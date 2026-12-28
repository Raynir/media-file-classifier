using System.Globalization;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.History;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Details;
using MediaFileClassifier.Ui.ViewModels.Import;

namespace MediaFileClassifier.Ui.Details;

/// <summary>
/// The texts of the edit history (E07-S07, sections 3 and 9).
/// </summary>
/// <param name="localizer">UI strings.</param>
internal sealed class HistoryTexts(Localizer localizer)
{
    private const int RestoreNameLimit = 80;

    public static string IconKey(MetadataOperationKind kind) => kind switch
    {
        MetadataOperationKind.Edit or MetadataOperationKind.BulkEdit => "Icon.Provenance.Edited",
        MetadataOperationKind.Review => "Icon.Review",
        MetadataOperationKind.Analysis or MetadataOperationKind.AiResultsRemoved => "Icon.Provenance.Ai",
        MetadataOperationKind.Import => "Icon.Download",
        MetadataOperationKind.DuplicateMerge => "Icon.Duplicates",
        MetadataOperationKind.FileRead or MetadataOperationKind.Pairing => "Icon.File",
        MetadataOperationKind.TagRename or MetadataOperationKind.TagMerge or MetadataOperationKind.TagDelete => "Icon.Tag",
        MetadataOperationKind.CustomFieldChange or MetadataOperationKind.CustomFieldDelete or MetadataOperationKind.CustomFieldChoiceDelete => "Icon.TextScan",
        _ => "Icon.History",
    };

    public static bool Has(MetadataState state) => state.Value is not null && state.Source != MetadataChangeSource.Rejected;

    public static string Retention(Localizer localizer, HistoryRetention retention) => localizer.Get("History_Retention_" + retention);

    public string Title(ItemHistoryEntry entry)
    {
        var operation = entry.Operation;
        var kind = operation.Kind;
        if (kind != MetadataOperationKind.Undo)
        {
            return Title(kind, operation, entry.IsFirstValues);
        }

        return operation.Detail?.UndoneKind is { } undone
            ? localizer.Format("History_Title_Undo", Title(undone, operation, entry.IsFirstValues))
            : localizer.Get("History_Title_UndoUnknown");
    }

    public string Label(MetadataKey key, HistoryCustomField? custom) => key switch
    {
        { Field: { } field } => localizer.Get(field switch
        {
            DescriptiveField.Title => "Details_Title_Label",
            DescriptiveField.Description => "Details_Description",
            _ => "Editor_Field_" + field,
        }),
        { Tag: not null } => localizer.Get("Details_Tags"),
        { CustomField: not null } => custom?.Name ?? localizer.Get("History_Field_Gone"),
        _ => localizer.Get("History_Field_Unknown"),
    };

    public string Value(FieldValue? value) =>
        value is null || value.Items.All(string.IsNullOrWhiteSpace) ? localizer.Get("History_Empty") : string.Join(", ", value.Items);

    public string Value(MetadataKey key, MetadataState state, CustomFieldValue? custom)
    {
        if (key.CustomField is null)
        {
            return Value(state.Value);
        }

        return custom is null ? localizer.Get("History_Empty") : CustomFieldFormat.ToText(custom, CultureInfo.CurrentCulture);
    }

    public string? Source(MetadataChangeSource source) => source switch
    {
        MetadataChangeSource.AI => localizer.Get("Provenance_Ai"),
        MetadataChangeSource.Edited => localizer.Get("Provenance_Edited"),
        MetadataChangeSource.Accepted => localizer.Get("Provenance_Accepted"),
        MetadataChangeSource.Technical => localizer.Get("History_Source_File"),
        _ => null,
    };

    public string Blocked(HistoryRestoreState state) => localizer.Get(state switch
    {
        HistoryRestoreState.Current => "History_CurrentValue",
        HistoryRestoreState.CustomFieldDeleted => "History_Blocked_FieldDeleted",
        HistoryRestoreState.CustomFieldTypeChanged => "History_Blocked_TypeChanged",
        HistoryRestoreState.ChoiceDeleted => "History_Blocked_ChoiceDeleted",
        _ => "History_Blocked_Newer",
    });

    public IReadOnlyList<HistoryRowViewModel> Rows(ItemHistoryEntry entry)
    {
        var rows = new List<HistoryRowViewModel>();
        var tags = entry.Values.Where(value => value.Key.Tag is not null).ToList();
        foreach (var value in entry.Values)
        {
            if (value.Key.Tag is null)
            {
                rows.Add(FieldRow(value));
            }
            else if (ReferenceEquals(value, tags[0]))
            {
                rows.Add(TagRow(tags));
            }
        }

        return rows;
    }

    private static string Cut(string text) => text.Length <= RestoreNameLimit ? text : text[..(RestoreNameLimit - 1)] + "…";

