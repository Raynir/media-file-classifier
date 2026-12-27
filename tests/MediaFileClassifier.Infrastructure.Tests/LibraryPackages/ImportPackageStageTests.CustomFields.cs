using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.UseCases.CustomFields;
using MediaFileClassifier.UseCases.LibraryPackages.ResolveImport;
using MediaFileClassifier.UseCases.LibraryPackages.UndoImport;
using MediaFileClassifier.UseCases.Metadata;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

// Custom fields through the whole import: the report, the choices about conflicts and Undo (MFC-1227).
public sealed partial class ImportPackageStageTests
{
    private static async Task<Id<CustomField>> AddFieldAsync(LibraryTestBed bed, string name, CustomFieldType type, params string[] choices)
    {
        var field = new CustomField { Id = Id<CustomField>.New(), Name = name, Type = type, CreatedAt = LibraryTestBed.Start };
        await bed.Library.CustomFields.AddAsync(field, choices, Token);
        return field.Id;
    }

    // "beach" and "same" get a value in the package, and "beach" another one in the library.
    private async Task<Id<CustomField>> ConflictOnCustomFieldAsync()
    {
        var theirs = await AddFieldAsync(set.Source, "Event", CustomFieldType.Choice, "Trip");
        var trip = CustomFieldValue.FromChoice(Assert.Single(await set.Source.Library.CustomFields.GetAllAsync(cancellationToken: Token)).Choices[0].Id);
        foreach (var path in new[] { "Photos:album/beach.jpg", "Photos:album/same.jpg" })
        {
            await set.Source.Library.Metadata.UpdateAsync(new(set.SourceIds[path]), metadata => metadata.SetCustomValue(theirs, trip, LibraryTestBed.Start), Token);
        }

        await set.Source.Library.PackageWriter.WriteAsync(LibraryPackageOptions.Default, set.PackagePath, cancellationToken: Token);
        var own = await AddFieldAsync(set.Target, "Event", CustomFieldType.Choice, "Wedding");
        var wedding = CustomFieldValue.FromChoice(Assert.Single(await Library.CustomFields.GetAllAsync(cancellationToken: Token)).Choices[0].Id);
        await Library.Metadata.UpdateAsync(Target("beach").Id, metadata => metadata.SetCustomValue(own, wedding, LibraryTestBed.Start), Token);
        return own;
    }

    private async Task<string?> ChoiceAsync(string item, Id<CustomField> field) =>
        (await Library.Metadata.GetAsync(Target(item).Id, Token)).GetCustomValue(field)?.ChoiceName;

    [Fact]
    public async Task CustomFieldConflict_IsReported_AndTakingItIsAnnounced()
    {
        var field = await ConflictOnCustomFieldAsync();
        await RunAsync();

        Assert.Single(publisher.Of<CustomFieldsChanged>());
        Assert.Contains(publisher.Of<ItemsMetadataChanged>(), change => change.Change.HasFlag(ItemMetadataChange.CustomFields));
        Assert.Equal("Trip", await ChoiceAsync("same", field));
        var entry = Assert.Single(await ConflictsAsync());
        Assert.Equal(("Event", "Wedding", "Trip", true), (entry.CustomField?.Name, entry.CurrentCustomValue?.ChoiceName, entry.IncomingCustomValue?.ChoiceName, entry.CanTakeIncoming));
        publisher.Notifications.Clear();

        var taken = await Resolver().Handle(new ResolvePackageConflictsCommand([entry.Conflict.Id], PackageConflictDecision.TakeIncoming), Token);

        Assert.Equal(PackageResolveOutcome.Done, taken.Outcome);
        Assert.Equal("Trip", await ChoiceAsync("beach", field));
        Assert.True(Assert.Single(publisher.Of<ItemsMetadataChanged>()).Change.HasFlag(ItemMetadataChange.CustomFields));
    }

