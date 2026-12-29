using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.Ui.ViewModels.Details;

namespace MediaFileClassifier.Ui.Views.Details;

/// <summary>
/// The metadata editor in the details panel (E07-S02). The tag input and the chips are driven from here for what a
/// binding can't do: moving focus between them and committing a suggestion.
/// </summary>
public sealed partial class MetadataEditorView : UserControl
{
    /// <summary>
    /// Identifies <see cref="IsReadOnlyMode"/>.
    /// </summary>
    public static readonly StyledProperty<bool> IsReadOnlyModeProperty = AvaloniaProperty.Register<MetadataEditorView, bool>(nameof(IsReadOnlyMode));

    /// <summary>
    /// Initializes a new instance of the <see cref="MetadataEditorView"/> class.
    /// </summary>
    public MetadataEditorView()
    {
        InitializeComponent();
        TagInput.AddHandler(KeyDownEvent, OnTagInputKeyDown, RoutingStrategies.Tunnel);
        TagInput.SelectionChanged += OnSuggestionChosen;
        TagList.AddHandler(KeyDownEvent, OnChipKeyDown);
        TagList.AddHandler(Button.ClickEvent, OnChipButtonClick);

        // The hint's buttons go away with it, so the focus returns to the tag box.
        TagHint.AddHandler(Button.ClickEvent, (_, _) => TagInput.Focus());
        EditorRoot.Classes.Set("ReadOnlyMode", false);
    }

    /// <summary>
    /// Gets or sets a value indicating whether the editor only shows the values: no typing and no per-field buttons.
    /// Single review shows the AI result this way until Edit (E08-S02, D628).
    /// </summary>
    public bool IsReadOnlyMode
    {
        get => GetValue(IsReadOnlyModeProperty);
        set => SetValue(IsReadOnlyModeProperty, value);
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsReadOnlyModeProperty)
        {
            EditorRoot.Classes.Set("ReadOnlyMode", change.GetNewValue<bool>());
        }
    }

    /// <summary>
    /// Moves focus to the first field (the title), for the Edit metadata command.
    /// </summary>
    public void FocusFirstField()
    {
        var box = this.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(candidate => !candidate.IsReadOnly);
        box?.Focus();
    }

    /// <summary>
    /// Scrolls a field's text box into view and focuses it, for a click on a row of the "Why it matched" card.
    /// </summary>
    /// <param name="field">The field.</param>
    public void FocusField(DescriptiveField field)
    {
        var box = this.GetVisualDescendants().OfType<TextBox>()
            .FirstOrDefault(candidate => candidate.DataContext is EditableFieldViewModel { } model && model.Field == field);
        if (box is null)
        {
            return;
        }

        box.BringIntoView();
        box.Focus(NavigationMethod.Tab);
    }

    /// <summary>
    /// Scrolls the input of a custom field into view and focuses it, opening its section first.
    /// </summary>
    /// <param name="field">The field.</param>
    public void FocusCustomField(Id<CustomField> field)
    {
        if (Editor is { } editor)
        {
            editor.CustomFields.IsExpanded = true;
        }

        // Once a section that was closed is laid out.
        Dispatcher.UIThread.Post(
            () =>
            {
                var input = this.GetVisualDescendants().OfType<Control>().FirstOrDefault(candidate =>
                    candidate is TextBox or AutoCompleteBox && candidate.IsEffectivelyVisible
                    && candidate.DataContext is CustomFieldInputViewModel model && model.Id == field);
                input?.BringIntoView();
                input?.Focus(NavigationMethod.Tab);
            },
            DispatcherPriority.Loaded);
    }

    private MetadataEditorViewModel? Editor => DataContext as MetadataEditorViewModel;

    private IEnumerable<Border> Chips => TagList.GetVisualDescendants().OfType<Border>().Where(border => border.Classes.Contains("Chip"));

    private void OnTagInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (Editor is not { } editor)
        {
            return;
        }

        if (e.Key == Key.Enter && (!TagInput.IsDropDownOpen || TagInput.SelectedItem is null))
        {
            editor.AddTypedTagCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Back && string.IsNullOrEmpty(editor.NewTagText) && e.KeyModifiers == KeyModifiers.None)
        {
            // Backspace on an empty input steps back into the chips.
            if (Chips.LastOrDefault() is { } last)
            {
                last.Focus();
                e.Handled = true;
            }
        }
    }

    private void OnSuggestionChosen(object? sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count == 0 || e.AddedItems[0] is not string tag || Editor is not { } editor)
        {
            return;
        }

        // The box has just written the suggestion into its text; take it as a tag once that has settled.
        Dispatcher.UIThread.Post(() =>
        {
            editor.AddTag(tag);
            editor.NewTagText = string.Empty;
            TagInput.SelectedItem = null;
        });
    }

    private void OnChipKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is not Border { DataContext: TagChipViewModel chip } border || Editor is not { } editor)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Delete when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                editor.RejectTag(chip);
                FocusAfter(border);
                break;
            case Key.Delete or Key.Back:
                if (chip.CanRemove)
                {
                    editor.RemoveTag(chip);
                }
                else if (!chip.IsUser)
                {
                    editor.RejectTag(chip);
                }

                FocusAfter(border);
                break;
            case Key.Enter or Key.Space when chip.IsRemoved || chip.IsRejected:
                editor.UndoTag(chip);
                break;
            case Key.Enter when chip.CanDecideSuggestion && e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                editor.DismissTagSuggestion(chip);
                break;
            case Key.Enter when chip.CanDecideSuggestion:
                editor.AcceptTagSuggestion(chip);
                break;
            case Key.Enter or Key.Space when chip.HasStagedSuggestion:
                editor.UndoTagSuggestion(chip);
                break;
            case Key.Left:
                MoveFocus(border, -1);
                break;
            case Key.Right:
                MoveFocus(border, 1);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void OnChipButtonClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is not Button { Tag: string action, DataContext: TagChipViewModel chip } || Editor is not { } editor)
        {
            return;
        }

        switch (action)
        {
            case "Undo":
                editor.UndoTag(chip);
                break;
            case "Remove":
                editor.RemoveTag(chip);
                break;
            case "Reject":
                editor.RejectTag(chip);
                break;
            case "AcceptSuggestion":
                editor.AcceptTagSuggestion(chip);
                break;
            case "DismissSuggestion":
                editor.DismissTagSuggestion(chip);
                break;
            case "UndoSuggestion":
                editor.UndoTagSuggestion(chip);
                break;
        }
    }

    private void MoveFocus(Border from, int step)
    {
        var chips = Chips.ToList();
        var index = chips.IndexOf(from) + step;
        if (index >= chips.Count)
        {
            TagInput.Focus();
        }
        else if (index >= 0)
        {
            chips[index].Focus();
        }
    }

    // After a chip is removed or rejected, focus lands on a neighbour so the keyboard user can go on.
    private void FocusAfter(Border removed)
    {
        var chips = Chips.ToList();
        var index = chips.IndexOf(removed);
        Dispatcher.UIThread.Post(() =>
        {
            var now = Chips.ToList();
            if (now.Count == 0)
            {
                TagInput.Focus();
            }
            else
            {
                now[Math.Clamp(index, 0, now.Count - 1)].Focus();
            }
        });
    }
}
