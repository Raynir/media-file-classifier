using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.ViewModels.Guide;

namespace MediaFileClassifier.Ui.Views.Guide;

/// <summary>
/// The guide window's content: the topic list and search on the left, the topic on the right. The window's keys
/// (D1521) are handled here and aren't in the keymap.
/// </summary>
public partial class GuideView : UserControl
{
    /// <summary>Below this width the list hides behind the Topics button.</summary>
    public const double NarrowWidth = 720;

    private const double ScrollStep = 48;

    /// <summary>
    /// Defines the <see cref="Terms"/> property.
    /// </summary>
    public static readonly DirectProperty<GuideView, IReadOnlyList<string>> TermsProperty =
        AvaloniaProperty.RegisterDirect<GuideView, IReadOnlyList<string>>(nameof(Terms), view => view.Terms);

    private GuideViewModel? model;
    private IReadOnlyList<string> terms = [];
    private IDisposable? dialogWatch;
    private Control? beforePicture;
    private TopLevel? keys;

    /// <summary>
    /// Initializes a new instance of the <see cref="GuideView"/> class.
    /// </summary>
    public GuideView()
    {
        InitializeComponent();
        Topic.PictureOpened = ShowPicture;
        ClosePictureButton.Click += (_, _) => ClosePicture();
        PictureOverlay.PointerPressed += (_, _) => ClosePicture();
        TopicTree.AddHandler(KeyDownEvent, OnTreeKey, RoutingStrategies.Tunnel);
        TopicTree.Tapped += OnTreeTapped;
        ResultList.Tapped += (_, e) => OpenResult(e.Source);
        ResultList.AddHandler(KeyDownEvent, OnResultKey, RoutingStrategies.Tunnel);
        SizeChanged += (_, e) => SetNarrow(e.NewSize.Width < NarrowWidth);
        ActualThemeVariantChanged += (_, _) => Rebuild();
    }

    /// <summary>Gets the words to mark in results.</summary>
    public IReadOnlyList<string> Terms
    {
        get => terms;
        private set => SetAndRaise(TermsProperty, ref terms, value);
    }

