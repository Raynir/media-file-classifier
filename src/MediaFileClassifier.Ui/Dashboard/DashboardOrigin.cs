namespace MediaFileClassifier.Ui.Dashboard;

/// <summary>
/// What was clicked on the dashboard, so that the focus can go back to it (MFC-870).
/// </summary>
/// <param name="ElementId">The tile, row or part.</param>
/// <param name="Row">The place of a row among those shown then, or -1: if it is gone, the next one gets the focus.</param>
/// <param name="Bar">The bar of the chart by year or month, or <see langword="null"/>.</param>
public sealed record DashboardOrigin(string ElementId, int Row = -1, (DateTime? From, DateTime? To)? Bar = null);
