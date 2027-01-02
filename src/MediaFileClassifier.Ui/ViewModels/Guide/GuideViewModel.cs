using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Guide;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.ViewModels.Guide;

/// <summary>Where the topic should scroll to after it changed.</summary>
/// <param name="Anchor">Heading to show, or <see langword="null"/> for <paramref name="Offset"/>.</param>
/// <param name="Offset">Scroll position.</param>
/// <param name="FocusTitle">Whether to focus the title, because a link from the app opened the topic.</param>
public sealed record GuideScroll(string? Anchor, double Offset, bool FocusTitle);

/// <summary>A link to another topic under a topic.</summary>
/// <param name="TopicId">The topic.</param>
/// <param name="Title">Its title.</param>
public sealed record GuideTopicReference(string TopicId, string Title);

/// <summary>The guide window: the topic list, search, Back and Forward, and the topic shown.</summary>
public sealed partial class GuideViewModel : ViewModelBase
{
    private readonly GuideTexts texts;
    private readonly Localizer localizer;
    private readonly Stack<Visit> back = new();
    private readonly Stack<Visit> forward = new();
    private IReadOnlyList<GuidePage> pages = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="GuideViewModel"/> class.
    /// </summary>
    /// <param name="texts">The topics' texts.</param>
    /// <param name="commands">The commands that topics show.</param>
    /// <param name="host">The app around the guide.</param>
    /// <param name="pictures">The pictures.</param>
    /// <param name="localizer">The app's language.</param>
    public GuideViewModel(GuideTexts texts, CommandRegistry commands, IGuideHost host, IGuidePictures pictures, Localizer localizer)
    {
        this.texts = texts;
        this.localizer = localizer;
        Commands = commands;
        Host = host;
        Pictures = pictures;
        localizer.Changed += (_, _) => Reload();
        Load();
    }

    /// <summary>Raised when the shown topic should scroll.</summary>
    public event Action<GuideScroll>? ScrollRequested;

    /// <summary>Gets the last scroll asked for while no view followed, for the view that attaches next.</summary>
    public GuideScroll? PendingScroll { get; private set; }

    /// <summary>Gets the commands that topics show.</summary>
    public CommandRegistry Commands { get; }

    /// <summary>Gets the app around the guide.</summary>
    public IGuideHost Host { get; }

    /// <summary>Gets the pictures.</summary>
    public IGuidePictures Pictures { get; }

    /// <summary>Gets the app's language.</summary>
    public Localizer Localizer => localizer;

    /// <summary>Gets or sets how to read the topic's scroll position, set by the view.</summary>
    public Func<double>? ReadOffset { get; set; }

    /// <summary>Gets the groups of the topic list. Groups without a topic are left out.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<GuideNodeViewModel> Groups { get; private set; } = [];

    /// <summary>Gets or sets the selected row of the topic list.</summary>
    [ObservableProperty]
    public partial GuideNodeViewModel? SelectedNode { get; set; }

    /// <summary>Gets the topic shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Related))]
    [NotifyPropertyChangedFor(nameof(Previous))]
    [NotifyPropertyChangedFor(nameof(Next))]
    public partial GuidePage? Page { get; private set; }

    /// <summary>Gets or sets what the user searches for.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearching))]
    [NotifyPropertyChangedFor(nameof(Terms))]
    [NotifyPropertyChangedFor(nameof(NothingFoundText))]
    public partial string SearchText { get; set; } = string.Empty;

    /// <summary>Gets the search's results, best first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResults))]
    [NotifyPropertyChangedFor(nameof(HasNoResults))]
    [NotifyPropertyChangedFor(nameof(ResultCountText))]
    public partial IReadOnlyList<GuideSearchResult> Results { get; private set; } = [];

    /// <summary>Gets or sets a value indicating whether the window is too narrow for the list beside the topic.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsListShown))]
    [NotifyPropertyChangedFor(nameof(IsTopicShown))]
    public partial bool IsNarrow { get; set; }

