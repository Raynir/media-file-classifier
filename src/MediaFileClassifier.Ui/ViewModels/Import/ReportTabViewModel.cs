using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Browsing.ItemLocation;

namespace MediaFileClassifier.Ui.ViewModels.Import;

/// <summary>
/// What a tab read: the rows of its page, and what else the tab shows of the same read.
/// </summary>
/// <param name="Rows">The rows.</param>
/// <param name="Show">Puts the rest on the tab. Called only when no later load started meanwhile, so a read doesn't
/// write the tab's state itself.</param>
public sealed record ReportTabContent(IReadOnlyList<ViewModelBase> Rows, Action? Show = null);

/// <summary>
/// What a tab of the Report page shares: its rows of one page, and reading them.
/// </summary>
/// <param name="context">What the tabs need from the app.</param>
public abstract partial class ReportTabViewModel(ImportReportContext context) : ViewModelBase
{
    // Counts the loads, so a slower, older one shows nothing.
    private int generation;

    /// <summary>Gets or sets what tells the user that the database refused to give the rows.</summary>
    internal Action<Exception>? ReadFailed { get; set; }

    /// <summary>Gets or sets what hears that the rows were read.</summary>
    internal Action? ReadDone { get; set; }

    /// <summary>Raised before the rows go, while the list still shows them.</summary>
    internal event EventHandler? RowsReplacing;

    /// <summary>Raised once a load's rows took the place of the ones before.</summary>
    internal event EventHandler? RowsReplaced;

    /// <summary>Gets what the tabs need from the app.</summary>
    protected ImportReportContext Context { get; } = context;

    /// <summary>Gets the rows of the page shown.</summary>
    public ObservableCollection<ViewModelBase> Rows { get; } = [];

    /// <summary>Gets whether the tab has nothing to show.</summary>
    [ObservableProperty]
    public partial bool IsEmpty { get; private set; }

    /// <summary>Gets what shows in place of a list that a filter left without rows, or empty.</summary>
    [ObservableProperty]
    public partial string NoMatches { get; private set; } = string.Empty;

    /// <summary>
    /// Reads the page shown again.
    /// </summary>
    /// <returns>A task that completes when the rows are shown.</returns>
    public async Task LoadAsync()
    {
        var load = ++generation;
        if (Context.Session.Current is not { } library)
        {
            Clear();
            return;
        }

        try
        {
            var content = await ReadAsync(library, CancellationToken.None);
            if (load != generation)
            {
                return;
            }

            // Before anything of the read shows: it can hide the list.
            RowsReplacing?.Invoke(this, EventArgs.Empty);
            Release();
            content.Show?.Invoke();
            foreach (var row in content.Rows)
            {
                Rows.Add(row);
            }

            ReadDone?.Invoke();
            IsEmpty = Rows.Count == 0;
            NoMatches = IsEmpty && NoMatchesKey() is { } key ? Context.Localizer.Get(key) : string.Empty;
            RowsReplaced?.Invoke(this, EventArgs.Empty);
            await LoadThumbnailsAsync(load);
        }
        catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
        {
            // The library closed.
        }
        catch (Exception exception) when (ImportReportViewModel.IsDatabaseFailure(exception))
        {
            if (load == generation)
            {
                ReadFailed?.Invoke(exception);
            }
        }
    }

    /// <summary>Gets the text for a filter that shows nothing of a tab that has something, or <see langword="null"/>.</summary>
    /// <returns>The text's key.</returns>
    protected virtual string? NoMatchesKey() => null;

    /// <summary>Drops the rows and their thumbnails.</summary>
    public void Clear()
    {
        generation++;
        RowsReplacing?.Invoke(this, EventArgs.Empty);
        Release();
    }

    /// <summary>
    /// Reads the rows of the page shown.
    /// </summary>
    /// <param name="library">The open library.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The rows and the rest of what the tab shows.</returns>
    protected abstract Task<ReportTabContent> ReadAsync(IOpenLibrary library, CancellationToken cancellationToken);

    /// <summary>
    /// Reads the library files of some matches.
    /// </summary>
    /// <param name="library">The open library.</param>
    /// <param name="ids">The items.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items still there, and where their files are.</returns>
    protected async Task<(IReadOnlyDictionary<Id<MediaItem>, MediaItem> Items, IReadOnlyDictionary<Id<MediaItem>, ItemLocation> Locations)> ReadItemsAsync(
        IOpenLibrary library, IReadOnlyCollection<Id<MediaItem>> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(library);

        var items = await library.Items.GetByIdsAsync(ids, cancellationToken);
        var locations = await Context.Sender.Send(new GetItemLocationsQuery([.. ids]), cancellationToken);
        return (items.ToDictionary(item => item.Id), locations.GroupBy(location => location.ItemId).ToDictionary(group => group.Key, group => group.First()));
    }

    /// <summary>
    /// Gets "Folder\sub folder" for a library file.
    /// </summary>
    /// <param name="location">Where the file is.</param>
    /// <returns>The folder's name and the folder within it.</returns>
    protected static string FolderText(ItemLocation? location)
    {
        if (location is null)
        {
            return string.Empty;
        }

        var path = location.Location.RelativePath;
        var slash = path.LastIndexOf('/');
        var folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(location.FolderName));
        folder = string.IsNullOrEmpty(folder) ? location.FolderName : folder;
        return slash < 0 ? folder : $"{folder}\\{path[..slash].Replace('/', '\\')}";
    }

    private void Release()
    {
        foreach (var row in Rows.OfType<IDisposable>())
        {
            row.Dispose();
        }

        Rows.Clear();
    }

    private async Task LoadThumbnailsAsync(int load)
    {
        if (Context.Thumbnails is not { } thumbnails)
        {
            return;
        }

        foreach (var row in Rows.OfType<ReportRowViewModel>().ToList())
        {
            if (load != generation)
            {
                return;
            }

            if (row.ItemId is not { } id)
            {
                continue;
            }

            try
            {
                if (await thumbnails.LoadAsync(id, row.FileModifiedAt, Infrastructure.Abstractions.Thumbnails.ThumbnailSize.Small, CancellationToken.None) is { } lease)
                {
                    row.Show(lease);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // The row keeps the placeholder.
            }
        }
    }
}
