using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Logging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.SavedSearches;
using MediaFileClassifier.Ui.Search;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.Views.SavedSearches;
using MediaFileClassifier.Ui.Views.Search;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.SavedSearches.CountSavedSearch;
using MediaFileClassifier.UseCases.SavedSearches.DeleteSavedSearch;
using MediaFileClassifier.UseCases.SavedSearches.GetSavedSearches;
using MediaFileClassifier.UseCases.SavedSearches.OpenSavedSearch;
using MediaFileClassifier.UseCases.SavedSearches.RenameSavedSearch;
using MediaFileClassifier.UseCases.SavedSearches.SaveSearch;
using MediaFileClassifier.UseCases.SavedSearches.UpdateSavedSearch;
using MediaFileClassifier.UseCases.Search.FindSimilar;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.LoadReferenceImage;
using MediaFileClassifier.UseCases.Search.SearchMedia;
using MediaFileClassifier.UseCases.Search.SearchResults;

namespace MediaFileClassifier.Ui.Tests.Search;

/// <summary>
/// The star button in the search box, the Save search popover, Update with Undo, Rename and Delete (E09-S09-T02,
/// D783–D785), against an in-memory store of saved searches.
/// </summary>
public sealed class SavedSearchUiTests
{
    private static readonly FilterState Favorites = FilterState.Empty.Set("favorite", new BooleanValue(true));

    private readonly Localizer localizer = TestLocalizer.EnUs();

    [Fact]
    public Task Star_WithNothingToSave_IsDisabled_AndEnablesForTextOrAFilter() => TestApp.RunAsync(() =>
    {
        var app = new App(localizer);

        Assert.False(app.Star.IsEnabled);
        Assert.Equal("Nothing to save yet", app.Star.ToolTipText);

        app.Source.SetText("beach");
        Assert.True(app.Star.IsEnabled);
        Assert.Equal("Save this search…", app.Star.ToolTipText);
        Assert.Equal("Save this search", app.Star.AutomationName);

        app.Source.SetText(string.Empty);
        app.Source.SetFilters(Favorites);
        Assert.True(app.Star.IsEnabled);
    });

    [Fact]
    public Task Save_FromThePopover_UsesTheDefaultName_FillsTheStar_AndToasts() => TestApp.RunAsync(async () =>
    {
        var app = new App(localizer);
        app.Source.SetText("beach videos from the summer holidays of 2023 in Spain");

        await app.Star.PrepareAsync();
        var form = app.Star.Form!;

        Assert.Equal("beach videos from the summer holidays of", form.Name);
        Assert.Equal("“beach videos from the summer holidays of 2023 in Spain”", form.Summary);
        await form.ConfirmCommand.ExecuteAsync(null);

        Assert.Equal(["beach videos from the summer holidays of"], app.Sender.Saved.Select(saved => saved.Name));
        Assert.True(app.Star.IsFilled);
        Assert.False(app.Star.IsModified);
        Assert.Equal("Saved “beach videos from the summer holidays of”", app.Notifications.Raised.Single().Message);
        Assert.Equal(1, app.Closes);
    });

    [Theory]
    [InlineData("beach", new string[0], "beach")]
    [InlineData("beach", new[] { "Beach" }, "beach (2)")]
    [InlineData("beach", new[] { "beach", " BEACH (2) " }, "beach (3)")]
    [InlineData("  a long description of what is searched for here  ", new string[0], "a long description of what is searched f")]
    public void DefaultName_CutsTo40Characters_AndNumbersAClash(string basis, string[] others, string expected) =>
        Assert.Equal(expected, SavedSearchNameViewModel.DefaultName(basis, others));

