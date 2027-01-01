using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Analysis;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.UseCases.Analysis.AnalyzeScope;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Browsing.Selection;

namespace MediaFileClassifier.Ui.Tests.Analysis;

/// <summary>
/// Tests for <see cref="AnalysisCommands"/> and <see cref="AnalysisRunner"/>: the Analyze entries for the selection,
/// the Library entries, the question before a large run, and the offer when automatic analysis is switched on
/// (E06-S06-T01, T02).
/// </summary>
public sealed class AnalysisCommandsTests
{
    [Fact]
    public async Task ItemMenu_OffersAnalyzeAndTheOnlyWithSubmenu_ForASelection()
    {
        var bed = new Bed();
        await bed.Selection.ApplyAsync(1, SelectionGesture.Replace);

        var entries = bed.Menu.Build();

        Assert.Contains(entries.OfType<AppCommand>(), command => command.Id == AnalysisCommands.Analyze);
        var only = Assert.Single(entries.OfType<MenuSubmenu>());
        Assert.Equal(
            [AnalysisCommands.AnalyzeEmbedding, AnalysisCommands.AnalyzeDescriber, AnalysisCommands.AnalyzeOcr],
            only.Items.OfType<AppCommand>().Select(command => command.Id));
    }

    [Fact]
    public void ItemMenu_HasNoAnalyzeEntries_WithoutASelection()
    {
        var bed = new Bed();

        Assert.Empty(bed.Menu.Build());
    }

    [Fact]
    public async Task Analyze_QueuesTheSelectedItems_WithTheWholeProfile()
    {
        var bed = new Bed();
        await bed.Selection.ApplyAsync(2, SelectionGesture.Replace);
        await bed.Selection.ApplyAsync(4, SelectionGesture.Toggle);

        await bed.RunAsync(AnalysisCommands.Analyze);

        var command = Assert.Single(bed.Queued);
        Assert.Null(command.Analyzers);
        Assert.Equal(new HashSet<Id<MediaItem>> { bed.Source.Ids[2], bed.Source.Ids[4] }, ((AnalysisScope.ItemsScope)command.Scope).ItemIds.ToHashSet());
        Assert.Empty(bed.Dialogs.Questions);
    }

    [Theory]
    [InlineData(AnalysisCommands.AnalyzeEmbedding, AnalyzerKeys.Embedding)]
    [InlineData(AnalysisCommands.AnalyzeDescriber, AnalyzerKeys.Describer)]
    [InlineData(AnalysisCommands.AnalyzeOcr, AnalyzerKeys.Ocr)]
    public async Task AnalyzeOnly_QueuesTheSelection_WithThatAnalyzer(string commandId, string analyzer)
    {
        var bed = new Bed();
        await bed.Selection.ApplyAsync(3, SelectionGesture.Replace);

        await bed.RunAsync(commandId);

        Assert.Equal([analyzer], Assert.Single(bed.Queued).Analyzers);
    }

