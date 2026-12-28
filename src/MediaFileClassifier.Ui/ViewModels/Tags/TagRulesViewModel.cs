using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tags;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Tags.ChangeTagRules;
using MediaFileClassifier.UseCases.Tags.GetTagUsage;
using MediaFileClassifier.UseCases.Tags.StartTagOperation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Tags;

/// <summary>
/// The Rules tab of the Tags page (E07-S05 design, section 6): the merge and block rules, removing them and adding
/// new ones.
/// </summary>
public sealed partial class TagRulesViewModel : ViewModelBase
{
    private readonly ISender sender;
    private readonly ILibrarySession session;
    private readonly Localizer localizer;
    private readonly Func<Task<IReadOnlyList<TagUsage>>> tags;
    private readonly INotificationService? notifications;
    private readonly ITagDialogs? dialogs;
    private readonly TagOperationMonitor? monitor;
    private readonly ILogger logger;
    private IReadOnlyList<TagRuleRowViewModel> all = [];
    private int generation;
    private bool isLoaded;
    private bool isDialogOpen;
    private string shownRules = string.Empty;

    /// <summary>
    /// Initializes a new instance of the <see cref="TagRulesViewModel"/> class.
    /// </summary>
    /// <param name="sender">Sends the requests.</param>
    /// <param name="session">The open library.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="tags">The library's tags as the page has them.</param>
    /// <param name="notifications">Shows "Rule removed.", or <see langword="null"/>.</param>
    /// <param name="dialogs">Shows the dialogs, or <see langword="null"/> where rules can't be added.</param>
    /// <param name="monitor">Starts the changes of tags that have uses.</param>
    /// <param name="logger">The log.</param>
    public TagRulesViewModel(
        ISender sender,
        ILibrarySession session,
        Localizer localizer,
        Func<Task<IReadOnlyList<TagUsage>>> tags,
        INotificationService? notifications = null,
        ITagDialogs? dialogs = null,
        TagOperationMonitor? monitor = null,
        ILogger? logger = null)
    {
        this.sender = sender;
        this.session = session;
        this.localizer = localizer;
        this.tags = tags;
        this.notifications = notifications;
        this.dialogs = dialogs;
        this.monitor = monitor;
        this.logger = logger ?? NullLogger.Instance;
        SearchText = string.Empty;
        NothingFoundText = string.Empty;
    }

    /// <summary>Gets or sets what's typed in Find.</summary>
    [ObservableProperty]
    public partial string SearchText { get; set; }

    /// <summary>Gets the merged and renamed rows shown.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<TagRuleRowViewModel> Merged { get; private set; } = [];

    /// <summary>Gets the blocked rows shown.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<TagRuleRowViewModel> Blocked { get; private set; } = [];

    /// <summary>Gets the number of old and blocked names, or <see langword="null"/> before the first read.</summary>
    [ObservableProperty]
    public partial int? Count { get; private set; }

    /// <summary>Gets a value indicating whether there are no rules.</summary>
    [ObservableProperty]
    public partial bool HasNoRules { get; private set; }

    /// <summary>Gets a value indicating whether Find matches nothing.</summary>
    [ObservableProperty]
    public partial bool IsNothingFound { get; private set; }

    /// <summary>Gets the text for nothing found.</summary>
    [ObservableProperty]
    public partial string NothingFoundText { get; private set; }

    /// <summary>Gets a value indicating whether the rules couldn't be read.</summary>
    [ObservableProperty]
    public partial bool HasFailed { get; private set; }

    /// <summary>Gets the newest read, for tests to await.</summary>
    internal Task Loading { get; private set; } = Task.CompletedTask;

    private bool CanAdd => dialogs is not null && !isDialogOpen;

    /// <summary>
    /// Reads the rules again.
    /// </summary>
    /// <returns>A task.</returns>
    public Task LoadAsync() => Loading = ReadAsync();

    /// <summary>
    /// Forgets what was read and typed.
    /// </summary>
    public void Reset()
    {
        generation++;
        isLoaded = false;
        all = [];
        Count = null;
        HasFailed = false;
        SearchText = string.Empty;
        Filter();
    }

    partial void OnSearchTextChanged(string value) => Filter();

    [RelayCommand]
    private Task RetryAsync() => LoadAsync();

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private Task AddMergeRuleAsync() => AddAsync(isBlock: false);

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private Task BlockTagAsync() => AddAsync(isBlock: true);

    [RelayCommand]
    private async Task RemoveAsync(TagRuleRowViewModel row)
    {
        var library = session.Current;
        var result = await SendAsync(new RemoveTagRulesCommand(row.Sources)).ConfigureAwait(true);
        await LoadAsync().ConfigureAwait(true);
        if (result is { Changes.Count: > 0 } removed)
        {
            notifications?.Info(
                localizer.Get("Tags_Rules_Removed"),
                new NotificationAction(localizer.Get("Tags_Undo"), () => ReferenceEquals(session.Current, library) ? RevertAsync(removed.Changes) : Task.CompletedTask));
        }
    }

