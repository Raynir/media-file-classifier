using Avalonia.Threading;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.Setup;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Toolbar;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.Ui.ViewModels.Libraries;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.Ui.ViewModels.Setup;
using MediaFileClassifier.UseCases.Libraries.OpenLibrary;

namespace MediaFileClassifier.Ui.Libraries;

/// <summary>
/// Shows the welcome screen in the browser area while no library is open (E02-S01-T02), and reopens the last
/// library on startup (E02-S02-T03). The thumbnail grid (E14-S01) takes the area once a library is open, and the
/// navigation panel and the toolbar (E13-S03) show only while one is.
/// </summary>
public sealed class LibraryShell
{
    private readonly ILibrarySession session;
    private readonly ShellRegions regions;
    private readonly WelcomeViewModel welcome;
    private readonly LibraryOpener opener;
    private readonly Func<ThumbnailGridViewModel> grid;
    private readonly NavigationPanelViewModel? navigation;
    private readonly ToolbarViewModel? toolbar;
    private readonly BrowserPages? pages;
    private readonly SetupWizardHost? setup;
    private readonly ISettingsStore? settings;
    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private ThumbnailGridViewModel? shownGrid;
    private ViewModelBase? browserBeforeOpening;
    private bool opensDashboard;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryShell"/> class and shows the state of the session.
    /// </summary>
    /// <param name="session">Holds the open library.</param>
    /// <param name="regions">The main window areas.</param>
    /// <param name="welcome">The welcome screen.</param>
    /// <param name="opener">Opens libraries.</param>
    /// <param name="grid">Gets the thumbnail grid, once a library opens.</param>
    /// <param name="navigation">The navigation panel, shown while a library is open, or <c>null</c> for none.</param>
    /// <param name="toolbar">The toolbar, shown while a library is open, or <c>null</c> for none.</param>
    /// <param name="pages">Swaps pages such as Duplicates with the media browser, or <c>null</c> for none.</param>
    /// <param name="setup">Shows the setup wizard on the first launch (E19-S07), or <c>null</c> for none.</param>
    /// <param name="settings">Tells whether the dashboard shows at startup (D1360), or <c>null</c> for never.</param>
    public LibraryShell(ILibrarySession session, ShellRegions regions, WelcomeViewModel welcome, LibraryOpener opener, Func<ThumbnailGridViewModel> grid, NavigationPanelViewModel? navigation = null, ToolbarViewModel? toolbar = null, BrowserPages? pages = null, SetupWizardHost? setup = null, ISettingsStore? settings = null)
    {
        this.settings = settings;
        this.setup = setup;
        if (setup is not null)
        {
            setup.Closed += (_, _) => SetupClosed();
        }

        this.pages = pages;
        this.toolbar = toolbar;
        this.grid = grid;
        this.navigation = navigation;
        this.session = session;
        this.regions = regions;
        this.welcome = welcome;
        this.opener = opener;
        session.CurrentChanged += (_, _) =>
        {
            // Libraries open on background threads.
            if (Dispatcher.UIThread.CheckAccess())
            {
                Update();
            }
            else
            {
                Dispatcher.UIThread.Post(Update);
            }
        };
        opener.IsOpeningChanged += (_, _) => ShowOpening();
        opener.Failed += (_, message) => OpenFailed(message);
        Update();
    }

    /// <summary>
    /// Gets a task that completes once the startup's attempt to reopen the last library ended, whatever its outcome,
    /// so what waits for a settled window (the crash report, E19-S08) can follow it.
    /// </summary>
    public Task Started => started.Task;

    /// <summary>
    /// Gets or sets what finds the folder of the library to open at startup instead of the last one, such as that of a
    /// clicked notification (D1351). It gives <see langword="null"/> for the last one.
    /// </summary>
    public Func<Task<string?>>? StartupLibrary { get; set; }

