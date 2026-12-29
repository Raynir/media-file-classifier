using System.Globalization;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.Ui.ViewModels.Details;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Metadata.GetBulkMetadata;

namespace MediaFileClassifier.Ui.Tests.CustomFields;

/// <summary>
/// The "My fields" section of the single and the bulk editor (MFC-517).
/// </summary>
public sealed class CustomFieldsSectionViewModelTests
{
    private readonly FieldsSender sender = new();

    private static string Date(int year, int month, int day) =>
        CustomFieldFormat.ToText(CustomFieldValue.FromDate(new DateOnly(year, month, day)), CultureInfo.CurrentCulture);

    [Fact]
    public async Task Load_ShowsEveryFieldInOrder_WithItsValue_EmptyOnesToo()
    {
        sender.Values[sender.Id("Source")] = CustomFieldValue.FromText("Album");
        sender.Values[sender.Id("Taken over on")] = CustomFieldValue.FromDate(new DateOnly(2026, 12, 24));
        sender.Values[sender.Id("Rating")] = CustomFieldValue.FromRating(4);

        var editor = await LoadedAsync();

        Assert.Equal(["Source", "Distance", "Taken over on", "Event", "Rating"], editor.CustomFields.Inputs.Select(input => input.Name));
        Assert.Equal("Album", Input(editor, "Source").Text);
        Assert.Equal(string.Empty, Input(editor, "Distance").Text);
        Assert.Equal(Date(2026, 12, 24), Input(editor, "Taken over on").Text);
        Assert.Equal(4, Input(editor, "Rating").Stars);
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task Save_SendsOneEditPerChangedField_OfEveryType()
    {
        var editor = await LoadedAsync();

        Input(editor, "Source").Text = " Album ";
        Input(editor, "Distance").Text = 12.5.ToString(CultureInfo.CurrentCulture);
        Input(editor, "Taken over on").Text = Date(2026, 1, 2);
        Input(editor, "Event").Text = "Holiday";
        Input(editor, "Rating").Stars = 3;
        Assert.True(editor.IsDirty);

        await editor.SaveAsync();

        Assert.Equal(
            [
                new MetadataEdit.SetCustomField(sender.Id("Source"), CustomFieldValue.FromText("Album")),
                new MetadataEdit.SetCustomField(sender.Id("Distance"), CustomFieldValue.FromNumber(12.5)),
                new MetadataEdit.SetCustomField(sender.Id("Taken over on"), CustomFieldValue.FromDate(new DateOnly(2026, 1, 2))),
                new MetadataEdit.SetCustomChoice(sender.Id("Event"), "Holiday"),
                new MetadataEdit.SetCustomField(sender.Id("Rating"), CustomFieldValue.FromRating(3)),
            ],
            Assert.Single(sender.Edits).Edits);
    }

    [Fact]
    public async Task ClearingAValue_RemovesIt_AndUndoPutsItBack()
    {
        sender.Values[sender.Id("Rating")] = CustomFieldValue.FromRating(4);
        var editor = await LoadedAsync();
        var rating = Input(editor, "Rating");

        rating.ClearCommand.Execute(null);

        Assert.Equal([new MetadataEdit.SetCustomField(sender.Id("Rating"), null)], editor.BuildEdits());

        rating.UndoCommand.Execute(null);
        Assert.Equal(4, rating.Stars);
        Assert.False(editor.IsDirty);
    }

    [Theory]
    [InlineData("Distance", "about ten")]
    [InlineData("Taken over on", "yesterday")]
    [InlineData("Event", "two\nlines")]
    public async Task AWrongText_ShowsAnError_AndCantBeSaved(string field, string text)
    {
        var editor = await LoadedAsync();

        Input(editor, field).Text = text;

        Assert.NotNull(Input(editor, field).Error);
        Assert.False(editor.SaveCommand.CanExecute(null));
        await editor.SaveAsync();
        Assert.Empty(sender.Edits);

        editor.Cancel();
        Assert.Null(Input(editor, field).Error);
        Assert.False(editor.IsDirty);
    }

    [Theory]
    [InlineData(CustomFieldLimits.TextLength, false)]
    [InlineData(CustomFieldLimits.TextLength + 1, true)]
    public async Task AText_HasAtMostTheLimit(int length, bool refused)
    {
        var editor = await LoadedAsync();

        Input(editor, "Source").Text = new string('a', length);

        Assert.Equal(refused, Input(editor, "Source").Error is not null);
    }

    [Fact]
    public async Task Options_OfferAddOnlyForANewText_AndTheFilterShowsAllOnAChosenOne()
    {
        var editor = await LoadedAsync();
        var choice = Input(editor, "Event");

        choice.Text = "Wed";
        Assert.Equal(["Wedding", "Birthday", "Add \"Wed\""], choice.Options.Select(option => option.Label));
        Assert.False(choice.ChoiceFilter("Wed", choice.Options[1]));
        Assert.True(choice.ChoiceFilter("Wed", choice.Options[0]));

        choice.Text = "wedding";
        Assert.Equal(["Wedding", "Birthday"], choice.Options.Select(option => option.Label));
        Assert.True(choice.ChoiceFilter("wedding", choice.Options[1]));
    }

    [Fact]
    public async Task AChangeElsewhere_KeepsWhatIsStaged_AndShowsTheRest()
    {
        sender.Values[sender.Id("Source")] = CustomFieldValue.FromText("Old");
        var editor = await LoadedAsync();
        var source = Input(editor, "Source");
        source.Text = "Mine";

        sender.Values[sender.Id("Source")] = CustomFieldValue.FromText("Theirs");
        sender.Values[sender.Id("Rating")] = CustomFieldValue.FromRating(2);
        await editor.MergeChangesAsync(new HashSet<Domain.Metadata.DescriptiveField>(), tagsChanged: false);

        Assert.Same(source, Input(editor, "Source"));
        Assert.Equal("Mine", source.Text);
        Assert.Equal(2, Input(editor, "Rating").Stars);
        Assert.NotNull(editor.Notice);
    }

    [Fact]
    public async Task Bulk_ShowsMultipleValuesAndCounts_AndLeavesUntouchedFieldsAlone()
    {
        sender.Bulk[sender.Id("Source")] = new BulkCustomFieldView(null, true, 3);
        sender.Bulk[sender.Id("Rating")] = new BulkCustomFieldView(CustomFieldValue.FromRating(5), false, 4);
        var editor = await LoadedBulkAsync(4);
        var source = Input(editor, "Source");

        Assert.Equal("Multiple values", source.Placeholder);
        Assert.Equal("3 of 4 items have a value", source.Counts);
        Assert.True(source.CanClearMixed);
        Assert.Equal(5, Input(editor, "Rating").Stars);
        Assert.Empty(editor.BuildEdits());

        source.Text = "x";
        source.Text = string.Empty;
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task Bulk_Clear_RemovesAFieldThatDiffers_FromEveryItem()
    {
        sender.Bulk[sender.Id("Event")] = new BulkCustomFieldView(null, true, 2);
        var editor = await LoadedBulkAsync(3);

        Input(editor, "Event").ClearCommand.Execute(null);

        Assert.True(editor.IsDirty);
        Assert.Equal(string.Empty, Input(editor, "Event").Placeholder);
        await editor.SaveAsync();
        Assert.Equal([new MetadataEdit.SetCustomField(sender.Id("Event"), null)], Assert.Single(sender.Edits).Edits);
    }

    [Fact]
    public async Task Bulk_ARefreshWhileDirty_KeepsTheStagedValue()
    {
        var editor = await LoadedBulkAsync(2);
        Input(editor, "Source").Text = "Mine";

        sender.Fields.RemoveAt(1);
        await editor.RefreshCustomFieldsAsync();

        Assert.Equal(4, editor.CustomFields.Inputs.Count);
        Assert.Equal("Mine", Input(editor, "Source").Text);
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public async Task WhyItMatched_NamesTheFieldThatMatched()
    {
        sender.Values[sender.Id("Source")] = CustomFieldValue.FromText("Grandma's album");
        var editor = await LoadedAsync();
        var card = new WhyItMatchedCardViewModel(TestLocalizer.EnUs());
        Id<CustomField>? focused = null;
        card.FocusCustomField = id => focused = id;

        card.Show(new ResultMatch(SearchFields.Other, false, false) { MatchedTerms = ["grandma"] }, "a.jpg", editor);

        var row = Assert.Single(card.Rows);
        Assert.Equal("Source", row.Label);
        row.FocusFieldCommand!.Execute(null);
        Assert.Equal(sender.Id("Source"), focused);
    }

    [Theory]
    [InlineData("Anniversary", "Anniversary")]
    [InlineData(null, "")]
    public async Task APickedChoice_FollowsARename_AndGoesWithADelete(string? renamed, string expected)
    {
        var editor = await LoadedAsync();
        Input(editor, "Event").Text = "Wedding";
        var index = sender.Fields.FindIndex(field => field.Field.Name == "Event");
        var field = sender.Fields[index];
        var picked = field.Choices[0];
        sender.Fields[index] = field with
        {
            Choices = renamed is null
                ? [field.Choices[1]]
                : [new CustomFieldChoice { Id = picked.Id, FieldId = picked.FieldId, Name = renamed }, field.Choices[1]],
        };

        await editor.MergeChangesAsync(new HashSet<Domain.Metadata.DescriptiveField>(), tagsChanged: false);

        Assert.Equal(expected, Input(editor, "Event").Text);
        Assert.Equal(renamed is not null, editor.IsDirty);
    }

    [Fact]
    public void EveryRefusalOfASave_HasAText()
    {
        var localizer = TestLocalizer.EnUs();

        Assert.All(
            Enum.GetNames<MetadataValidationCode>(),
            code => Assert.NotEqual("Editor_Error_" + code, localizer.Get("Editor_Error_" + code)));
    }

    private static CustomFieldInputViewModel Input(MetadataEditorViewModel editor, string name) =>
        editor.CustomFields.Inputs.Single(input => input.Name == name);

    private static CustomFieldInputViewModel Input(BulkEditorViewModel editor, string name) =>
        editor.CustomFields.Inputs.Single(input => input.Name == name);

    private async Task<MetadataEditorViewModel> LoadedAsync()
    {
        var editor = new MetadataEditorViewModel(sender, TestLocalizer.EnUs());
        await editor.LoadAsync(sender.Item);
        return editor;
    }

    private async Task<BulkEditorViewModel> LoadedBulkAsync(int count)
    {
        var editor = new BulkEditorViewModel(sender, TestLocalizer.EnUs());
        await editor.LoadAsync([.. Enumerable.Range(0, count).Select(_ => Id<MediaItem>.New())]);
        return editor;
    }
}
