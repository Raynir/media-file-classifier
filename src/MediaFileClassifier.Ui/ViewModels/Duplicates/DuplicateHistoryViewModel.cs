using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Duplicates.Resolution.ResolutionHistory;
using MediaFileClassifier.UseCases.Duplicates.Resolution.UndoDuplicateResolution;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.ViewModels.Duplicates;

/// <summary>
/// The History of the Duplicates view (E12-S04-T06): the resolution log, newest first, a page at a time, with Undo for a
/// resolved group and "Mark as duplicates again" for an ignored one.
/// </summary>
public sealed partial class DuplicateHistoryViewModel : ViewModelBase
{
    private readonly ISender sender;
    private readonly Localizer localizer;
    private readonly ILogger logger;
    private int generation;

    /// <summary>
    /// Initializes a new instance of the <see cref="DuplicateHistoryViewModel"/> class.
    /// </summary>
    /// <param name="sender">Sends the query and the undo.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="logger">Logs a failed undo.</param>
    public DuplicateHistoryViewModel(ISender sender, Localizer localizer, ILogger logger)
    {
        this.sender = sender;
        this.localizer = localizer;
        this.logger = logger;
        Status = string.Empty;
    }

    /// <summary>
    /// Gets the entries loaded so far, newest first.
    /// </summary>
    public ObservableCollection<DuplicateHistoryEntryViewModel> Entries { get; } = [];

    /// <summary>
    /// Gets a value indicating whether the log has entries not loaded yet.
    /// </summary>
    [ObservableProperty]
    public partial bool HasMore { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the log is empty.
    /// </summary>
    [ObservableProperty]
    public partial bool IsEmpty { get; private set; }

    /// <summary>
    /// Gets the result of the last undo, or an empty text.
    /// </summary>
    [ObservableProperty]
    public partial string Status { get; private set; }

    /// <summary>
    /// Loads the newest page again.
    /// </summary>
    /// <returns>A task that completes when the list is loaded.</returns>
    public async Task LoadAsync()
    {
        var mine = ++generation;
        var history = await sender.Send(new GetDuplicateResolutionHistoryQuery()).ConfigureAwait(true);
        if (mine != generation)
        {
            return;
        }

        Entries.Clear();
        Add(history);
    }

    /// <summary>
    /// Forgets the loaded entries, e.g. when the library closes.
    /// </summary>
    public void Clear()
    {
        generation++;
        Entries.Clear();
        HasMore = false;
        IsEmpty = false;
        Status = string.Empty;
    }

    /// <summary>
    /// Loads the next page.
    /// </summary>
    /// <returns>A task that completes when the page is added.</returns>
    [RelayCommand]
    public async Task ShowMoreAsync()
    {
        var mine = ++generation;
        var history = await sender.Send(new GetDuplicateResolutionHistoryQuery(Entries.Count)).ConfigureAwait(true);
        if (mine == generation)
        {
            Add(history);
        }
    }

    /// <summary>
    /// Undoes an entry: brings the removed members back and reverts the merge, or marks an ignored group as duplicates
    /// again.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <returns>A task that completes when the list is reloaded.</returns>
    [RelayCommand]
    public async Task UndoAsync(DuplicateHistoryEntryViewModel? entry)
    {
        if (entry is null || entry.IsUndone)
        {
            return;
        }

        try
        {
            var result = await sender.Send(new UndoDuplicateResolutionCommand(entry.Id)).ConfigureAwait(true);
            Status = result.Status switch
            {
                UndoDuplicateResolutionStatus.Undone when entry.IsIgnored => localizer.Get("Duplicates_History_MarkedAgain"),
                UndoDuplicateResolutionStatus.Undone when result.Revert is { KeptFields.Count: > 0 } revert =>
                    localizer.Format("Duplicates_History_UndoneKept", Format.Number(revert.KeptFields.Count)),
                UndoDuplicateResolutionStatus.Undone => localizer.Get("Duplicates_History_Undone"),
                _ => localizer.Get("Duplicates_History_UndoFailed"),
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "Undoing duplicate resolution {Resolution} failed", entry.Id);
            Status = localizer.Get("Duplicates_History_UndoFailed");
        }

        await LoadAsync().ConfigureAwait(true);
    }

    private void Add(DuplicateResolutionHistory history)
    {
        foreach (var entry in history.Entries)
        {
            Entries.Add(new DuplicateHistoryEntryViewModel(entry, localizer));
        }

        HasMore = Entries.Count < history.TotalCount;
        IsEmpty = history.TotalCount == 0;
    }
}

/// <summary>
/// One entry of the History: when, which group type, the keeper, what happened to each member, and the files moved to the
/// trash.
/// </summary>
public sealed class DuplicateHistoryEntryViewModel
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DuplicateHistoryEntryViewModel"/> class.
    /// </summary>
    /// <param name="entry">The log entry.</param>
    /// <param name="localizer">UI strings.</param>
    public DuplicateHistoryEntryViewModel(DuplicateResolutionEntry entry, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(localizer);

        var resolution = entry.Resolution;
        Id = resolution.Id;
        IsIgnored = resolution.Kind == DuplicateResolutionKind.Ignored;
        IsUndone = resolution.IsUndone;
        var type = localizer.Get(resolution.GroupType == DuplicateGroupType.Exact ? "Duplicates_Type_Exact" : "Duplicates_Type_Similar");
        Title = localizer.Format(IsIgnored ? "Duplicates_History_Ignored" : "Duplicates_History_Resolved", type, Format.Number(entry.Members.Count));
        DateText = Format.DateTime(resolution.CreatedAt);
        UndoneText = resolution.UndoneAt is { } undone ? localizer.Format("Duplicates_History_UndoneAt", Format.DateTime(undone)) : string.Empty;
        UndoLabel = localizer.Get(IsIgnored ? "Duplicates_History_MarkAgain" : "Duplicates_History_Undo");
        Members = [.. entry.Members.Select(member => new DuplicateHistoryMemberLine(member.Path, Describe(member, localizer)))];
        TrashedPaths = [.. entry.Members.Where(member => member.Action == DuplicateMemberAction.Trashed).Select(member => member.Path)];
        TrashedText = localizer.Format("Duplicates_History_Trashed", Format.Number(TrashedPaths.Count));
        AccessibleName = $"{Title}, {DateText}";
    }

