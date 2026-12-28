using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tags;
using MediaFileClassifier.UseCases.Tags.Operations;

namespace MediaFileClassifier.Ui.ViewModels.Tags;

/// <summary>
/// One change on the Changes tab (E07-S05 design, section 7). It stays the same object while the change runs, so a
/// focused button keeps the focus.
/// </summary>
public sealed partial class TagChangeRowViewModel : ViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="TagChangeRowViewModel"/> class.
    /// </summary>
    /// <param name="operation">The change.</param>
    /// <param name="carryOn">Continues the change, given the row.</param>
    /// <param name="undo">Undoes the change, given the row.</param>
    public TagChangeRowViewModel(TagOperation operation, ICommand carryOn, ICommand undo)
    {
        ContinueCommand = carryOn;
        UndoCommand = undo;
        ArgumentNullException.ThrowIfNull(operation);
        Operation = operation;
    }

    /// <summary>Gets the Continue button's command. The row carries it, since the tab's view has no model while it's hidden.</summary>
    public ICommand ContinueCommand { get; }

    /// <summary>Gets the Undo button's command.</summary>
    public ICommand UndoCommand { get; }

    /// <summary>Gets the change's identifier.</summary>
    public Id<MetadataOperation> Id => Operation.OperationId;

    /// <summary>Gets the change.</summary>
    public TagOperation Operation { get; private set; }

    /// <summary>Gets the row's title, e.g. "puppy → dog".</summary>
    [ObservableProperty]
    public partial string Title { get; private set; } = string.Empty;

    /// <summary>Gets what happened, e.g. "merged" or "stopped, 210 of 900".</summary>
    [ObservableProperty]
    public partial string StateText { get; private set; } = string.Empty;

    /// <summary>Gets the number of items, empty while the state says it.</summary>
    [ObservableProperty]
    public partial string ItemsText { get; private set; } = string.Empty;

    /// <summary>Gets when it last changed.</summary>
    [ObservableProperty]
    public partial string DateText { get; private set; } = string.Empty;

    /// <summary>Gets the row's accessible name.</summary>
    [ObservableProperty]
    public partial string AutomationName { get; private set; } = string.Empty;

    /// <summary>Gets a value indicating whether the change can be continued.</summary>
    [ObservableProperty]
    public partial bool CanContinue { get; private set; }

    /// <summary>Gets a value indicating whether the change can be undone.</summary>
    [ObservableProperty]
    public partial bool CanUndo { get; private set; }

    /// <summary>Gets the Continue button's accessible name.</summary>
    [ObservableProperty]
    public partial string ContinueName { get; private set; } = string.Empty;

    /// <summary>Gets the Undo button's accessible name.</summary>
    [ObservableProperty]
    public partial string UndoName { get; private set; } = string.Empty;

    /// <summary>
    /// Shows the change as it is now.
    /// </summary>
    /// <param name="operation">The same change, read again.</param>
    /// <param name="progress">Its live progress, while it runs.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="now">The current local time, for "today".</param>
    public void Update(TagOperation operation, TagOperationProgress? progress, Localizer localizer, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(localizer);

        Operation = operation;
        var sources = TagTexts.Join(localizer, operation.Sources);
        var target = operation.Target?.Value ?? string.Empty;
        var names = string.Join(", ", operation.Sources.Select(source => source.Value));
        Title = operation.Target is null ? names : localizer.Format("Tags_Rules_Arrow", names, target);

        var kind = operation.Kind switch
        {
            MetadataOperationKind.TagRename => "Rename",
            MetadataOperationKind.TagMerge => "Merge",
            _ => "Delete",
        };
        var (state, hasItems) = Describe(operation, progress, localizer);
        StateText = state;
        ItemsText = hasItems ? TagTexts.Items(localizer, operation.ChangedItems) : string.Empty;

        var changed = operation.ChangedAt.ToOffset(now.Offset);
        DateText = changed.Date == now.Date
            ? localizer.Format("Tags_Changes_Today", changed.ToString("t", CultureInfo.CurrentCulture))
            : Format.Date(operation.ChangedAt);

        // Only a change that ran to its end says so: "puppy merged into dog". Else it's "merging puppy into dog".
        var isDone = operation.Waiting is null && operation.State is TagOperationState.Completed or TagOperationState.Undone;
        var doing = localizer.Format($"Tags_Changes_Doing_{kind}", sources, target);
        string[] parts =
        [
            isDone ? localizer.Format($"Tags_Changes_Name_{kind}", sources, target) : doing,
            isDone && operation.State == TagOperationState.Completed ? ItemsText : state,
            isDone && operation.State == TagOperationState.Undone ? ItemsText : string.Empty,
            DateText,
        ];
        AutomationName = string.Join(", ", parts.Where(part => part.Length > 0));

        CanContinue = operation.CanContinue;
        CanUndo = operation.CanUndo;
        ContinueName = localizer.Format("Tags_Changes_ContinueName", doing);
        UndoName = localizer.Format("Tags_Changes_UndoName", doing);
    }

    private static (string State, bool HasItems) Describe(TagOperation operation, TagOperationProgress? progress, Localizer localizer)
    {
        string Counted(string key, int done, int total) =>
            localizer.Format(key, Format.Number(progress?.Done ?? done), Format.Number(progress?.Total ?? total));

        if (operation.Waiting is not null)
        {
            return (localizer.Get("Tags_Changes_Waiting"), false);
        }

        return operation.State switch
        {
            TagOperationState.Completed => (
                localizer.Get(operation.Kind switch
                {
                    MetadataOperationKind.TagRename => "Tags_Changes_Renamed",
                    MetadataOperationKind.TagMerge => "Tags_Changes_Merged",
                    _ => "Tags_Changes_Deleted",
                }),
                true),
            TagOperationState.Undone => (localizer.Get("Tags_Changes_Undone"), true),
            TagOperationState.UndoStopped => (localizer.Get("Tags_Changes_UndoStopped"), false),
            TagOperationState.Stopped => (Counted("Tags_Changes_Stopped", operation.ChangedItems, operation.TotalItems), false),
            TagOperationState.Failed => (Counted("Tags_Changes_Failed", operation.ChangedItems, operation.TotalItems), false),
            TagOperationState.Undoing => (Counted("Tags_Changes_Undoing", operation.RestoredItems, operation.ChangedItems), false),
            _ => (Counted("Tags_Changes_Running", operation.ChangedItems, operation.TotalItems), false),
        };
    }
}
