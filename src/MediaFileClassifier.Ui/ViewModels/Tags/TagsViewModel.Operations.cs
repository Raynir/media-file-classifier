using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tags;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediaFileClassifier.UseCases.Tags.GetTagOverview;
using MediaFileClassifier.UseCases.Tags.GetTagUsage;
using MediaFileClassifier.UseCases.Tags.StartTagOperation;

namespace MediaFileClassifier.Ui.ViewModels.Tags;

/// <summary>
/// Rename, merge and delete from the Tags page (E07-S05-T01), and the bar of the running operation.
/// </summary>
public sealed partial class TagsViewModel
{
    private bool isDialogOpen;
    private bool isFollowingOperations;
    private TagName? focusAfter;
    private bool isImportStale;

    /// <summary>Raised to move the keyboard focus to <see cref="CurrentRow"/>, after an operation or a dialog.</summary>
    public event EventHandler? RowFocusRequested;

    /// <summary>Gets a value indicating whether an import runs, so tags can't be changed.</summary>
    [ObservableProperty]
    public partial bool IsImportRunning { get; private set; }

    /// <summary>Gets a value indicating whether a tag operation runs or waits.</summary>
    [ObservableProperty]
    public partial bool IsOperationRunning { get; private set; }

    /// <summary>Gets what the running operation does.</summary>
    [ObservableProperty]
    public partial string? OperationText { get; private set; }

    /// <summary>Gets how far it is, or <see langword="null"/> before it reports.</summary>
    [ObservableProperty]
    public partial string? OperationProgressText { get; private set; }

    /// <summary>Gets how many operations wait, or <see langword="null"/>.</summary>
    [ObservableProperty]
    public partial string? OperationWaitingText { get; private set; }

    /// <summary>Gets the name of the progress for screen readers.</summary>
    [ObservableProperty]
    public partial string? OperationName { get; private set; }

    /// <summary>Gets the progress from 0 to 100.</summary>
    [ObservableProperty]
    public partial double OperationPercent { get; private set; }

    /// <summary>Gets the latest read of the running imports; tests wait for it.</summary>
    internal Task ImportCheck { get; private set; } = Task.CompletedTask;

    /// <summary>Gets a value indicating whether the actions of a row, or of the ticked tags, can be used.</summary>
    /// <param name="row">The row, or <see langword="null"/> for the ticked tags.</param>
    /// <returns>Whether they can.</returns>
    public bool CanChange(TagRowViewModel? row)
    {
        if (IsImportRunning || isDialogOpen || monitor is null)
        {
            return false;
        }

        var targets = Targets(row);
        return targets.Count > 0 && !targets.Any(usage => monitor.Busy.Contains(usage.Tag));
    }

    private bool CanRename(TagRowViewModel? row) => CanChange(row) && Targets(row).Count == 1;

    private bool CanMerge() => CanChange(null) && ticked.Count > 1;

    [RelayCommand(CanExecute = nameof(CanRename))]
    private Task RenameAsync(TagRowViewModel? row) => InDialogAsync(async () =>
    {
        var tag = Targets(row)[0];
        var usage = await UsageAsync([tag.Tag]).ConfigureAwait(true);
        var dialog = new RenameTagDialogViewModel(localizer, tag.Tag, usage, Usages());
        if (await dialogs!.ShowAsync(dialog).ConfigureAwait(true))
        {
            await StartAsync(new MergeTagsCommand([tag.Tag], dialog.Target), TagName.From(dialog.Target)).ConfigureAwait(true);
        }
    });

    [RelayCommand(CanExecute = nameof(CanMerge))]
    private Task MergeAsync() => MergeDialogAsync(Targets(null));

    [RelayCommand(CanExecute = nameof(CanRename))]
    private Task MergeIntoAsync(TagRowViewModel? row) => MergeDialogAsync(Targets(row));

    [RelayCommand(CanExecute = nameof(CanChange))]
    private Task DeleteAsync(TagRowViewModel? row) => InDialogAsync(async () =>
    {
        var tags = Targets(row).Select(usage => usage.Tag).ToList();
        var next = RowAfter(tags);
        var dialog = new DeleteTagsDialogViewModel(localizer, tags, await UsageAsync(tags).ConfigureAwait(true));
        if (await dialogs!.ShowAsync(dialog).ConfigureAwait(true))
        {
            await StartAsync(new DeleteTagsCommand(tags, dialog.Block), next).ConfigureAwait(true);
        }
    });

    [RelayCommand]
    private Task StopOperationAsync() => monitor?.StopAsync() ?? Task.CompletedTask;

    private Task MergeDialogAsync(IReadOnlyList<TagUsage> merged) => InDialogAsync(async () =>
    {
        var dialog = new MergeTagsDialogViewModel(localizer, merged, Usages(), UsageAsync, exception => LogLoadFailed(logger, exception));
        if (await dialogs!.ShowAsync(dialog).ConfigureAwait(true))
        {
            await StartAsync(new MergeTagsCommand(dialog.Sources, dialog.Target), TagName.From(dialog.Target)).ConfigureAwait(true);
        }
    });

    private async Task StartAsync(MediatR.IRequest<UseCases.Tags.Operations.TagOperationResult> request, TagName? focus)
    {
        if (await monitor!.StartAsync(request).ConfigureAwait(true))
        {
            focusAfter = focus;
            ClearSelection();
            ScheduleRefresh();
        }
    }