    /// <summary>Gets or sets a value indicating whether the list covers a narrow window.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsListShown))]
    [NotifyPropertyChangedFor(nameof(IsTopicShown))]
    public partial bool AreTopicsOpen { get; set; }

    /// <summary>Gets a value indicating whether the topic list shows.</summary>
    public bool IsListShown => !IsNarrow || AreTopicsOpen;

    /// <summary>Gets a value indicating whether the topic shows.</summary>
    public bool IsTopicShown => !IsNarrow || !AreTopicsOpen;

    /// <summary>Gets a value indicating whether search results replace the topic list.</summary>
    public bool IsSearching => Terms.Count > 0;

    /// <summary>Gets the words to mark in the results and in the topic.</summary>
    public IReadOnlyList<string> Terms => GuideSearch.Words(SearchText);

    /// <summary>Gets a value indicating whether the search found something.</summary>
    public bool HasResults => IsSearching && Results.Count > 0;

    /// <summary>Gets a value indicating whether the search found nothing.</summary>
    public bool HasNoResults => IsSearching && Results.Count == 0;

    /// <summary>Gets the line above the results.</summary>
    public string ResultCountText => localizer.Plural("Guide_Results", Results.Count);

    /// <summary>Gets the text for an empty search.</summary>
    public string NothingFoundText => localizer.Format("Guide_NothingFound", SearchText.Trim());

    /// <summary>Gets the related topics that have a text.</summary>
    public IReadOnlyList<GuideTopicReference> Related =>
        [.. (GuideCatalog.Find(Page?.Id)?.Related ?? []).Select(Reference).OfType<GuideTopicReference>()];

    /// <summary>Gets the topic before this one in the list.</summary>
    public GuideTopicReference? Previous => Neighbour(-1);

    /// <summary>Gets the topic after this one in the list.</summary>
    public GuideTopicReference? Next => Neighbour(1);

    /// <summary>
    /// Shows a topic when the window opens. An unknown or unlisted topic becomes the first listed one.
    /// </summary>
    /// <param name="topicId">The topic asked for or remembered.</param>
    /// <param name="anchor">Heading to scroll to.</param>
    /// <param name="focusTitle">Whether to focus the title.</param>
    public void Start(string? topicId, string? anchor, bool focusTitle = false)
    {
        back.Clear();
        forward.Clear();
        SearchText = string.Empty;
        AreTopicsOpen = false;
        foreach (var group in Groups)
        {
            group.IsExpanded = IsFirstGroup(group);
        }

        var page = Listed(topicId) ?? Listed(GuideCatalog.FirstTopic) ?? (pages.Count > 0 ? pages[0] : null);
        Page = null;
        Show(page, new GuideScroll(anchor, 0, focusTitle));
        NotifyHistory();
    }

    /// <summary>
    /// Follows a link. A topic that has no text does nothing; an unknown heading shows the topic's top.
    /// </summary>
    /// <param name="topicId">The topic.</param>
    /// <param name="anchor">Heading to scroll to.</param>
    /// <param name="focusTitle">Whether to focus the title.</param>
    public void Open(string topicId, string? anchor = null, bool focusTitle = false)
    {
        if (Listed(topicId) is not { } page)
        {
            return;
        }

        AreTopicsOpen = false;
        if (Page is { } current && current.Id != topicId)
        {
            back.Push(new Visit(current.Id, ReadOffset?.Invoke() ?? 0));
            forward.Clear();
        }

        Show(page, new GuideScroll(anchor, 0, focusTitle));
        NotifyHistory();
    }

    /// <summary>Tells whether a link has somewhere to go.</summary>
    /// <param name="topicId">The topic.</param>
    /// <returns>Whether the topic has a text.</returns>
    public bool IsListed(string topicId) => Listed(topicId) is not null;

    /// <summary>Opens a search result at its heading. The words stay marked until the search is cleared.</summary>
    /// <param name="result">The result.</param>
    [RelayCommand]
    private void OpenResult(GuideSearchResult result) => Open(result.TopicId, result.Anchor);

