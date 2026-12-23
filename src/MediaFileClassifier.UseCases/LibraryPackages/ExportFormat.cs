namespace MediaFileClassifier.UseCases.LibraryPackages;

/// <summary>
/// What an export writes (E07-S08, D927): the library package, or a flat per-item file for other tools.
/// </summary>
public enum ExportFormat
{
    /// <summary>
    /// A library package (<c>.mfcpkg</c>), the only format the import reads.
    /// </summary>
    Package,

    /// <summary>
    /// A spreadsheet file (<c>.csv</c>): one row per item, UTF-8 with a byte order mark.
    /// </summary>
    Csv,

    /// <summary>
    /// A JSON file (<c>.json</c>): an array with one object per item.
    /// </summary>
    Json,
}