    // One dialog at a time: a second key press while the counts are read does nothing.
    private async Task InDialogAsync(Func<Task> show)
    {
        isDialogOpen = true;
        NotifyActions();
        try
        {
            await show().ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogLoadFailed(logger, exception);
            notifications?.Warning(localizer.Get("Tags_NotStarted"));
        }
        finally
        {
            isDialogOpen = false;
            NotifyActions();
        }

        RowFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    private Task<TagUsageDetails> UsageAsync(IReadOnlyList<TagName> tags) => Task.Run(() => sender.Send(new GetTagUsageQuery(tags)));

    private IReadOnlyList<TagUsage> Usages() => [.. all.Select(row => row.Usage)];

    // The Rules tab can ask before the list is read, and must not treat a used tag as unused.
    private async Task<IReadOnlyList<TagUsage>> LoadedUsagesAsync() =>
        isLoaded ? Usages() : await Task.Run(() => sender.Send(new GetTagOverviewQuery())).ConfigureAwait(true);

    private IReadOnlyList<TagUsage> Targets(TagRowViewModel? row) =>
        row is not null ? [row.Usage] : [.. all.Where(candidate => ticked.Contains(candidate.Tag)).Select(candidate => candidate.Usage)];

    // The first row after the deleted ones, or else the last before them.
    private TagName? RowAfter(IReadOnlyList<TagName> deleted)
    {
        var shown = Rows.Select(row => row.Tag).ToList();
        var last = shown.FindLastIndex(deleted.Contains);
        var after = shown.Skip(last + 1).Concat(shown.Take(Math.Max(0, last)).Reverse()).Where(tag => !deleted.Contains(tag)).ToList();
        return after.Count > 0 ? after[0] : null;
    }

    private void NotifyActions()
    {
        RenameCommand.NotifyCanExecuteChanged();
        MergeCommand.NotifyCanExecuteChanged();
        MergeIntoCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
    }

    private void FollowOperations()
    {
        if (isFollowingOperations)
        {
            return;
        }

        isFollowingOperations = true;
        if (monitor is not null)
        {
            monitor.Changed += OnOperationsChanged;
            _ = monitor.RefreshAsync();
        }

        if (jobs is not null)
        {
            jobs.Changed += OnJobsChanged;
        }

        ImportCheck = CheckImportAsync();
        ShowOperation();
    }

    private void UnfollowOperations()
    {
        isFollowingOperations = false;
        focusAfter = null;
        if (monitor is not null)
        {
            monitor.Changed -= OnOperationsChanged;
        }

        if (jobs is not null)
        {
            jobs.Changed -= OnJobsChanged;
        }
    }

    private void OnOperationsChanged(object? sender, EventArgs e)
    {
        var wasRunning = IsOperationRunning;
        ShowOperation();
        Changes.Show();

        // A rule starts and ends with its change.
        _ = Rules.LoadAsync();
        if (wasRunning)
        {
            ScheduleRefresh();
        }
    }

    // Raised on any thread, often; the imports are read at most once at a time.
    private void OnJobsChanged(object? sender, EventArgs e) => UiDispatch.Post(() =>
    {
        isImportStale = true;
        if (ImportCheck.IsCompleted)
        {
            ImportCheck = CheckImportAsync();
        }
    });

    private async Task CheckImportAsync()
    {
        if (jobSystem?.Current is not { } scheduler)
        {
            return;
        }

        try
        {
            do
            {
                isImportStale = false;
                var unfinished = await Task.Run(() => scheduler.Library.Jobs.GetUnfinishedJobsAsync()).ConfigureAwait(true);
                IsImportRunning = unfinished.Any(job => job.Type == PackageImportJobs.Job);
                NotifyActions();
            }
            while (isImportStale);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogLoadFailed(logger, exception);
        }
    }

    private void ShowOperation()
    {
        foreach (var row in all)
        {
            row.IsBusy = monitor?.Busy.Contains(row.Tag) == true;
        }

        var operation = monitor?.Running;
        IsOperationRunning = operation is not null;
        if (operation is null)
        {
            OperationText = OperationProgressText = OperationWaitingText = OperationName = null;
            OperationPercent = 0;
            NotifyActions();
            return;
        }

        var progress = monitor!.Progress;
        var sources = TagTexts.Join(localizer, operation.Sources);
        var target = operation.Target?.Value ?? string.Empty;
        var isUndo = progress?.IsUndo == true || operation.State == Domain.Tags.TagOperationState.Undoing || operation.Waiting == Domain.Tags.TagOperationAction.Undo;
        OperationText = isUndo ? localizer.Get("Tags_Running_Undo") : operation.Kind switch
        {
            Domain.Metadata.History.MetadataOperationKind.TagRename => localizer.Format("Tags_Running_Rename", sources, target),
            Domain.Metadata.History.MetadataOperationKind.TagMerge => localizer.Format("Tags_Running_Merge", sources, target),
            _ => localizer.Format("Tags_Running_Delete", sources),
        };
        OperationPercent = progress is { Total: > 0 } ? 100.0 * progress.Done / progress.Total : 0;
        OperationProgressText = progress is null ? null : localizer.Plural("Tags_Running_Progress", progress.Total, Format.Number(progress.Done), Format.Number(progress.Total));
        OperationName = localizer.Format("Tags_Running_Name", OperationText.TrimEnd('…'), (int)OperationPercent);
        OperationWaitingText = monitor.Waiting > 0 ? localizer.Format("Tags_Running_Waiting", Format.Number(monitor.Waiting)) : null;
        NotifyActions();
    }
}
