using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.ViewModels.CustomFields;
using MediaFileClassifier.UseCases.CustomFields;
using MediaFileClassifier.UseCases.CustomFields.CreateCustomField;
using MediaFileClassifier.UseCases.CustomFields.DeleteCustomFieldChoice;
using MediaFileClassifier.UseCases.CustomFields.UndoCustomFieldOperation;
using MediaFileClassifier.UseCases.CustomFields.UpdateCustomField;

namespace MediaFileClassifier.Ui.Tests.CustomFields;

public sealed class CustomFieldsViewModelTests
{
    [Theory]
    [InlineData(CustomFieldType.Text)]
    [InlineData(CustomFieldType.Number)]
    [InlineData(CustomFieldType.Date)]
    [InlineData(CustomFieldType.Choice)]
    [InlineData(CustomFieldType.Rating)]
    public Task EachTypeCanBeDefined(CustomFieldType type) => TestApp.RunAsync(async () =>
    {
        var bed = new CustomFieldsBed();
        await bed.Model.LoadAsync();
        Assert.True(bed.Model.IsEmpty);

        await bed.Model.AddFieldCommand.ExecuteAsync(null);
        var editor = bed.Model.Editor!;
        editor.Name = "  Event ";
        editor.SelectedType = editor.Types.Single(option => option.Type == type);
        editor.Unit = "km";
        editor.NewChoice = "Wedding";
        await bed.Model.SaveCommand.ExecuteAsync(null);

        var sent = Assert.IsType<CreateCustomFieldCommand>(Assert.Single(bed.Sender.Changes));
        Assert.Equal(("Event", type), (sent.Name, sent.Type));
        Assert.Equal(type == CustomFieldType.Number ? "km" : null, sent.Unit);
        Assert.Equal(type == CustomFieldType.Choice ? ["Wedding"] : null, sent.Choices);
        Assert.Equal("Event", Assert.Single(bed.Model.Fields).Name);
        Assert.False(bed.Model.Editor!.IsNew);
    });

    [Theory]
    [InlineData("Title")]
    [InlineData("tags")]
    [InlineData("File size")]
    public Task ALabelTheAppShowsIsRefused(string name) => TestApp.RunAsync(async () =>
    {
        var bed = new CustomFieldsBed();
        await bed.Model.LoadAsync();
        await bed.Model.AddFieldCommand.ExecuteAsync(null);
        bed.Model.Editor!.Name = name;

        await bed.Model.SaveCommand.ExecuteAsync(null);

        Assert.Empty(bed.Sender.Changes);
        Assert.Contains("built-in field", bed.Model.Editor.NameError, StringComparison.Ordinal);
    });

    [Fact]
    public Task EveryRefusalHasItsOwnText() => TestApp.RunAsync(async () =>
    {
        var bed = new CustomFieldsBed();
        bed.Add("Event", CustomFieldType.Text);
        await bed.Model.LoadAsync();
        HashSet<string> texts = [];
        foreach (var code in Enum.GetValues<CustomFieldErrorCode>())
        {
            bed.Sender.Refusal = new CustomFieldResult(code) { Name = "Event", Limit = 50 };
            bed.Model.Editor!.Name = $"Trip {code}";
            await bed.Model.SaveCommand.ExecuteAsync(null);
            var editor = bed.Model.Editor;
            var text = editor?.NameError ?? editor?.UnitError ?? editor?.ChoiceError ?? bed.Model.ErrorText;
            Assert.False(string.IsNullOrEmpty(text), code.ToString());
            Assert.DoesNotContain("CustomFields_", text, StringComparison.Ordinal);
            texts.Add(text);
            bed.Model.IsImportRunning = false;
            bed.Model.ErrorText = null;
        }

        // Two limits of characters read the same.
        Assert.True(texts.Count >= Enum.GetValues<CustomFieldErrorCode>().Length - 2);
    });

    [Fact]
    public Task AnImportMakesTheDialogReadOnly() => TestApp.RunAsync(async () =>
    {
        var bed = new CustomFieldsBed();
        bed.Add("Event", CustomFieldType.Text);
        await bed.Model.LoadAsync();

        bed.Model.IsImportRunning = true;

        Assert.False(bed.Model.SaveCommand.CanExecute(null));
        Assert.False(bed.Model.AddFieldCommand.CanExecute(null));
        Assert.False(bed.Model.DeleteFieldCommand.CanExecute(null));
    });

