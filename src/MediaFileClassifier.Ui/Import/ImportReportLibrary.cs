using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Search;
using MediaFileClassifier.Ui.Search.Filters;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Browsing;

namespace MediaFileClassifier.Ui.Import;

/// <summary>
/// Finds and selects library items for the Report page. When the current view hides an item, All media is shown with no
/// search and no filter.
/// </summary>
/// <param name="services">Gives the app's view parts, which are made after this.</param>
public sealed class ImportReportLibrary(IServiceProvider services) : IImportReportLibrary
{
    /// <inheritdoc />
    public async Task<bool> OpenAsync(Id<MediaItem> itemId)
    {
        var results = Get<IMediaResultSource>();
        var position = await FindAsync(results, itemId);
        if (position < 0)
        {
            ShowAllMedia();

            // Showing All media leaves the report: it comes back.
            Get<BrowserPages>().ShowImportReport();
            position = await FindAsync(results, itemId);
        }

        return await SelectAtAsync(position, SelectionGesture.Replace);
    }

    /// <inheritdoc />
    public async Task<bool> ShowAsync(Id<MediaItem> itemId) => await SelectAsync([itemId]) == 1;

    /// <inheritdoc />
    public async Task<int> SelectAsync(IReadOnlyList<Id<MediaItem>> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);

        var results = Get<IMediaResultSource>();
        foreach (var id in itemIds)
        {
            if (await FindAsync(results, id) < 0)
            {
                ShowAllMedia();
                break;
            }
        }

        Close();
        var grid = Get<ThumbnailGridViewModel>();
        await grid.RefreshNowAsync();

        var selected = 0;
        var selection = Get<SelectionModel>();
        foreach (var id in itemIds)
        {
            var position = await FindAsync(results, id);
            if (position < 0)
            {
                continue;
            }

            if (selected == 0)
            {
                await selection.RefreshAsync(await results.CountAsync(CancellationToken.None));
                await grid.ClickAsync(position, SelectionGesture.Replace);
            }
            else
            {
                await selection.ApplyAsync(position, SelectionGesture.Toggle);
            }

            selected++;
        }

        grid.RequestFocus();
        return selected;
    }

    /// <inheritdoc />
    public void Close() => Get<BrowserPages>().ShowBrowser();

    // Where the item is in the results, or -1 when they don't show it. PositionOfAsync alone doesn't tell: for a hidden
    // item it gives where it would be.
    private static async Task<int> FindAsync(IMediaResultSource results, Id<MediaItem> itemId)
    {
        var position = await results.PositionOfAsync(itemId, CancellationToken.None);
        var found = await results.GetPageAsync(position, 1, CancellationToken.None);
        return found.Count == 1 && found[0].Id == itemId ? position : -1;
    }

    private async Task<bool> SelectAtAsync(int position, SelectionGesture gesture)
    {
        if (position < 0)
        {
            return false;
        }

        var selection = Get<SelectionModel>();
        await selection.RefreshAsync(await Get<IMediaResultSource>().CountAsync(CancellationToken.None));
        await selection.ApplyAsync(position, gesture);
        return true;
    }

    private void ShowAllMedia()
    {
        var navigation = Get<NavigationPanelViewModel>();
        var all = navigation.Sections.SelectMany(section => section.Entries).FirstOrDefault(entry => entry.Key == Navigation.LibraryNavigation.AllMediaKey);
        navigation.Select(all);
        Get<SearchBarViewModel>().Clear();
        Get<FilterBarViewModel>().ClearAll();
    }

    private T Get<T>()
        where T : notnull => (T)(services.GetService(typeof(T)) ?? throw new InvalidOperationException($"{typeof(T).Name} isn't registered."));
}
