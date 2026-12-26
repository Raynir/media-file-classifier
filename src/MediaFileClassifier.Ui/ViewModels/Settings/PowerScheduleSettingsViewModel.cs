using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Processing;
using MediaFileClassifier.UseCases.Settings.SetSettingValue;
using MediatR;

namespace MediaFileClassifier.Ui.ViewModels.Settings;

/// <summary>
/// The "Power and schedule" group of Settings › Processing (E05-S06): the levels on battery and while the
/// computer is in use, the schedule, and what applies now.
/// </summary>
public sealed partial class PowerScheduleSettingsViewModel : ViewModelBase, IDisposable
{
    private readonly ISettingsStore store;
    private readonly ISender sender;
    private readonly Localizer localizer;
    private readonly ProcessingLimitStatus status;
    private readonly ProcessingPause? pause;
    private readonly IPowerStatus? power;
    private readonly Action<Action> post;
    private readonly LimitText text;
    private readonly ThrottledAnnouncement announcement;
    private bool isLoading;

    /// <summary>
    /// Initializes a new instance of the <see cref="PowerScheduleSettingsViewModel"/> class.
    /// </summary>
    /// <param name="store">The settings.</param>
    /// <param name="sender">Saves changes.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="status">The processing level.</param>
    /// <param name="pause">The user's own pause, which comes first.</param>
    /// <param name="power">Whether there is a battery.</param>
    /// <param name="post">Runs an action on the UI thread.</param>
    public PowerScheduleSettingsViewModel(
        ISettingsStore store,
        ISender sender,
        Localizer localizer,
        ProcessingLimitStatus status,
        ProcessingPause? pause = null,
        IPowerStatus? power = null,
        Action<Action>? post = null)
    {
        ArgumentNullException.ThrowIfNull(status);

        this.store = store;
        this.sender = sender;
        this.localizer = localizer;
        this.status = status;
        this.pause = pause;
        this.power = power;
        this.post = post ?? (action => Dispatcher.UIThread.Post(action));
        text = new LimitText(localizer, status.Clock);
        announcement = new ThrottledAnnouncement(status.Clock, this.post, said => Announcement = said);
        BatteryOptions = Options(ThrottlingSettings.OnBattery);
        InUseOptions = Options(ThrottlingSettings.WhileInUse);
        DelayOptions = Options(ThrottlingSettings.FullSpeedAfter);

        store.Changed += OnSettingChanged;
        status.Changed += OnStatusChanged;
        localizer.Changed += OnLanguageChanged;
        if (pause is not null)
        {
            pause.Changed += OnStatusChanged;
        }

        if (power is not null)
        {
            power.Changed += OnPowerChanged;
        }

        Load();
        ShowNow();
    }

    /// <summary>
    /// Gets the levels to choose from on battery.
    /// </summary>
    public IReadOnlyList<ChoiceOptionViewModel> BatteryOptions { get; }

    /// <summary>
    /// Gets the levels to choose from while the computer is in use.
    /// </summary>
    public IReadOnlyList<ChoiceOptionViewModel> InUseOptions { get; }

    /// <summary>
    /// Gets the delays to choose from.
    /// </summary>
    public IReadOnlyList<ChoiceOptionViewModel> DelayOptions { get; }

    /// <summary>
    /// Gets a value indicating whether the computer has a battery, so its row shows.
    /// </summary>
    public bool HasBattery => power?.HasBattery == true;

    /// <summary>
    /// Gets or sets the level on battery.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BatteryHelp))]
    public partial ChoiceOptionViewModel? Battery { get; set; }

    /// <summary>
    /// Gets or sets the level while the computer is in use.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InUseHelp), nameof(ShowsInUseDetails))]
    public partial ChoiceOptionViewModel? InUse { get; set; }

    /// <summary>
    /// Gets the line under the battery choice.
    /// </summary>
    public string BatteryHelp => Help(Battery);

    /// <summary>
    /// Gets the line under the in-use choice.
    /// </summary>
    public string InUseHelp => Help(InUse);

    /// <summary>
    /// Gets a value indicating whether the choices of what counts as use show.
    /// </summary>
    public bool ShowsInUseDetails => InUse?.Value is ProcessingLevel level && level != ProcessingLevel.FullSpeed;

