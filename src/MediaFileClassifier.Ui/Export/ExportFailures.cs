namespace MediaFileClassifier.Ui.Export;

/// <summary>
/// Why an export failed, in the short list the dialog words (E07-S08 section 5).
/// </summary>
public enum ExportFailure
{
    /// <summary>
    /// The destination drive is full.
    /// </summary>
    Disk,

    /// <summary>
    /// The app can't write to the destination folder.
    /// </summary>
    Write,

    /// <summary>
    /// The destination isn't available any more.
    /// </summary>
    Gone,

    /// <summary>
    /// The library was closed during the export.
    /// </summary>
    Closed,

    /// <summary>
    /// Anything else.
    /// </summary>
    Other,
}

/// <summary>
/// Sorts the error text of a failed export into an <see cref="ExportFailure"/>. The export keeps only the writer's
/// message (in the system's language is not guaranteed), so the match is on the English texts of the usual errors.
/// </summary>
public static class ExportFailures
{
    /// <summary>
    /// Sorts an error text.
    /// </summary>
    /// <param name="message">The failure's message.</param>
    /// <returns>The reason.</returns>
    public static ExportFailure Classify(string? message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return ExportFailure.Other;
        }

        if (Has(message, "not enough space", "disk is full", "no space left", "disk full"))
        {
            return ExportFailure.Disk;
        }

        if (Has(message, "access to the path", "access is denied", "unauthorized", "read-only", "permission"))
        {
            return ExportFailure.Write;
        }

        if (Has(message, "could not find a part of the path", "device is not ready", "network path", "network name", "no longer available", "directory not found"))
        {
            return ExportFailure.Gone;
        }

        return Has(message, "library was closed", "library is closed", "disposed") ? ExportFailure.Closed : ExportFailure.Other;
    }

    /// <summary>
    /// Gets the resource key of a reason's sentence.
    /// </summary>
    /// <param name="failure">The reason.</param>
    /// <returns>The key.</returns>
    public static string Key(ExportFailure failure) => failure switch
    {
        ExportFailure.Disk => "Export_Failed_Disk",
        ExportFailure.Write => "Export_Failed_Write",
        ExportFailure.Gone => "Export_Failed_Gone",
        ExportFailure.Closed => "Export_Failed_Closed",
        _ => "Export_Failed_Other",
    };

    /// <summary>
    /// Gets whether Choose another place is offered: for the reasons a different destination can fix.
    /// </summary>
    /// <param name="failure">The reason.</param>
    /// <returns><see langword="true"/> for a full drive, an unwritable folder or a vanished destination.</returns>
    public static bool OffersAnotherPlace(ExportFailure failure) => failure is ExportFailure.Disk or ExportFailure.Write or ExportFailure.Gone;

    private static bool Has(string message, params string[] parts) =>
        parts.Any(part => message.Contains(part, StringComparison.OrdinalIgnoreCase));
}