    [Fact]
    public Task DefaultName_ForAPictureOrFindSimilarOrFiltersAlone_DescribesThem() => TestApp.RunAsync(async () =>
    {
        var app = new App(localizer);
        var picture = new ReferenceImage(new AiImage(new byte[] { 1 }, "image/png", "sunset.png"), "sunset.png");

        app.Source.SetReferenceImage(picture);
        await app.Star.PrepareAsync();
        Assert.Equal("Like sunset.png", app.Star.Form!.Name);

        app.Source.SetSimilarTo(new SimilarSource(Id<MediaItem>.New(), "IMG_1.jpg"));
        await app.Star.PrepareAsync();
        Assert.Equal("Similar to IMG_1.jpg", app.Star.Form!.Name);

        app.Source.ClearSimilar();
        app.Source.SetFilters(Favorites);
        await app.Star.PrepareAsync();
        Assert.Equal("Filtered search", app.Star.Form!.Name);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Open_WithAFilterOfADeletedField_SaysSo(bool gone) => TestApp.RunAsync(async () =>
    {
        var app = new App(localizer);
        app.Sender.Add("Weddings", new SearchDefinition("beach", FilterState.Empty, SortChoice.SearchDefault));
        app.Sender.IsFieldGone = gone;

        Assert.True(await app.Manager.OpenAsync(app.Sender.Saved.Single().Id));

        Assert.Equal("beach", app.Source.Text);
        Assert.Equal(gone ? ["A filter of this search no longer exists."] : [], app.Notifications.Raised.Select(raised => raised.Message));
    });

    [Fact]
    public Task NameField_ChecksTheRuleAsYouType() => TestApp.RunAsync(async () =>
    {
        var app = new App(localizer);
        app.Sender.Add("Beach", new SearchDefinition("beach", FilterState.Empty, SortChoice.SearchDefault));
        app.Source.SetText("cars");
        await app.Star.PrepareAsync();
        var form = app.Star.Form!;

        form.Name = " bEACH ";
        Assert.Equal("A saved search named “bEACH” already exists.", form.Error);
        Assert.False(form.ConfirmCommand.CanExecute(null));

        form.Name = new string('a', SavedSearch.MaxNameLength + 1);
        Assert.Equal("Use 100 characters or fewer.", form.Error);

        form.Name = string.Empty;
        Assert.False(form.HasError);
        Assert.False(form.ConfirmCommand.CanExecute(null));

        form.Name = "Cars";
        Assert.False(form.HasError);
        Assert.True(form.ConfirmCommand.CanExecute(null));
    });

    [Fact]
    public Task Save_WhenTheStoreFails_KeepsThePopoverOpenWithTheReason() => TestApp.RunAsync(async () =>
    {
        var app = new App(localizer);
        app.Source.SetText("beach");
        await app.Star.PrepareAsync();
        app.Sender.Failure = new IOException("disk full");

        await app.Star.Form!.ConfirmCommand.ExecuteAsync(null);

        Assert.Equal("Couldn't save the search. disk full", app.Star.Form!.Error);
        Assert.Equal(0, app.Closes);
        Assert.False(app.Star.IsOpened);
    });

    [Fact]
    public Task ChangedSearch_ShowsTheDot_AndUpdate_OverwritesIt_WithAnUndo() => TestApp.RunAsync(async () =>
    {
        var app = new App(localizer);
        var stored = new SearchDefinition("beach", FilterState.Empty, SortChoice.SearchDefault);
        var id = app.Sender.Add("Beach", stored);
        app.Sender.StoredQuery = SavedSearchQuery.ForText("beach", "{}", SortMode.Relevance, false);
        await app.Manager.OpenAsync(id);
        Assert.Equal("beach", app.Bar.Text);
        Assert.True(app.Star.IsFilled);
        Assert.False(app.Star.UpdateCommand.CanExecute(null));

        app.Source.SetFilters(Favorites);
        Assert.True(app.Star.IsModified);
        Assert.Equal("Update “Beach”…", app.Star.ToolTipText);
        Assert.Equal("Update saved search Beach", app.Star.AutomationName);
        await app.Star.PrepareAsync();
        Assert.True(app.Star.IsMenuShown);

        await app.Star.UpdateCommand.ExecuteAsync(null);

        Assert.True(app.Sender.Find(id)!.Search.IsSameSearch(app.Source.Capture()));
        Assert.False(app.Star.IsModified);
        var toast = app.Notifications.Raised.Single();
        Assert.Equal("Updated “Beach”", toast.Message);
        Assert.Equal(SavedSearchManager.UndoCommandId, toast.Action?.CommandId);

        Assert.Null(app.Sender.PutBack);
        await app.Manager.UndoUpdateAsync();

        Assert.Same(app.Sender.StoredQuery, app.Sender.PutBack);
        Assert.True(app.Sender.Find(id)!.Search.IsSameSearch(stored));
        Assert.True(app.Star.IsModified);
        Assert.False(app.Manager.CanUndo);
    });

    [Fact]
    public Task Rename_FromTheMenu_RenamesTheOpenedSearch_AndRefusesATakenName() => TestApp.RunAsync(async () =>
    {
        var app = new App(localizer);
        var id = app.Sender.Add("Beach", new SearchDefinition("beach", FilterState.Empty, SortChoice.SearchDefault));
        app.Sender.Add("Cars", new SearchDefinition("car", FilterState.Empty, SortChoice.SearchDefault));
        await app.Manager.OpenAsync(id);
        app.Dialogs.OnName = async dialog =>
        {
            Assert.Equal("Rename saved search", dialog.Title);
            Assert.Equal("Beach", dialog.Name);
            dialog.Name = "cars";
            Assert.False(dialog.ConfirmCommand.CanExecute(null));
            dialog.Name = "BEACH";
            Assert.True(dialog.ConfirmCommand.CanExecute(null));
            dialog.Name = "Sea";
            await dialog.ConfirmCommand.ExecuteAsync(null);
        };

        await app.Star.RenameCommand.ExecuteAsync(null);

        Assert.Equal("Sea", app.Sender.Find(id)!.Name);
        Assert.Equal("Sea", app.Manager.Opened?.Name);
        Assert.Equal("Saved as “Sea”", app.Star.ToolTipText);
    });

    [Fact]
    public Task Delete_AsksFirst_CancelKeepsIt_AndDeleteForgetsTheOpenedSearch() => TestApp.RunAsync(async () =>
    {
        var app = new App(localizer);
        var id = app.Sender.Add("Beach", new SearchDefinition("beach", FilterState.Empty, SortChoice.SearchDefault));
        await app.Manager.OpenAsync(id);

        app.Dialogs.DeleteAnswer = false;
        await app.Star.DeleteCommand.ExecuteAsync(null);
        Assert.NotNull(app.Sender.Find(id));
        Assert.Equal("Delete “Beach”? Only the saved search goes. Your media and filters aren't touched.", app.Dialogs.Questions.Single());

        app.Dialogs.DeleteAnswer = true;
        await app.Star.DeleteCommand.ExecuteAsync(null);

        Assert.Null(app.Sender.Find(id));
        Assert.Null(app.Manager.Opened);
        Assert.True(app.Star.IsOutline);
        Assert.Equal("beach", app.Bar.Text);
    });

    [Fact]
    public Task Open_PutsAPictureBackAsTheChip_AndStartsNoTypedSearch() => TestApp.RunAsync(async () =>
    {
        var app = new App(localizer);
        var picture = new ReferenceImage(new AiImage(new byte[] { 1 }, "image/png", "sunset.png"), "sunset.png");
        app.Bar.Text = "typed";
        var id = app.Sender.Add("Sunset", new SearchDefinition(string.Empty, Favorites, SortChoice.SearchDefault, Image: picture));

        await app.Manager.OpenAsync(id);

        Assert.Equal(string.Empty, app.Bar.Text);
        Assert.Same(picture, app.Bar.ReferenceImage);
        Assert.Same(picture, app.Source.ReferenceImage);
        Assert.Equal(Favorites, app.Source.Filters);
        Assert.True(app.Star.IsFilled);
        Assert.False(app.Star.IsModified);
    });

    [Fact]
    public Task SearchBar_WithTheStar_OpensThePopover_AndLogsNoBindingWarnings() => TestApp.RunAsync(async () =>
    {
        var warnings = new List<string>();
        var previous = Logger.Sink;
        Logger.Sink = new WarningSink(warnings);
        try
        {
            var app = new App(localizer);
            app.Bar.SaveButton = app.Star;
            app.Source.SetText("beach");
            var window = new Window { Content = new SearchBarView { DataContext = app.Bar }, Width = 500, Height = 300 };
            window.DataTemplates.Add(new FuncDataTemplate<SaveSearchButtonViewModel>((_, _) => new SaveSearchButtonView(), true));
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var star = ((SearchBarView)window.Content!).FindControl<ContentControl>("SaveSearchHost")!.GetVisualDescendants().OfType<Button>().First(button => button.Name == "StarButton");

            star.Flyout!.ShowAt(star);
            await TestWait.UntilAsync(() => app.Star.Form is not null, () => "the popover shows the form");
            Dispatcher.UIThread.RunJobs();
            var form = app.Star.Form!;
            form.Name = "Beach";
            await form.ConfirmCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();

            Assert.True(app.Star.IsFilled);
            window.Close();
        }
        finally
        {
            Logger.Sink = previous;
        }

        Assert.True(warnings.Count == 0, string.Join(Environment.NewLine, warnings));
    });

    private sealed class App
    {
        public App(Localizer localizer)
        {
            Source = new SearchResultSource(new LibraryItemsSource(Sender, new FakeBrowserSession(open: false), new ManualClock()), Sender);
            Bar = new SearchBarViewModel(Source, Sender, new NoPicker(), localizer, TimeSpan.FromMilliseconds(30));
            Manager = new SavedSearchManager(Sender, Dialogs, localizer, Notifications) { ShowSearch = Bar.ShowSearch };
            Star = new SaveSearchButtonViewModel(Source, Manager, localizer);
            Star.CloseRequested += (_, _) => Closes++;
        }

        public StoreSender Sender { get; } = new();

        public FakeSavedSearchDialogs Dialogs { get; } = new();

        public FakeNotifications Notifications { get; } = new();

        public SearchResultSource Source { get; }

        public SearchBarViewModel Bar { get; }

        public SavedSearchManager Manager { get; }

        public SaveSearchButtonViewModel Star { get; }

        public int Closes { get; private set; }
    }

    private sealed class NoPicker : IReferenceImagePicker
    {
        public Task<PickedImage?> PickAsync() => Task.FromResult<PickedImage?>(null);
    }

    internal sealed class WarningSink(List<string> messages) : ILogSink
    {
        public bool IsEnabled(LogEventLevel level, string area) => level >= LogEventLevel.Warning && area == LogArea.Binding;

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate)
            => Log(level, area, source, messageTemplate, []);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
        {
            if (IsEnabled(level, area))
            {
                messages.Add(string.Join(" | ", [messageTemplate, .. propertyValues.Select(value => value?.ToString())]));
            }
        }
    }
}

/// <summary>
/// Saved searches kept in memory, answering the saved-search use cases; searches return nothing.
/// </summary>
internal sealed class StoreSender : FakeSender
{
    public List<StoredSearch> Saved { get; } = [];

