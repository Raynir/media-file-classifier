using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tags;

namespace MediaFileClassifier.Ui.ViewModels.Tags;

/// <summary>
/// The Add merge rule and Block a tag dialogs. When the typed tag is on items, it says so, and confirming changes
/// them too (a merge, or the delete dialog with blocking ticked).
/// </summary>
public sealed partial class AddTagRuleDialogViewModel : TagDialogViewModel
{
    private readonly Localizer localizer;
    private readonly IReadOnlyList<TagUsage> tags;

    /// <summary>
    /// Initializes a new instance of the <see cref="AddTagRuleDialogViewModel"/> class.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    /// <param name="isBlock"><see langword="true"/> to block a tag, <see langword="false"/> to add a merge rule.</param>
    /// <param name="tags">The library's tags, for suggestions and item counts.</param>
    public AddTagRuleDialogViewModel(Localizer localizer, bool isBlock, IReadOnlyList<TagUsage> tags)
        : base(Guard(localizer).Get(isBlock ? "Tags_Rules_BlockTitle" : "Tags_Rules_AddTitle"))
    {
        this.localizer = localizer;
        this.tags = tags;
        IsBlock = isBlock;
        Suggestions = [.. tags.Select(usage => usage.Tag.Value)];
        Read();
    }

    /// <summary>Gets a value indicating whether the dialog blocks a tag.</summary>
    public bool IsBlock { get; }

    /// <summary>Gets a value indicating whether there is a "Merge into" box.</summary>
    public bool IsMerge => !IsBlock;

    /// <summary>Gets the tag names offered in the boxes.</summary>
    public IReadOnlyList<string> Suggestions { get; }

    /// <summary>Gets or sets what's in the Tag box.</summary>
    [ObservableProperty]
    public partial string? TagText { get; set; }

    /// <summary>Gets or sets what's in the Merge into box.</summary>
    [ObservableProperty]
    public partial string? TargetText { get; set; }

    /// <summary>Gets what's wrong with the tag, or <see langword="null"/>.</summary>
    [ObservableProperty]
    public partial string? TagError { get; private set; }

    /// <summary>Gets what's wrong with the target, or <see langword="null"/>.</summary>
    [ObservableProperty]
    public partial string? TargetError { get; private set; }

    /// <summary>Gets the line saying items have the tag, or <see langword="null"/>.</summary>
    [ObservableProperty]
    public partial string? UsesText { get; private set; }

    /// <summary>Gets the main button's text.</summary>
    [ObservableProperty]
    public partial string ConfirmText { get; private set; } = string.Empty;

    /// <summary>Gets the tag to block or merge away, cleaned, in its existing spelling.</summary>
    public string Source { get; private set; } = string.Empty;

    /// <summary>Gets the tag to merge into, cleaned, in its existing spelling; empty for a block.</summary>
    public string Target { get; private set; } = string.Empty;

    /// <summary>Gets a value indicating whether the tag is on items, which confirming changes.</summary>
    public bool HasUses { get; private set; }

    /// <inheritdoc />
    protected override bool CanConfirm =>
        Source.Length > 0 && (IsBlock || (Target.Length > 0 && !string.Equals(Source, Target, StringComparison.Ordinal)));

    private static Localizer Guard(Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        return localizer;
    }

    partial void OnTagTextChanged(string? value) => Read();

    partial void OnTargetTextChanged(string? value) => Read();

    // An untouched box has no error yet.
    private (string Name, string? Error) Clean(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return (string.Empty, null);
        }

        var (name, error) = TagNameEntry.Read(localizer, text, tags);
        return (name, error);
    }

    private void Read()
    {
        var (source, sourceError) = Clean(TagText);
        var existing = source.Length > 0 ? TagNameEntry.Find(tags, source) : null;
        Source = existing?.Tag.Value ?? source;
        TagError = sourceError;

        var (target, targetError) = IsBlock ? (string.Empty, null) : Clean(TargetText);
        var into = target.Length > 0 ? TagNameEntry.Find(tags, target) : null;

        // The same tag in another spelling is a new spelling for it, so what was typed stays.
        Target = into is not null && into.Tag != TagName.From(Source.Length > 0 ? Source : target) ? into.Tag.Value : target;
        TargetError = targetError;

        HasUses = existing is { Counts.Items: > 0 };
        UsesText = HasUses
            ? localizer.Format(
                IsBlock ? "Tags_Rules_UsesBlock" : "Tags_Rules_UsesMerge", Source, TagTexts.Items(localizer, existing!.Counts.Items))
            : null;
        ConfirmText = localizer.Get((IsBlock, HasUses) switch
        {
            (true, true) => "Tags_Rules_Continue",
            (true, false) => "Tags_Rules_Block",
            (false, true) => "Tags_Merge_Button",
            _ => "Tags_Rules_Add",
        });
        ConfirmCommand.NotifyCanExecuteChanged();
    }
}