    [Theory]
    [InlineData(CustomFieldType.Number, "2 of 5 values aren't numbers. Change them first.")]
    [InlineData(CustomFieldType.Date, "2 of 5 values aren't dates. Change them first.")]
    [InlineData(CustomFieldType.Rating, "2 of 5 values aren't whole numbers from 1 to 5. Change them first.")]
    public Task ValuesThatDontFitBlockTheSaveAndCanBeShown(CustomFieldType type, string expected) => TestApp.RunAsync(async () =>
    {
        var bed = new CustomFieldsBed();
        bed.Add("Event", CustomFieldType.Text, used: 5);
        Id<MediaItem>[] items = [Id<MediaItem>.New(), Id<MediaItem>.New()];
        bed.Sender.Check = new CustomFieldTypeCheck(5, items, 0);
        await bed.Model.LoadAsync();
        var editor = bed.Model.Editor!;
        var closed = false;
        bed.Model.CloseRequested += (_, _) => closed = true;

        editor.SelectedType = editor.Types.Single(option => option.Type == type);
        await TestWait.UntilAsync(() => editor.TypeCheckText is not null, () => "the type check");

        Assert.Equal(expected, editor.TypeCheckText);
        Assert.False(bed.Model.SaveCommand.CanExecute(null));
        bed.Model.ShowItemsCommand.Execute(null);
        Assert.True(closed);
        Assert.Equal(items, bed.Model.ItemsToShow!.Value.Ids);
        Assert.Equal($"Event: doesn't fit {type}", bed.Model.ItemsToShow.Value.Label);

        // The type change is dropped, so closing has nothing to ask about.
        Assert.Equal(0, bed.Dialogs.UnsavedAsked);
        Assert.False(bed.Model.Editor!.IsDirty);
    });

    [Theory]
    [InlineData(CustomFieldType.Number, "1 of 5 values isn't a number. Change it first.")]
    [InlineData(CustomFieldType.Date, "1 of 5 values isn't a date. Change it first.")]
    [InlineData(CustomFieldType.Rating, "1 of 5 values isn't a whole number from 1 to 5. Change it first.")]
    [InlineData(CustomFieldType.Choice, "1 of 5 values can't be a choice. Change it first.")]
    public Task OneValueThatDoesntFitReadsInTheSingular(CustomFieldType type, string expected) => TestApp.RunAsync(async () =>
    {
        var bed = new CustomFieldsBed();
        bed.Add("Event", CustomFieldType.Text, used: 5);
        bed.Sender.Check = new CustomFieldTypeCheck(5, [Id<MediaItem>.New()], 0);
        await bed.Model.LoadAsync();
        var editor = bed.Model.Editor!;

        editor.SelectedType = editor.Types.Single(option => option.Type == type);
        await TestWait.UntilAsync(() => editor.TypeCheckText is not null, () => "the type check");

        Assert.Equal(expected, editor.TypeCheckText);
    });

    [Theory]
    [InlineData(UnsavedChangesChoice.Stay, false)]
    [InlineData(UnsavedChangesChoice.Discard, true)]
    public Task ShowingItemsAsksAboutOtherUnsavedChanges(UnsavedChangesChoice answer, bool shown) => TestApp.RunAsync(async () =>
    {
        var bed = new CustomFieldsBed();
        bed.Add("Event", CustomFieldType.Text, used: 5);
        bed.Sender.Check = new CustomFieldTypeCheck(5, [Id<MediaItem>.New()], 0);
        bed.Dialogs.Unsaved = answer;
        await bed.Model.LoadAsync();
        var editor = bed.Model.Editor!;
        var closed = false;
        bed.Model.CloseRequested += (_, _) => closed = true;

        editor.Name = "Occasion";
        editor.SelectedType = editor.Types.Single(option => option.Type == CustomFieldType.Number);
        await TestWait.UntilAsync(() => editor.TypeCheckText is not null, () => "the type check");
        bed.Model.ShowItemsCommand.Execute(null);

        Assert.Equal(1, bed.Dialogs.UnsavedAsked);
        Assert.Equal(shown, closed);
        Assert.Equal(shown, bed.Model.ItemsToShow is not null);
        Assert.Equal(!shown, bed.Model.Editor!.IsDirty);
    });

