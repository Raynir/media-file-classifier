using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Analysis.AnalyzeScope;
using MediaFileClassifier.UseCases.Settings.SetSettingValue;
using MediatR;

namespace MediaFileClassifier.Ui.ViewModels.Settings;

/// <summary>
/// "Most frames per video" of Settings › Processing (MFC-1246): a number, a "No limit" tick that keeps the number for
/// later, and notes on how long reading the frames takes.
/// </summary>
public sealed partial class MaxVideoFramesSettingViewModel : ViewModelBase
{
    /// <summary>
    /// The limit from which the note about long videos shows.
    /// </summary>
    public const int NoteFrom = 65;

    // The frames of the warning's example, a 2-hour film at one frame per 5 seconds.
    private const int FilmFrames = 1440;

    private readonly ISettingsStore store;
    private readonly ISender sender;
    private readonly Localizer localizer;
    private int lastNumber = KeyframeSettings.DefaultMaxVideoFrames;
    private bool isLoading;

    /// <summary>
    /// Initializes a new instance of the <see cref="MaxVideoFramesSettingViewModel"/> class.
    /// </summary>
    /// <param name="store">The settings.</param>
    /// <param name="sender">Saves changes.</param>
    /// <param name="localizer">UI strings.</param>
    public MaxVideoFramesSettingViewModel(ISettingsStore store, ISender sender, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(localizer);

        this.store = store;
        this.sender = sender;
        this.localizer = localizer;

        store.Changed += (_, e) =>
        {
            if (e.Setting == KeyframeSettings.MaxVideoFrames)
            {
                Load();
            }
        };
        localizer.Changed += (_, _) => OnPropertyChanged(string.Empty);
        Load();
    }

    /// <summary>
    /// Gets or sets the number in the box. A whole number from 4 to 256 is saved.
    /// </summary>
    [ObservableProperty]
    public partial decimal? Number { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether there is no limit.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLimit), nameof(Note), nameof(ShowsNote), nameof(Warning), nameof(ShowsWarning))]
    public partial bool NoLimit { get; set; }

    /// <summary>
    /// Gets why the number wasn't saved, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? Error { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the number can be changed.
    /// </summary>
    public bool HasLimit => !NoLimit;

    /// <summary>
    /// Gets a value indicating whether the note on reading time shows.
    /// </summary>
    public bool ShowsNote => !NoLimit && Stored >= NoteFrom;

    /// <summary>
    /// Gets the note on reading time of a limit of 65 frames or more.
    /// </summary>
    public string? Note => ShowsNote
        ? localizer.Format("Setting_MaxVideoFrames_Note", ReadingTime(Stored), Format.Number(Stored))
        : null;

    /// <summary>
    /// Gets a value indicating whether the warning about no limit shows.
    /// </summary>
    public bool ShowsWarning => NoLimit;

    /// <summary>
    /// Gets the warning that there is no limit.
    /// </summary>
    public string? Warning => ShowsWarning
        ? localizer.Format("Setting_MaxVideoFrames_Warning", Format.Number(FilmFrames), ReadingTime(FilmFrames))
        : null;

    private int Stored => store.Get(KeyframeSettings.MaxVideoFrames);

    private string ReadingTime(int frames)
    {
        var time = GetAnalysisEstimateQueryHandler.FrameReadTime * frames;
        return time < TimeSpan.FromMinutes(1)
            ? localizer.Format("Setting_MaxVideoFrames_Seconds", Format.Number((int)Math.Round(time.TotalSeconds / 5) * 5))
            : localizer.Format("Setting_MaxVideoFrames_Minutes", Format.Number((int)Math.Round(time.TotalMinutes)));
    }

    private void Load()
    {
        isLoading = true;
        try
        {
            var stored = Stored;
            if (stored != KeyframeSettings.NoVideoFrameLimit)
            {
                lastNumber = stored;
            }

            Number = lastNumber;
            NoLimit = stored == KeyframeSettings.NoVideoFrameLimit;
            Error = null;
            OnPropertyChanged(nameof(Note));
            OnPropertyChanged(nameof(ShowsNote));
        }
        finally
        {
            isLoading = false;
        }
    }

    partial void OnNumberChanged(decimal? value)
    {
        if (isLoading)
        {
            return;
        }

        if (value is { } number && number == decimal.Truncate(number)
            && number is >= KeyframeSettings.SmallestMaxVideoFrames and <= KeyframeSettings.LargestMaxVideoFrames)
        {
            Error = null;
            _ = SaveAsync((int)number);
        }
        else
        {
            Error = localizer.Format(
                "Setting_MaxVideoFrames_Range", KeyframeSettings.SmallestMaxVideoFrames, KeyframeSettings.LargestMaxVideoFrames);
        }
    }

    partial void OnNoLimitChanged(bool value)
    {
        if (!isLoading)
        {
            _ = SaveAsync(value ? KeyframeSettings.NoVideoFrameLimit : lastNumber);
        }
    }

    private Task SaveAsync(int value) => sender.Send(new SetSettingValueCommand(KeyframeSettings.MaxVideoFrames, value));
}
