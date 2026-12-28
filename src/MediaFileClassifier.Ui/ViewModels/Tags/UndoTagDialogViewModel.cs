using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tags;

namespace MediaFileClassifier.Ui.ViewModels.Tags;

/// <summary>
/// Asks before a tag operation is undone (E07-S05-T01).
/// </summary>
public sealed class UndoTagDialogViewModel : TagDialogViewModel
{
    /// <summary>
    /// Initializes a new instance of the <see cref="UndoTagDialogViewModel"/> class.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    /// <param name="operation">The operation to undo.</param>
    /// <param name="counts">What the undo would restore and skip.</param>
    public UndoTagDialogViewModel(Localizer localizer, TagOperation operation, MetadataUndoCounts counts)
        : base(localizer.Format("Tags_Undo_Title", Describe(localizer, operation)))
    {
        ArgumentNullException.ThrowIfNull(counts);
        BackText = localizer.Format(
            operation.Sources.Count == 1 ? "Tags_Undo_Back_One" : "Tags_Undo_Back",
            TagTexts.Join(localizer, operation.Sources),
            TagTexts.Items(localizer, counts.RestoredItems));
        SkippedText = counts.SkippedItems switch
        {
            0 => null,
            1 => localizer.Get("Tags_Undo_Skipped_One"),
            _ => localizer.Format("Tags_Undo_Skipped", Format.Number(counts.SkippedItems)),
        };
        RuleText = operation.Kind == MetadataOperationKind.TagDelete && !operation.Blocks ? null : localizer.Get("Tags_Undo_Rule");
    }

    /// <summary>Gets which tags come back on how many items.</summary>
    public string BackText { get; }

    /// <summary>Gets how many items keep their tags, or <see langword="null"/>.</summary>
    public string? SkippedText { get; }

    /// <summary>Gets what says that the rule goes, or <see langword="null"/>.</summary>
    public string? RuleText { get; }

    private static string Describe(Localizer localizer, TagOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var sources = TagTexts.Join(localizer, operation.Sources);
        return operation.Target is { } target ? localizer.Format("Tags_Undo_Arrow", sources, target.Value) : sources;
    }
}
