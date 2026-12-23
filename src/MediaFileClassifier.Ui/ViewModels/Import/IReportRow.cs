namespace MediaFileClassifier.Ui.ViewModels.Import;

/// <summary>
/// A row of a Report page tab. Every load makes new rows, so the key tells which one was there before.
/// </summary>
public interface IReportRow
{
    /// <summary>Gets what the row is about: the same in every load.</summary>
    object RowKey { get; }
}
