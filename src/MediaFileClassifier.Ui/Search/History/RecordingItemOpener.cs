using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.UseCases.Search.History;

namespace MediaFileClassifier.Ui.Search.History;

/// <summary>
/// Opens items with another opener and tells the search history (E09-S08-T01) when one opened: opening a result counts
/// the search as run.
/// </summary>
/// <param name="inner">Opens the item.</param>
/// <param name="recorder">Records the search.</param>
public sealed class RecordingItemOpener(IItemOpener inner, SearchHistoryRecorder recorder) : IItemOpener
{
    /// <inheritdoc />
    public async Task<bool> OpenAsync(Id<MediaItem> itemId)
    {
        var opened = await inner.OpenAsync(itemId).ConfigureAwait(true);
        if (opened)
        {
            recorder.NoteItemOpened();
        }

        return opened;
    }
}