    [Fact]
    public async Task AnalyzePending_QueuesThePendingItems_UnderTheQuestionThreshold()
    {
        var bed = new Bed { Resolved = Items(3) };

        await bed.RunAsync(AnalysisCommands.AnalyzePending);

        var command = Assert.Single(bed.Queued);
        Assert.Equal(3, ((AnalysisScope.ItemsScope)command.Scope).ItemIds.Count);
        Assert.Equal("Analyze 3 pending items", bed.Descriptions.Single());
        Assert.Empty(bed.Dialogs.Questions);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task AnalyzeResults_AsksBeforeALargeRun_AndQueuesOnlyWhenConfirmed(bool confirm, int queued)
    {
        var bed = new Bed { Resolved = Items(AnalysisRunner.ConfirmFrom) };
        bed.Dialogs.Answer = confirm;

        await bed.RunAsync(AnalysisCommands.AnalyzeResults);

        Assert.Equal(queued, bed.Queued.Count);
        var question = Assert.Single(bed.Dialogs.Questions);
        Assert.Contains("500 items", question);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnalyzeResults_LargeRun_OffersStaging_AndQueuesAStagedJobOnlyWhenTicked(bool stage)
    {
        var bed = new Bed { Resolved = Items(AnalysisRunner.ConfirmFrom) };
        bed.Dialogs.Stage = stage;

        await bed.RunAsync(AnalysisCommands.AnalyzeResults);

        Assert.Single(bed.Dialogs.StageableQuestions);
        Assert.Equal(stage, Assert.Single(bed.Queued).Staged);
    }

    [Fact]
    public async Task AnalyzePending_LargeRun_DoesNotOfferStaging()
    {
        var bed = new Bed { Resolved = Items(AnalysisRunner.ConfirmFrom) };
        bed.Dialogs.Stage = true;

        await bed.RunAsync(AnalysisCommands.AnalyzePending);

        Assert.Single(bed.Dialogs.Questions);
        Assert.Empty(bed.Dialogs.StageableQuestions);
        Assert.False(Assert.Single(bed.Queued).Staged);
    }

    [Fact]
    public async Task Analyze_SmallRun_IsNeverStaged()
    {
        var bed = new Bed { Resolved = Items(3) };
        bed.Dialogs.Stage = true;

        await bed.RunAsync(AnalysisCommands.AnalyzeResults);

        Assert.False(Assert.Single(bed.Queued).Staged);
    }

    [Fact]
    public async Task AnalyzeResults_ShowsTheEstimate_WhenARateIsKnown()
    {
        var bed = new Bed { Resolved = Items(600), Rate = 10 };

        await bed.RunAsync(AnalysisCommands.AnalyzeResults);

        Assert.Contains("1 min", Assert.Single(bed.Dialogs.Questions));
    }

    [Fact]
    public async Task AnalyzeResults_ShowsTheCountOnly_WhenNoRateIsKnown()
    {
        var bed = new Bed { Resolved = Items(600), Rate = null };

        await bed.RunAsync(AnalysisCommands.AnalyzeResults);

        Assert.DoesNotContain("about", Assert.Single(bed.Dialogs.Questions));
    }

    // The items the user was asked about are queued, each with only its outdated analyzers.
    [Fact]
    public async Task Outdated_QueuesTheResolvedItems_WithTheirAnalyzers()
    {
        var id = Id<MediaItem>.New();
        var analyzers = new Dictionary<Id<MediaItem>, IReadOnlyList<string>> { [id] = [AnalyzerKeys.Ocr] };
        var bed = new Bed { Resolved = new AnalysisScopeItems([id], 1, 0, 0) { ItemAnalyzers = analyzers } };

        await bed.Runner.StartAsync(AnalysisScope.Outdated);

        var command = Assert.Single(bed.Queued);
        Assert.Equal([id], ((AnalysisScope.ItemsScope)command.Scope).ItemIds);
        Assert.Same(analyzers, command.ItemAnalyzers);
    }

    [Fact]
    public async Task Analyze_TellsTheUser_WhenThereIsNothingToAnalyze()
    {
        var bed = new Bed { Resolved = Items(0) };

        await bed.RunAsync(AnalysisCommands.AnalyzePending);

        Assert.Empty(bed.Queued);
        Assert.Equal(["There is nothing to analyze."], bed.Dialogs.Notices);
    }

    [Fact]
    public async Task Analyze_TellsTheUser_WhenBackgroundProcessingIsNotRunning()
    {
        var bed = new Bed { Resolved = Items(2), JobQueued = false };

        await bed.RunAsync(AnalysisCommands.AnalyzePending);

        Assert.Equal(["Background processing isn't running, so nothing was queued."], bed.Dialogs.Notices);
    }

    [Fact]
    public async Task OfferPending_QueuesTheBacklog_WithoutAskingAgain_WhenAccepted()
    {
        var bed = new Bed { PendingCount = 600, Resolved = Items(600) };

        await bed.Commands.OfferPendingAsync();

        var question = Assert.Single(bed.Dialogs.Questions);
        Assert.Contains("600 items", question);
        Assert.Equal(600, ((AnalysisScope.ItemsScope)Assert.Single(bed.Queued).Scope).ItemIds.Count);
    }

    [Fact]
    public async Task OfferPending_QueuesNothing_WhenDeclined()
    {
        var bed = new Bed { PendingCount = 4, Resolved = Items(4) };
        bed.Dialogs.Answer = false;

        await bed.Commands.OfferPendingAsync();

        Assert.Single(bed.Dialogs.Questions);
        Assert.Empty(bed.Queued);
    }

    [Fact]
    public async Task OfferPending_SaysNothing_WhenNothingIsPending()
    {
        var bed = new Bed { PendingCount = 0 };

        await bed.Commands.OfferPendingAsync();

        Assert.Empty(bed.Dialogs.Questions);
        Assert.Empty(bed.Queued);
    }

    private static AnalysisScopeItems Items(int count) =>
        new([.. Enumerable.Range(0, count).Select(_ => Id<MediaItem>.New())], count, 0);

    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(true, false, 1)]
    [InlineData(true, true, 1)]
    public async Task Analyze_LongVideos_AreAskedAboutBelowTheThreshold(bool confirm, bool reduce, int queued)
    {
        var bed = new Bed { Resolved = LongItems(1) };
        bed.Dialogs.Answer = confirm;
        bed.Dialogs.Reduce = reduce;
        await bed.RunAsync(AnalysisCommands.AnalyzeResults);

        var prompt = Assert.Single(bed.Dialogs.LongPrompts);
        Assert.StartsWith("1 long video may need about", prompt.Warning, StringComparison.Ordinal);
        Assert.Equal(["video0.mp4 · 1:00:00"], prompt.Videos);
        Assert.Equal("Use at most 16 frames for it this time", prompt.ReduceLabel);
        Assert.True(prompt.Stageable);
        Assert.Empty(bed.Dialogs.Questions);
        Assert.Equal(queued, bed.Queued.Count);
        if (queued > 0)
        {
            Assert.Equal(reduce, bed.Queued[0].ReduceLongVideos);
        }
    }

    [Fact]
    public async Task Analyze_ManyLongVideos_NamesFive_AndShowsBothEstimates()
    {
        var bed = new Bed { Resolved = LongItems(7), Rate = 1 };

        await bed.RunAsync(AnalysisCommands.AnalyzeResults);

        var prompt = Assert.Single(bed.Dialogs.LongPrompts);
        Assert.Equal(6, prompt.Videos.Count);
        Assert.Equal("and 2 more", prompt.Videos[^1]);
        Assert.StartsWith("7 long videos may need about", prompt.Warning, StringComparison.Ordinal);
        Assert.NotEqual(prompt.Message, prompt.ReducedMessage);
    }

    [Fact]
    public async Task OfferPending_WithALongVideo_StillAsksAboutIt()
    {
        var bed = new Bed { Resolved = LongItems(1), PendingCount = 1 };

        await bed.Commands.OfferPendingAsync();

        Assert.False(Assert.Single(bed.Dialogs.LongPrompts).Stageable);
        Assert.Single(bed.Queued);
    }

    [Fact]
    public async Task AnalyzeOnlyTranscript_DoesNotAskAboutLongVideos()
    {
        var bed = new Bed();
        var question = new LongVideoQuestion(new FakeEstimateSender(), bed.Dialogs, Localizer.Current);

        Assert.Null(await question.AskAsync(LongItems(1), [AnalyzerKeys.Transcript]));
        Assert.Null(await question.AskAsync(Items(3)));
        Assert.Empty(bed.Dialogs.LongPrompts);
    }

    private static AnalysisScopeItems LongItems(int videos)
    {
        var ids = Enumerable.Range(0, videos).Select(_ => Id<MediaItem>.New()).ToList();
        return new AnalysisScopeItems(ids, 0, videos, videos * 720L)
        {
            LongVideos = [.. ids.Select((id, index) => new LongVideo(id, $"video{index}.mp4", TimeSpan.FromHours(1), 720))],
        };
    }

    private sealed class FakeEstimateSender : FakeSender
    {
        protected override object? Handle(object request) => null;
    }

    private sealed class Bed
    {
        public Bed()
        {
            Source = new FakeResultSource(10);
            Selection = new SelectionModel(() => Source);
            Selection.KnownId = index => index >= 0 && index < Source.Ids.Count ? Source.Ids[index] : null;
            Selection.Reset(10);
            var sender = new BedSender(this);
            Runner = new AnalysisRunner(sender, Dialogs, Localizer.Current);
            Commands = new AnalysisCommands(sender, Runner, Selection, Dialogs, Localizer.Current, session: new FakeBrowserSession());
            Registry = new CommandRegistry([Commands], Localizer.Current, new FakeCapabilityGate());
            Menu = new BrowserContextMenu(Registry, Localizer.Current);
        }

        public Task RunAsync(string commandId)
        {
            Registry.Refresh();
            return Registry[commandId].ExecuteAsync();
        }

        public FakeResultSource Source { get; }

        public SelectionModel Selection { get; }

        public FakeAnalysisDialogs Dialogs { get; } = new();

        public AnalysisCommands Commands { get; }

        public AnalysisRunner Runner { get; }

        public CommandRegistry Registry { get; }

        public BrowserContextMenu Menu { get; }

        public List<AnalyzeScopeCommand> Queued { get; } = [];

        public List<string?> Descriptions { get; } = [];

        public AnalysisScopeItems Resolved { get; set; } = AnalysisScopeItems.Empty;

        public int PendingCount { get; set; }

        public double? Rate { get; set; }

        public bool JobQueued { get; set; } = true;

        private sealed class BedSender(Bed bed) : FakeSender
        {
            protected override object? Handle(object request)
            {
                switch (request)
                {
                    case ResolveItemSelectionQuery query:
                        return (IReadOnlyList<Id<MediaItem>>)[.. bed.Source.Ids.Where(query.Selection.Contains)];
                    case ResolveAnalysisScopeQuery { Scope: AnalysisScope.ItemsScope chosen }:
                        return new AnalysisScopeItems([.. chosen.ItemIds], chosen.ItemIds.Count, 0);
                    case ResolveAnalysisScopeQuery:
                        return bed.Resolved;
                    case GetAnalysisEstimateQuery estimate:
                        return GetAnalysisEstimateQueryHandler.Estimate(bed.Rate, estimate.Images, estimate.VideoFrames);
                    case CountLibraryItemsQuery:
                        return bed.PendingCount;
                    case AnalyzeScopeCommand command:
                        bed.Queued.Add(command);
                        bed.Descriptions.Add(command.Description);
                        return new AnalyzeScopeResult(
                            bed.JobQueued ? Id<ProcessingJob>.New() : null,
                            ((AnalysisScope.ItemsScope)command.Scope).ItemIds.Count);
                    default:
                        throw new NotSupportedException(request.GetType().Name);
                }
            }
        }
    }

    private sealed class FakeAnalysisDialogs : IAnalysisDialogs
    {
        public bool Answer { get; set; } = true;

        public bool Stage { get; set; }

        public List<string> Questions { get; } = [];

        public List<string> StageableQuestions { get; } = [];

        public List<string> Notices { get; } = [];

        public bool Reduce { get; set; }

        public List<LongVideoPrompt> LongPrompts { get; } = [];

        public Task<LongVideoAnswer> ConfirmLongVideosAsync(LongVideoPrompt prompt)
        {
            LongPrompts.Add(prompt);
            return Task.FromResult(new LongVideoAnswer(Answer, Answer && Stage, Answer && Reduce));
        }

        public Task<(bool Confirmed, bool Staged)> ConfirmStageableAsync(string message, string confirmLabel, string cancelLabel)
        {
            Questions.Add(message);
            StageableQuestions.Add(message);
            return Task.FromResult((Answer, Answer && Stage));
        }

        public Task<bool> ConfirmAsync(string message, string confirmLabel, string cancelLabel)
        {
            Questions.Add(message);
            return Task.FromResult(Answer);
        }

        public Task ShowAsync(string message)
        {
            Notices.Add(message);
            return Task.CompletedTask;
        }
    }
}