    [Theory]
    [InlineData(CustomFieldType.Choice)]
    [InlineData(CustomFieldType.Text)]
    public Task ATypeChangeCanBeUndone_AlsoOfAChoiceFieldWithoutValues(CustomFieldType from) => TestApp.RunAsync(async () =>
    {
        var bed = new CustomFieldsBed();
        bed.Add("Event", from);
        await bed.Model.LoadAsync();
        var editor = bed.Model.Editor!;

        editor.SelectedType = editor.Types.Single(option => option.Type == CustomFieldType.Number);
        await TestWait.UntilAsync(() => !editor.IsTypeBlocked, () => "the type check");
        await bed.Model.SaveCommand.ExecuteAsync(null);

        Assert.IsType<UpdateCustomFieldCommand>(bed.Sender.Changes[0]);
        Assert.Equal("\"Event\" is now a Number field.", bed.Model.NoticeText);
        await bed.Model.UndoCommand.ExecuteAsync(null);
        Assert.IsType<UndoCustomFieldOperationCommand>(bed.Sender.Changes[1]);
        Assert.Equal($"\"Event\" is a {from} field again.", bed.Model.NoticeText);
        Assert.False(bed.Model.CanUndo);
    });

    [Theory]
    [InlineData(0, true, 0)]
    [InlineData(3, true, 1)]
    [InlineData(3, false, 1)]
    public Task DeletingAFieldAsksOnlyWhenItHasValues(int used, bool confirms, int questions) => TestApp.RunAsync(async () =>
    {
        var bed = new CustomFieldsBed();
        bed.Add("Event", CustomFieldType.Text, used);
        bed.Dialogs.Confirms = confirms;
        await bed.Model.LoadAsync();

        await bed.Model.DeleteFieldCommand.ExecuteAsync(null);

        Assert.Equal(questions, bed.Dialogs.Questions.Count);
        var deleted = questions == 0 || confirms;
        Assert.Equal(deleted ? 0 : 1, bed.Model.Fields.Count);
        Assert.Equal(deleted ? "Field \"Event\" deleted." : null, bed.Model.NoticeText);
        Assert.Equal(deleted, bed.Model.CanUndo);
    });

    [Theory]
    [InlineData(null)]
    [InlineData("Used in 1 saved search: Weddings", "Weddings")]
    [InlineData("Used in 2 saved searches: Birthdays, Weddings", "Birthdays", "Weddings")]
    public Task DeletingAFieldNamesTheSavedSearchesThatUseIt(string? expected, params string[] searches) => TestApp.RunAsync(async () =>
    {
        var bed = new CustomFieldsBed();
        bed.Add("Event", CustomFieldType.Text, used: 3);
        bed.Sender.Searches.AddRange(searches);
        await bed.Model.LoadAsync();

        await bed.Model.DeleteFieldCommand.ExecuteAsync(null);

        Assert.Equal(expected, Assert.IsType<DeleteFieldQuestionViewModel>(bed.Dialogs.Questions.Single()).SearchesText);
    });

    [Fact]
    public Task DeletingAChoiceRefreshesTheCountsOfTheOthers() => TestApp.RunAsync(async () =>
    {
        var bed = new CustomFieldsBed();
        var field = bed.Add("Event", CustomFieldType.Choice, 0, "Wedding", "Birthday");
        await bed.Model.LoadAsync();
        var editor = bed.Model.Editor!;
        bed.Sender.ChoiceUsage[field.Choices[1].Id] = 3;

        await bed.Model.DeleteChoiceCommand.ExecuteAsync(editor.Choices[0]);

        var other = editor.Choices.Single(row => row.Name == "Birthday");
        Assert.Equal(3, other.Count);
        Assert.Equal("Birthday, 3 items", other.AccessibleName);
    });

    [Fact]
    public Task ARefusedRenameStopsTheSaveAlsoWithAChoiceTyped() => TestApp.RunAsync(async () =>
    {
        var bed = new CustomFieldsBed();
        bed.Add("Event", CustomFieldType.Choice, 0, "Wedding", "Birthday");
        await bed.Model.LoadAsync();
        var editor = bed.Model.Editor!;
        editor.BeginRename(editor.Choices[1]);
        editor.Choices[1].EditName = "Wedding";
        editor.NewChoice = "Trip";

        await bed.Model.SaveCommand.ExecuteAsync(null);

        Assert.Empty(bed.Sender.Changes);
        Assert.NotNull(editor.ChoiceError);
    });

    [Fact]
    public Task AChoiceStillBeingTypedCountsAsUnsaved() => TestApp.RunAsync(async () =>
    {
        var bed = new CustomFieldsBed();
        bed.Add("Event", CustomFieldType.Choice, 0, "Wedding");
        await bed.Model.LoadAsync();

        bed.Model.Editor!.NewChoice = "Trip";

        Assert.False(await bed.Model.CanCloseAsync());
        Assert.Equal(1, bed.Dialogs.UnsavedAsked);
    });

