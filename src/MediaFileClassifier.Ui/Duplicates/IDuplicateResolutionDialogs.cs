using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Duplicates;

namespace MediaFileClassifier.Ui.Duplicates;

/// <summary>
/// Shows the dialogs of the duplicate resolution actions (E12-S04).
/// </summary>
public interface IDuplicateResolutionDialogs
{
    /// <summary>
    /// Shows the resolve dialog of one group.
    /// </summary>
    /// <param name="dialog">The dialog; its keeper and options hold the user's choice afterwards.</param>
    /// <returns>What the user chose.</returns>
    Task<ResolveGroupAnswer> ResolveAsync(ResolveGroupDialogViewModel dialog);

    /// <summary>
    /// Shows the "Resolve all exact groups" dialog.
    /// </summary>
    /// <param name="dialog">The dialog; its options hold the user's choice afterwards.</param>
    /// <returns>Whether the user chose to resolve.</returns>
    Task<bool> ResolveAllAsync(BulkResolveDialogViewModel dialog);

    /// <summary>
    /// Shows the report of the files that were handed to the trash.
    /// </summary>
    /// <param name="report">The report.</param>
    /// <returns>A task that completes when the user closes it.</returns>
    Task ShowReportAsync(TrashReportViewModel report);
}

/// <summary>
/// Shows the dialogs in modal windows over the main window.
/// </summary>
/// <param name="localizer">UI strings.</param>
public sealed class DuplicateResolutionDialogs(Localizer localizer) : IDuplicateResolutionDialogs
{
    /// <inheritdoc />
    public Task<ResolveGroupAnswer> ResolveAsync(ResolveGroupDialogViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            return Task.FromResult(ResolveGroupAnswer.Cancel);
        }

        var window = new Window
        {
            Title = localizer["Duplicates_Resolve_Title"],
            Content = dialog,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        dialog.Answered += (_, answer) => window.Close(answer);
        return window.ShowDialog<ResolveGroupAnswer>(owner);
    }

    /// <inheritdoc />
    public Task<bool> ResolveAllAsync(BulkResolveDialogViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);

        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            return Task.FromResult(false);
        }

        var window = new Window
        {
            Title = localizer["Duplicates_Bulk_Title"],
            Content = dialog,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        dialog.Answered += (_, resolve) => window.Close(resolve);
        return window.ShowDialog<bool>(owner);
    }

    /// <inheritdoc />
    public Task ShowReportAsync(TrashReportViewModel report)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            return Task.CompletedTask;
        }

        var window = new Window
        {
            Title = localizer["Duplicates_Report_Title"],
            Content = report,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        report.Closed += (_, _) => window.Close();
        return window.ShowDialog(owner);
    }
}