    private async Task RevertAsync(IReadOnlyList<TagRuleChange> changes)
    {
        await SendAsync(new RevertTagRulesCommand(changes)).ConfigureAwait(true);
        await LoadAsync().ConfigureAwait(true);
    }

    private async Task AddAsync(bool isBlock)
    {
        SetDialogOpen(true);
        try
        {
            var dialog = new AddTagRuleDialogViewModel(localizer, isBlock, await tags().ConfigureAwait(true));
            if (!await dialogs!.ShowAsync(dialog).ConfigureAwait(true))
            {
                return;
            }

            if (!dialog.HasUses)
            {
                await SendAsync(new AddTagRuleCommand(dialog.Source, isBlock ? null : dialog.Target)).ConfigureAwait(true);
                await LoadAsync().ConfigureAwait(true);
            }
            else if (!isBlock)
            {
                await StartAsync(new MergeTagsCommand([TagName.From(dialog.Source)], dialog.Target)).ConfigureAwait(true);
            }
            else
            {
                IReadOnlyList<TagName> names = [TagName.From(dialog.Source)];
                var usage = await Task.Run(() => sender.Send(new GetTagUsageQuery(names))).ConfigureAwait(true);
                var delete = new DeleteTagsDialogViewModel(localizer, names, usage) { Block = true };
                if (await dialogs.ShowAsync(delete).ConfigureAwait(true))
                {
                    await StartAsync(new DeleteTagsCommand(names, delete.Block)).ConfigureAwait(true);
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogRequestFailed(logger, exception);
            notifications?.Warning(localizer.Get("Tags_NotStarted"));
        }
        finally
        {
            SetDialogOpen(false);
        }
    }

    private Task StartAsync(IRequest<UseCases.Tags.Operations.TagOperationResult> request) =>
        monitor?.StartAsync(request) ?? Task.CompletedTask;

    private void SetDialogOpen(bool value)
    {
        isDialogOpen = value;
        AddMergeRuleCommand.NotifyCanExecuteChanged();
        BlockTagCommand.NotifyCanExecuteChanged();
    }

    private async Task<TagRuleResult?> SendAsync(IRequest<TagRuleResult> request)
    {
        try
        {
            return await Task.Run(() => sender.Send(request)).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogRequestFailed(logger, exception);
            notifications?.Warning(localizer.Get("Tags_Rules_NotChanged"));
            return null;
        }
    }

    private async Task ReadAsync()
    {
        var current = ++generation;
        var library = session.Current;
        try
        {
            var rules = await Task.Run(() => sender.Send(new GetTagRulesQuery())).ConfigureAwait(true);
            if (current != generation || !ReferenceEquals(library, session.Current))
            {
                return;
            }

            // Read once per batch of a running change: the rows stay, and keep the focus, unless a rule changed.
            var read = string.Join('\n', rules.Rules.Select(rule => $"{rule.Source.Value}\t{rule.Target?.Value}\t{rule.CreatedAt.UtcTicks}").Order(StringComparer.Ordinal));
            if (isLoaded && string.Equals(read, shownRules, StringComparison.Ordinal))
            {
                return;
            }

            shownRules = read;
            isLoaded = true;
            HasFailed = false;
            Count = rules.Rules.Count;
            all =
            [
                .. rules.Rules.GroupBy(rule => rule.IsBlock ? (Block: true, Name: rule.Source) : (Block: false, Name: rule.Target!))
                    .Select(group => new TagRuleRowViewModel(localizer, [.. group], RemoveCommand))
                    .OrderByDescending(row => row.CreatedAt)
                    .ThenBy(row => row.SourcesText, StringComparer.CurrentCultureIgnoreCase),
            ];
            Filter();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogRequestFailed(logger, exception);
            if (current == generation)
            {
                HasFailed = true;
                all = [];
                Count = null;
                isLoaded = false;
                Filter();
            }
        }
    }

    private void Filter()
    {
        var text = SearchText.Trim();
        var shown = text.Length == 0 ? all : [.. all.Where(row => row.Matches(text))];
        Merged = [.. shown.Where(row => row.Target is not null)];
        Blocked = [.. shown.Where(row => row.Target is null)];
        HasNoRules = isLoaded && all.Count == 0;
        IsNothingFound = all.Count > 0 && shown.Count == 0;
        NothingFoundText = IsNothingFound ? localizer.Format("Tags_Rules_NothingFound", text) : string.Empty;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A tag rule request failed")]
    private static partial void LogRequestFailed(ILogger logger, Exception exception);
}