    /// <summary>Checks again which command buttons can run.</summary>
    public void RefreshCommands() => Topic.RefreshCommands();

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (this.IsAttachedToVisualTree())
        {
            Follow(DataContext as GuideViewModel);
        }
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // On the window, so the keys work also when nothing in the view has the focus.
        keys = TopLevel.GetTopLevel(this);
        keys?.AddHandler(KeyDownEvent, OnPreviewKey, RoutingStrategies.Tunnel);
        keys?.AddHandler(KeyDownEvent, OnUnhandledKey);
        Follow(DataContext as GuideViewModel);
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        keys?.RemoveHandler(KeyDownEvent, OnPreviewKey);
        keys?.RemoveHandler(KeyDownEvent, OnUnhandledKey);
        keys = null;
        Follow(null);
    }

    private void Follow(GuideViewModel? next)
    {
        if (ReferenceEquals(model, next))
        {
            return;
        }

        if (model is not null)
        {
            model.PropertyChanged -= OnModelChanged;
            model.ScrollRequested -= OnScrollRequested;
            model.ReadOffset = null;
            dialogWatch?.Dispose();
            dialogWatch = null;
            Topic.Detach();
        }

        model = next;
        if (next is null)
        {
            return;
        }

        next.PropertyChanged += OnModelChanged;
        next.ScrollRequested += OnScrollRequested;
        next.ReadOffset = () => Scroller.Offset.Y;
        dialogWatch = next.Host.WatchDialogs(RefreshCommands);
        SetNarrow(Bounds.Width > 0 && Bounds.Width < NarrowWidth);
        Terms = next.Terms;
        Rebuild();
        if (next.TakePendingScroll() is { } pending)
        {
            OnScrollRequested(pending);
        }

        // A link from the app starts on the topic's title, everything else in the search box (D1521).
        Dispatcher.UIThread.Post(() =>
        {
            if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null)
            {
                SearchBox.Focus();
            }
        });
    }

    private void SetNarrow(bool narrow)
    {
        if (model is null)
        {
            return;
        }

        model.IsNarrow = narrow;
        if (!narrow)
        {
            model.AreTopicsOpen = false;
        }

        Layout.ColumnDefinitions[0].Width = narrow ? new GridLength(model.AreTopicsOpen ? 1 : 0, GridUnitType.Star) : new GridLength(264);
        Layout.ColumnDefinitions[1].Width = new GridLength(narrow && model.AreTopicsOpen ? 0 : 1, GridUnitType.Star);
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(GuideViewModel.Page):
                Rebuild();
                break;
            case nameof(GuideViewModel.Terms):
                Terms = model!.Terms;
                Rebuild();
                break;
            case nameof(GuideViewModel.AreTopicsOpen):
                SetNarrow(model!.IsNarrow);
                if (model.AreTopicsOpen)
                {
                    Dispatcher.UIThread.Post(() => SearchBox.Focus());
                }

                break;
        }
    }

    private void Rebuild()
    {
        if (model is not null)
        {
            Topic.Show(model);
        }
    }

    // After layout, so the heading has its place.
    private void OnScrollRequested(GuideScroll scroll) => Dispatcher.UIThread.Post(
        () =>
        {
            UpdateLayout();
            var target = Topic.FindAnchor(scroll.Anchor);
            var offset = target?.TranslatePoint(default, Topic) is { } point ? point.Y : scroll.Offset;
            Scroller.Offset = new Vector(0, offset);
            if (scroll.FocusTitle)
            {
                Topic.FocusTitle();
            }
        },
        DispatcherPriority.Loaded);

    private void OnPreviewKey(object? sender, KeyEventArgs e)
    {
        // A context menu or another popup has its own keys.
        if (model is null || (e.Source is Visual from && TopLevel.GetTopLevel(from) != keys))
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (PictureOverlay.IsVisible)
            {
                ClosePicture();
            }
            else if (model.SearchText.Length > 0)
            {
                model.SearchText = string.Empty;
            }
            else if (model.AreTopicsOpen)
            {
                model.AreTopicsOpen = false;
            }
            else
            {
                (TopLevel.GetTopLevel(this) as Window)?.Close();
            }

            e.Handled = true;
        }
        else if (PictureOverlay.IsVisible && e.KeyModifiers == KeyModifiers.Alt && e.Key is Key.Left or Key.Right)
        {
            e.Handled = true;
        }
        else if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            ClosePicture();
            if (model.IsNarrow)
            {
                model.AreTopicsOpen = true;
            }

            Dispatcher.UIThread.Post(() =>
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
            });
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.Alt && e.Key is Key.Left or Key.Right)
        {
            var command = e.Key == Key.Left ? model.GoBackCommand : model.GoForwardCommand;
            if (command.CanExecute(null))
            {
                command.Execute(null);
            }

            e.Handled = true;
        }
        else if (e.Key == Key.Down && e.KeyModifiers == KeyModifiers.None && SearchBox.IsKeyboardFocusWithin)
        {
            if (model.HasResults)
            {
                ResultList.SelectedIndex = 0;
                ResultList.ContainerFromIndex(0)?.Focus(NavigationMethod.Directional);
            }
            else if (!model.IsSearching)
            {
                TopicTree.Focus(NavigationMethod.Directional);
                (TopicTree.TreeContainerFromItem(model.SelectedNode ?? model.Groups.FirstOrDefault()!) as Control)?.Focus(NavigationMethod.Directional);
            }

            e.Handled = true;
        }
    }

    // Page Up, Page Down, Home, End and the arrows scroll the topic, unless the focused control used them.
    private void OnUnhandledKey(object? sender, KeyEventArgs e)
    {
        var focused = keys?.FocusManager?.GetFocusedElement();
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || (focused is not null && !ReferenceEquals(focused, keys) && !TopicPane.IsKeyboardFocusWithin))
        {
            return;
        }

        double? offset = e.Key switch
        {
            Key.Up => Scroller.Offset.Y - ScrollStep,
            Key.Down => Scroller.Offset.Y + ScrollStep,
            Key.PageUp => Scroller.Offset.Y - Scroller.Viewport.Height,
            Key.PageDown => Scroller.Offset.Y + Scroller.Viewport.Height,
            Key.Home => 0,
            Key.End => Scroller.Extent.Height,
            _ => null,
        };
        if (offset is { } value)
        {
            Scroller.Offset = new Vector(0, Math.Clamp(value, 0, Math.Max(0, Scroller.Extent.Height - Scroller.Viewport.Height)));
            e.Handled = true;
        }
    }

    private void OnTreeKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || model?.SelectedNode is not { } node)
        {
            return;
        }

        Choose(node);
        e.Handled = true;
    }

    private void OnTreeTapped(object? sender, TappedEventArgs e)
    {
        // The chevron opens and closes on its own.
        if (e.Source is Visual source
            && source.FindAncestorOfType<Avalonia.Controls.Primitives.ToggleButton>(includeSelf: true) is null
            && source.FindAncestorOfType<TreeViewItem>(includeSelf: true) is { DataContext: GuideNodeViewModel node })
        {
            Choose(node);
        }
    }

    private void Choose(GuideNodeViewModel node)
    {
        if (node.TopicId is { } id)
        {
            model!.Open(id);
        }
        else
        {
            node.IsExpanded = !node.IsExpanded;
        }
    }

    private void OnResultKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OpenResult(e.Source);
            e.Handled = true;
        }
    }

    private void OpenResult(object? source)
    {
        if (source is Visual visual
            && visual.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { DataContext: Ui.Guide.GuideSearchResult result })
        {
            model?.OpenResultCommand.Execute(result);
        }
    }

    private void ShowPicture(Bitmap picture, string description)
    {
        beforePicture = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        FullPicture.Source = picture;
        Avalonia.Automation.AutomationProperties.SetName(FullPicture, description);
        PictureOverlay.IsVisible = true;
        ClosePictureButton.Focus();

        // Keeps Tab in the overlay.
        Layout.IsEnabled = false;
    }

    private void ClosePicture()
    {
        if (PictureOverlay.IsVisible)
        {
            PictureOverlay.IsVisible = false;
            Layout.IsEnabled = true;
            beforePicture?.Focus();
        }
    }
}
