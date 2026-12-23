using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Ui.Browser;

namespace MediaFileClassifier.Ui.ViewModels.Import;

/// <summary>
/// A library file as the Report page shows it: its thumbnail and facts.
/// </summary>
public abstract partial class ReportRowViewModel : ViewModelBase, IReportRow, IDisposable
{
    private ThumbnailLease? lease;
    private bool disposed;

    /// <inheritdoc />
    public abstract object RowKey { get; }

    /// <summary>Gets the library item, or <see langword="null"/> when the row has none or it is gone.</summary>
    public Id<MediaItem>? ItemId { get; init; }

    /// <summary>Gets the library item's media type.</summary>
    public MediaType MediaType { get; init; }

    /// <summary>Gets the library file's last change, which keys its thumbnail.</summary>
    public DateTimeOffset FileModifiedAt { get; init; }

    /// <summary>Gets the thumbnail, or <see langword="null"/> until it loads.</summary>
    [ObservableProperty]
    public partial Bitmap? Thumbnail { get; private set; }

    /// <summary>
    /// Shows a loaded thumbnail, which the row releases when it goes.
    /// </summary>
    /// <param name="loaded">The lease.</param>
    public void Show(ThumbnailLease loaded)
    {
        ArgumentNullException.ThrowIfNull(loaded);

        if (disposed)
        {
            loaded.Dispose();
            return;
        }

        lease = loaded;
        Thumbnail = loaded.Bitmap;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases the thumbnail.</summary>
    /// <param name="disposing">Whether called from <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (!disposing)
        {
            return;
        }

        disposed = true;
        Thumbnail = null;
        lease?.Dispose();
        lease = null;
    }
}