    /// <summary>
    /// Reopens the last library, if the setting allows, once the main window is up.
    /// </summary>
    public void Start() => Dispatcher.UIThread.Post(async () =>
    {
        try
        {
            if (StartupLibrary is not null && await StartupLibrary() is { } directory)
            {
                await opener.OpenAsync(directory);
            }
            else
            {
                // Only here: a clicked notification opens its own view, and a library opened later starts in the browser.
                opensDashboard = settings?.Get(LibraryStartupSettings.StartOnDashboard) == true;
                try
                {
                    await opener.OpenLastAsync();
                }
                finally
                {
                    opensDashboard = false;
                }
            }

            started.TrySetResult();
        }
        catch (Exception ex)
        {
            started.TrySetException(ex);
        }
    });

    // While a library opens over an open one, the area shows the opening message, and the old view returns if the open fails (MFC-1162).
    private void ShowOpening()
    {
        if (opener.IsOpening && session.Current is not null && regions.Browser != welcome)
        {
            // The dashboard stays for the new library.
            opensDashboard = pages?.IsDashboardShown == true;
            browserBeforeOpening = regions.Browser;
            regions.Browser = welcome;
        }
        else if (!opener.IsOpening && session.Current is not null && regions.Browser == welcome && welcome.Message is null)
        {
            Update();
        }
    }

    private void OpenFailed(string message)
    {
        welcome.Message = message;
        if (browserBeforeOpening is not null && regions.Browser == welcome && session.Current is not null)
        {
            regions.Browser = browserBeforeOpening;
        }

        browserBeforeOpening = null;
        opensDashboard = false;
    }

    // The welcome screen's recent libraries decide whether the first-run wizard takes its place (D843).
    private async Task RefreshWelcomeAsync()
    {
        await welcome.RefreshAsync();
        if (setup is not null && session.Current is null && regions.Browser == welcome && setup.ShouldShowOnLaunch(welcome.Recent.Count))
        {
            setup.Open(SetupWizardMode.FirstRun);
        }
    }

    // The wizard ended: the welcome screen without a library, else the page it replaced or the media browser.
    private void SetupClosed()
    {
        var replaced = setup?.Replaced;
        if (session.Current is null)
        {
            regions.Browser = welcome;
            _ = welcome.RefreshAsync();
        }
        else if (replaced is not null && replaced != welcome && replaced is not SetupWizardViewModel)
        {
            regions.Browser = replaced;
        }
        else
        {
            shownGrid ??= grid();
            regions.Browser = shownGrid;
            shownGrid.Deactivate();
            _ = shownGrid.ActivateAsync();
        }
    }

    private void Update()
    {
        // A library change shows the media browser again, so a page of the old library never stays. The dashboard comes
        // back with the new library's figures.
        opensDashboard |= pages?.IsDashboardShown == true;
        pages?.CloseForLibraryChange();
        if (session.Current is null)
        {
            opensDashboard &= opener.IsOpening;
            shownGrid?.Deactivate();
            regions.Navigation = null;
            regions.Toolbar = null;
            // The wizard stays while a library closes under it (a rerun).
            regions.Browser = (ViewModelBase?)setup?.Current ?? welcome;
            _ = RefreshWelcomeAsync();
        }
        else
        {
            welcome.Message = null;
            regions.Navigation = navigation;
            regions.Toolbar = toolbar;
            shownGrid ??= grid();

            // The session holds the new library while the old one's jobs still stop: the opening message stays until
            // the switch has ended (E02-S08).
            if (!opener.IsOpening)
            {
                browserBeforeOpening = null;
                if (regions.Browser == welcome || regions.Browser is null)
                {
                    regions.Browser = shownGrid;
                }
            }

            shownGrid.Deactivate();
            _ = shownGrid.ActivateAsync();
            if (opensDashboard && regions.Browser == shownGrid)
            {
                opensDashboard = false;
                navigation?.SelectEntry(LibraryNavigation.SectionKey, LibraryNavigation.DashboardKey);
            }
        }
    }
}