    [Fact]
    public Task AStagedTypeChangeIsCheckedAgainAfterAChange() => TestApp.RunAsync(async () =>
    {
        var bed = new CustomFieldsBed();
        bed.Add("Event", CustomFieldType.Choice, 0, "Wedding", "Birthday");
        bed.Sender.Check = new CustomFieldTypeCheck(2, [Id<MediaItem>.New()], 0);
        await bed.Model.LoadAsync();
        var editor = bed.Model.Editor!;
        editor.SelectedType = editor.Types.Single(option => option.Type == CustomFieldType.Number);
        await TestWait.UntilAsync(() => editor.TypeCheckText is not null, () => "the type check");

        bed.Sender.Check = new CustomFieldTypeCheck(2, [], 0);
        await bed.Model.DeleteChoiceCommand.ExecuteAsync(editor.Choices[0]);

        await TestWait.UntilAsync(() => !editor.IsTypeBlocked, () => editor.TypeCheckText ?? "no check");
    });

    [Fact]
    public Task DeletingAUsedChoiceCanChangeItsItemsToAnother() => TestApp.RunAsync(async () =>
    {
        var bed = new CustomFieldsBed();
        var field = bed.Add("Event", CustomFieldType.Choice, 2, "Wedding", "Birthday");
        await bed.Model.LoadAsync();
        var editor = bed.Model.Editor!;
        editor.Name = "Occasion";
        bed.Dialogs.Confirms = true;
        var question = bed.Model.DeleteChoiceCommand;

        await question.ExecuteAsync(editor.Choices[1]);

        var sent = Assert.IsType<DeleteCustomFieldChoiceCommand>(Assert.Single(bed.Sender.Changes));
        Assert.Equal(field.Choices[1].Id, sent.ChoiceId);
        Assert.Null(sent.ReplacementId);
        Assert.Equal("Choice \"Birthday\" deleted.", bed.Model.NoticeText);

        // What was staged stays.
        Assert.Equal("Occasion", bed.Model.Editor!.Name);
    });

    [Theory]
    [InlineData(UnsavedChangesChoice.Save, "Source", 1)]
    [InlineData(UnsavedChangesChoice.Discard, "Source", 0)]
    [InlineData(UnsavedChangesChoice.Stay, "Event", 0)]
    public Task LeavingWithUnsavedChangesAsks(UnsavedChangesChoice answer, string open, int saves) => TestApp.RunAsync(async () =>
    {
        var bed = new CustomFieldsBed();
        bed.Add("Event", CustomFieldType.Text);
        bed.Add("Source", CustomFieldType.Text);
        bed.Dialogs.Unsaved = answer;
        await bed.Model.LoadAsync();
        bed.Model.Editor!.Name = "Trip";

        bed.Model.SelectedRow = bed.Model.Fields[1];
        await TestWait.UntilAsync(() => bed.Model.SelectedRow?.Name == open && bed.Model.Editor?.Original?.Field.Name == open, () => bed.Model.SelectedRow?.Name ?? "nothing selected");

        Assert.Equal(1, bed.Dialogs.UnsavedAsked);
        Assert.Equal(saves, bed.Sender.Changes.Count);
    });

    [Fact]
    public Task FieldsAndChoicesCanBeReordered_AndChoicesRenamed() => TestApp.RunAsync(async () =>
    {
        var bed = new CustomFieldsBed();
        bed.Add("Event", CustomFieldType.Choice, 0, "Wedding", "Birthday");
        bed.Add("Source", CustomFieldType.Text);
        await bed.Model.LoadAsync();
        var editor = bed.Model.Editor!;

        bed.Model.MoveChoice(editor.Choices[1], 0);
        editor.BeginRename(editor.Choices[0]);
        editor.Choices[0].EditName = "wedding";
        editor.CommitRename(editor.Choices[0]);
        Assert.Equal("\"wedding\" is already in the list.", editor.ChoiceError);
        editor.Choices[0].EditName = "Party";
        editor.CommitRename(editor.Choices[0]);
        Assert.Equal(["Party", "Wedding"], editor.Choices.Select(choice => choice.Name));
        Assert.True(editor.IsDirty);

        await bed.Model.MoveFieldAsync(bed.Model.Fields[1], 0);

        Assert.Equal(["Source", "Event"], bed.Model.Fields.Select(row => row.Name));
        Assert.Equal("Source, now 1 of 2", bed.Model.Announcement);
        Assert.Same(editor, bed.Model.Editor);
    });
}
