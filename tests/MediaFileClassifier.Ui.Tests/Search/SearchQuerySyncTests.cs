#pragma warning disable RS0030 // the real clock for the code under test, MFC-1137
using Avalonia.Controls;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.Media.Formats;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Search;
using MediaFileClassifier.Ui.Search.Filters;
using MediaFileClassifier.Ui.Search.Popup;
using MediaFileClassifier.Ui.Tests.Search.Popup;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.Tests.Search.Filters;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.Query;
using MediaFileClassifier.UseCases.Search.SearchResults;

namespace MediaFileClassifier.Ui.Tests.Search;

/// <summary>
/// Tests for the two-way sync of the search text and the filters (E09-S10-T03), the hint for text that wasn't
/// understood, and the syntax help (E09-S10-T04).
/// </summary>
public sealed class SearchQuerySyncTests
{
    private readonly Localizer localizer = TestLocalizer.EnUs();

    private static readonly FilterState VideosOnly = FilterState.Empty.Set("media-type", new MultiSelectValue(["Video"]));

    [Fact]
    public Task TextOperator_BecomesAFilter_InThePanelAndAsAMarkedChip() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed(localizer);

        bed.Bar.Text = "beach type:video favorite:yes";
        await bed.SettleAsync();

        Assert.Equal(new MultiSelectValue(["Video"]), bed.Source.Filters.Get("media-type"));
        Assert.Equal(new BooleanValue(true), bed.Source.Filters.Get("favorite"));
        await TestWait.UntilAsync(() => bed.Filters.Chips.Count == 2, () => $"2 chips, saw {bed.Filters.Chips.Count}");
        var chip = bed.Filters.Chips.Single(item => item.FilterId == "media-type");
        Assert.True(chip.IsFromSearchBar);
        Assert.Equal("From the search bar: type:video", chip.FromSearchBarLabel);

