using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.ViewModels.Tags;

/// <summary>
/// One tag in the list of the Tags page. The texts are built when read, so a list of thousands of tags costs only what
/// is on screen.
/// </summary>
public sealed partial class TagRowViewModel : ObservableObject
{
    private const string None = "–";

    private readonly Localizer localizer;
    private readonly Action<TagRowViewModel> ticked;

    /// <summary>
    /// Initializes a new instance of the <see cref="TagRowViewModel"/> class.
    /// </summary>
    /// <param name="usage">The tag and its counts.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="isTicked">Whether it is ticked already.</param>
    /// <param name="ticked">Called when the tick changed.</param>
    public TagRowViewModel(TagUsage usage, Localizer localizer, bool isTicked, Action<TagRowViewModel> ticked)
    {
        ArgumentNullException.ThrowIfNull(usage);
        Usage = usage;
        this.localizer = localizer;
        IsTicked = isTicked;
        this.ticked = ticked;
    }

    /// <summary>Gets the tag and its counts.</summary>
    public TagUsage Usage { get; }

    /// <summary>Gets the tag.</summary>
    public TagName Tag => Usage.Tag;

    /// <summary>Gets the tag's name.</summary>
    public string Name => Usage.Tag.Value;

    /// <summary>Gets the name in the other language, or <see langword="null"/>.</summary>
    public string? OtherForm => Usage.OtherForm;

    /// <summary>Gets a value indicating whether there is a name in the other language.</summary>
    public bool HasOtherForm => !string.IsNullOrEmpty(Usage.OtherForm);

    /// <summary>Gets the number of items.</summary>
    public string ItemsText => Format.Number(Usage.Counts.Items);

    /// <summary>Gets the number of items with the tag from the AI.</summary>
    public string AiText => Count(Usage.Counts.FromAi);

    /// <summary>Gets a value indicating whether no item has it from the AI.</summary>
    public bool NoAi => Usage.Counts.FromAi == 0;

    /// <summary>Gets the number of items with the tag from the user.</summary>
    public string YoursText => Count(Usage.Counts.FromUser);

    /// <summary>Gets a value indicating whether no item has it from the user.</summary>
    public bool NoYours => Usage.Counts.FromUser == 0;

    /// <summary>Gets the number of items with the tag from the file.</summary>
    public string FileText => Count(Usage.Counts.FromFile);

    /// <summary>Gets a value indicating whether no item has it from the file.</summary>
    public bool NoFile => Usage.Counts.FromFile == 0;

    /// <summary>Gets the items and sources in one line, for a narrow window.</summary>
    public string NarrowText => string.Join(" · ", SourceParts("Tags_Narrow_Ai", "Tags_Narrow_Yours", "Tags_Narrow_File").Prepend(ItemsPhrase()));

    /// <summary>Gets what a screen reader says for the row.</summary>
    public string AutomationName => string.Join(
        ", ",
        new[] { Name, OtherForm ?? string.Empty, ItemsPhrase() }
            .Where(part => part.Length > 0)
            .Concat(SourceParts("Tags_Row_Ai", "Tags_Row_Yours", "Tags_Row_File")));

    /// <summary>Gets the name of the tick box.</summary>
    public string SelectName => localizer.Format("Tags_Select", Name);

    /// <summary>Gets the name of the row's menu button.</summary>
    public string MoreName => localizer.Format("Tags_More", Name);

    /// <summary>Gets or sets a value indicating whether an operation is changing this tag.</summary>
    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    /// <summary>Gets or sets a value indicating whether the tag is ticked.</summary>
    [ObservableProperty]
    public partial bool IsTicked { get; set; }

    /// <summary>
    /// Gets whether the tag belongs in the list under a source filter.
    /// </summary>
    /// <param name="filter">The filter.</param>
    /// <returns>Whether it does.</returns>
    public bool Passes(TagSourceFilter filter)
    {
        var counts = Usage.Counts;
        return filter switch
        {
            TagSourceFilter.HasAi => counts.FromAi > 0,
            TagSourceFilter.HasYours => counts.FromUser > 0,
            TagSourceFilter.OnlyAi => counts.FromAi > 0 && counts is { FromUser: 0, FromFile: 0 },
            TagSourceFilter.OnlyYours => counts.FromUser > 0 && counts is { FromAi: 0, FromFile: 0 },
            TagSourceFilter.FromFiles => counts.FromFile > 0,
            _ => true,
        };
    }

    /// <summary>
    /// Gets whether the name or its other-language form contains some text.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>Whether it does.</returns>
    public bool Matches(string text) =>
        text.Length == 0
        || Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)
        || (OtherForm?.Contains(text, StringComparison.CurrentCultureIgnoreCase) ?? false);

    /// <inheritdoc />
    public override string ToString() => AutomationName;

    partial void OnIsTickedChanged(bool value) => ticked?.Invoke(this);

    private static string Count(int count) => count == 0 ? None : Format.Number(count);

    private string ItemsPhrase() => Usage.Counts.Items == 1
        ? localizer.Get("Tags_Items_One")
        : localizer.Format("Tags_Items", ItemsText);

    private IEnumerable<string> SourceParts(string ai, string yours, string file)
    {
        var counts = Usage.Counts;
        if (counts.FromAi > 0)
        {
            yield return localizer.Format(ai, Format.Number(counts.FromAi));
        }

        if (counts.FromUser > 0)
        {
            yield return localizer.Format(yours, Format.Number(counts.FromUser));
        }

        if (counts.FromFile > 0)
        {
            yield return localizer.Format(file, Format.Number(counts.FromFile));
        }
    }
}
