using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Search;

namespace MediaFileClassifier.Ui.Views.Search;

/// <summary>
/// The search box in the toolbar (E09-S01-T05). A picture dropped on it or pasted into it starts an image-to-image
/// search (E09-S04-T01). The drop is handled here, so it never reaches a drop target behind the toolbar, such as the
/// library import.
/// </summary>
public partial class SearchBarView : UserControl
{
    private const double MinimumPopupWidth = 360;

    private SearchBarViewModel? viewModel;

    /// <summary>
    /// Gets the name a pasted or dropped bitmap shows on the chip, in the UI language.
    /// </summary>
    internal static string PastedImageName => Localizer.Current.Get("Search_PastedImageName");

    /// <summary>
    /// Initializes a new instance of the <see cref="SearchBarView"/> class.
    /// </summary>
    public SearchBarView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        SearchBox.PastingFromClipboard += OnPasting;
        SearchBox.AddHandler(KeyDownEvent, OnSearchKeyDown, RoutingStrategies.Tunnel);

        // Only the box's own focus counts: the buttons inside it raise the same bubbling events (the syntax help
        // button hands the focus back to the box, which must not close the panel it has just opened).
        SearchBox.GotFocus += (_, e) =>
        {
            if (e.Source == SearchBox)
            {
                viewModel?.Suggestions?.SetBoxFocus(true);
            }
        };
        SearchBox.LostFocus += (_, e) =>
        {
            if (e.Source == SearchBox)
            {
                viewModel?.Suggestions?.SetBoxFocus(false);
            }
        };
        SearchBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.CaretIndexProperty && viewModel is not null)
            {
                viewModel.CaretIndex = SearchBox.CaretIndex;
            }
        };
        SearchBox.SizeChanged += (_, _) => SuggestionContent.Width = Math.Max(MinimumPopupWidth, SearchBox.Bounds.Width);
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (viewModel is not null)
        {
            viewModel.FocusRequested -= OnFocusRequested;
            viewModel.CaretFocusRequested -= OnCaretFocusRequested;
            if (viewModel.Suggestions is { } old)
            {
                old.Activated -= OnSuggestionActivated;
            }
        }

        viewModel = DataContext as SearchBarViewModel;
        if (viewModel is not null && VisualRoot is not null)
        {
            viewModel.FocusRequested += OnFocusRequested;
            viewModel.CaretFocusRequested += OnCaretFocusRequested;
        }

        if (viewModel?.Suggestions is { } suggestions)
        {
            suggestions.Activated += OnSuggestionActivated;
        }
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (viewModel is not null)
        {
            viewModel.FocusRequested -= OnFocusRequested;
            viewModel.FocusRequested += OnFocusRequested;
            viewModel.CaretFocusRequested -= OnCaretFocusRequested;
            viewModel.CaretFocusRequested += OnCaretFocusRequested;
        }
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (viewModel is not null)
        {
            viewModel.FocusRequested -= OnFocusRequested;
            viewModel.CaretFocusRequested -= OnCaretFocusRequested;
        }
    }

    private static bool HasPicture(IDataTransfer data) =>
        data.Contains(DataFormat.File) || data.Contains(DataFormat.Bitmap);

    private static async Task UseFileAsync(SearchBarViewModel viewModel, IStorageFile file)
    {
        PickedImage picture;
        try
        {
            picture = await ReferenceImageFiles.ReadAsync(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            viewModel.ShowUnreadableImage();
            return;
        }

        await viewModel.UseImageAsync(picture);
    }

    private static void UseBitmap(SearchBarViewModel viewModel, Bitmap bitmap, string name)
    {
        _ = viewModel.UseImageAsync(ReferenceImageFiles.FromBitmap(bitmap, name));
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = HasPicture(e.DataTransfer) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        // Whatever was dropped on the search bar is a search, never an import.
        e.Handled = true;
        if (DataContext is not SearchBarViewModel viewModel)
        {
            return;
        }

        if (e.DataTransfer.TryGetFile() is IStorageFile file)
        {
            _ = UseFileAsync(viewModel, file);
        }
        else if (e.DataTransfer.TryGetBitmap() is { } bitmap)
        {
            UseBitmap(viewModel, bitmap, PastedImageName);
        }
    }

    // A picture on the clipboard replaces the text paste; anything else pastes as text, as usual.
    private void OnPasting(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SearchBarViewModel viewModel || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        e.Handled = true;
        _ = PasteAsync(viewModel, clipboard);
    }

    // D771: the box drives the popup, which gets the keys first. Enter with no highlight searches the text now, and
    // Esc with the popup closed clears the box, as before the popup existed.
    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (viewModel is null)
        {
            return;
        }

        if (viewModel.Suggestions is { } suggestions && suggestions.HandleKey(e.Key, e.KeyModifiers))
        {
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Enter)
        {
            viewModel.SubmitCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Escape && viewModel.ClearCommand.CanExecute(null))
        {
            viewModel.ClearCommand.Execute(null);
            e.Handled = true;
        }
    }

    // Every activation returns the focus to the box, with the caret at the end.
    private void OnSuggestionActivated(object? sender, EventArgs e)
    {
        if (viewModel?.TakeCaret() is { } caret)
        {
            SearchBox.Focus();
            SearchBox.CaretIndex = Math.Clamp(caret, 0, SearchBox.Text?.Length ?? 0);
            return;
        }

        SearchBox.Focus();
        SearchBox.CaretIndex = SearchBox.Text?.Length ?? 0;
    }

    // The syntax help was opened, or inserted an example: the box has the focus, with the caret behind the example.
    private void OnCaretFocusRequested(object? sender, EventArgs e)
    {
        var caret = viewModel?.TakeCaret();
        SearchBox.Focus();
        SearchBox.CaretIndex = Math.Clamp(caret ?? SearchBox.Text?.Length ?? 0, 0, SearchBox.Text?.Length ?? 0);
    }

    private void OnFocusRequested(object? sender, EventArgs e)
    {
        SearchBox.Focus(NavigationMethod.Tab);
        SearchBox.SelectAll();
    }

    private async Task PasteAsync(SearchBarViewModel viewModel, IClipboard clipboard)
    {
        if (await clipboard.TryGetFileAsync() is IStorageFile file)
        {
            await UseFileAsync(viewModel, file);
            return;
        }

        if (await clipboard.TryGetBitmapAsync() is { } bitmap)
        {
            UseBitmap(viewModel, bitmap, PastedImageName);
            return;
        }

        if (await clipboard.TryGetTextAsync() is { Length: > 0 } text)
        {
            SearchBox.SelectedText = text;
        }
    }
}
