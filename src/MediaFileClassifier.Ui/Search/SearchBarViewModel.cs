using System.Diagnostics;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.Analysis;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.SavedSearches;
using MediaFileClassifier.Ui.Search.Popup;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.ViewModels.Collections;
using MediaFileClassifier.UseCases.Search.FindSimilar;
using MediaFileClassifier.UseCases.Search.LoadReferenceImage;
using MediaFileClassifier.UseCases.Search.SearchMedia;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Search;

/// <summary>
/// The search box in the toolbar's Search slot (E09-S01-T05). Typing starts a search once the keystrokes pause for
/// <see cref="DefaultDelay"/> (D031); the search before it is cancelled. Enter searches at once, and Clear goes
/// back to browsing. A picture picked with the image button, dropped on the box or pasted into it starts an
/// image-to-image search instead and shows as a chip (E09-S04-T01); typing replaces it. "Find similar" (E09-S03-T02)
/// shows as a chip with the item's thumbnail and name; text typed then replaces it, and clearing the chip goes back to
/// browsing. For an item without an embedding, the chip offers "Analyze now" (E09-S03-T03) and shows how the analysis
/// goes; the results appear by themselves once it's done.
/// </summary>
public sealed partial class SearchBarViewModel : ViewModelBase, IDisposable
{
    /// <summary>
    /// How long the text must rest before it is searched (MFC-990). D031's 300 ms budget starts when it ends.
    /// </summary>
    public static readonly TimeSpan DefaultDelay = TimeSpan.FromMilliseconds(200);

    private readonly SearchResultSource source;
    private readonly ISender sender;
    private readonly IReferenceImagePicker picker;
    private readonly Localizer localizer;
    private readonly ThumbnailLoader? thumbnails;
    private readonly AnalyzeNow? analyzeNow;
    private readonly LongVideoQuestion? longVideos;
    private readonly ILogger logger;
    private readonly UiTimer timer;
    private readonly SearchQuerySync? sync;
    private int? pendingCaret;
    private bool typing;
    private long lastKeystroke;
    private string lastTyped = string.Empty;
    private bool settingImage;
    private CancellationTokenSource? thumbnailLoading;
    private ThumbnailLease? thumbnailLease;

