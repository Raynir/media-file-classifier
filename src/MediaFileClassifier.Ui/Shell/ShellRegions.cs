using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.ViewModels.Libraries;
using MediaFileClassifier.Ui.ViewModels.Setup;

namespace MediaFileClassifier.Ui.Shell;

/// <summary>
/// The main window areas that other Epics fill with their views (E13-S01-T01). Set a slot to a view model,
/// and the shell shows the view that <see cref="ViewLocator"/> maps to it. An empty slot shows the area's
/// empty state.
/// </summary>
public sealed partial class ShellRegions : ObservableObject
{
    /// <summary>
    /// Gets or sets the navigation panel's content: libraries, collections and saved searches (E13-S02).
    /// </summary>
    [ObservableProperty]
    public partial ViewModelBase? Navigation { get; set; }

    /// <summary>
    /// Gets or sets the search and toolbar area above the media browser (E13-S03). While it's empty, the area
    /// takes no space.
    /// </summary>
    [ObservableProperty]
    public partial ViewModelBase? Toolbar { get; set; }

    /// <summary>
    /// Gets or sets the media browser in the centre (E14).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetails), nameof(IsDetailsVisible), nameof(IsSetup), nameof(IsChromeVisible), nameof(IsToolbarShown))]
    public partial ViewModelBase? Browser { get; set; }

    /// <summary>
    /// Gets or sets the preview and details panel's content (E14).
    /// </summary>
    [ObservableProperty]
    public partial ViewModelBase? Details { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the browser area fills the window: the navigation panel, toolbar and
    /// details panel are hidden, and the menu bar and status bar stay (Single review, D627).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChromeVisible), nameof(IsToolbarShown), nameof(IsDetailsVisible))]
    public partial bool IsFullWindow { get; set; }

    /// <summary>
    /// Gets or sets the full-screen viewer (E14-S08): a layer over the whole window while set. The rest of the window
    /// stays loaded behind it, hidden and out of reach of the keyboard.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsViewerClosed))]
    public partial ViewModelBase? Viewer { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the window covers its screen for the viewer. The window applies it.
    /// </summary>
    [ObservableProperty]
    public partial bool IsViewerFullScreen { get; set; }

    /// <summary>
    /// Gets a value indicating whether no viewer is open, so the window's own content shows.
    /// </summary>
    public bool IsViewerClosed => Viewer is null;

    /// <summary>
    /// Gets a value indicating whether the setup wizard is shown: it has the window without the side panels and the
    /// model banner (D1476), and without the toolbar.
    /// </summary>
    public bool IsSetup => Browser is SetupWizardViewModel;

    /// <summary>
    /// Gets a value indicating whether the side panels and the toolbar may show.
    /// </summary>
    public bool IsChromeVisible => !IsFullWindow && !IsSetup;

    /// <summary>
    /// Gets a value indicating whether the browser area's content goes with the details panel; the dashboard doesn't.
    /// </summary>
    public bool HasDetails => Browser is not (IBrowserPage { HasDetails: false } or WelcomeViewModel or SetupWizardViewModel);

    /// <summary>
    /// Gets a value indicating whether the details panel may show. Its own state, such as its width, stays as it is.
    /// </summary>
    public bool IsDetailsVisible => IsChromeVisible && HasDetails;

    /// <summary>
    /// Gets a value indicating whether the toolbar shows: something fills it and the side panels may show.
    /// </summary>
    public bool IsToolbarShown => IsChromeVisible && Toolbar is not null;

    partial void OnToolbarChanged(ViewModelBase? value) => OnPropertyChanged(nameof(IsToolbarShown));
}
