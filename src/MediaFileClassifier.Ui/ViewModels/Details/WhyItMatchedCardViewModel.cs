using System.Windows.Input;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Text;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.UseCases.Browsing;

namespace MediaFileClassifier.Ui.ViewModels.Details;

/// <summary>
/// One row of the "Why it matched" card: a field the search matched, with an excerpt where the matched terms are
/// highlighted (E09-S06-T02, D885).
/// </summary>
/// <param name="Icon">The field's icon.</param>
/// <param name="Label">The field's name.</param>
/// <param name="Excerpt">The text around the first match, or <see langword="null"/> for a tags row or the visual row.</param>
/// <param name="Chips">For the tags row, the tags that matched.</param>
/// <param name="Terms">The terms to highlight.</param>
/// <param name="Moment">Where in the video the row points, or <see langword="null"/>.</param>
/// <param name="MomentText">The moment as a time, e.g. <c>1:24</c>.</param>
/// <param name="JumpCommand">Seeks to the moment, or <see langword="null"/> without one.</param>
public sealed record MatchRowViewModel(
    Geometry? Icon,
    string Label,
    string? Excerpt,
    IReadOnlyList<MatchChip> Chips,
    IReadOnlyList<string> Terms,
    TimeSpan? Moment,
    string? MomentText,
    ICommand? JumpCommand)
{
    /// <summary>
    /// Gets the row's accessible name: the field, then its text.
    /// </summary>
    public string AccessibleName => Excerpt is { } excerpt ? $"{Label}: {excerpt}" : Chips.Count > 0 ? $"{Label}: {string.Join(", ", Chips.Select(chip => chip.Text))}" : Label;

    /// <summary>
    /// Gets the accessible name of the time button, e.g. "Jump to 1:24".
    /// </summary>
    public string? JumpName { get; init; }

    /// <summary>
    /// Gets the command of the "Open in transcript" link, or <see langword="null"/> for a row without one.
    /// </summary>
    public ICommand? OpenInTranscriptCommand { get; init; }

    /// <summary>
    /// Gets the link's text.
    /// </summary>
    public string? OpenInTranscriptText { get; init; }

    /// <summary>
    /// Gets the command of a click on the row: focuses the editor field the row shows, or <see langword="null"/> for a
    /// row without one (E09-S06, MFC-1181).
    /// </summary>
    public ICommand? FocusFieldCommand { get; init; }

    /// <summary>
    /// Gets a value indicating whether the row shows tag chips.
    /// </summary>
    public bool HasChips => Chips.Count > 0;
}

/// <summary>
/// A tag of the "Why it matched" card's tags row.
/// </summary>
/// <param name="Text">The tag.</param>
/// <param name="Terms">The terms to highlight in it.</param>
public sealed record MatchChip(string Text, IReadOnlyList<string> Terms);

/// <summary>
/// The "Why it matched" card at the top of the Overview tab (E09-S06-T02, D885): while a search is active, one row per
/// field it matched, in the badges' order, with the matched terms highlighted.
/// </summary>
public sealed partial class WhyItMatchedCardViewModel : ViewModelBase
{
    private const int FallbackLength = 120;
    private readonly Localizer localizer;

    /// <summary>
    /// Initializes a new instance of the <see cref="WhyItMatchedCardViewModel"/> class.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    public WhyItMatchedCardViewModel(Localizer localizer) => this.localizer = localizer;

    /// <summary>
    /// Gets or sets what a time button does: seeks the video to a moment.
    /// </summary>
    public Action<TimeSpan>? SeekTo { get; set; }

    /// <summary>
    /// Gets or sets what "Open in transcript" does: shows the Transcript tab at the matched segment and seeks there.
    /// </summary>
    public Action<MatchMoment>? OpenInTranscript { get; set; }

    /// <summary>
    /// Gets or sets what a click on a row does: scrolls the editor field to the view and focuses it.
    /// </summary>
    public Action<DescriptiveField>? FocusField { get; set; }

    /// <summary>
    /// Gets or sets what a click on a custom field's row does: scrolls its input into view and focuses it.
    /// </summary>
    public Action<Id<CustomField>>? FocusCustomField { get; set; }

    /// <summary>
    /// Gets the rows; empty while browsing.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVisible))]
    public partial IReadOnlyList<MatchRowViewModel> Rows { get; private set; } = [];

    /// <summary>
    /// Gets a value indicating whether the card shows: a search is active and matched something.
    /// </summary>
    public bool IsVisible => Rows.Count > 0;

    /// <summary>
    /// Gets or sets a value indicating whether the rows show. The choice lasts for the session.
    /// </summary>
    [ObservableProperty]
    public partial bool IsExpanded { get; set; } = true;

    /// <summary>
    /// Gets the card's title.
    /// </summary>
    public string Title => localizer.Get("Match_Card_Title");

