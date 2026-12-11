using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.SavedSearches;
using MediaFileClassifier.Ui.Search.Popup;
using MediaFileClassifier.Ui.Search.Suggestions;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.UseCases.SavedSearches.GetSavedSearches;
using MediaFileClassifier.UseCases.SavedSearches.OpenSavedSearch;

namespace MediaFileClassifier.Ui.Tests.Search.Suggestions;

/// <summary>
/// The Saved searches section of the search popup (E09-S07-T02): its rows under an empty box and while typing, opening
/// one, and following the saved searches of the open library.
/// </summary>
public sealed class SavedSearchesSectionTests
{
    private readonly Localizer localizer = TestLocalizer.EnUs();
    private readonly SavedSender sender = new();
    private readonly FakeBrowserSession session = new();
    private readonly SavedSearchManager manager;

    public SavedSearchesSectionTests()
    {
        manager = new SavedSearchManager(sender, new FakeSavedSearchDialogs(), localizer, new FakeNotifications());
    }

    [Fact]
    public Task EmptyBox_ShowsFiveSavedSearches_UnderTheirHeader() => TestApp.RunAsync(async () =>
    {
        sender.Names = ["Alpha", "Beach videos", "Cats", "Dogs", "Eagles", "Foxes"];
        using var section = await CreateAsync();

        var rows = section.GetRows(new SearchPopupContext(string.Empty, 0));

        Assert.Equal(["Alpha", "Beach videos", "Cats", "Dogs", "Eagles"], rows.Select(row => row.Text));
        Assert.Equal("Saved searches", section.Header);
        Assert.Equal(SearchPopupOrder.Saved, section.Order);
        Assert.Equal("Saved search Alpha", rows[0].AutomationName);
    });

    [Fact]
    public Task Typing_ShowsThreeAtMost_WhoseNameHasAWordStartingWithIt_IgnoringCaseAndDiacritics() => TestApp.RunAsync(async () =>
    {
        sender.Names = ["Beach videos", "Summer beach", "Café", "Bee photos", "Best of", "Cats"];
        using var section = await CreateAsync();

        Assert.Equal(["Beach videos", "Summer beach", "Bee photos"], section.GetRows(new SearchPopupContext("be", 2)).Select(row => row.Text));
        Assert.Equal(["Café"], section.GetRows(new SearchPopupContext("CAFE", 4)).Select(row => row.Text));
        Assert.Empty(section.GetRows(new SearchPopupContext("zz", 2)));
    });

    [Fact]
    public Task ChoosingARow_OpensTheSavedSearch_AndClosesThePopup() => TestApp.RunAsync(async () =>
    {
        sender.Names = ["Alpha", "Beach videos"];
        using var section = await CreateAsync();
        var row = section.GetRows(new SearchPopupContext(string.Empty, 0))[1];

        var after = section.Activate(row, new SearchPopupContext(string.Empty, 0));

        Assert.Equal(SearchPopupAfter.Close, after);
        await TestWait.UntilAsync(() => sender.Opened.Count == 1, () => "the saved search opened");
        Assert.Equal(sender.Ids["Beach videos"], sender.Opened[0]);
    });

    [Fact]
    public Task TheList_FollowsChangesOfTheSavedSearches_AndTheLibrary() => TestApp.RunAsync(async () =>
    {
        sender.Names = ["Alpha"];
        using var section = await CreateAsync();
        Assert.Single(section.GetRows(new SearchPopupContext(string.Empty, 0)));

        sender.Names = ["Alpha", "Beta"];
        await manager.OpenAsync(Id<SavedSearch>.New());
        await TestWait.UntilAsync(() => section.GetRows(new SearchPopupContext(string.Empty, 0)).Count == 2, () => "two rows after a change");

        await session.SetCurrentAsync(null);
        await TestWait.UntilAsync(() => section.GetRows(new SearchPopupContext(string.Empty, 0)).Count == 0, () => "no rows without a library");
    });

    private async Task<SavedSearchesSection> CreateAsync()
    {
        var section = new SavedSearchesSection(sender, manager, localizer, session);
        await section.Loading;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return section;
    }

    private sealed class SavedSender : FakeSender
    {
        private readonly Dictionary<string, Id<SavedSearch>> ids = [];

        public IReadOnlyList<string> Names { get; set; } = [];

        public IReadOnlyDictionary<string, Id<SavedSearch>> Ids => ids;

        public List<Id<SavedSearch>> Opened { get; } = [];

        protected override object? Handle(object request)
        {
            switch (request)
            {
                case GetSavedSearchesQuery:
                    return (IReadOnlyList<SavedSearchSummary>)[.. Names.Select(name => new SavedSearchSummary(IdOf(name), name, SavedSearchKind.Text))];
                case OpenSavedSearchQuery open:
                    Opened.Add(open.Id);
                    return null;
                default:
                    return base.Handle(request);
            }
        }

        private Id<SavedSearch> IdOf(string name)
        {
            if (!ids.TryGetValue(name, out var id))
            {
                ids[name] = id = Id<SavedSearch>.New();
            }

            return id;
        }
    }
}
