using System.Collections.ObjectModel;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Collections.GetCollectionTree;

namespace MediaFileClassifier.Ui.ViewModels.Collections;

/// <summary>
/// The "Move to…" picker (E11-S04-T02, D707): the collection tree, indented, with "Top level" first. The collection itself
/// and its descendants are dimmed and can't be chosen, nor can its current parent, which would change nothing. This is the
/// keyboard route to re-parenting.
/// </summary>
public sealed partial class MoveCollectionViewModel : ViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MoveCollectionViewModel"/> class.
    /// </summary>
    /// <param name="collectionId">The collection to move.</param>
    /// <param name="name">Its name.</param>
    /// <param name="tree">The top-level collections of the library.</param>
    /// <param name="localizer">UI strings.</param>
    public MoveCollectionViewModel(Id<Collection> collectionId, string name, IReadOnlyList<CollectionTreeNode> tree, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(localizer);

        Title = localizer.Format("CollectionMove_Title", name);
        var moved = tree.SelectMany(Flatten).FirstOrDefault(node => node.Collection.Id == collectionId);
        var blocked = moved is null ? [collectionId] : Flatten(moved).Select(node => node.Collection.Id).ToHashSet();
        var current = moved?.Collection.ParentId;
        List<MoveTargetRow> rows = [new(null, localizer["CollectionMove_TopLevel"], 0, isEnabled: current is not null)];
        foreach (var node in tree.SelectMany(Flatten))
        {
            rows.Add(new MoveTargetRow(node.Collection.Id, node.Collection.Name, node.Depth + 1, isEnabled: !blocked.Contains(node.Collection.Id) && node.Collection.Id != current));
        }

        Rows = [.. rows];
        SelectedRow = Rows.FirstOrDefault(row => row.IsEnabled);
    }

    /// <summary>
    /// Raised when the user chose: <see langword="true"/> for Move.
    /// </summary>
    public event EventHandler<bool>? Answered;

    /// <summary>
    /// Gets the window title.
    /// </summary>
    public string Title { get; }

    /// <summary>
    /// Gets the places the collection can go, "Top level" first.
    /// </summary>
    public ObservableCollection<MoveTargetRow> Rows { get; }

    /// <summary>
    /// Gets or sets the place chosen.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(MoveCommand))]
    public partial MoveTargetRow? SelectedRow { get; set; }

    /// <summary>
    /// Gets the chosen parent, or <see langword="null"/> for the top level. Only meaningful when answered with Move.
    /// </summary>
    public Id<Collection>? ChosenParentId => SelectedRow?.CollectionId;

    /// <summary>
    /// Gets the name of the chosen parent, or <see langword="null"/> for the top level.
    /// </summary>
    public string? ChosenParentName => SelectedRow?.CollectionId is null ? null : SelectedRow.Name;

    private static IEnumerable<CollectionTreeNode> Flatten(CollectionTreeNode node)
    {
        yield return node;
        foreach (var descendant in node.Children.SelectMany(Flatten))
        {
            yield return descendant;
        }
    }

    private bool CanMove() => SelectedRow is { IsEnabled: true };

    [RelayCommand(CanExecute = nameof(CanMove))]
    private void Move() => Answered?.Invoke(this, true);

    [RelayCommand]
    private void Cancel() => Answered?.Invoke(this, false);
}

/// <summary>
/// A place in the "Move to…" picker.
/// </summary>
public sealed class MoveTargetRow
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MoveTargetRow"/> class.
    /// </summary>
    /// <param name="collectionId">The collection, or <see langword="null"/> for the top level.</param>
    /// <param name="name">The text shown.</param>
    /// <param name="depth">0 for "Top level", 1 for a top-level collection, and so on.</param>
    /// <param name="isEnabled">Whether it can be chosen.</param>
    public MoveTargetRow(Id<Collection>? collectionId, string name, int depth, bool isEnabled)
    {
        CollectionId = collectionId;
        Name = name;
        Indent = new Thickness(Math.Max(0, depth - 1) * 16, 0, 0, 0);
        IsEnabled = isEnabled;
    }

    /// <summary>Gets the collection, or <see langword="null"/> for the top level.</summary>
    public Id<Collection>? CollectionId { get; }

    /// <summary>Gets the text shown.</summary>
    public string Name { get; }

    /// <summary>Gets the left margin that shows the depth.</summary>
    public Thickness Indent { get; }

    /// <summary>Gets a value indicating whether it can be chosen.</summary>
    public bool IsEnabled { get; }
}
