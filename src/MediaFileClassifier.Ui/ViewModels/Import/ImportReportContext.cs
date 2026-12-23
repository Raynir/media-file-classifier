using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Ui.Analysis;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Import;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Platform;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.ViewModels.Import;

/// <summary>
/// What the Report page and its tabs need from the app.
/// </summary>
/// <param name="Session">Holds the open library.</param>
/// <param name="Sender">Sends the queries and commands.</param>
/// <param name="Localizer">UI strings.</param>
/// <param name="Library">The library view behind the page.</param>
/// <param name="Thumbnails">Loads thumbnails, or <see langword="null"/> where there are none.</param>
/// <param name="Dialogs">Asks before a bulk action.</param>
/// <param name="Files">Picks where the unmatched list is saved.</param>
/// <param name="Clipboard">Takes the copied unmatched list.</param>
/// <param name="Clock">Tells whether Undo has expired.</param>
/// <param name="Log">Logs a change that the library refused.</param>
public sealed record ImportReportContext(
    ILibrarySession Session,
    ISender Sender,
    Localizer Localizer,
    IImportReportLibrary Library,
    ThumbnailLoader? Thumbnails = null,
    IAnalysisDialogs? Dialogs = null,
    IFileDialogs? Files = null,
    ITextClipboard? Clipboard = null,
    TimeProvider? Clock = null,
    ILogger<ImportReportViewModel>? Log = null);
