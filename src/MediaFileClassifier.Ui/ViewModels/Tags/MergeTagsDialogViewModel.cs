using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tags;
using MediaFileClassifier.UseCases.Tags.GetTagUsage;

namespace MediaFileClassifier.Ui.ViewModels.Tags;

/// <summary>
/// The Merge dialog (E07-S05-T01). For several tags it offers their names, the most used first, or another one; for one
/// tag (Merge into…) it asks for the other in a tag box.
/// </summary>
public sealed partial class MergeTagsDialogViewModel : TagDialogViewModel
{
    private readonly Localizer localizer;
    private readonly IReadOnlyList<TagUsage> tags;
    private readonly Func<IReadOnlyList<TagName>, Task<TagUsageDetails>> usageOf;
    private readonly TagChoiceViewModel? other;
    private readonly Action<Exception>? usageFailed;
    private int request;

    /// <summary>
    /// Initializes a new instance of the <see cref="MergeTagsDialogViewModel"/> class.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    /// <param name="merged">The tags to merge; one for Merge into….</param>
    /// <param name="tags">Every tag of the library.</param>
    /// <param name="usageOf">Reads where tags are used.</param>
    /// <param name="usageFailed">Told when that read fails; the dialog then says nothing about it.</param>
    public MergeTagsDialogViewModel(
        Localizer localizer,
        IReadOnlyList<TagUsage> merged,
        IReadOnlyList<TagUsage> tags,
        Func<IReadOnlyList<TagName>, Task<TagUsageDetails>> usageOf,
        Action<Exception>? usageFailed = null)
        : base(merged.Count == 1
            ? localizer.Format("Tags_Merge_TitleInto", merged[0].Tag.Value)
            : localizer.Format("Tags_Merge_Title", Format.Number(merged.Count)))
    {
        this.localizer = localizer;
        this.tags = tags;
        this.usageOf = usageOf;
        this.usageFailed = usageFailed;
        var ordered = merged.OrderByDescending(usage => usage.Counts.Items).ThenBy(usage => usage.Tag.Value, StringComparer.CurrentCultureIgnoreCase).ToList();
        Sources = [.. ordered.Select(usage => usage.Tag)];
        IsInto = merged.Count == 1;
        Suggestions = [.. tags.Where(usage => !Sources.Contains(usage.Tag)).Select(usage => usage.Tag.Value)];
        if (IsInto)
        {
            Choices = [];
        }
        else
        {
            other = new TagChoiceViewModel(null, localizer.Get("Tags_Merge_Other"), null, Choose);
            Choices =
            [
                .. ordered.Select(usage => new TagChoiceViewModel(usage.Tag, usage.Tag.Value, TagTexts.Items(localizer, usage.Counts.Items), Choose)),
                other,
            ];
            Choices[0].IsChosen = true;
        }

        Read();
    }

    /// <summary>Gets the merged tags, the most used first.</summary>
    public IReadOnlyList<TagName> Sources { get; }

    /// <summary>Gets a value indicating whether one tag is merged into another one (Merge into…).</summary>
    public bool IsInto { get; }

    /// <summary>Gets the names to choose from.</summary>
    public IReadOnlyList<TagChoiceViewModel> Choices { get; }

    /// <summary>Gets the names the tag box suggests.</summary>
    public IReadOnlyList<string> Suggestions { get; }

    /// <summary>Gets or sets the name typed for Another name or Merge into.</summary>
    [ObservableProperty]
    public partial string? OtherName { get; set; }

    /// <summary>Gets what's wrong with the typed name, or <see langword="null"/>.</summary>
    [ObservableProperty]
    public partial string? Error { get; private set; }

    /// <summary>Gets which tags become which on how many items, or <see langword="null"/> before a name is given.</summary>
    [ObservableProperty]
    public partial string? SummaryText { get; private set; }

    /// <summary>Gets what says that new AI results use the name too, or <see langword="null"/>.</summary>
    [ObservableProperty]
    public partial string? FutureText { get; private set; }

    /// <summary>Gets the warning about saved searches, or <see langword="null"/>.</summary>
    [ObservableProperty]
    public partial string? SavedSearchesText { get; private set; }

    /// <summary>Gets the name that is kept, or an empty text while there's none.</summary>
    public string Target { get; private set; } = string.Empty;

    /// <summary>Gets the task that reads the counts of the chosen name; tests wait for it.</summary>
    internal Task Loading { get; private set; } = Task.CompletedTask;

    /// <inheritdoc />
    protected override bool CanConfirm => Target.Length > 0 && Sources.Any(source => source.Value != Target);

    partial void OnOtherNameChanged(string? value)
    {
        if (other is not null && !string.IsNullOrEmpty(value))
        {
            other.IsChosen = true;
        }

        Read();
    }

    private void Choose(TagChoiceViewModel chosen)
    {
        foreach (var choice in Choices ?? [])
        {
            choice.IsChosen = choice == chosen;
        }

        Read();
    }

    private void Read()
    {
        var chosen = Choices.FirstOrDefault(choice => choice.IsChosen);
        var (name, error) = (string.Empty, (string?)null);
        if (chosen?.Tag is { } kept)
        {
            name = kept.Value;
        }
        else if (!string.IsNullOrEmpty(OtherName))
        {
            (name, error) = TagNameEntry.Read(localizer, OtherName, tags);
            if (error is null)
            {
                name = TagNameEntry.Find(tags, name)?.Tag.Value ?? name;
            }
        }

        // Merge into… can't name the tag itself, in any case: that would be a rename.
        Target = IsInto && name.Length > 0 && TagName.From(name) == Sources[0] ? string.Empty : name;
        Error = error;
        ConfirmCommand.NotifyCanExecuteChanged();
        Loading = DescribeAsync(Target);
    }

    private async Task DescribeAsync(string target)
    {
        var current = ++request;
        SummaryText = null;
        FutureText = null;
        SavedSearchesText = null;
        if (target.Length == 0)
        {
            return;
        }

        var wanted = TagName.From(target);
        var changed = Sources.Where(source => source != wanted).ToList();
        if (changed.Count == 0)
        {
            return;
        }

        TagUsageDetails usage;
        try
        {
            usage = await usageOf(changed);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            usageFailed?.Invoke(exception);
            return;
        }

        if (current != request)
        {
            return;
        }

        SummaryText = localizer.Format(
            changed.Count == 1 ? "Tags_Merge_Summary_One" : "Tags_Merge_Summary",
            TagTexts.Join(localizer, changed),
            target,
            TagTexts.Items(localizer, usage.Counts.Items));
        FutureText = localizer.Format("Tags_Merge_Future", target);
        SavedSearchesText = TagTexts.SavedSearches(localizer, usage.SavedSearches);
    }
}