    public Exception? Failure { get; set; }

    /// <summary>Gets or sets a value indicating whether an opened search had a filter of a deleted field.</summary>
    public bool IsFieldGone { get; set; }

    /// <summary>Gets or sets the stored form of the opened search.</summary>
    public SavedSearchQuery? StoredQuery { get; set; }

    /// <summary>Gets the stored form the last update put back, or <see langword="null"/>.</summary>
    public SavedSearchQuery? PutBack { get; private set; }

    public int SearchCount { get; private set; }

    /// <summary>Gets or sets the count a saved text search finds; the length of its text unless set.</summary>
    public Func<StoredSearch, int> CountOf { get; set; } = saved => saved.Search.Text.Length;

    /// <summary>Gets or sets what counting throws, or <see langword="null"/>.</summary>
    public Exception? CountFailure { get; set; }

    /// <summary>Gets or sets a gate each count waits on (on the thread pool) after reading its value, or <see langword="null"/>.</summary>
    public SemaphoreSlim? CountGate { get; set; }

    /// <summary>Gets how many counts were asked for.</summary>
    public int CountRequests => Volatile.Read(ref countRequests);

    private int countRequests;

    public Id<SavedSearch> Add(string name, SearchDefinition search)
    {
        var id = Id<SavedSearch>.New();
        Saved.Add(new StoredSearch(id, name, search));
        return id;
    }