    /// <summary>
    /// Initializes a new instance of the <see cref="SearchBarViewModel"/> class.
    /// </summary>
    /// <param name="source">The results to search.</param>
    /// <param name="sender">Checks the reference pictures.</param>
    /// <param name="picker">Asks for a reference picture.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="delay">The keystroke pause, or <see langword="null"/> for <see cref="DefaultDelay"/>.</param>
    /// <param name="thumbnails">Loads the "find similar" chip's thumbnail, or <see langword="null"/> for none.</param>
    /// <param name="analyzeNow">Analyzes an item without an embedding, or <see langword="null"/> to not offer it.</param>
    /// <param name="longVideos">Asks about long videos before "Analyze now".</param>
    /// <param name="logger">Logger; it gets the time from the last keystroke to the results (E09-S02-T03).</param>
    /// <param name="scope">The collection header, which names the open collection for the placeholder (E11-S03-T01), or
    /// <see langword="null"/> for the plain "Search".</param>
    /// <param name="clock">Times the keystroke pause, or <see langword="null"/> for the system clock.</param>
    /// <param name="suggestions">The popup under the box (MFC-1140), or <see langword="null"/> for none.</param>
    /// <param name="sync">Keeps the operators in the text and the filters in step (E09-S10-T03), or <see langword="null"/>
    /// to leave the text alone.</param>
    public SearchBarViewModel(
        SearchResultSource source,
        ISender sender,
        IReferenceImagePicker picker,
        Localizer localizer,
        TimeSpan? delay = null,
        ThumbnailLoader? thumbnails = null,
        AnalyzeNow? analyzeNow = null,
        LongVideoQuestion? longVideos = null,
        ILogger<SearchBarViewModel>? logger = null,
        CollectionHeaderViewModel? scope = null,
        TimeProvider? clock = null,
        SearchPopupViewModel? suggestions = null,
        SearchQuerySync? sync = null)
    {
        Suggestions = suggestions;
        this.sync = sync;
        if (sync is not null)
        {
            sync.TextRewritten += OnTextRewritten;
            sync.HelpRequested += (_, _) => ShowSyntaxHelp(open: true);
        }

        if (suggestions is not null)
        {
            suggestions.TextInserted += InsertText;
            suggestions.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SearchPopupViewModel.IsOpen))
                {
                    OnPropertyChanged(nameof(IsSuggestionsOpen));
                }
                else if (e.PropertyName == nameof(SearchPopupViewModel.Announcement))
                {
                    OnPropertyChanged(nameof(Announcement));
                }
                else if (e.PropertyName == nameof(SearchPopupViewModel.IsPanelOpen))
                {
                    OnPropertyChanged(nameof(IsHelpOpen));
                }
            };
            suggestions.ContextSource = () => new SearchPopupContext(Text, Math.Clamp(CaretIndex, 0, Text.Length))
            {
                SearchFor = SearchForText,
                SearchWithPicture = ShowReferenceImage,
                ReplaceText = ReplaceRange,
            };
        }

        this.logger = logger ?? NullLogger<SearchBarViewModel>.Instance;
        PlaceholderText = localizer.Get("Search_Placeholder");
        if (scope is not null)
        {
            PlaceholderText = scope.PlaceholderText;
            scope.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(CollectionHeaderViewModel.PlaceholderText))
                {
                    PlaceholderText = scope.PlaceholderText;
                }
            };
        }

        this.source = source;
        this.sender = sender;
        this.picker = picker;
        this.localizer = localizer;
        this.thumbnails = thumbnails;
        this.analyzeNow = analyzeNow;
        this.longVideos = longVideos;
        timer = new UiTimer(clock ?? TimeProvider.System, delay ?? DefaultDelay);
        timer.Tick += (_, _) => Submit();
        source.SummaryChanged += (_, _) => LogLatency();
        source.Changed += (_, _) =>
        {
            // "Find similar" starts from a command, and the results follow the browse scope on any thread.
            if (Dispatcher.UIThread.CheckAccess())
            {
                Sync();
            }
            else
            {
                Dispatcher.UIThread.Post(Sync);
            }
        };
        if (analyzeNow is not null)
        {
            AnalyzeState = analyzeNow.State;
            analyzeNow.StateChanged += (_, _) => UiDispatch.Post(() => AnalyzeState = analyzeNow.State);
        }
    }

    /// <summary>
    /// Raised when the search box should take the keyboard focus (Ctrl+F, E16-S02).
    /// </summary>
    public event EventHandler? FocusRequested;

    /// <summary>
    /// Gets or sets the Save search button in the box (E09-S09-T02), or <see langword="null"/> for none.
    /// </summary>
    public SaveSearchButtonViewModel? SaveButton { get; set; }

    /// <summary>
    /// Gets a value indicating whether the box shows the Save search button.
    /// </summary>
    public bool HasSaveButton => SaveButton is not null;

    /// <summary>
    /// Gets the popup under the box, whose sections other Stories add (MFC-1140), or <see langword="null"/> without one.
    /// </summary>
    public SearchPopupViewModel? Suggestions { get; }

    /// <summary>
    /// Gets the popup's live announcement, or empty without a popup; the view binds to this, not to
    /// <c>Suggestions.Announcement</c>, which would log a binding warning when there is no popup.
    /// </summary>
    public string Announcement => Suggestions?.Announcement ?? string.Empty;

    /// <summary>
    /// Gets a value indicating whether the popup is open. The view binds to this, not to <c>Suggestions.IsOpen</c>,
    /// which would log a binding warning when there is no popup.
    /// </summary>
    public bool IsSuggestionsOpen => Suggestions?.IsOpen ?? false;

    /// <summary>
    /// Raised when the box should take the focus without selecting its text, with the caret where <see cref="TakeCaret"/>
    /// says (after the syntax help inserted an example, E09-S10-T04).
    /// </summary>
    public event EventHandler? CaretFocusRequested;

    /// <summary>
    /// Gets a value indicating whether the syntax help is offered: some popup section has the panel for it.
    /// </summary>
    public bool HasSyntaxHelp => Suggestions?.HasPanel ?? false;

    /// <summary>
    /// Gets a value indicating whether the syntax help shows; the "?" button is pressed then.
    /// </summary>
    public bool IsHelpOpen => Suggestions?.IsPanelOpen ?? false;

    /// <summary>
    /// Gets or sets the caret's index in the box; the view keeps it current. While the popup is open, moving the caret
    /// asks the sections for their rows again.
    /// </summary>
    public int CaretIndex
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            // Typing sets the text first and moves the caret right after: the popup asks again with the new caret, also
            // when it was closed, because the suggestions follow the word at the caret.
            if (Suggestions is { IsOpen: true } || typing)
            {
                Suggestions?.Update(new SearchPopupContext(Text, Math.Clamp(value, 0, Text.Length)));
            }
        }
    }

    /// <summary>
    /// Gets the box's placeholder: "Search", or "Search in Wedding" inside a collection (D701).
    /// </summary>
    [ObservableProperty]
    public partial string PlaceholderText { get; private set; }

    /// <summary>
    /// Gets or sets what the user typed.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ClearCommand))]
    public partial string Text { get; set; } = string.Empty;

    /// <summary>
    /// Gets the item of the "find similar" search, or <see langword="null"/> outside similarity mode.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSimilarMode), nameof(SimilarLabel))]
    [NotifyCanExecuteChangedFor(nameof(ClearCommand))]
    public partial SimilarSource? SimilarTo { get; private set; }

    /// <summary>
    /// Gets the thumbnail of <see cref="SimilarTo"/>, or <see langword="null"/> while it loads or without one.
    /// </summary>
    [ObservableProperty]
    public partial IImage? SimilarThumbnail { get; private set; }

    /// <summary>
    /// Gets where "Analyze now" stands for <see cref="SimilarTo"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnalyzeNowOffered), nameof(AnalyzeStatus), nameof(HasAnalyzeStatus))]
    [NotifyCanExecuteChangedFor(nameof(AnalyzeNowCommand))]
    public partial AnalyzeNowState AnalyzeState { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the chip offers "Analyze now": the item has no embedding, and isn't being
    /// analyzed.
    /// </summary>
    public bool IsAnalyzeNowOffered => AnalyzeState is AnalyzeNowState.Offered or AnalyzeNowState.Failed or AnalyzeNowState.NotRunning;

    /// <summary>
    /// Gets how "Analyze now" goes, e.g. <c>Analyzing…</c>, or <see langword="null"/> when there's nothing to say.
    /// </summary>
    public string? AnalyzeStatus => AnalyzeState switch
    {
        AnalyzeNowState.Analyzing => Localizer.Current["Search_Analyzing"],
        AnalyzeNowState.Paused => Localizer.Current["Search_AnalyzePaused"],
        AnalyzeNowState.NotRunning => Localizer.Current["Search_AnalyzeNotRunning"],
        AnalyzeNowState.Failed => Localizer.Current["Search_AnalyzeFailed"],
        _ => null,
    };

    /// <summary>
    /// Gets a value indicating whether <see cref="AnalyzeStatus"/> is shown.
    /// </summary>
    public bool HasAnalyzeStatus => AnalyzeStatus is not null;

    /// <summary>
    /// Gets a value indicating whether the chip is shown.
    /// </summary>
    public bool IsSimilarMode => SimilarTo is not null;

    /// <summary>
    /// Gets the chip's text, e.g. <c>Similar to: IMG_1234.jpg</c>, or <see langword="null"/> outside similarity mode.
    /// </summary>
    public string? SimilarLabel => SimilarTo switch
    {
        null => null,
        { IsSingle: true } similar => Localizer.Current.Format("Search_SimilarTo", similar.Name),
        { } several => Localizer.Current.Format("Search_SimilarToMany", several.ItemIds.Count),
    };

    /// <summary>
    /// Gets the picture being searched with, shown as the chip, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReferenceImage))]
    [NotifyPropertyChangedFor(nameof(ReferenceImageName))]
    [NotifyCanExecuteChangedFor(nameof(ClearCommand))]
    public partial ReferenceImage? ReferenceImage { get; private set; }

    /// <summary>
    /// Gets the name the chip shows, or <see langword="null"/> without a picture. The chip binds to it rather than to
    /// <c>ReferenceImage.Name</c>, which logs a binding warning whenever there's no picture (MFC-1006).
    /// </summary>
    public string? ReferenceImageName => ReferenceImage?.Name;

    /// <summary>
    /// Gets why the last picture couldn't be used, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImageError))]
    [NotifyCanExecuteChangedFor(nameof(ClearCommand))]
    public partial string? ImageError { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the chip shows.
    /// </summary>
    public bool HasReferenceImage => ReferenceImage is not null;

    /// <summary>
    /// Gets a value indicating whether the picture error shows.
    /// </summary>
    public bool HasImageError => ImageError is not null;

    /// <summary>
    /// Asks the view to put the keyboard focus in the search box and select its text.
    /// </summary>
    public void RequestFocus() => FocusRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Searches the typed text now if it still waits for the typing delay.
    /// </summary>
    public void SubmitPending()
    {
        if (timer.IsEnabled)
        {
            Submit();
        }
    }

    /// <summary>
    /// Raised when a text was searched, also the same one again.
    /// </summary>
    public event EventHandler? Submitted;

    /// <summary>
    /// Searches for the text now, without waiting for the pause. Text replaces a picture or a "find similar" search.
    /// </summary>
    [RelayCommand]
    public void Submit()
    {
        timer.Stop();
        source.SetText(Text);
        Sync();
        Submitted?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Queues the item of the chip for analysis at user priority; the results appear once its embedding is ready.
    /// </summary>
    /// <returns>A task that completes when the item is queued.</returns>
    [RelayCommand(CanExecute = nameof(IsAnalyzeNowOffered))]
    public async Task AnalyzeNowAsync()
    {
        if (analyzeNow?.CandidateItemId is not { } itemId)
        {
            return;
        }

        LongVideoAnswer? answer;
        try
        {
            answer = longVideos is null ? null : await longVideos.AskForItemsAsync([itemId]);
        }
        catch (InvalidOperationException)
        {
            // The library closed meanwhile.
            return;
        }

        if (answer is not { Confirmed: false })
        {
            await analyzeNow.AnalyzeAsync(answer?.Reduce ?? false);
        }
    }

    /// <summary>
    /// Leaves similarity mode and goes back to browsing.
    /// </summary>
    [RelayCommand]
    public void ClearSimilar()
    {
        source.ClearSimilar();
        Sync();
    }

    /// <summary>
    /// Empties the box, removes the picture and goes back to browsing; with an empty box, leaves similarity mode.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanClear))]
    public void Clear()
    {
        ImageError = null;
        if (ReferenceImage is not null)
        {
            RemoveImage();
        }

        if (Text.Length == 0 && SimilarTo is not null)
        {
            ClearSimilar();
            return;
        }

        Text = string.Empty;
        Submit();
    }

    /// <summary>
    /// Removes the picture and goes back to browsing.
    /// </summary>
    [RelayCommand]
    public void RemoveImage()
    {
        ReferenceImage = null;
        source.SetReferenceImage(null);
    }

    /// <summary>
    /// Asks for a picture and searches with it.
    /// </summary>
    /// <returns>A task that completes when the search has started, or the picture was refused.</returns>
    [RelayCommand]
    public async Task PickImageAsync()
    {
        PickedImage? picked;
        try
        {
            picked = await picker.PickAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ImageError = localizer.Get("Search_ImageError_Unreadable");
            return;
        }

        if (picked is not null)
        {
            await UseImageAsync(picked);
        }
    }

    /// <summary>
    /// Searches with a picture that was picked, dropped or pasted, once it's checked. A picture that isn't one of the
    /// supported images shows an error and leaves the search as it is.
    /// </summary>
    /// <param name="picture">The picture.</param>
    /// <returns>A task that completes when the search has started, or the picture was refused.</returns>
    public async Task UseImageAsync(PickedImage picture)
    {
        ArgumentNullException.ThrowIfNull(picture);

        if (picture.IsTooLarge)
        {
            ImageError = localizer.Get("Search_ImageError_TooLarge");
            return;
        }

        var typed = Text;
        var load = await sender.Send(new LoadReferenceImageQuery(picture.Content, picture.Name));

        // The user typed while the picture was checked: the newer text wins.
        if (Text != typed)
        {
            return;
        }

        if (load.Image is not { } image)
        {
            ImageError = localizer.Get(load.Problem switch
            {
                ReferenceImageProblem.TooLarge => "Search_ImageError_TooLarge",
                ReferenceImageProblem.Unreadable => "Search_ImageError_Unreadable",
                _ => "Search_ImageError_Unsupported",
            });
            return;
        }

        ShowReferenceImage(image);
    }

    /// <summary>
    /// Shows a picture that is already checked as the search's chip and searches with it, replacing the text. A search
    /// from the popup's Recent section does it.
    /// </summary>
    /// <param name="image">The picture.</param>
    public void ShowReferenceImage(ReferenceImage image)
    {
        ArgumentNullException.ThrowIfNull(image);

        // The picture replaces the text: emptying the box must not start a text search of its own.
        timer.Stop();
        settingImage = true;
        try
        {
            Text = string.Empty;
        }
        finally
        {
            settingImage = false;
        }

        ImageError = null;
        ReferenceImage = image;
        source.SetReferenceImage(image);
    }

    /// <summary>
    /// Puts a whole search back in the box and runs it at once (E09-S09, opening a saved search, D784): its text or
    /// picture shows as typed or as the chip, and "find similar" shows its chip.
    /// </summary>
    /// <param name="search">The search.</param>
    public void ShowSearch(SearchDefinition search)
    {
        ArgumentNullException.ThrowIfNull(search);
        timer.Stop();
        settingImage = true;
        try
        {
            Text = search.Image is null && search.Similar is null ? search.Text : string.Empty;
        }
        finally
        {
            settingImage = false;
        }

        ImageError = null;
        ReferenceImage = search.Similar is null ? search.Image : null;
        source.Restore(search);
        Sync();
    }

    /// <summary>
    /// Puts text in the box and searches it at once, as a row of the popup that is a search does.
    /// </summary>
    /// <param name="text">The text.</param>
    public void SearchForText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Text = text;
        Submit();
    }

    /// <summary>
    /// Shows that a picture couldn't be read, for example from a drop.
    /// </summary>
    public void ShowUnreadableImage() => ImageError = localizer.Get("Search_ImageError_Unreadable");

    /// <summary>
    /// Opens the syntax help in the popup, or closes it when it is open (the "?" button, D790).
    /// </summary>
    [RelayCommand]
    public void ToggleSyntaxHelp() => ShowSyntaxHelp(open: false);

    /// <summary>
    /// Gets where the caret goes after the box was given the focus by <see cref="CaretFocusRequested"/>, once.
    /// </summary>
    /// <returns>The caret's index, or <see langword="null"/> for the end of the text.</returns>
    public int? TakeCaret()
    {
        var caret = pendingCaret;
        pendingCaret = null;
        return caret;
    }

    partial void OnTextChanged(string value)
    {
        sync?.OnTextChanged(value);
        if (settingImage)
        {
            return;
        }

        ImageError = null;

        // Typing replaces the picture at once, so the chip and the results agree; the text search follows after the pause.
        if (value.Length > 0 && ReferenceImage is not null)
        {
            RemoveImage();
        }

        Suggestions?.Update(new SearchPopupContext(value, Math.Clamp(CaretIndex, 0, value.Length)));
        typing = true;
        Dispatcher.UIThread.Post(() => typing = false);
        lastTyped = value;
        lastKeystroke = Stopwatch.GetTimestamp();
        timer.Stop();
        timer.Start();
    }

    private void ShowSyntaxHelp(bool open)
    {
        if (Suggestions is null || (open && Suggestions.IsPanelOpen))
        {
            return;
        }

        if (Suggestions.TogglePanel())
        {
            CaretFocusRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    // A suggestion takes the place of the word it completes; the view puts the caret behind it.
    private void ReplaceRange(int start, int length, string replacement)
    {
        start = Math.Clamp(start, 0, Text.Length);
        length = Math.Clamp(length, 0, Text.Length - start);
        Text = Text[..start] + replacement + Text[(start + length)..];
        pendingCaret = start + replacement.Length;
        CaretIndex = pendingCaret.Value;
    }

    // The syntax help inserts its example where the caret is, with a space after it so the next word starts fresh.
    private void InsertText(string insert)
    {
        var caret = Math.Clamp(CaretIndex, 0, Text.Length);
        var before = Text[..caret];
        var lead = before.Length > 0 && !char.IsWhiteSpace(before[^1]) ? " " : string.Empty;
        var after = Text[caret..];
        var added = lead + insert + (after.Length > 0 && char.IsWhiteSpace(after[0]) ? string.Empty : " ");
        Text = before + added + after;

        // The popup raises Activated next, and the view puts the caret there.
        pendingCaret = before.Length + added.Length;
    }

    // The filters changed in the panel and the operators in the text follow (E09-S10-T03). A picture or a "find
    // similar" search has no text to write to.
    private void OnTextRewritten(string value)
    {
        if (ReferenceImage is not null || SimilarTo is not null)
        {
            return;
        }

        Text = value;
        Submit();
    }

    // The time from the last keystroke to the results being known: the pause, the search and the hand-over to this
    // thread. Logged once per typed text, so the real numbers can be compared with the budget of D031.
    private void LogLatency()
    {
        // Only the summary of the text that was typed counts: another search's summary says nothing about typing.
        if (source.Summary is not { } summary || summary.Text.Length == 0 || summary.Text != lastTyped)
        {
            return;
        }

        var typedAt = Interlocked.Exchange(ref lastKeystroke, 0);
        if (typedAt != 0)
        {
            LogKeystrokeToResults(logger, Stopwatch.GetElapsedTime(typedAt).TotalMilliseconds, summary.Mode, summary.Semantic, summary.TotalCount);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Search as you type: {Milliseconds:F0} ms from the last keystroke to the results ({Mode}, semantic {Semantic}, {Total} results)")]
    private static partial void LogKeystrokeToResults(ILogger logger, double milliseconds, SearchMode mode, SemanticSearchStatus semantic, int total);

    private bool CanClear() => Text.Length > 0 || ReferenceImage is not null || ImageError is not null || SimilarTo is not null;

    // The source decides whether the search is a "find similar" one. Entering the mode empties the box and removes
    // the picture.
    private void Sync()
    {
        var similar = source.SimilarTo;
        if (SimilarTo == similar)
        {
            return;
        }

        SimilarTo = similar;
        thumbnailLoading?.Cancel();
        thumbnailLoading = null;
        SimilarThumbnail = null;
        thumbnailLease?.Dispose();
        thumbnailLease = null;
        if (similar is null)
        {
            return;
        }

        // "Find similar" replaces a picture.
        ReferenceImage = null;
        ImageError = null;
        Text = string.Empty;
        timer.Stop();
        if (thumbnails is not null)
        {
            _ = LoadThumbnailAsync(thumbnails, similar);
        }
    }

    private async Task LoadThumbnailAsync(ThumbnailLoader loader, SimilarSource item)
    {
        var cancellation = new CancellationTokenSource();
        thumbnailLoading = cancellation;
        ThumbnailLease? lease;
        try
        {
            lease = await loader.LoadAsync(item.ItemId, item.FileModifiedAt, ThumbnailSize.Small, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!ReferenceEquals(thumbnailLoading, cancellation) || SimilarTo != item)
        {
            lease?.Dispose();
            return;
        }

        thumbnailLoading = null;
        thumbnailLease = lease;
        SimilarThumbnail = lease?.Bitmap;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        timer.Dispose();
        thumbnailLoading?.Cancel();
        thumbnailLoading?.Dispose();
        thumbnailLoading = null;
        thumbnailLease?.Dispose();
        thumbnailLease = null;
    }
}
