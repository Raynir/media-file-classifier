using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Metadata.History.Pruning;
using MediatR;

namespace MediaFileClassifier.Ui.ViewModels.Settings;

/// <summary>A period in the "Keep edit history for" box.</summary>
/// <param name="Value">The period.</param>
/// <param name="Label">Its text.</param>
public sealed record HistoryRetentionOption(HistoryRetention Value, string Label);

/// <summary>
/// Settings › Library › Edit history (E07-S07, design section 5): how long the open library keeps its history, the
/// space it takes, and clearing it. A question asked in place comes before entries are deleted.
/// </summary>
public sealed partial class LibraryHistorySectionViewModel : LibrarySectionViewModel
{
    // Shortest first; the enum lists the default first.
    private static readonly HistoryRetention[] Periods =
    [
        HistoryRetention.ThirtyDays,
        HistoryRetention.NinetyDays,
        HistoryRetention.OneYear,
        HistoryRetention.TwoYears,
        HistoryRetention.Forever,
    ];

    private readonly ISender? sender;
    private readonly Localizer localizer;
    private readonly TimeProvider clock;
    private readonly Action? historyRemoved;
    private HistoryRetention stored = HistoryRetention.OneYear;
    private long? size;
    private int entries;
    private HistoryRetention? asked;
    private bool askingClear;
    private bool showing;
    private int generation;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryHistorySectionViewModel"/> class.
    /// </summary>
    /// <param name="session">The open library.</param>
    /// <param name="sender">Reads and changes the history.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="historyRemoved">Reloads what shows history, since deleting it sends no notification.</param>
    /// <param name="clock">Tells which of two periods is shorter.</param>
    /// <param name="post">Runs an action on the UI thread.</param>
    public LibraryHistorySectionViewModel(
        ILibrarySession session,
        ISender? sender = null,
        Localizer? localizer = null,
        Action? historyRemoved = null,
        TimeProvider? clock = null,
        Action<Action>? post = null)
        : base(session, post)
    {
        this.sender = sender;
        this.localizer = localizer ?? Localizer.Current;
        this.historyRemoved = historyRemoved;
        this.clock = clock ?? TimeProvider.System;
        Options = CreateOptions();
        this.localizer.Changed += (_, _) => RefreshTexts();
    }

    /// <summary>Gets the periods to choose from.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<HistoryRetentionOption> Options { get; private set; }

    /// <summary>Gets or sets the chosen period.</summary>
    [ObservableProperty]
    public partial HistoryRetentionOption? SelectedOption { get; set; }

    /// <summary>Gets the space the history takes, e.g. "Uses 84 MB", or nothing until it is read.</summary>
    [ObservableProperty]
    public partial string SizeText { get; private set; } = string.Empty;

    /// <summary>Gets the question's first line, or nothing while nothing is asked.</summary>
    [ObservableProperty]
    public partial string Question { get; private set; } = string.Empty;

    /// <summary>Gets how much the question would delete.</summary>
    [ObservableProperty]
    public partial string QuestionDetail { get; private set; } = string.Empty;

    /// <summary>Gets a value indicating whether a question is asked.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AskClearCommand))]
    public partial bool IsAsking { get; private set; }

    /// <summary>Gets a value indicating whether history is being deleted (DNEW-583).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChoose))]
    [NotifyCanExecuteChangedFor(nameof(AskClearCommand))]
    public partial bool IsDeleting { get; private set; }