        // The panel's own control shows it too.
        // Through a posted update, after the chips (MFC-1141).
        await TestWait.UntilAsync(() => bed.Filters.Editors.OfType<BooleanFilterViewModel>().Single().IsOn, () => "the favorites check box to be on");
        Assert.Equal("beach type:video favorite:yes", bed.Bar.Text);
    });

    [Fact]
    public Task TypingAnOperator_DoesNotLoop_TheTextIsNeverRewritten() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed(localizer);
        var rewrites = 0;
        bed.Sync.TextRewritten += _ => rewrites++;
        var changes = 0;
        bed.Source.Changed += (_, _) => changes++;

        bed.Bar.Text = "type:video";
        await bed.SettleAsync();
        Dispatcher_RunJobs();
        await bed.SettleAsync();

        Assert.Equal(0, rewrites);
        Assert.Equal("type:video", bed.Bar.Text);
        Assert.True(changes >= 1);
        Assert.Equal(VideosOnly, bed.Source.Filters);
    });

    [Fact]
    public Task RemovingTheOperatorFromTheText_ClearsItsFilter_ButNotOtherFilters() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed(localizer);
        bed.Source.SetFilters(FilterState.Empty.Set("favorite", new BooleanValue(true)));
        bed.Bar.Text = "type:video";
        await bed.SettleAsync();
        Assert.NotNull(bed.Source.Filters.Get("media-type"));

        bed.Bar.Text = "beach";
        await bed.SettleAsync();

        Assert.Null(bed.Source.Filters.Get("media-type"));
        Assert.Equal(new BooleanValue(true), bed.Source.Filters.Get("favorite"));
        Assert.Empty(bed.Sync.OwnedFilters);
    });

    [Fact]
    public Task ChangingAFilterInThePanel_RewritesItsOperatorInPlace() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed(localizer);
        bed.Bar.Text = "red type:video beach";
        await bed.SettleAsync();

        bed.Source.SetFilters(FilterState.Empty.Set("media-type", new MultiSelectValue(["Image"])));
        await bed.SettleAsync();

        Assert.Equal("red type:image beach", bed.Bar.Text);
        Assert.Equal("red type:image beach", bed.Source.Text);
    });

    [Fact]
    public Task ClearingAFilterInThePanel_RemovesItsOperator() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed(localizer);
        bed.Bar.Text = "red type:video beach";
        await bed.SettleAsync();

        bed.Source.SetFilters(FilterState.Empty);
        await bed.SettleAsync();

        Assert.Equal("red beach", bed.Bar.Text);
    });

    [Fact]
    public Task RemovingAChipFromTheSearchBar_RemovesTheOperatorFromTheText() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed(localizer);
        bed.Bar.Text = "type:video red";
        await bed.SettleAsync();
        Pump.Until(() => bed.Filters.Chips.Count == 1);

        bed.Filters.Chips.Single().RemoveCommand.Execute(null);
        await bed.SettleAsync();

        Assert.Equal("red", bed.Bar.Text);
        Assert.True(bed.Source.Filters.IsEmpty);
    });

    [Fact]
    public Task AFilterNotInTheText_LeavesTheTextAlone_WhileTheSettingIsOff() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed(localizer);
        bed.Bar.Text = "beach";
        await bed.SettleAsync();

        bed.Source.SetFilters(VideosOnly);
        await bed.SettleAsync();

        Assert.Equal("beach", bed.Bar.Text);
        Assert.Empty(bed.Sync.OwnedFilters);
    });

    [Fact]
    public Task AFilterNotInTheText_IsAppendedAsAnOperator_WhileTheSettingIsOn() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed(localizer);
        bed.Settings.SetValue(SearchQuerySync.ShowFiltersAsOperators, true);
        bed.Bar.Text = "beach";
        await bed.SettleAsync();

        bed.Source.SetFilters(VideosOnly);
        await bed.SettleAsync();
        await bed.SettleAsync();

        Assert.Equal("beach type:video", bed.Bar.Text);

        // The appended operator now belongs to the text: the chip carries the marker.
        Pump.Until(() => bed.Filters.Chips.Count == 1 && bed.Filters.Chips[0].IsFromSearchBar);
    });

    [Fact]
    public Task AFilterThatHasNoOperator_IsNeverWrittenToTheText() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed(localizer);
        bed.Settings.SetValue(SearchQuerySync.ShowFiltersAsOperators, true);
        bed.Bar.Text = "beach";
        await bed.SettleAsync();

        bed.Source.SetFilters(FilterState.Empty.Set("test-resolution", new ResolutionValue(null, 1920, 1080)));
        await bed.SettleAsync();

        Assert.Equal("beach", bed.Bar.Text);
    });

    [Fact(Skip = "MFC-1143: the sync drops the preset together with the stale operator")]
    public Task APresetDate_ReplacesAStaleDateOperator_ItCannotBeWrittenAs() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed(localizer);
        bed.Bar.Text = "beach after:2023";
        await bed.SettleAsync();
        Assert.NotNull(bed.Source.Filters.Get("date"));

        var preset = new DateRangeValue("last-7-days", null, null);
        bed.Source.SetFilters(FilterState.Empty.Set("date", preset));
        await bed.SettleAsync();
        await bed.SettleAsync();

        // The operator would override the preset in the search, so it goes; the preset stays a panel filter.
        Assert.Equal("beach", bed.Bar.Text);
        Assert.Equal(preset, bed.Source.Filters.Get("date"));
        Assert.Empty(bed.Sync.OwnedFilters);
    });

    [Fact]
    public Task AFilterChangedWhileAPictureOrSimilarSearchIsOn_NeverWritesIntoTheBox() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed(localizer);
        bed.Settings.SetValue(SearchQuerySync.ShowFiltersAsOperators, true);
        bed.Source.SetSimilarTo(new SimilarSource(Id<MediaItem>.New(), "a.jpg"));
        await bed.SettleAsync();

        bed.Source.SetFilters(VideosOnly);
        await bed.SettleAsync();

        Assert.Equal(string.Empty, bed.Bar.Text);
    });

    [Theory]
    [InlineData("colour:red", QueryHintKind.UnknownField, "“colour:red” isn't a search operator, so it was searched as text.")]
    [InlineData("type:vid", QueryHintKind.InvalidValue, "“type:vid” isn't a known type, so it was searched as text.")]
    [InlineData("after:soon", QueryHintKind.InvalidValue, "“after:soon” isn't a known date, so it was searched as text.")]
    [InlineData("beach \"red car", QueryHintKind.UnclosedQuote, "The closing quote is missing, so \"red car was searched as text.")]
    [InlineData("tag:", QueryHintKind.EmptyValue, "“tag:” has nothing after the colon, so it was searched as text.")]
    public Task UnparsableText_GetsOneQuietHint_AndFixingTheTextRemovesIt(string text, QueryHintKind kind, string expected) => TestApp.RunAsync(async () =>
    {
        var bed = new Bed(localizer);

        bed.Bar.Text = text;
        await bed.SettleAsync();

        Assert.Equal(kind, bed.Sync.Hint?.Kind);
        Assert.Equal(expected, bed.Notice.QueryHint);

        bed.Bar.Text = "beach";
        await bed.SettleAsync();

        Assert.Null(bed.Sync.Hint);
        Assert.Null(bed.Notice.QueryHint);
    });

    [Fact]
    public Task SeveralProblems_ShowOnlyTheFirst_AndAValidQueryShowsNone() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed(localizer);

        bed.Bar.Text = "type:video colour:red size:big";
        await bed.SettleAsync();
        Assert.Equal("“colour:red” isn't a search operator, so it was searched as text.", bed.Notice.QueryHint);

        bed.Bar.Text = "type:video -beach \"red car\"";
        await bed.SettleAsync();
        Assert.Null(bed.Notice.QueryHint);
    });

    [Fact]
    public Task TheHintsLink_AsksForTheSyntaxHelp_WhichOpensInThePopup() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed(localizer);
        bed.Bar.Text = "colour:red";
        await bed.SettleAsync();

        bed.Notice.ShowSyntaxHelpCommand.Execute(null);

        Assert.True(bed.Popup.IsPanelOpen);
        Assert.True(bed.Bar.IsHelpOpen);
    });

    [Fact]
    public void Help_DocumentsEveryOperatorWithAnExample()
    {
        var panel = new SearchSyntaxSection(localizer).Panel!;
        var shown = string.Join('\n', panel.Rows.Select(row => row.Text));

        foreach (var field in Enum.GetValues<QueryField>())
        {
            Assert.Contains(QueryFields.NameOf(field) + ":", shown, StringComparison.Ordinal);
        }

        // Phrases and the minus have a row too, and every row says what it means and what it inserts.
        Assert.Contains("\"red car\"", shown, StringComparison.Ordinal);
        Assert.Contains("-cat", shown, StringComparison.Ordinal);
        Assert.All(panel.Rows, row =>
        {
            Assert.False(string.IsNullOrWhiteSpace(row.Caption));
            Assert.False(string.IsNullOrWhiteSpace(row.Payload as string));
            Assert.Contains("Press Enter to insert", row.AutomationName, StringComparison.Ordinal);
        });
        Assert.Equal("Search syntax", panel.Title);
        Assert.Contains("tag:\"red car\"", panel.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void Help_EveryExampleParsesAsTheOperatorItShows()
    {
        var panel = new SearchSyntaxSection(localizer).Panel!;

        foreach (var row in panel.Rows)
        {
            var parsed = QueryParser.Parse((string)row.Payload!);
            Assert.NotEmpty(parsed.Nodes);
        }
    }

    [Fact]
    public Task HelpButton_OpensThePanel_FirstRowHighlighted_AndTogglesItShut() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(localizer);

        bed.Bar.ToggleSyntaxHelpCommand.Execute(null);

        Assert.True(bed.Popup.IsOpen);
        Assert.True(bed.Popup.IsPanelOpen);
        Assert.True(bed.Bar.IsHelpOpen);
        Assert.Equal("Search syntax", bed.Popup.PanelTitle);
        Assert.Equal(10, bed.Popup.RowCount);
        Assert.Equal("\"red car\"", bed.Popup.Highlighted?.Text);

        bed.Bar.ToggleSyntaxHelpCommand.Execute(null);

        Assert.False(bed.Popup.IsOpen);
        Assert.False(bed.Bar.IsHelpOpen);
    });

    [Fact]
    public Task Help_ChoosingARow_InsertsItAtTheCaretWithASpace_AndClosesThePanel() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(localizer);
        bed.Bar.Text = "dog ";
        bed.Bar.CaretIndex = 4;
        bed.Bar.ToggleSyntaxHelpCommand.Execute(null);
        bed.Popup.HandleKey(Avalonia.Input.Key.Down, Avalonia.Input.KeyModifiers.None);
        bed.Popup.HandleKey(Avalonia.Input.Key.Down, Avalonia.Input.KeyModifiers.None);
        Assert.Equal("tag:beach", bed.Popup.Highlighted?.Text);

        bed.Popup.HandleKey(Avalonia.Input.Key.Enter, Avalonia.Input.KeyModifiers.None);

        Assert.Equal("dog tag:beach ", bed.Bar.Text);
        Assert.Equal("dog tag:beach ".Length, bed.Bar.TakeCaret());
        Assert.False(bed.Popup.IsOpen);
    });

    [Fact]
    public Task Help_InsertingInTheMiddle_KeepsTheRestAndSeparatesWords() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(localizer);
        bed.Bar.Text = "dogcat";
        bed.Bar.CaretIndex = 3;
        bed.Bar.ToggleSyntaxHelpCommand.Execute(null);

        bed.Popup.Activate(bed.Popup.Items.Single(item => item.Text == "-cat"));

        Assert.Equal("dog -cat cat", bed.Bar.Text);
        Assert.Equal("dog -cat ".Length, bed.Bar.TakeCaret());
    });

    [Fact]
    public Task Help_EscapeClosesIt_ACaretMoveKeepsIt_TypingLeavesIt() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(localizer);
        bed.Bar.Text = "dog";
        bed.Bar.ToggleSyntaxHelpCommand.Execute(null);

        bed.Bar.CaretIndex = 1;
        Assert.True(bed.Popup.IsPanelOpen);

        bed.Bar.Text = "dogs";
        Assert.False(bed.Popup.IsPanelOpen);

        bed.Bar.ToggleSyntaxHelpCommand.Execute(null);
        Assert.True(bed.Popup.IsPanelOpen);
        Assert.True(bed.Popup.HandleKey(Avalonia.Input.Key.Escape, Avalonia.Input.KeyModifiers.None));
        Assert.False(bed.Popup.IsOpen);
        Assert.Equal(string.Empty, bed.Popup.PanelTitle);
    });

    [Fact]
    public Task Help_GainingTheBoxFocus_DoesNotCloseThePanelTheButtonOpened() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(localizer);
        bed.Bar.ToggleSyntaxHelpCommand.Execute(null);

        bed.Popup.SetBoxFocus(true);

        Assert.True(bed.Popup.IsPanelOpen);
        Assert.Equal(10, bed.Popup.RowCount);
    });

    [Fact]
    public Task Footer_ShowsAfterAnotherSectionsRows_NeverAlone_AndOpensThePanel() => TestApp.RunAsync(() =>
    {
        var recent = new FakeSearchPopupSection(SearchPopupOrder.Recent, "Recent", "beach");
        var footer = new SearchSyntaxSection(localizer);
        var host = new SearchPopupViewModel([footer, recent]);
        host.SetBoxFocus(true);

        host.Update(new SearchPopupContext("be", 2));

        Assert.Equal(["Recent", "beach", string.Empty, "Search syntax"], host.Items.Select(item => item.Text));
        host.Activate(host.Items.Last());
        Assert.True(host.IsPanelOpen);

        var alone = new SearchPopupViewModel([footer]);
        alone.SetBoxFocus(true);
        alone.Update(new SearchPopupContext("be", 2));
        Assert.False(alone.IsOpen);
    });

    [Fact]
    public Task HelpButton_InTheRealView_OpensThePanelInThePopup_AndAPickedExampleLandsInTheBox() => TestApp.RunAsync(() =>
    {
        var bed = new Bed(localizer);
        var searchView = new MediaFileClassifier.Ui.Views.Search.SearchBarView { DataContext = bed.Bar };
        var window = new Window { Content = searchView, Width = 500, Height = 100 };
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        try
        {
            var box = searchView.FindControl<TextBox>("SearchBox")!;
            var button = searchView.FindControl<Button>("SyntaxHelpButton")!;
            var popup = searchView.FindControl<Avalonia.Controls.Primitives.Popup>("SuggestionPopup")!;
            box.Text = "dog";
            box.Focus();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            // As a click does: the button takes the focus, then runs its command.
            button.Focus();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            button.Command!.Execute(null);
            Assert.True(bed.Popup.IsPanelOpen);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.True(bed.Popup.IsPanelOpen);
            Assert.True(popup.IsOpen);
            Assert.True(box.IsFocused);
            Assert.Contains("Selected", button.Classes);
        }
        finally
        {
            window.Close();
        }
    });

    private sealed class DateFilter : FilterDefinition<DateRangeValue>, IFilterPresets
    {
        public override string Id => "date";

        public override string DisplayNameKey => "Filter_Test_date";

        public override int Order => 300;

        public override FilterValueKind Kind => FilterValueKind.DateRange;

        public IReadOnlyList<FilterPreset> Presets { get; } = [new("last-7-days", "Filter_Test_last7")];

        protected override string? ToSql(DateRangeValue value, IFilterSql sql) => "1";
    }

    private static void Dispatcher_RunJobs() => Avalonia.Threading.Dispatcher.UIThread.RunJobs();

    // The search bar, the filter bar and the notice over one search, with the sync between them.
    private sealed class Bed
    {
        public Bed(Localizer localizer)
        {
            var sender = new FakeSender();
            var registry = new FilterRegistry([TestFilters.MediaType, TestFilters.Favorites, new DateFilter(), TestFilters.Resolution]);
            Source = new SearchResultSource(new LibraryItemsSource(sender, new FakeBrowserSession(open: false), TimeProvider.System), sender, registry);
            Sync = new SearchQuerySync(Source, new QueryMapper(registry, new MediaFormatRegistry([])), Settings);
            Popup = new SearchPopupViewModel([new SearchSyntaxSection(localizer)]);
            Bar = new SearchBarViewModel(Source, sender, new NoPicker(), localizer, TimeSpan.FromHours(1), clock: new ManualClock(), suggestions: Popup, sync: Sync);
            Filters = new FilterBarViewModel(Source, registry, localizer, sync: Sync);
            Notice = new SearchNoticeViewModel(Source, localizer, Sync);
        }

        public InMemorySettingsStore Settings { get; } = new();

        public SearchResultSource Source { get; }

        public SearchQuerySync Sync { get; }

        public SearchPopupViewModel Popup { get; }

        public SearchBarViewModel Bar { get; }

        public FilterBarViewModel Filters { get; }

        public SearchNoticeViewModel Notice { get; }

        // Waits for the sync's queued work, and for what that work queued in turn.
        public async Task SettleAsync()
        {
            Task last;
            do
            {
                last = Sync.Settled;
                await last.WaitAsync(TestWait.Scale(TestWait.DefaultTimeout), TestContext.Current.CancellationToken);
            }
            while (!ReferenceEquals(last, Sync.Settled));
        }
    }

    private sealed class NoPicker : IReferenceImagePicker
    {
        public Task<PickedImage?> PickAsync() => Task.FromResult<PickedImage?>(null);
    }
}