    [RelayCommand]
    private void OpenTopic(GuideTopicReference topic) => Open(topic.TopicId);

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    [RelayCommand]
    private void ToggleTopics() => AreTopicsOpen = !AreTopicsOpen;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void GoBack() => Travel(back, forward);

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private void GoForward() => Travel(forward, back);

    private bool CanGoBack() => back.Count > 0;

    private bool CanGoForward() => forward.Count > 0;

    private void Travel(Stack<Visit> from, Stack<Visit> to)
    {
        if (from.Count == 0 || Page is not { } current)
        {
            return;
        }

        var visit = from.Pop();
        to.Push(new Visit(current.Id, ReadOffset?.Invoke() ?? 0));
        Show(Listed(visit.TopicId), new GuideScroll(null, visit.Offset, false));
        NotifyHistory();
    }

    private void Show(GuidePage? page, GuideScroll scroll)
    {
        Page = page;
        Select(page?.Id);
        PendingScroll = ScrollRequested is null ? scroll : null;
        ScrollRequested?.Invoke(scroll);
    }

    /// <summary>Hands the pending scroll to the view.</summary>
    /// <returns>The scroll, or <see langword="null"/>.</returns>
    public GuideScroll? TakePendingScroll()
    {
        var scroll = PendingScroll;
        PendingScroll = null;
        return scroll;
    }

    private void Select(string? topicId)
    {
        foreach (var group in Groups)
        {
            if (group.Children.FirstOrDefault(node => node.TopicId == topicId) is { } node)
            {
                group.IsExpanded = true;
                SelectedNode = node;
            }
        }
    }

    partial void OnSearchTextChanged(string value) => Search();

    private void Search() => Results = GuideSearch.Find(
        pages,
        SearchText,
        id => Commands.TryGet(id, out var command) ? command.PlainLabel : null);

    private void Load()
    {
        pages = [.. GuideCatalog.Topics.Select(topic => texts.Find(topic.Id)).OfType<GuidePage>()];
        var open = Groups.Where(group => group.IsExpanded).Select(group => group.TopicId ?? group.Children[0].TopicId).ToHashSet();
        var first = Groups.Count == 0;
        var groups = new List<GuideNodeViewModel>();
        foreach (var group in GuideCatalog.Groups)
        {
            var children = group.Topics
                .Select(topic => Listed(topic.Id))
                .OfType<GuidePage>()
                .Select(page => new GuideNodeViewModel(page.Title, page.Id, []))
                .ToList();
            if (children.Count > 0)
            {
                var node = new GuideNodeViewModel(localizer.Get(group.TitleKey), null, children);
                node.IsExpanded = first ? groups.Count == 0 : children.Any(child => open.Contains(child.TopicId));
                groups.Add(node);
            }
        }

        Groups = groups;
    }

    private void Reload()
    {
        var offset = ReadOffset?.Invoke() ?? 0;
        var id = Page?.Id;
        Load();
        Search();
        OnPropertyChanged(nameof(NothingFoundText));
        OnPropertyChanged(nameof(ResultCountText));
        if (id is not null)
        {
            Show(Listed(id), new GuideScroll(null, offset, false));
        }
    }

    private bool IsFirstGroup(GuideNodeViewModel group) => Groups.Count > 0 && ReferenceEquals(group, Groups[0]);

    private GuidePage? Listed(string? topicId) => pages.FirstOrDefault(page => page.Id == topicId);

    private GuideTopicReference? Reference(string topicId) =>
        Listed(topicId) is { } page ? new GuideTopicReference(page.Id, page.Title) : null;

    private GuideTopicReference? Neighbour(int step)
    {
        for (var i = 0; i < pages.Count; i++)
        {
            if (pages[i].Id == Page?.Id)
            {
                var other = i + step;
                return other >= 0 && other < pages.Count ? Reference(pages[other].Id) : null;
            }
        }

        return null;
    }

    private void NotifyHistory()
    {
        GoBackCommand.NotifyCanExecuteChanged();
        GoForwardCommand.NotifyCanExecuteChanged();
    }

    private sealed record Visit(string TopicId, double Offset);
}
