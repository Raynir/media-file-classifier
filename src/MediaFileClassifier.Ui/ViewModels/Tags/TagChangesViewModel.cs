using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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

    /// <summary>
    /// Initializes a new instance of the <see cref="TagChangesViewModel"/> class.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    /// <param name="monitor">Reads and starts the changes, or <see langword="null"/> where there's none.</param>
    /// <param name="clock">Says which day is today.</param>
    public TagChangesViewModel(Localizer localizer, TagOperationMonitor? monitor = null, TimeProvider? clock = null)
    {
        this.localizer = localizer;
        this.monitor = monitor;
        this.clock = clock ?? TimeProvider.System;
    }

    /// <summary>Gets the changes, newest first.</summary>
    public ObservableCollection<TagChangeRowViewModel> Rows { get; } = [];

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

        HasRows = Rows.Count > 0;
        HasNoChanges = operations is { Count: 0 };
    }

    [RelayCommand]
    private Task RetryAsync() => monitor?.RefreshAsync() ?? Task.CompletedTask;

    [RelayCommand]
    private Task ContinueAsync(TagChangeRowViewModel row) =>
        monitor?.StartAsync(new ContinueTagOperationCommand(row.Id)) ?? Task.CompletedTask;

    [RelayCommand]
    private Task UndoAsync(TagChangeRowViewModel row) => monitor?.UndoAsync(row.Operation, alwaysAsk: true) ?? Task.CompletedTask;
}