    /// <summary>
    /// Fills the card for an item.
    /// </summary>
    /// <param name="match">Why the item is in the results, or <see langword="null"/> while browsing.</param>
    /// <param name="fileName">The item's file name.</param>
    /// <param name="editor">The editor that holds the item's texts.</param>
    public void Show(ResultMatch? match, string fileName, MetadataEditorViewModel editor)
    {
        ArgumentNullException.ThrowIfNull(editor);
        if (match is null or { IsSource: true })
        {
            Rows = [];
            return;
        }

        var terms = match.MatchedTerms;
        var rows = new List<MatchRowViewModel>(4);
        Add(rows, match, SearchFields.Transcript, "Icon.Speech", "Search_Field_Transcript", editor.Transcript.Text, terms, excerpt: true, match.TranscriptMoment);
        Add(rows, match, SearchFields.Title, "Icon.Title", "Search_Field_Title", Text(editor, DescriptiveField.Title), terms, excerpt: false, editorField: DescriptiveField.Title);
        if (match.Fields.HasFlag(SearchFields.Tags))
        {
            var chips = editor.Tags.Select(tag => tag.Text).Where(tag => TermHighlighter.Split(tag, terms).Any(part => part.IsMatch)).Select(tag => new MatchChip(tag, terms)).ToList();
            if (chips.Count > 0)
            {
                rows.Add(new MatchRowViewModel(MatchBadge.IconFor("Icon.Tag"), localizer.Get("Search_Field_Tags"), null, chips, terms, null, null, null));
            }
        }

        Add(rows, match, SearchFields.Description, "Icon.Description", "Search_Field_Description", Text(editor, DescriptiveField.Description), terms, excerpt: true, editorField: DescriptiveField.Description);
        Add(rows, match, SearchFields.OcrText, "Icon.TextScan", "Search_Field_OcrText", Text(editor, DescriptiveField.OcrText), terms, excerpt: true, editorField: DescriptiveField.OcrText);
        Add(rows, match, SearchFields.FileName, "Icon.File", "Search_Field_FileName", fileName, terms, excerpt: false);

        // "Notes and details" has no badge, but it's in the card (the notes, the summary and the AI's lists).
        if (match.Fields.HasFlag(SearchFields.Other))
        {
            // Custom texts and choices are in the same index column, and each is named (D1190).
            var custom = AddCustomRows(rows, editor, terms);

            var otherField = new[] { DescriptiveField.Notes, DescriptiveField.Summary, DescriptiveField.Objects, DescriptiveField.Scenes, DescriptiveField.Actions, DescriptiveField.Emotions }
                .Cast<DescriptiveField?>()
                .FirstOrDefault(field => MatchExcerpt.Around(Text(editor, field!.Value), terms) is not null);
            var other = otherField is { } found ? Text(editor, found) : null;
            if (otherField is not null || !custom)
            {
                Add(rows, match, SearchFields.Other, "Icon.Description", "Search_Field_Other", other, terms, excerpt: true, editorField: otherField);
            }
        }

        if (match.IsSemantic)
        {
            var moment = match.KeyframeMoment?.Time;
            var time = moment is { } at ? Format.Timestamp(at) : null;
            rows.Add(new MatchRowViewModel(
                MatchBadge.IconFor("Icon.Visual"),
                localizer.Get("Search_VisualMatch"),
                localizer.Get("Match_Card_Visual"),
                [],
                [],
                moment,
                time,
                moment is null ? null : new RelayCommand(() => SeekTo?.Invoke(moment.Value))) { JumpName = time is null ? null : localizer.Format("Match_JumpTo", time) });
        }

        Rows = rows;
    }

    private bool AddCustomRows(List<MatchRowViewModel> rows, MetadataEditorViewModel editor, IReadOnlyList<string> terms)
    {
        var added = false;
        foreach (var input in editor.CustomFields.Inputs)
        {
            if (input.StoredText is { Length: > 0 } text && MatchExcerpt.Around(text, terms) is { } excerpt)
            {
                var id = input.Id;
                rows.Add(new MatchRowViewModel(MatchBadge.IconFor("Icon.Description"), input.Name, excerpt.ReplaceLineEndings(" "), [], terms, null, null, null)
                {
                    FocusFieldCommand = new RelayCommand(() => FocusCustomField?.Invoke(id)),
                });
                added = true;
            }
        }

        return added;
    }

    private static string? Text(MetadataEditorViewModel editor, DescriptiveField field) =>
        editor.Descriptive.Concat(editor.Analysis).FirstOrDefault(candidate => candidate.Field == field)?.Text;

    private void Add(List<MatchRowViewModel> rows, ResultMatch match, SearchFields field, string icon, string labelKey, string? text, IReadOnlyList<string> terms, bool excerpt, MatchMoment? spoken = null, DescriptiveField? editorField = null)
    {
        if (!match.Fields.HasFlag(field) || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        // The search matches stems too, so a term may not appear as such: then the text starts the row, unmarked.
        var shown = !excerpt
            ? text
            : MatchExcerpt.Around(text, terms) ?? (text.Length > FallbackLength ? text[..FallbackLength].TrimEnd() + "…" : text);
        if (spoken is null)
        {
            rows.Add(new MatchRowViewModel(MatchBadge.IconFor(icon), localizer.Get(labelKey), shown.ReplaceLineEndings(" "), [], terms, null, null, null)
            {
                FocusFieldCommand = editorField is { } target ? new RelayCommand(() => FocusField?.Invoke(target)) : null,
            });
            return;
        }

        // Where it was said (E09-S06-T04): the time seeks, the link opens the Transcript tab at the segment.
        var time = Format.Timestamp(spoken.Time);
        rows.Add(new MatchRowViewModel(
            MatchBadge.IconFor(icon),
            localizer.Get(labelKey),
            shown.ReplaceLineEndings(" "),
            [],
            terms,
            spoken.Time,
            time,
            new RelayCommand(() => SeekTo?.Invoke(spoken.Time)))
        {
            JumpName = localizer.Format("Match_JumpTo", time),
            OpenInTranscriptCommand = new RelayCommand(() => OpenInTranscript?.Invoke(spoken)),
            OpenInTranscriptText = localizer.Get("Match_OpenInTranscript"),
        });
    }
}