    /// <summary>
    /// Gets or sets a value indicating whether input counts as using the computer.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeFullScreen), nameof(FullScreenTip), nameof(WithoutText))]
    public partial bool InputCounts { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether a full-screen app counts as using the computer.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeInput), nameof(InputTip), nameof(WithoutText))]
    public partial bool FullScreenCounts { get; set; }

    /// <summary>
    /// Gets a value indicating whether the input tick can change: the last ticked one can't.
    /// </summary>
    public bool CanChangeInput => !InputCounts || FullScreenCounts;

    /// <summary>
    /// Gets a value indicating whether the full-screen tick can change.
    /// </summary>
    public bool CanChangeFullScreen => !FullScreenCounts || InputCounts;

    /// <summary>
    /// Gets why the input tick can't change.
    /// </summary>
    public string? InputTip => CanChangeInput ? null : localizer.Get("PowerSchedule_LastTick");

    /// <summary>
    /// Gets why the full-screen tick can't change.
    /// </summary>
    public string? FullScreenTip => CanChangeFullScreen ? null : localizer.Get("PowerSchedule_LastTick");

    /// <summary>
    /// Gets the words after the delay, which follow what is ticked.
    /// </summary>
    public string WithoutText => localizer.Get(
        InputCounts && FullScreenCounts ? "PowerSchedule_WithoutEither"
        : InputCounts ? "PowerSchedule_WithoutInput"
        : "PowerSchedule_AfterFullScreen");

    /// <summary>
    /// Gets or sets how long until full speed again.
    /// </summary>
    [ObservableProperty]
    public partial ChoiceOptionViewModel? Delay { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the schedule is on.
    /// </summary>
    [ObservableProperty]
    public partial bool ScheduleOn { get; set; }

    /// <summary>
    /// Gets or sets the start of the hours, as typed.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsNextDay), nameof(ScheduleNote))]
    public partial TimeOnly From { get; set; }

    /// <summary>
    /// Gets or sets the end of the hours, as typed.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsNextDay), nameof(ScheduleNote))]
    public partial TimeOnly To { get; set; }

    /// <summary>
    /// Gets a value indicating whether the hours end the next day.
    /// </summary>
    public bool ShowsNextDay => To < From;

    /// <summary>
    /// Gets the line under the hours.
    /// </summary>
    public string ScheduleNote => ShowsNextDay
        ? localizer.Format("Limit_Status_Join_Sentences", localizer.Get("PowerSchedule_NextDay"), localizer.Get("PowerSchedule_ImportsRun"))
        : localizer.Get("PowerSchedule_ImportsRun");

    /// <summary>
    /// Gets or sets the error of the two times.
    /// </summary>
    [ObservableProperty]
    public partial string? TimeError { get; set; }

    /// <summary>
    /// Gets or sets what applies now.
    /// </summary>
    [ObservableProperty]
    public partial string NowText { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets what a screen reader is told about <see cref="NowText"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? Announcement { get; set; }

    /// <inheritdoc />
    public void Dispose()
    {
        store.Changed -= OnSettingChanged;
        status.Changed -= OnStatusChanged;
        localizer.Changed -= OnLanguageChanged;
        if (pause is not null)
        {
            pause.Changed -= OnStatusChanged;
        }

        if (power is not null)
        {
            power.Changed -= OnPowerChanged;
        }

        announcement.Dispose();
    }

    partial void OnBatteryChanged(ChoiceOptionViewModel? value) => Save(ThrottlingSettings.OnBattery, value?.Value);

    partial void OnInUseChanged(ChoiceOptionViewModel? value) => Save(ThrottlingSettings.WhileInUse, value?.Value);

    partial void OnDelayChanged(ChoiceOptionViewModel? value) => Save(ThrottlingSettings.FullSpeedAfter, value?.Value);

    partial void OnInputCountsChanged(bool value) => Save(ThrottlingSettings.InputCounts, value);

    partial void OnFullScreenCountsChanged(bool value) => Save(ThrottlingSettings.FullScreenCounts, value);

    partial void OnScheduleOnChanged(bool value) => Save(ThrottlingSettings.ScheduleOn, value);

    partial void OnFromChanged(TimeOnly value) => SaveTimes();

    partial void OnToChanged(TimeOnly value) => SaveTimes();

    private IReadOnlyList<ChoiceOptionViewModel> Options(SettingDefinition setting)
    {
        var choice = (IChoiceSetting)setting;
        return [.. choice.Options.Select(option => new ChoiceOptionViewModel(option, choice.OptionLabelKey(option), localizer))];
    }

    private string Help(ChoiceOptionViewModel? option) =>
        option is null ? string.Empty : localizer.Get("PowerSchedule_Help_" + option.Value);

    private void Load(bool keepTimes = false)
    {
        isLoading = true;
        try
        {
            Battery = Find(BatteryOptions, store.Get(ThrottlingSettings.OnBattery));
            InUse = Find(InUseOptions, store.Get(ThrottlingSettings.WhileInUse));
            Delay = Find(DelayOptions, store.Get(ThrottlingSettings.FullSpeedAfter));

            // Both off is treated as both on, so neither box is left as the only choice to make.
            var input = store.Get(ThrottlingSettings.InputCounts);
            var fullScreen = store.Get(ThrottlingSettings.FullScreenCounts);
            InputCounts = input || !fullScreen;
            FullScreenCounts = fullScreen || !input;
            ScheduleOn = store.Get(ThrottlingSettings.ScheduleOn);
            if (!keepTimes)
            {
                From = store.Get(ThrottlingSettings.ScheduleFrom);
                To = store.Get(ThrottlingSettings.ScheduleTo);
                TimeError = null;
            }
        }
        finally
        {
            isLoading = false;
        }

        static ChoiceOptionViewModel? Find(IReadOnlyList<ChoiceOptionViewModel> options, object value) =>
            options.FirstOrDefault(option => Equals(option.Value, value));
    }

    private void Save(SettingDefinition setting, object? value)
    {
        if (!isLoading && value is not null && !Equals(store.GetValue(setting), value))
        {
            _ = sender.Send(new SetSettingValueCommand(setting, value));
        }
    }

    // Equal times limit nothing, so they aren't saved: the last valid ones stay in use.
    private void SaveTimes()
    {
        if (isLoading)
        {
            return;
        }

        if (From == To)
        {
            TimeError = localizer.Get("PowerSchedule_SameTimes");
            return;
        }

        TimeError = null;

        // Both are read first: saving one reloads the page from the store.
        var (from, to) = (From, To);
        Save(ThrottlingSettings.ScheduleFrom, from);
        Save(ThrottlingSettings.ScheduleTo, to);
    }

    private void ShowNow()
    {
        NowText = text.Now(status.State, pause?.IsPaused == true);
        announcement.Set(NowText);
    }

    // Times refused as equal are only on the page, so they stay when this page saved another of its settings. A
    // change the page doesn't show yet, as after Reset, reloads everything.
    private void OnSettingChanged(object? sender, SettingChangedEventArgs e)
    {
        var setting = e.Setting;
        if (setting == ThrottlingSettings.ScheduleFrom || setting == ThrottlingSettings.ScheduleTo)
        {
            post(() => Load());
            return;
        }

        object? shown =
            setting == ThrottlingSettings.OnBattery ? Battery?.Value
            : setting == ThrottlingSettings.WhileInUse ? InUse?.Value
            : setting == ThrottlingSettings.FullSpeedAfter ? Delay?.Value
            : setting == ThrottlingSettings.InputCounts ? InputCounts
            : setting == ThrottlingSettings.FullScreenCounts ? FullScreenCounts
            : setting == ThrottlingSettings.ScheduleOn ? ScheduleOn
            : null;
        if (shown is not null)
        {
            var isOwn = Equals(store.GetValue(setting), shown);
            post(() => Load(keepTimes: isOwn && TimeError is not null));
        }
    }

    private void OnStatusChanged(object? sender, EventArgs e) => ShowNow();

    private void OnPowerChanged(object? sender, EventArgs e) => post(() => OnPropertyChanged(nameof(HasBattery)));

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        foreach (var option in BatteryOptions.Concat(InUseOptions).Concat(DelayOptions))
        {
            option.RefreshTexts();
        }

        OnPropertyChanged(string.Empty);
        ShowNow();
    }
}
