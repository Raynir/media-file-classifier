using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Ui.Analysis;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Analysis.AnalyzeScope;
using MediaFileClassifier.UseCases.Analysis.Keyframes;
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
    private readonly AnalysisRunner? runner;
    private IReadOnlyList<Id<MediaItem>> moreFrames = [];
    private int generation;
    private int lastNumber = KeyframeSettings.DefaultMaxVideoFrames;
    private bool isLoading;

    /// <summary>
    /// Initializes a new instance of the <see cref="MaxVideoFramesSettingViewModel"/> class.
    /// </summary>
    /// <param name="store">The settings.</param>
    /// <param name="sender">Saves changes.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="runner">Starts the analysis of the videos that may get more frames.</param>
    /// <param name="history">Remembers the number chosen before "No limit".</param>
    public MaxVideoFramesSettingViewModel(ISettingsStore store, ISender sender, Localizer localizer, AnalysisRunner? runner = null, VideoFrameLimitHistory? history = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(localizer);

        this.store = store;
        this.sender = sender;
        this.localizer = localizer;
        this.runner = runner;
        lastNumber = history?.LastNumber ?? lastNumber;

        store.Changed += (_, e) =>
        {
            if (e.Setting == KeyframeSettings.MaxVideoFrames)
            {
                Load();
                _ = RefreshMoreFramesAsync();
            }
        };

        // Libraries open and close on background threads.
        store.AvailabilityChanged += (_, _) => Dispatcher.UIThread.Post(() => _ = RefreshMoreFramesAsync());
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

    /// <summary>
    /// Gets a value indicating whether analyzed videos may get more frames.
    /// </summary>
    public bool ShowsMoreFrames => moreFrames.Count > 0;

    /// <summary>
    /// Gets how many analyzed videos may get more frames.
    /// </summary>
    public string? MoreFramesText => ShowsMoreFrames
        ? localizer.Format(moreFrames.Count == 1 ? "Setting_MaxVideoFrames_MoreOne" : "Setting_MaxVideoFrames_More", Format.Number(moreFrames.Count))
        : null;

    /// <summary>
    /// Gets the name of the button that analyzes them again.
    /// </summary>
    public string AnalyzeAgainName => localizer.Format("Setting_MaxVideoFrames_AnalyzeName", Format.Number(moreFrames.Count));

    private int Stored => store.Get(KeyframeSettings.MaxVideoFrames);

    private string ReadingTime(int frames)
    {
        var time = GetAnalysisEstimateQueryHandler.FrameReadTime * frames;
        return time < TimeSpan.FromMinutes(1)
            ? localizer.Format("Setting_MaxVideoFrames_Seconds", Format.Number((int)Math.Round(time.TotalSeconds / 5) * 5))
            : localizer.Format("Setting_MaxVideoFrames_Minutes", Format.Number((int)Math.Round(time.TotalMinutes)));
    }

    /// <summary>
    /// Counts the videos again.
    /// </summary>
    /// <returns>A task that completes when the count is shown.</returns>
    public async Task RefreshMoreFramesAsync()
    {
        var current = ++generation;
        IReadOnlyList<Id<MediaItem>> found = [];
        try
        {
            found = await sender.Send(new GetVideosWithMoreFramesQuery()) ?? [];
        }
        catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException)
        {
            // The library closed meanwhile.
        }

        if (current == generation)
        {
            Show(found);
        }
    }

    // Redoes what uses every frame, except descriptions (D1387).
    [RelayCommand]
    private async Task AnalyzeAgainAsync()
    {
        if (runner is null || moreFrames.Count == 0)
        {
            return;
        }

        var result = await runner.StartAsync(
            AnalysisScope.Items(moreFrames), [AnalyzerKeys.Embedding, AnalyzerKeys.Ocr], askAlways: true);
        if (result is not null)
        {
            generation++;
            Show([]);
        }
    }

    private void Show(IReadOnlyList<Id<MediaItem>> found)
    {
        moreFrames = found;
        OnPropertyChanged(nameof(ShowsMoreFrames));
        OnPropertyChanged(nameof(MoreFramesText));
        OnPropertyChanged(nameof(AnalyzeAgainName));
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