    [Fact]
    public async Task CustomFieldConflict_WhoseChoiceOrFieldWasDeleted_CannotBeTaken()
    {
        var field = await ConflictOnCustomFieldAsync();
        await RunAsync();
        var trip = Assert.Single(await Library.CustomFields.GetAllAsync(cancellationToken: Token)).Choices.Single(choice => choice.Name == "Trip");

        await Library.CustomFields.DeleteChoiceAsync(trip.Id, null, new MetadataOperation(MetadataOperationKind.CustomFieldChoiceDelete), cancellationToken: Token);
        var withoutChoice = Assert.Single(await ConflictsAsync());
        await Library.CustomFields.DeleteAsync(field, new MetadataOperation(MetadataOperationKind.CustomFieldDelete), cancellationToken: Token);
        var withoutField = Assert.Single(await ConflictsAsync());

        Assert.Equal((false, "Trip"), (withoutChoice.CanTakeIncoming, withoutChoice.IncomingCustomValue?.ChoiceName));
        Assert.Equal((false, "Event"), (withoutField.CanTakeIncoming, withoutField.CustomField?.Name));
        var taken = await Resolver().Handle(new ResolvePackageConflictsCommand([withoutField.Conflict.Id], PackageConflictDecision.TakeIncoming), Token);
        Assert.Equal((PackageResolveOutcome.Done, 0), (taken.Outcome, taken.MergedCount));
        Assert.Equal(PackageConflictDecision.None, Assert.Single(await ConflictsAsync()).Conflict.Decision);
        Assert.Empty((await Library.Metadata.GetAsync(Target("beach").Id, Token)).CustomValues);
    }

    [Fact]
    public async Task ConfirmedMatch_ThatBringsANewField_IsAnnounced()
    {
        var field = await AddFieldAsync(set.Source, "Place", CustomFieldType.Text);
        await set.Source.Library.Metadata.UpdateAsync(new(set.SourceIds["Photos:album/name.jpg"]), metadata => metadata.SetCustomValue(field, CustomFieldValue.FromText("Rome"), LibraryTestBed.Start), Token);
        await set.Source.Library.PackageWriter.WriteAsync(LibraryPackageOptions.Default, set.PackagePath, cancellationToken: Token);
        await RunAsync();
        await Library.CustomFields.DeleteAsync(field, new MetadataOperation(MetadataOperationKind.CustomFieldDelete), cancellationToken: Token);
        publisher.Notifications.Clear();

        await MergeAsync(("name.jpg", "name"));

        Assert.Equal("Rome", Assert.Single((await Library.Metadata.GetAsync(Target("name").Id, Token)).CustomValues).Value.Text);
        Assert.Single(publisher.Of<CustomFieldsChanged>());
    }

    [Fact]
    public async Task Undo_RemovesTheImportedFieldsAndValues()
    {
        var field = await AddFieldAsync(set.Source, "Place", CustomFieldType.Text);
        await set.Source.Library.Metadata.UpdateAsync(new(set.SourceIds["Photos:album/beach.jpg"]), metadata => metadata.SetCustomValue(field, CustomFieldValue.FromText("Rome"), LibraryTestBed.Start), Token);
        await set.Source.Library.PackageWriter.WriteAsync(LibraryPackageOptions.Default, set.PackagePath, cancellationToken: Token);
        var id = (await ImportAsync()).Id;
        Assert.Single(await Library.CustomFields.GetAllAsync(cancellationToken: Token));
        await using var app = await OpenInAppAsync();

        var result = await app.UndoAsync(id);

        Assert.Equal(UndoImportOutcome.Done, result.Outcome);
        Assert.Empty(await app.Library.CustomFields.GetAllAsync(cancellationToken: Token));
        Assert.Empty((await app.Library.Metadata.GetAsync(Target("beach").Id, Token)).CustomValues);
    }

    [Fact]
    public async Task ItemChanges_CountAnItemWhoseCustomValueWasEditedSinceTheImport()
    {
        var field = await AddFieldAsync(set.Target, "Place", CustomFieldType.Text);
        await RunAsync();
        var before = await Library.ImportReport.GetItemChangesAsync(Token);

        await Library.Metadata.UpdateAsync(Target("beach").Id, metadata => metadata.SetCustomValue(field, CustomFieldValue.FromText("Rome"), DateTimeOffset.MaxValue.AddYears(-1)), Token);

        Assert.Equal(before!.EditedItems + 1, (await Library.ImportReport.GetItemChangesAsync(Token))!.EditedItems);
    }
}
