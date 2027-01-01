namespace MediaFileClassifier.Ui.Browser;

/// <summary>
/// The result positions under a selection rectangle (E14-S11): whole rows from one to another, and in each of them the
/// same columns. It's made from the rows' and tiles' sizes, so it covers items that aren't on screen.
/// </summary>
/// <param name="Columns">The number of columns of the results' layout; 1 in the list.</param>
/// <param name="FirstRow">The first row.</param>
/// <param name="LastRow">The last row.</param>
/// <param name="FirstColumn">The first column.</param>
/// <param name="LastColumn">The last column.</param>
public readonly record struct PositionBlock(int Columns, int FirstRow, int LastRow, int FirstColumn, int LastColumn)
{
    /// <summary>
    /// Gets the block with no positions.
    /// </summary>
    public static PositionBlock Empty { get; } = new(1, 0, -1, 0, -1);

    /// <summary>
    /// Gets a value indicating whether the block has no positions.
    /// </summary>
    public bool IsEmpty => LastRow < FirstRow || LastColumn < FirstColumn;

    /// <summary>
    /// Gets the lowest position, when the block isn't empty.
    /// </summary>
    public int First => (FirstRow * Columns) + FirstColumn;

    /// <summary>
    /// Gets the highest position, when the block isn't empty.
    /// </summary>
    public int Last => (LastRow * Columns) + LastColumn;

    /// <summary>
    /// Tells whether a position is in the block.
    /// </summary>
    /// <param name="index">The result position.</param>
    /// <returns><see langword="true"/> if it is.</returns>
    public bool Contains(int index)
    {
        if (IsEmpty || index < 0)
        {
            return false;
        }

        var (row, column) = Math.DivRem(index, Columns);
        return row >= FirstRow && row <= LastRow && column >= FirstColumn && column <= LastColumn;
    }

    /// <summary>
    /// Drops the rows that have no result, e.g. below a short last row.
    /// </summary>
    /// <param name="resultCount">The number of results.</param>
    /// <returns>The block within the results.</returns>
    public PositionBlock Within(int resultCount) =>
        IsEmpty || First >= resultCount ? Empty : this with { LastRow = Math.Min(LastRow, (resultCount - 1 - FirstColumn) / Columns) };

    /// <summary>
    /// Counts the results in the block.
    /// </summary>
    /// <param name="resultCount">The number of results.</param>
    /// <returns>The count.</returns>
    public int Count(int resultCount)
    {
        var block = Within(resultCount);
        if (block.IsEmpty)
        {
            return 0;
        }

        var width = block.LastColumn - block.FirstColumn + 1;
        var inLastRow = Math.Min(width, resultCount - ((block.LastRow * block.Columns) + block.FirstColumn));
        return ((block.LastRow - block.FirstRow) * width) + inLastRow;
    }

    /// <summary>
    /// Gets the result at a corner of the block, e.g. the one nearest to where the rectangle's drag ended.
    /// </summary>
    /// <param name="bottom">Whether the corner is in the last row.</param>
    /// <param name="right">Whether the corner is in the last column.</param>
    /// <param name="resultCount">The number of results.</param>
    /// <returns>The result's position, or -1 when the block has no results.</returns>
    public int Corner(bool bottom, bool right, int resultCount)
    {
        var block = Within(resultCount);
        if (block.IsEmpty)
        {
            return -1;
        }

        var index = ((bottom ? block.LastRow : block.FirstRow) * block.Columns) + (right ? block.LastColumn : block.FirstColumn);
        return Math.Min(index, resultCount - 1);
    }
}