    private static string TagText(ItemHistoryValue value) =>
        value.After?.Value?.Items.FirstOrDefault() ?? value.Before.Value?.Items.FirstOrDefault() ?? value.Key.Tag!.Value;

    // "+" added, "−" removed, "⊘" rejected, "✓" only the source changed, as when an AI tag is accepted (DNEW-584).
    private static (string Sign, string Word) TagChange(ItemHistoryValue value)
    {
        var (had, after) = (Has(value.Before), value.After);
        if (after is null)
        {
            return had ? ("−", "History_Tag_Removed") : ("+", "History_Tag_Added");
        }

        if (after.Source == MetadataChangeSource.Rejected)
        {
            return ("⊘", "History_Tag_Rejected");
        }

        return (had, Has(after)) switch
        {
            (false, true) => ("+", "History_Tag_Added"),
            (true, false) => ("−", "History_Tag_Removed"),
            (true, true) => ("✓", "History_Tag_Confirmed"),
            _ => (string.Empty, "History_Tag_Unrejected"),
        };
    }

    private HistoryRowViewModel FieldRow(ItemHistoryValue value)
    {
        var label = Label(value.Key, value.Custom);
        var was = Value(value.Key, value.Before, value.Custom?.Before);
        var now = value.After is { } after ? Value(value.Key, after, value.Custom?.After) : null;
        var same = now == was;
        var target = value.Restore == HistoryRestoreState.Available ? HistoryRestoreTarget.Of(value.Key) : null;
        return new HistoryRowViewModel(
            label,
            was,
            now,
            same ? Source(value.Before.Source) : null,
            same ? Source(value.After!.Source) : null,
            null,
            target is null ? Blocked(value.Restore) : null,
            target,
            Cut(localizer.Format("History_Restore_Name", label, was)),
            now is null ? localizer.Format("History_Row_WasName", label, was) : localizer.Format("History_Row_Name", label, was, now));
    }

    private HistoryRowViewModel TagRow(IReadOnlyList<ItemHistoryValue> tags)
    {
        var label = Label(tags[0].Key, null);
        var changes = tags.Select(value => (Change: TagChange(value), Name: TagText(value))).ToList();
        var shown = string.Join("   ", changes.Select(change => $"{change.Change.Sign} {change.Name}".TrimStart()));
        var spoken = string.Join(", ", changes.GroupBy(change => change.Change.Word)
            .Select(group => localizer.Format(group.Key, string.Join(", ", group.Select(change => change.Name)))));
        var state = tags.Select(value => value.Restore).FirstOrDefault(restore => restore != HistoryRestoreState.Current, HistoryRestoreState.Current);
        var target = tags.Any(value => value.Restore == HistoryRestoreState.Available) ? HistoryRestoreTarget.Tags : null;
        return new HistoryRowViewModel(
            label,
            null,
            null,
            null,
            null,
            shown,
            target is null ? Blocked(state) : null,
            target,
            localizer.Get("History_Restore_TagsName"),
            $"{label}, {spoken}");
    }

    private string Title(MetadataOperationKind kind, MetadataLogOperation operation, bool isFirst)
    {
        var name = operation.Detail?.Name ?? string.Empty;
        return kind switch
        {
            MetadataOperationKind.Edit => localizer.Get("History_Title_Edit"),
            MetadataOperationKind.BulkEdit => localizer.Counted("History_Title_Bulk", operation.ItemCount),
            MetadataOperationKind.Review => localizer.Get("History_Title_Review"),
            MetadataOperationKind.Analysis => localizer.Get(isFirst ? "History_Title_Analyzed" : "History_Title_AnalyzedAgain"),
            MetadataOperationKind.AiResultsRemoved => localizer.Get("History_Title_AiRemoved"),
            MetadataOperationKind.Import => localizer.Format("History_Title_Import", name),
            MetadataOperationKind.DuplicateMerge => localizer.Get("History_Title_DuplicateMerge"),
            MetadataOperationKind.Pairing => localizer.Get("History_Title_Pairing"),
            MetadataOperationKind.FileRead => localizer.Get("History_Title_FileRead"),
            MetadataOperationKind.TagRename => localizer.Format("History_Title_TagRename", name, operation.Detail?.NewName ?? string.Empty),
            MetadataOperationKind.TagMerge => localizer.Format("History_Title_TagMerge", name, operation.Detail?.NewName ?? string.Empty),
            MetadataOperationKind.TagDelete => localizer.Format("History_Title_TagDelete", name),
            MetadataOperationKind.CustomFieldChange or MetadataOperationKind.CustomFieldChoiceDelete => localizer.Format("History_Title_FieldChange", name),
            MetadataOperationKind.CustomFieldDelete => localizer.Format("History_Title_FieldDelete", name),
            MetadataOperationKind.Restore => localizer.Get("History_Title_Restore"),
            _ => localizer.Get("History_Title_UndoUnknown"),
        };
    }
}
