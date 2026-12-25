using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Processing;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.Ui.Settings;
using MediaFileClassifier.UseCases.Analysis.AnalyzeItems;
using MediaFileClassifier.UseCases.Transcripts.GetItemTranscript;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Details;

/// <summary>
/// One line of a transcript in the Transcript tab: a start time and the text.
/// </summary>
/// <param name="Index">The segment's index in the transcript, from 0. The key MFC-155 T04 seeks and scrolls by.</param>
/// <param name="Start">Where the segment starts in the video.</param>
/// <param name="TimeText">The start as <c>m:ss</c> or <c>h:mm:ss</c>.</param>
/// <param name="Text">What is said.</param>
/// <param name="AutomationName">The row's accessible name, "0:14, We watched the sunset".</param>
public sealed record TranscriptRowViewModel(int Index, TimeSpan Start, string TimeText, string Text, string AutomationName);

/// <summary>
/// The details panel's Transcript tab (E06-S09-T06, D888–D890): a video's transcript as timed lines, or the page that
/// says why there is none (no speech, no audio, FFmpeg or the speech model missing, switched off, not yet, failed).
/// The tab seeks nowhere by itself: a chosen line raises <see cref="SegmentChosen"/>, which the panel connects to the
/// player (MFC-155 T04).
/// </summary>
public sealed partial class TranscriptTabViewModel : ViewModelBase
{
    private readonly ISender sender;
    private readonly HeldAnalysisNotifier? held;
    private readonly Localizer localizer;
    private readonly ITextClipboard? clipboard;
    private readonly SettingsWindowPresenter? settings;
    private readonly IAppPaths? paths;
    private readonly IFolderLauncher? folderLauncher;
    private readonly ILogger logger;
    private Id<MediaItem>? itemId;
    private ItemTranscriptView view = ItemTranscriptView.Empty;
    private int loads;
    private int? pendingSegment;
    private bool showing;

    /// <summary>
    /// Initializes a new instance of the <see cref="TranscriptTabViewModel"/> class.
    /// </summary>
    /// <param name="sender">Sends the transcript query and the transcribe command.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="clipboard">Takes the copied transcript, or <see langword="null"/> for no Copy button.</param>
    /// <param name="settings">Opens the settings window on the AI models page for "Open model settings" and "Turn on".</param>
    /// <param name="paths">Where FFmpeg's folder is, for "Open FFmpeg folder".</param>
    /// <param name="folderLauncher">Opens that folder.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="held">Says when the analysis will run, when a limit holds it.</param>
    public TranscriptTabViewModel(
        ISender sender,
        Localizer localizer,
        ITextClipboard? clipboard = null,
        SettingsWindowPresenter? settings = null,
        IAppPaths? paths = null,
        IFolderLauncher? folderLauncher = null,
        ILogger<TranscriptTabViewModel>? logger = null,
        HeldAnalysisNotifier? held = null)
    {
        this.held = held;
        this.sender = sender;
        this.localizer = localizer;
        this.clipboard = clipboard;
        this.settings = settings;
        this.paths = paths;
        this.folderLauncher = folderLauncher;
        this.logger = logger ?? NullLogger<TranscriptTabViewModel>.Instance;
        localizer.Changed += (_, _) => Rebuild();
    }

    /// <summary>
    /// Raised when the user chooses a line (click, Enter). MFC-155 T04 seeks the player to the line's start.
    /// </summary>
    public event EventHandler<TranscriptRowViewModel>? SegmentChosen;

    /// <summary>
    /// Gets which page the tab shows.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTranscript), nameof(HasState), nameof(IsWarning), nameof(IsFfmpegMissing), nameof(CanShowFfmpegFolder), nameof(IsNoModel), nameof(IsSwitchedOff), nameof(CanTranscribeNow), nameof(CanTurnOn))]
    public partial TranscriptTabState State { get; private set; } = TranscriptTabState.None;

    /// <summary>
    /// Gets the transcript's lines.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<TranscriptRowViewModel> Rows { get; private set; } = [];

    /// <summary>
    /// Gets or sets the chosen line. Choosing one raises <see cref="SegmentChosen"/>.
    /// </summary>
    [ObservableProperty]
    public partial TranscriptRowViewModel? SelectedRow { get; set; }

