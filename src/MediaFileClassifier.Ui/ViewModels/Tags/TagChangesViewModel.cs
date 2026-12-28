using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.UseCases.Metadata.History.Pruning;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tags;
using MediaFileClassifier.UseCases.Tags.ResumeTagOperation;

namespace MediaFileClassifier.Ui.ViewModels.Tags;

/// <summary>
/// The Changes tab of the Tags page (E07-S05 design, section 7): every change made to tags, newest first, with
/// Continue and Undo. It shows what the <see cref="TagOperationMonitor"/> read.
/// </summary>
public sealed partial class TagChangesViewModel : ViewModelBase
{
    private readonly Localizer localizer;
    private readonly TagOperationMonitor? monitor;
    private readonly TimeProvider clock;
    private readonly ISender? sender;
    private readonly ILogger logger;
    private HistoryRetention? retention;
    private int keptRequests;

    /// <summary>
    /// Initializes a new instance of the <see cref="TagChangesViewModel"/> class.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    /// <param name="monitor">Reads and starts the changes, or <see langword="null"/> where there's none.</param>
    /// <param name="clock">Says which day is today.</param>
    /// <param name="sender">Reads how long the library keeps its history, or <c>null</c>.</param>
    /// <param name="logger">Logs a read that failed.</param>
    public TagChangesViewModel(Localizer localizer, TagOperationMonitor? monitor = null, TimeProvider? clock = null, ISender? sender = null, ILogger? logger = null)
    {
        this.localizer = localizer;
        this.monitor = monitor;
        this.clock = clock ?? TimeProvider.System;
        this.sender = sender;
        this.logger = logger ?? NullLogger.Instance;
    }

    /// <summary>Gets the changes, newest first.</summary>
    public ObservableCollection<TagChangeRowViewModel> Rows { get; } = [];

    /// <summary>
    /// Gets the sentence about how long changes are kept, empty until it is read.
    /// </summary>
    [ObservableProperty]
    public partial string KeptText { get; private set; } = string.Empty;

    /// <summary>Gets a value indicating whether there are no changes.</summary>
    [ObservableProperty]
    public partial bool HasNoChanges { get; private set; }

    /// <summary>Gets a value indicating whether there are changes to list.</summary>
    [ObservableProperty]
    public partial bool HasRows { get; private set; }

    /// <summary>Gets a value indicating whether the changes couldn't be read.</summary>
    [ObservableProperty]
    public partial bool HasFailed { get; private set; }

    /// <summary>
    /// Shows what the monitor read last.
    /// </summary>
    public void Show()
    {
        var operations = monitor?.Operations;
        HasFailed = operations is null && monitor?.HasFailed == true;
        var now = clock.GetLocalNow();
        var rows = Rows.ToDictionary(row => row.Id);
        var next = 0;
        foreach (var operation in operations ?? [])
        {
            if (!rows.Remove(operation.OperationId, out var row))
            {
                row = new TagChangeRowViewModel(operation, ContinueCommand, UndoCommand);
                Rows.Insert(next, row);
            }
            else if (Rows.IndexOf(row) != next)
            {
                Rows.Move(Rows.IndexOf(row), next);
            }

            var progress = monitor!.Running?.OperationId == operation.OperationId ? monitor.Progress : null;
            row.Update(operation, progress, localizer, now);
            next++;
        }

        while (Rows.Count > next)
        {
            Rows.RemoveAt(Rows.Count - 1);
        }

        WordKept();
        HasRows = Rows.Count > 0;
        HasNoChanges = operations is { Count: 0 };
    }

    /// <summary>
    /// Reads the changes and the history setting again. Pruning and clearing the history remove entries without telling
    /// anyone (D1185), so this runs whenever the tab comes into view.
    /// </summary>
    /// <returns>A task that completes when both are read.</returns>
    public Task ReloadAsync() => Task.WhenAll(monitor?.RefreshAsync() ?? Task.CompletedTask, LoadKeptAsync());

    private async Task LoadKeptAsync()
    {
        if (sender is null)
        {
            return;
        }

        var request = ++keptRequests;
        HistorySettings? settings;
        try
        {
            settings = await sender.Send(new GetHistorySettingsQuery());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogKeptFailed(logger, ex);
            return;
        }

        if (request == keptRequests)
        {
            retention = settings?.Retention;
            WordKept();
        }
    }

    private void WordKept() => KeptText = retention is { } kept ? localizer.Get($"Tags_Changes_Kept_{kept}") : string.Empty;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't read how long the history is kept")]
    private static partial void LogKeptFailed(ILogger logger, Exception exception);

    [RelayCommand]
    private Task RetryAsync() => monitor?.RefreshAsync() ?? Task.CompletedTask;

    [RelayCommand]
    private Task ContinueAsync(TagChangeRowViewModel row) =>
        monitor?.StartAsync(new ContinueTagOperationCommand(row.Id)) ?? Task.CompletedTask;

    [RelayCommand]
    private Task UndoAsync(TagChangeRowViewModel row) => monitor?.UndoAsync(row.Operation, alwaysAsk: true) ?? Task.CompletedTask;
}