    public StoredSearch? Find(Id<SavedSearch> id) => Saved.FirstOrDefault(saved => saved.Id == id);

    protected override object? Handle(object request)
    {
        if (Failure is { } failure && request is SaveSearchCommand or UpdateSavedSearchCommand or RenameSavedSearchCommand or DeleteSavedSearchCommand)
        {
            throw failure;
        }

        switch (request)
        {
            case SearchMediaQuery or FindSimilarQuery:
                SearchCount++;
                return new MediaSearchResults([], 0, [], SearchMode.Hybrid, SemanticSearchStatus.Used);
            case SaveSearchCommand save when !SavedSearch.IsValidName(save.Name):
                return new SaveSearchResult(SaveSearchOutcome.InvalidName);
            case SaveSearchCommand save when Saved.Any(saved => SavedSearch.IsSameName(saved.Name, save.Name)):
                return new SaveSearchResult(SaveSearchOutcome.NameTaken);
            case SaveSearchCommand save:
                return new SaveSearchResult(SaveSearchOutcome.Saved, Add(save.Name.Trim(), save.Search));
            case UpdateSavedSearchCommand update when Find(update.Id) is { } found:
                Saved[Saved.IndexOf(found)] = found with { Search = update.Search };
                PutBack = update.Stored;
                return SaveSearchOutcome.Saved;
            case UpdateSavedSearchCommand:
                return SaveSearchOutcome.NotFound;
            case RenameSavedSearchCommand rename when Saved.Any(saved => saved.Id != rename.Id && SavedSearch.IsSameName(saved.Name, rename.Name)):
                return SaveSearchOutcome.NameTaken;
            case RenameSavedSearchCommand rename when Find(rename.Id) is { } found:
                Saved[Saved.IndexOf(found)] = found with { Name = rename.Name.Trim() };
                return SaveSearchOutcome.Saved;
            case RenameSavedSearchCommand:
                return SaveSearchOutcome.NotFound;
            case DeleteSavedSearchCommand delete:
                return Saved.RemoveAll(saved => saved.Id == delete.Id) > 0;
            case GetSavedSearchesQuery:
                return (IReadOnlyList<SavedSearchSummary>)[.. Saved.OrderBy(saved => saved.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(saved => new SavedSearchSummary(
                        saved.Id,
                        saved.Name,
                        saved.Search.Image is not null ? SavedSearchKind.Image : saved.Search.Similar is not null ? SavedSearchKind.Similar : SavedSearchKind.Text,
                        saved.Search.Image?.Name ?? saved.Search.Similar?.Name,
                        saved.Search.Similar?.ItemId,
                        saved.Search.Similar?.FileModifiedAt))];
            case CountSavedSearchQuery count:
                return Count(count.Id);
            case OpenSavedSearchQuery open:
                return Find(open.Id) is { } opened ? new OpenedSavedSearch(opened.Name, opened.Search, IsFieldGone) { Stored = StoredQuery } : null;
            default:
                return base.Handle(request);
        }
    }

    // Runs on the thread pool, as the panel counts there.
    private int? Count(Id<SavedSearch> id)
    {
        Interlocked.Increment(ref countRequests);
        var found = Find(id);
        int? value = found is { Search.Image: null, Search.Similar: null } ? CountOf(found) : null;
        if (CountGate is { } gate && !gate.Wait(TimeSpan.FromSeconds(30)))
        {
            throw new TimeoutException("The test never opened the count gate.");
        }

        return CountFailure is { } failure ? throw failure : value;
    }

    internal sealed record StoredSearch(Id<SavedSearch> Id, string Name, SearchDefinition Search);
}

/// <summary>
/// <see cref="ISavedSearchDialogs"/> answered by the test.
/// </summary>
internal sealed class FakeSavedSearchDialogs : ISavedSearchDialogs
{
    public Func<SavedSearchNameViewModel, Task>? OnName { get; set; }

    public bool DeleteAnswer { get; set; }

    public List<string> Questions { get; } = [];

    public async Task<bool> ShowNameAsync(SavedSearchNameViewModel name)
    {
        var answer = false;
        name.Answered += (_, saved) => answer = saved;
        if (OnName is { } act)
        {
            await act(name);
        }

        return answer;
    }

    public Task<bool> ConfirmDeleteAsync(DeleteSavedSearchViewModel confirmation)
    {
        Questions.Add(confirmation.Question);
        return Task.FromResult(DeleteAnswer);
    }
}

/// <summary>
/// Records the toasts.
/// </summary>
internal sealed class FakeNotifications : INotificationService
{
    public List<Notification> Raised { get; } = [];

    public void Notify(Notification notification) => Raised.Add(notification);
}
