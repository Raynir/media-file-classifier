using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Ui.ViewModels.Details;
using MediaFileClassifier.UseCases.Browsing;

namespace MediaFileClassifier.Ui.Tests.Details;

/// <summary>
/// The "Why it matched" card (E09-S06-T02, D885).
/// </summary>
public sealed class WhyItMatchedCardTests
{
    private static readonly string[] Terms = ["beach", "sunset"];
    private readonly MetadataEditorViewModel editor = new(new MetadataEditorSender(), TestLocalizer.EnUs());
    private readonly WhyItMatchedCardViewModel card = new(TestLocalizer.EnUs());

    [Fact]
    public void Rows_FollowTheBadgeOrder_AndCarryAnExcerptWithTheTerms()
    {
        Set(DescriptiveField.Title, "Sunset beach");
        Set(DescriptiveField.Description, string.Concat(Enumerable.Repeat("We walked a long way along the shore. ", 8)) + "The sunset over the beach was lovely. " + string.Concat(Enumerable.Repeat("Then we went home. ", 8)));
        Set(DescriptiveField.OcrText, "SUNSET BEACH BAR open daily");
        var match = new ResultMatch(SearchFields.OcrText | SearchFields.Title | SearchFields.Description | SearchFields.FileName, IsSemantic: false, IsLessRelevant: false) { MatchedTerms = Terms };

        card.Show(match, "beach.mp4", editor);

        Assert.True(card.IsVisible);
        Assert.Equal(["Title", "Description", "Text in the image", "File name"], card.Rows.Select(row => row.Label));
        Assert.Equal("Sunset beach", card.Rows[0].Excerpt);
        var description = card.Rows[1].Excerpt!;
        Assert.StartsWith("…", description, StringComparison.Ordinal);
        Assert.Contains("sunset over the beach", description, StringComparison.Ordinal);
        Assert.Equal(Terms, card.Rows[1].Terms);
        Assert.Equal("Description: " + description, card.Rows[1].AccessibleName);
    }

    [Fact]
    public void ATermThatIsNotInTheTextAsSuch_FallsBackToTheStartOfTheText()
    {
        Set(DescriptiveField.Description, "Walking on sandy beaches at dusk");
        var match = new ResultMatch(SearchFields.Description, false, false) { MatchedTerms = ["beach"] };

        card.Show(match, "a.jpg", editor);

        Assert.Equal("Walking on sandy beaches at dusk", Assert.Single(card.Rows).Excerpt);
    }

    [Fact]
    public void VisualMatch_GetsASentenceAndAJumpButtonForItsMoment()
    {
        var jumped = new List<TimeSpan>();
        card.SeekTo = jumped.Add;
        var match = new ResultMatch(SearchFields.None, IsSemantic: true, IsLessRelevant: false)
        {
            KeyframeMoment = new MatchMoment(TimeSpan.FromSeconds(84), MomentKind.Keyframe),
        };

        card.Show(match, "a.mp4", editor);

        var row = Assert.Single(card.Rows);
        Assert.Equal("The picture looks like your search.", row.Excerpt);
        Assert.Equal("01:24", row.MomentText);
        Assert.Equal("Jump to 01:24", row.JumpName);
        row.JumpCommand!.Execute(null);
        Assert.Equal([TimeSpan.FromSeconds(84)], jumped);
    }

    [Fact]
    public void NoCard_WhileBrowsing_ForTheSource_OrWithNothingToShow()
    {
        card.Show(null, "a.jpg", editor);
        Assert.False(card.IsVisible);

        card.Show(new ResultMatch(SearchFields.None, false, false, IsSource: true), "a.jpg", editor);
        Assert.False(card.IsVisible);

        // Matched in a field whose text is empty here (e.g. the transcript of a video that has none yet).
        card.Show(new ResultMatch(SearchFields.Transcript, false, false) { MatchedTerms = Terms }, "a.mp4", editor);
        Assert.False(card.IsVisible);
    }

    private void Set(DescriptiveField field, string text) =>
        editor.Descriptive.Concat(editor.Analysis).First(candidate => candidate.Field == field).Text = text;
}
