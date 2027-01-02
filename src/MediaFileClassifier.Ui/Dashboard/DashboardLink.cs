using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.UseCases.Search.LoadReferenceImage;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.SearchResults;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Dashboard;

/// <summary>
/// The way from the dashboard to the media browser and back (MFC-870): what a click on the dashboard opens gets the link
/// "‹ Dashboard" above its results, until the filters, the search or the page change.
/// </summary>
public sealed partial class DashboardLink : ViewModelBase
{
    private readonly BrowserNavigator navigator;
    private readonly IServiceProvider services;
    private Opened? opened;
    private bool following;

    /// <summary>
    /// Initializes a new instance of the <see cref="DashboardLink"/> class.
    /// </summary>
    /// <param name="navigator">Opens the media browser with a filter.</param>
    /// <param name="services">Finds what to watch and where the link leads.</param>
    public DashboardLink(BrowserNavigator navigator, IServiceProvider services)
    {
        this.navigator = navigator;
        this.services = services;
    }

    /// <summary>
    /// Raised when the link is used, before the dashboard shows.
    /// </summary>
    public event EventHandler? GoingBack;

    /// <summary>
    /// Gets a value indicating whether the results above which the link shows are the ones a click opened.
    /// </summary>
    [ObservableProperty]
    public partial bool IsShown { get; private set; }

    /// <summary>
    /// Opens All media with a filter, as a click on the dashboard does.
    /// </summary>
    /// <param name="filters">The filters to set.</param>
    /// <param name="sort">How to sort the list, or <see langword="null"/> to keep the current sort.</param>
    public void Open(FilterState filters, SortChoice? sort = null)
    {
        Forget();
        navigator.Open(BrowseScope.All, filters, sort);
        if (Read() is { } now)
        {
            Follow();
            opened = now;
            IsShown = true;
        }
    }

    [RelayCommand]
    private void GoBack()
    {
        Forget();
        GoingBack?.Invoke(this, EventArgs.Empty);
        services.GetService<NavigationPanelViewModel>()?.SelectEntry(LibraryNavigation.SectionKey, LibraryNavigation.DashboardKey);
    }

    private Opened? Read() =>
        services.GetService<SearchResultSource>() is { } results && services.GetService<LibraryItemsSource>() is { } items
            ? new Opened(items.Scope, results.Text, results.Filters, results.ReferenceImage, results.SimilarTo)
            : null;

    // Once, on first use: the link is made while the sources and the shell may still be.
    private void Follow()
    {
        if (following)
        {
            return;
        }

        following = true;
        services.GetRequiredService<SearchResultSource>().Changed += OnResultsChanged;
        if (services.GetService<ShellRegions>() is { } regions)
        {
            regions.PropertyChanged += OnRegionsChanged;
        }

        if (services.GetService<ILibrarySession>() is { } session)
        {
            session.CurrentChanged += (_, _) => Dispatcher.UIThread.Post(Forget);
        }
    }

    private void OnResultsChanged(object? sender, EventArgs e)
    {
        // Changed items are reported on any thread, in the middle of a click too.
        if (!Dispatcher.UIThread.CheckAccess())
        {
            UiDispatch.Post(() => OnResultsChanged(sender, e));
            return;
        }

        // Also raised when only the items changed, which leaves the link.
        if (opened is not null && Read() != opened)
        {
            Forget();
        }
    }

    private void OnRegionsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellRegions.Browser) && sender is ShellRegions { Browser: not ThumbnailGridViewModel })
        {
            Forget();
        }
    }

    private void Forget()
    {
        opened = null;
        IsShown = false;
    }

    private sealed record Opened(
        BrowseScope Scope, string Text, FilterState Filters, ReferenceImage? Image, SimilarSource? SimilarTo);
}