    /// <summary>Gets the entry's ID.</summary>
    public Id<DuplicateResolution> Id { get; }

    /// <summary>Gets a value indicating whether the group was marked as not duplicates.</summary>
    public bool IsIgnored { get; }

    /// <summary>Gets a value indicating whether the entry was undone.</summary>
    public bool IsUndone { get; }

    /// <summary>Gets a value indicating whether the entry can still be undone.</summary>
    public bool CanUndo => !IsUndone;

    /// <summary>Gets what was done, e.g. "Resolved · Exact · 3 files".</summary>
    public string Title { get; }

    /// <summary>Gets when it was done.</summary>
    public string DateText { get; }

    /// <summary>Gets when it was undone, or an empty text.</summary>
    public string UndoneText { get; }

    /// <summary>Gets the text of the undo button: Undo, or Mark as duplicates again.</summary>
    public string UndoLabel { get; }

    /// <summary>Gets every member with what happened to it, the keeper first.</summary>
    public IReadOnlyList<DuplicateHistoryMemberLine> Members { get; }

    /// <summary>Gets the paths of the files moved to the trash.</summary>
    public IReadOnlyList<string> TrashedPaths { get; }

    /// <summary>Gets a value indicating whether files were moved to the trash.</summary>
    public bool HasTrashed => TrashedPaths.Count > 0;

    /// <summary>Gets the header of the trashed paths, e.g. "2 files moved to the trash".</summary>
    public string TrashedText { get; }

    /// <summary>Gets the name screen readers announce.</summary>
    public string AccessibleName { get; }

    private static string Describe(DuplicateResolutionMember member, Localizer localizer) => member.Action switch
    {
        DuplicateMemberAction.TrashSkipped => localizer.Format(
            "Duplicates_History_Action_TrashSkipped",
            localizer.Get("Duplicates_Report_Reason_" + (member.Reason is "ReadOnly" or "NotFound" or "NotAFile" or "Cancelled" ? member.Reason : "NoTrash"))),
        DuplicateMemberAction.TrashFailed => localizer.Format("Duplicates_History_Action_TrashFailed", member.Reason ?? string.Empty),
        _ => localizer.Get("Duplicates_History_Action_" + member.Action),
    };
}

/// <summary>
/// One member of a History entry.
/// </summary>
/// <param name="Path">The path its file had then.</param>
/// <param name="Action">What happened to it.</param>
public sealed record DuplicateHistoryMemberLine(string Path, string Action);
