using System.Globalization;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;

/// <content>
/// The custom fields of a package (D1189): their definitions, then each item's values by the rules of user values (D960).
/// </content>
internal sealed partial class LibraryPackageMerger
{
    private sealed partial class Merge
    {
        private readonly Dictionary<Id<CustomField>, PackageCustomField> packageFields = [];
        private readonly Dictionary<Id<CustomField>, MappedField> fieldMap = [];
        private readonly HashSet<Id<CustomField>> joinedFields = [];
        private List<CustomField> ownFields = [];

        public async Task LoadCustomFieldsAsync(CancellationToken cancellationToken)
        {
            foreach (var field in rows.ReadCustomFields(ref skipped))
            {
                packageFields[field.Id] = field;
            }

            if (packageFields.Count == 0)
            {
                return;
            }

            ownFields = await db.CustomFields.AsNoTracking().Where(field => field.DeletedAt == null).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (options.IncludeLibraryData)
            {
                // All of them, in the package's order; otherwise only those a merged item has a value of.
                foreach (var field in packageFields.Values.ToList())
                {
                    await MapFieldAsync(field, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        // The same type, and no two different units: 5 mi mustn't turn into 5 km (DNEW-490).
        private static bool Fits(CustomField own, PackageCustomField incoming) =>
            own.Type == incoming.Type
            && (own.Type != CustomFieldType.Number || string.IsNullOrWhiteSpace(own.Unit) || incoming.Unit is null
                || string.Equals(own.Unit.Trim(), incoming.Unit, StringComparison.OrdinalIgnoreCase));

        // The package's values of an item, with the library's fields and choices; what it can't hold is counted as skipped.
        private async Task<List<CustomFieldEntry>> ReadCustomValuesAsync(Guid packageItemId, bool countSkipped, CancellationToken cancellationToken)
        {
            var values = new List<CustomFieldEntry>();
            foreach (var value in rows.ReadCustomValues(packageItemId))
            {
                if (packageFields.TryGetValue(value.FieldId, out var field))
                {
                    var mapped = await MapFieldAsync(field, cancellationToken).ConfigureAwait(false);
                    var choice = value.ChoiceId is { } id && mapped.Choices.TryGetValue(id, out var own) ? own : (Id<CustomFieldChoice>?)null;
                    if (PackageEncoding.ReadCustomValue(field.Type, value.Text, choice) is { } read)
                    {
                        values.Add(new CustomFieldEntry(mapped.Id, read, value.UpdatedAt));
                        continue;
                    }
                }

                skipped += countSkipped ? 1 : 0;
            }

            return values;
        }

        private async Task MergeCustomValuesAsync(PackageMergePair pair, ItemMetadata result, ItemChange change, CancellationToken cancellationToken)
        {
            foreach (var entry in await ReadCustomValuesAsync(pair.PackageItemId, countSkipped: true, cancellationToken).ConfigureAwait(false))
            {
                if (result.GetCustomValue(entry.FieldId) is not { } own)
                {
                    result.SetCustomValue(entry.FieldId, entry.Value, entry.UpdatedAt);
                    change.Add(true, PackageItemChangeKinds.CustomFields);
                }
                else if (own != entry.Value)
                {
                    conflicts.Add(new PackageMergeConflict(
                        pair.TargetItemId,
                        pair.PackageItemId,
                        PackageConflictKind.CustomField,
                        Incoming: entry.Value.ToLogValue(),
                        IncomingChangedAt: entry.UpdatedAt,
                        CustomFieldId: entry.FieldId));
                }
            }
        }

        // By ID, then by name, then the "{name} (imported)" of an earlier import, else a new field (DNEW-488). A field the
        // package has by ID is another one, whatever its name, so it isn't matched by name, as with collections.
        private async Task<MappedField> MapFieldAsync(PackageCustomField incoming, CancellationToken cancellationToken)
        {
            if (fieldMap.TryGetValue(incoming.Id, out var known))
            {
                return known;
            }

            var key = CustomField.KeyOf(incoming.Name);
            var free = ownFields.FindAll(own => !joinedFields.Contains(own.Id) && Fits(own, incoming));
            var byName = free.FindAll(own => !packageFields.TryGetValue(own.Id, out var other) || !Fits(own, other));
            var match = free.Find(own => own.Id == incoming.Id)
                ?? byName.Find(own => own.NameKey == key)
                ?? byName.Find(own => IsImportedField(own.Name, incoming.Name));
            MappedField mapped;
            if (match is not null)
            {
                mapped = new MappedField(match.Id, await MergeChoicesAsync(match.Id, incoming, cancellationToken).ConfigureAwait(false));
                libraryData = libraryData with { CustomFieldsMatched = libraryData.CustomFieldsMatched + 1 };
            }
            else
            {
                // The limit of 50 fields applies to adding by hand (DNEW-485). A deleted field keeps its ID.
                var name = FindFreeName(incoming.Name, CustomFieldLimits.NameLength, other => ownFields.Exists(own => own.NameKey == CustomField.KeyOf(other)));
                match = new CustomField
                {
                    Id = await db.CustomFields.AnyAsync(own => own.Id == incoming.Id, cancellationToken).ConfigureAwait(false) ? Id<CustomField>.New() : incoming.Id,
                    Name = name,
                    Type = incoming.Type,
                    Unit = incoming.Unit,
                    Position = ownFields.Count == 0 ? 0 : ownFields.Max(own => own.Position) + 1,
                    CreatedAt = incoming.CreatedAt,
                };
                db.CustomFields.Add(match);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                db.ChangeTracker.Clear();
                ownFields.Add(match);
                var added = libraryData.CustomFieldChoicesAdded;
                mapped = new MappedField(match.Id, await MergeChoicesAsync(match.Id, incoming, cancellationToken).ConfigureAwait(false));
                libraryData = libraryData with
                {
                    CustomFieldsAdded = libraryData.CustomFieldsAdded + 1,
                    CustomFieldsRenamed = libraryData.CustomFieldsRenamed + (match.NameKey == key ? 0 : 1),
                    CustomFieldChoicesAdded = added,
                };
            }

            joinedFields.Add(match.Id);
            fieldMap[incoming.Id] = mapped;
            return mapped;
        }

        // By ID, then by name; missing ones go after the library's own, in the package's order.
        private async Task<Dictionary<Id<CustomFieldChoice>, Id<CustomFieldChoice>>> MergeChoicesAsync(
            Id<CustomField> fieldId,
            PackageCustomField incoming,
            CancellationToken cancellationToken)
        {
            var map = new Dictionary<Id<CustomFieldChoice>, Id<CustomFieldChoice>>();
            if (incoming.Choices.Count == 0)
            {
                return map;
            }

            var own = await db.CustomFieldChoices.AsNoTracking().Where(choice => choice.FieldId == fieldId && choice.DeletedAt == null)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var ids = incoming.Choices.ConvertAll(choice => choice.Id);
            var taken = (await db.CustomFieldChoices.Where(choice => ids.Contains(choice.Id)).Select(choice => choice.Id)
                .ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
            var position = own.Count == 0 ? 0 : own.Max(choice => choice.Position) + 1;
            var added = 0;
            foreach (var choice in incoming.Choices.Where(choice => choice.Name.Length > 0))
            {
                var match = own.Find(candidate => candidate.Id == choice.Id) ?? own.Find(candidate => candidate.NameKey == CustomField.KeyOf(choice.Name));
                if (match is null)
                {
                    match = new CustomFieldChoice
                    {
                        Id = taken.Contains(choice.Id) ? Id<CustomFieldChoice>.New() : choice.Id,
                        FieldId = fieldId,
                        Name = choice.Name,
                        Position = position++,
                    };
                    own.Add(match);
                    db.CustomFieldChoices.Add(match);
                    added++;
                }

                map[choice.Id] = match.Id;
            }

            if (added > 0)
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                db.ChangeTracker.Clear();
                libraryData = libraryData with { CustomFieldChoicesAdded = libraryData.CustomFieldChoicesAdded + added };
            }

            return map;
        }

        // Exactly the name FindFreeName would make, unlike IsImportedName: here nothing but the name says it's the same field.
        private static bool IsImportedField(string own, string incoming)
        {
            var suffix = ImportedSuffix().Match(own);
            if (!suffix.Success)
            {
                return false;
            }

            var number = suffix.Groups[1].Success ? int.TryParse(suffix.Groups[1].ValueSpan, NumberStyles.AllowLeadingWhite, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0 : 1;
            return number > 0 && CustomField.KeyOf(NumberedName(incoming, CustomFieldLimits.NameLength, number)) == CustomField.KeyOf(own);
        }

        // A package field's counterpart in the library, and those of its choices.
        private sealed record MappedField(Id<CustomField> Id, Dictionary<Id<CustomFieldChoice>, Id<CustomFieldChoice>> Choices);
    }
}