    /// <summary>
    /// Gets the language and the number of segments, "English · 14 segments".
    /// </summary>
    [ObservableProperty]
    public partial string Header { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the title of the state page.
    /// </summary>
    [ObservableProperty]
    public partial string StateTitle { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the text of the state page.
    /// </summary>
    [ObservableProperty]
    public partial string StateBody { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the Copy button's label.
    /// </summary>
    [ObservableProperty]
    public partial string CopyLabel { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the list's accessible name, "Transcript, 14 segments".
    /// </summary>
    [ObservableProperty]
    public partial string ListName { get; private set; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether the transcript's lines show.
    /// </summary>
    public bool HasTranscript => State == TranscriptTabState.Transcript;

    /// <summary>
    /// Gets a value indicating whether a state page shows instead.
    /// </summary>
    public bool HasState => State is not (TranscriptTabState.Transcript or TranscriptTabState.None);

    /// <summary>
    /// Gets a value indicating whether the state page is a warning (something is missing or failed), not just information.
    /// </summary>
    public bool IsWarning => State is TranscriptTabState.FfmpegMissing or TranscriptTabState.NoModel or TranscriptTabState.Failed;

    /// <summary>
    /// Gets a value indicating whether FFmpeg is missing, so the download link and folder button show.
    /// </summary>
    public bool IsFfmpegMissing => State == TranscriptTabState.FfmpegMissing;

    /// <summary>
    /// Gets a value indicating whether the speech model is missing.
    /// </summary>
    public bool IsNoModel => State == TranscriptTabState.NoModel;

    /// <summary>
    /// Gets a value indicating whether transcription is switched off in the profile.
    /// </summary>
    public bool IsSwitchedOff => State == TranscriptTabState.SwitchedOff;

    /// <summary>
    /// Gets a value indicating whether the video can be queued for transcription from here.
    /// </summary>
    public bool CanTranscribeNow => State is TranscriptTabState.NotYet or TranscriptTabState.SwitchedOff or TranscriptTabState.Failed;

    /// <summary>
    /// Gets a value indicating whether "Turn on" shows.
    /// </summary>
    public bool CanTurnOn => IsSwitchedOff && settings is not null;

    /// <summary>
    /// Gets a value indicating whether Copy is offered.
    /// </summary>
    public bool CanCopy => clipboard is not null;

    /// <summary>
    /// Gets a value indicating whether "Open FFmpeg folder" is offered.
    /// </summary>
    public bool CanOpenFfmpegFolder => paths is not null && folderLauncher is not null;

    /// <summary>
    /// Gets a value indicating whether the "Open FFmpeg folder" button shows.
    /// </summary>
    public bool CanShowFfmpegFolder => IsFfmpegMissing && CanOpenFfmpegFolder;

    /// <summary>
    /// Gets the label of the button that queues the video: "Transcribe now", or "Try again" after a failure.
    /// </summary>
    public string TranscribeLabel => localizer.Get(State == TranscriptTabState.Failed ? "Transcript_Retry" : "Transcript_TranscribeNow");

    /// <summary>
    /// Shows a video's transcript, or clears the tab.
    /// </summary>
    /// <param name="id">The video, or <see langword="null"/> for none (no item, or not a video).</param>
    /// <returns>A task that completes when the tab shows the video's state.</returns>
    public async Task LoadAsync(Id<MediaItem>? id)
    {
        var load = ++loads;
        if (itemId != id && Rows.Count > 0)
        {
            // Another video: its lines must not show, nor be selected, while its transcript loads.
            Rows = [];
            SelectedRow = null;
        }

        itemId = id;
        if (id is null)
        {
            view = ItemTranscriptView.Empty;
            Rebuild();
            return;
        }

        try
        {
            var loaded = await sender.Send(new GetItemTranscriptQuery(id.Value));
            if (load != loads)
            {
                return;
            }

            view = loaded;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The tab shows nothing rather than a wrong state; the log has the reason.
            LogLoadFailed(ex);
            if (load != loads)
            {
                return;
            }

            view = ItemTranscriptView.Empty;
        }

        Rebuild();
    }

    /// <summary>
    /// Gets or sets the terms the search matched, which the lines highlight (E09-S06, MFC-1182); empty while browsing.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> Terms { get; set; } = [];

    /// <summary>
    /// Selects a line without raising <see cref="SegmentChosen"/>: where a search matched (E09-S06-T04). Kept until the
    /// transcript has loaded, and replaced by the next call.
    /// </summary>
    /// <param name="segmentIndex">The segment's place in the transcript, or <see langword="null"/> for none.</param>
    public void ShowSegment(int? segmentIndex)
    {
        pendingSegment = segmentIndex;
        ApplyPendingSegment();
    }

    private void ApplyPendingSegment()
    {
        var row = pendingSegment is { } index ? Rows.FirstOrDefault(candidate => candidate.Index == index) : null;
        if (row is null && pendingSegment is not null && Rows.Count == 0)
        {
            // Still loading: Rebuild tries again.
            return;
        }

        showing = true;
        try
        {
            SelectedRow = row;
        }
        finally
        {
            showing = false;
        }
    }

    partial void OnSelectedRowChanged(TranscriptRowViewModel? value)
    {
        if (!showing)
        {
            // The user's own choice replaces where the search matched.
            pendingSegment = null;
        }

        if (value is not null && !showing)
        {
            SegmentChosen?.Invoke(this, value);
        }
    }

    [RelayCommand(CanExecute = nameof(CanCopy))]
    private async Task CopyAsync()
    {
        if (clipboard is null || view.Transcript is not { Segments.Count: > 0 } transcript)
        {
            return;
        }

        // One "[0:06] text" line per segment.
        await clipboard.SetTextAsync(string.Join(Environment.NewLine, transcript.Segments.Select(segment => $"[{Format.Duration(segment.Start)}] {segment.Text}")));
        CopyLabel = localizer.Get("Transcript_Copied");
    }

    [RelayCommand]
    private async Task TranscribeNowAsync()
    {
        if (itemId is not { } id)
        {
            return;
        }

        try
        {
            // The video's own analyzer only, at once for the user who waits (E09-S03-T03's priority).
            var jobId = await sender.Send(new AnalyzeItemsCommand([id], [AnalyzerKeys.Transcript], Priority: JobPriority.UserAction));
            if (jobId is { } queued)
            {
                held?.Queued(queued, 1);
            }

            await LoadAsync(id);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogTranscribeFailed(ex);
        }
    }

    [RelayCommand]
    private void OpenSettings() => settings?.Show(SettingCategories.AiModels);

    [RelayCommand]
    private Task OpenFfmpegFolderAsync() => folderLauncher?.OpenFolderAsync(paths?.FfmpegDirectory ?? string.Empty) ?? Task.CompletedTask;

    private void Rebuild()
    {
        State = view.State;
        CopyLabel = localizer.Get("Transcript_Copy");
        var transcript = view.State == TranscriptTabState.Transcript ? view.Transcript : null;
        Rows =
        [
            .. (transcript?.Segments ?? []).Select(segment =>
            {
                var time = Format.Duration(segment.Start);
                return new TranscriptRowViewModel(segment.SegmentIndex, segment.Start, time, segment.Text, localizer.Format("Transcript_Row_Name", time, segment.Text));
            }),
        ];
        SelectedRow = null;
        ApplyPendingSegment();
        Header = transcript is null ? string.Empty : localizer.Format(
            Rows.Count == 1 ? "Transcript_Language_One" : "Transcript_Language_Other",
            LanguageName(transcript.Transcript.Language),
            Format.Number(Rows.Count));
        ListName = transcript is null ? string.Empty : localizer.Format("Transcript_List_Name", Format.Number(Rows.Count));
        (StateTitle, StateBody) = view.State switch
        {
            TranscriptTabState.NoSpeech => (localizer.Get("Transcript_NoSpeech_Title"), localizer.Get("Transcript_NoSpeech_Body")),
            TranscriptTabState.NoAudio => (localizer.Get("Transcript_NoAudio_Title"), localizer.Get("Transcript_NoAudio_Body")),
            TranscriptTabState.FfmpegMissing => (localizer.Get("Transcript_Ffmpeg_Title"), localizer.Get("Transcript_Ffmpeg_Body") + " " + localizer.Get("Transcript_Ffmpeg_Then")),
            TranscriptTabState.NoModel => (localizer.Get("Transcript_NoModel_Title"), localizer.Get("Transcript_NoModel_Body")),
            TranscriptTabState.SwitchedOff => (localizer.Get("Transcript_Off"), string.Empty),
            TranscriptTabState.NotYet => (localizer.Get("Transcript_NotYet"), string.Empty),
            TranscriptTabState.Failed => (localizer.Get("Transcript_Failed"), string.Empty),
            _ => (string.Empty, string.Empty),
        };
        OnPropertyChanged(nameof(TranscribeLabel));
    }

    private string LanguageName(string? code) => code switch
    {
        "en" => localizer.Get("Profile_LanguageEnglish"),
        "ru" => localizer.Get("Profile_LanguageRussian"),
        { Length: > 0 } other => localizer.Format("Transcript_Language_Detected", other),
        _ => localizer.Get("Transcript_Language_Unknown"),
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't load the transcript of the shown video")]
    private partial void LogLoadFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't queue the transcription of the shown video")]
    private partial void LogTranscribeFailed(Exception exception);
}
