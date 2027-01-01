using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Common.Notifications;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.ViewModels.Browser;

/// <summary>
/// Selecting by dragging a rectangle from empty space (E14-S11). Points are in the results' content, scrolling included.
/// Which items the rectangle touches comes from the sizes of rows and tiles, so it covers items that left the screen.
/// While it's drawn the touched tiles are only highlighted; the selection changes once, on release.
/// </summary>
public sealed partial class ThumbnailGridViewModel
{
    private readonly INotificationService? notifications;
    private readonly Localizer? localizer;
    private RubberBand? band;

    // What is highlighted instead of the selection: while the rectangle is drawn, and until its release is applied.
    private Highlight? highlight;

    /// <summary>
    /// Gets a value indicating whether a selection rectangle is being drawn, e.g. so hover previews don't start.
    /// </summary>
    [ObservableProperty]
    public partial bool IsRubberBandSelecting { get; private set; }

    /// <summary>
    /// Gets the text a screen reader is told once a rectangle selected its items, or an empty string.
    /// </summary>
    [ObservableProperty]
    public partial string Announcement { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the clock of the grid's delays, so the view's auto-scroll runs on it too.
    /// </summary>
    internal TimeProvider Clock { get; }

    /// <summary>
    /// Starts a selection rectangle.
    /// </summary>
    /// <param name="start">Where the pointer was pressed.</param>
    /// <param name="add">Whether Ctrl or Shift was down, so the items are added to the selection.</param>
    public void BeginRubberBand(Point start, bool add)
    {
        band = new RubberBand(start, start, add, source.ResultsKey);
        highlight = new Highlight(PositionBlock.Empty, add);
        Announcement = string.Empty;
        IsRubberBandSelecting = true;
        UpdateRubberBandBlock();
    }

    /// <summary>
    /// Moves the rectangle's other corner.
    /// </summary>
    /// <param name="end">Where the pointer is now.</param>
    public void UpdateRubberBand(Point end)
    {
        if (band is { } current)
        {
            band = current with { End = end };
            UpdateRubberBandBlock();
        }
    }

    /// <summary>
    /// Ends the rectangle and selects what it touches. Unsaved edits are asked about first, once.
    /// </summary>
    /// <returns>A task that completes when the selection changed.</returns>
    public async Task CompleteRubberBandAsync()
    {
        CancelRubberBandIfResultsAreNew();
        if (band is not { } done || highlight is not { } shown)
        {
            return;
        }

        var block = shown.Block;
        var right = done.End.X >= done.Start.X;
        var bottom = done.End.Y >= done.Start.Y;
        var focus = block.Corner(bottom, right, Count);
        var anchor = block.Corner(!bottom, !right, Count);
        band = null;
        IsRubberBandSelecting = false;
        selection.PendingCount = null;
        try
        {
            if (await selection.SelectBlockAsync(block, done.Add, focus, anchor) && selection.Count > 0 && localizer is not null)
            {
                Announcement = localizer.Format(
                    selection.Count == 1 ? "StatusBar_Selected_One" : "StatusBar_Selected_Other", Format.Number(selection.Count));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRubberBandFailed(logger, ex);
            if (localizer is not null)
            {
                notifications?.Error(localizer.Get("Browser_SelectFailed"));
            }
        }
        finally
        {
            // Unless another rectangle has started meanwhile.
            if (ReferenceEquals(highlight, shown))
            {
                highlight = null;
                UpdateTileStates();
            }
        }
    }

    /// <summary>
    /// Drops the rectangle and leaves the selection as it was. It does nothing when none is drawn.
    /// </summary>
    public void CancelRubberBand()
    {
        if (band is null)
        {
            return;
        }

        band = null;
        highlight = null;
        IsRubberBandSelecting = false;
        selection.PendingCount = null;
        UpdateTileStates();
    }

    /// <summary>
    /// Finds the positions a rectangle touches: any part of a tile, its text strip included, or a list row's height
    /// between its first and last column.
    /// </summary>
    /// <param name="area">The rectangle in the results' content.</param>
    /// <returns>The positions.</returns>
    internal PositionBlock BlockTouching(Rect area)
    {
        if (Count == 0)
        {
            return PositionBlock.Empty;
        }

        var (firstRow, lastRow) = Touched(area.Top, area.Bottom, RowHeight, IsListView ? ListRowHeight : ImageHeight + InfoStripHeight, RowCount());
        var (firstColumn, lastColumn) = IsListView
            ? Touched(area.Left, area.Right, ListColumns.TotalWidth, ListColumns.TotalWidth, 1)
            : Touched(area.Left, area.Right, TileSize + Gap, TileSize, Columns);
        return new PositionBlock(Columns, firstRow, lastRow, firstColumn, lastColumn).Within(Count);
    }

    // The first and last of "count" cells, "step" apart and "size" long, that overlap the span from "from" to "to".
    private static (int First, int Last) Touched(double from, double to, double step, double size, int count)
    {
        var first = Math.Max(0, (int)Math.Floor((from - size) / step) + 1);
        var last = Math.Min(count - 1, (int)Math.Ceiling(to / step) - 1);
        return (first, last);
    }

    private void UpdateRubberBandBlock()
    {
        if (band is not { } current)
        {
            return;
        }

        var area = new Rect(current.Start, current.End).Normalize();
        var block = BlockTouching(area);
        if (highlight?.Block != block)
        {
            highlight = new Highlight(block, current.Add);
            UpdateTileStates();
        }

        selection.PendingCount = block.Count(Count);
    }

    // New results (another search, filter, sort, scope or library) aren't what the rectangle was drawn over.
    private void CancelRubberBandIfResultsAreNew()
    {
        if (band is { } current && !Equals(current.ResultsKey, source.ResultsKey))
        {
            CancelRubberBand();
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't read the items under a selection rectangle")]
    private static partial void LogRubberBandFailed(ILogger logger, Exception exception);

    private sealed record RubberBand(Point Start, Point End, bool Add, object ResultsKey);

    private sealed record Highlight(PositionBlock Block, bool Add);
}