    /// <summary>Gets what went wrong, or nothing.</summary>
    [ObservableProperty]
    public partial string Status { get; private set; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether the view should scroll to the section and focus the period box, because the
    /// History tab's "Change…" opened the settings.
    /// </summary>
    [ObservableProperty]
    public partial bool IsRevealWanted { get; set; }

    /// <summary>Gets a value indicating whether the period can be changed.</summary>
    public bool CanChoose => HasLibrary && !IsDeleting;

    /// <summary>Gets the latest change or count, for tests.</summary>
    internal Task Working { get; private set; } = Task.CompletedTask;

    private bool CanClear => HasLibrary && !IsDeleting && !IsAsking && entries > 0;

    /// <inheritdoc />
    protected override async Task LoadAsync()
    {
        if (sender is null || IsDeleting)
        {
            return;
        }

        var request = generation;
        var settings = await sender.Send(new GetHistorySettingsQuery()).ConfigureAwait(true);
        if (request != generation || settings is null)
        {
            return;
        }

        stored = settings.Retention;
        if (asked is null)
        {
            Show(stored);
        }

        await LoadSizeAsync().ConfigureAwait(true);
    }

    /// <inheritdoc />
    protected override void OnHidden() => CloseQuestion();

    /// <inheritdoc />
    protected override void OnLibraryChanged()
    {
        generation++;
        IsDeleting = false;
        Status = string.Empty;
        size = null;
        entries = 0;
        SizeText = string.Empty;
        CloseQuestion();
        OnPropertyChanged(nameof(CanChoose));
        AskClearCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedOptionChanged(HistoryRetentionOption? value)
    {
        if (!showing && value is not null)
        {
            Working = ChooseAsync(value.Value);
        }
    }

    private async Task ChooseAsync(HistoryRetention retention)
    {
        if (sender is null || IsDeleting)
        {
            return;
        }

        var request = ++generation;
        Status = string.Empty;
        asked = null;
        askingClear = false;
        IsAsking = false;
        if (retention == stored)
        {
            return;
        }

        try
        {
            // Only a shorter period deletes entries now, so only that one asks.
            var count = IsShorter(retention, stored)
                ? await sender.Send(new CountPrunableHistoryQuery(retention)).ConfigureAwait(true)
                : 0;
            if (request != generation)
            {
                return;
            }

            if (count == 0)
            {
                await ApplyAsync(new SetHistoryRetentionCommand(retention), deletes: false).ConfigureAwait(true);
                return;
            }

            asked = retention;
            Ask(count);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The library closed meanwhile, or its database can't be read.
            Fail();
        }
    }

    [RelayCommand(CanExecute = nameof(CanClear))]
    private async Task AskClearAsync()
    {
        if (sender is null)
        {
            return;
        }

        var request = ++generation;
        Status = string.Empty;
        CloseQuestion();
        try
        {
            var count = await sender.Send(new CountPrunableHistoryQuery(null)).ConfigureAwait(true);
            if (request != generation)
            {
                return;
            }

            entries = count;
            AskClearCommand.NotifyCanExecuteChanged();
            if (count > 0)
            {
                askingClear = true;
                Ask(count);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Fail();
        }
    }

    [RelayCommand]
    private void ConfirmDelete()
    {
        var retention = asked;
        if (retention is null && !askingClear)
        {
            return;
        }

        asked = null;
        askingClear = false;
        IsAsking = false;
        Working = ApplyAsync(retention is { } period ? new SetHistoryRetentionCommand(period) : new ClearHistoryCommand(), deletes: true);
    }

    [RelayCommand]
    private void CancelDelete()
    {
        generation++;
        CloseQuestion();
    }

    private async Task ApplyAsync(IRequest command, bool deletes)
    {
        if (sender is null)
        {
            return;
        }

        var request = generation;
        IsDeleting = deletes;
        try
        {
            await sender.Send(command).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (request == generation)
            {
                IsDeleting = false;
                Fail();
            }

            return;
        }

        if (request != generation)
        {
            return;
        }

        IsDeleting = false;
        if (command is SetHistoryRetentionCommand set)
        {
            stored = set.Retention;
            if (asked is null)
            {
                // The page may have been left and shown again meanwhile, with the old period.
                Show(stored);
            }
        }

        historyRemoved?.Invoke();
        try
        {
            await LoadSizeAsync().ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The next time the section is shown reads it.
        }
    }

    private async Task LoadSizeAsync()
    {
        if (sender is null)
        {
            return;
        }

        var request = generation;
        var bytes = await sender.Send(new GetHistorySizeQuery()).ConfigureAwait(true);
        var count = await sender.Send(new CountPrunableHistoryQuery(null)).ConfigureAwait(true);
        if (request != generation)
        {
            return;
        }

        size = bytes;
        entries = count;
        WordSize();
        AskClearCommand.NotifyCanExecuteChanged();
    }

    // Deleting that failed leaves the period box on what the library still keeps.
    private void Fail()
    {
        Status = localizer.Get("History_Settings_Failed");
        CloseQuestion();
    }

    private bool IsShorter(HistoryRetention retention, HistoryRetention than)
    {
        var now = clock.GetUtcNow();
        return retention.CutoffAt(now) is { } cutoff && (than.CutoffAt(now) is not { } old || cutoff > old);
    }

    private void Ask(int count)
    {
        Question = asked is { } retention
            ? localizer.Format("History_Settings_AskPeriod", HistoryTexts.Retention(localizer, retention))
            : localizer.Get("History_Settings_AskClear");
        QuestionDetail = count == 1
            ? localizer.Get("History_Settings_AskDetailOne")
            : localizer.Format("History_Settings_AskDetail", count);
        IsAsking = true;
    }

    private void CloseQuestion()
    {
        asked = null;
        askingClear = false;
        IsAsking = false;
        Question = string.Empty;
        QuestionDetail = string.Empty;
        Show(stored);
    }

    private void Show(HistoryRetention retention)
    {
        showing = true;
        try
        {
            SelectedOption = Options.FirstOrDefault(option => option.Value == retention);
        }
        finally
        {
            showing = false;
        }
    }

    private void WordSize() =>
        SizeText = size is { } bytes ? localizer.Format("History_Settings_Uses", Localization.Format.FileSize(bytes)) : string.Empty;

    private IReadOnlyList<HistoryRetentionOption> CreateOptions() =>
        [.. Periods.Select(value => new HistoryRetentionOption(value, HistoryTexts.Retention(localizer, value)))];

    private void RefreshTexts()
    {
        var chosen = SelectedOption?.Value;
        showing = true;
        try
        {
            Options = CreateOptions();
            SelectedOption = Options.FirstOrDefault(option => option.Value == chosen);
        }
        finally
        {
            showing = false;
        }

        WordSize();
        if (IsAsking)
        {
            CloseQuestion();
        }
    }
}
