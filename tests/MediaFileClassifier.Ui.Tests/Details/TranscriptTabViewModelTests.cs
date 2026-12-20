using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Transcripts;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.Ui.ViewModels.Details;
using MediaFileClassifier.UseCases.Analysis.AnalyzeItems;
using MediaFileClassifier.UseCases.Transcripts.GetItemTranscript;

namespace MediaFileClassifier.Ui.Tests.Details;

/// <summary>
/// Tests for <see cref="TranscriptTabViewModel"/> (E06-S09-T06): the lines, the header, Copy, the state pages and the
/// "Transcribe now" action.
/// </summary>
public sealed class TranscriptTabViewModelTests
{
    private readonly TranscriptSender sender = new();
    private readonly FakeTextClipboard clipboard = new();
    private readonly Id<MediaItem> item = Id<MediaItem>.New();

    [Fact]
    public async Task Load_Transcript_ShowsTheLinesWithTimesAndTheHeader()
    {
        sender.View = SpeechView("en", (0, "Hi everyone, welcome back."), (6, "Today we are at the beach."), (3726, "Goodbye."));
        var tab = Create();

        await tab.LoadAsync(item);

        Assert.True(tab.HasTranscript);
        Assert.False(tab.HasState);
        Assert.Equal(["0:00", "0:06", "1:02:06"], tab.Rows.Select(row => row.TimeText));
        Assert.Equal([0, 1, 2], tab.Rows.Select(row => row.Index));
        Assert.Equal("0:06, Today we are at the beach.", tab.Rows[1].AutomationName);
        Assert.Equal("English · 3 segments", tab.Header);
        Assert.Equal("Transcript, 3 segments", tab.ListName);
    }

    [Theory]
    [InlineData("en", 1, "English · 1 segment")]
    [InlineData("ru", 2, "Russian · 2 segments")]
    [InlineData("de", 2, "Detected: de · 2 segments")]
    [InlineData(null, 2, "Language not detected · 2 segments")]
    public async Task Header_NamesTheLanguage(string? language, int segments, string expected)
    {
        sender.View = SpeechView(language, [.. Enumerable.Range(0, segments).Select(index => (index * 5, $"Line {index}"))]);
        var tab = Create();

        await tab.LoadAsync(item);

        Assert.Equal(expected, tab.Header);
    }

    [Fact]
    public async Task ChoosingALine_RaisesSegmentChosen_WithItsIndexAndStart()
    {
        sender.View = SpeechView("en", (0, "First"), (14, "Second"));
        var tab = Create();
        await tab.LoadAsync(item);
        var chosen = new List<TranscriptRowViewModel>();
        tab.SegmentChosen += (_, row) => chosen.Add(row);

        tab.SelectedRow = tab.Rows[1];

        var row = Assert.Single(chosen);
        Assert.Equal(1, row.Index);
        Assert.Equal(TimeSpan.FromSeconds(14), row.Start);
    }

    [Fact]
    public async Task ShowSegment_SelectsTheLineWithoutRaisingSegmentChosen_AlsoBeforeTheTranscriptHasLoaded()
    {
        sender.View = SpeechView("en", (0, "First"), (14, "Second"), (30, "Third"));
        var tab = Create();
        var chosen = new List<TranscriptRowViewModel>();
        tab.SegmentChosen += (_, row) => chosen.Add(row);

        tab.ShowSegment(2);
        await tab.LoadAsync(item);

        Assert.Same(tab.Rows[2], tab.SelectedRow);
        Assert.Empty(chosen);

        // A later choice by the user still raises it; a new match replaces the selection, none clears it.
        tab.SelectedRow = tab.Rows[0];
        Assert.Single(chosen);
        tab.ShowSegment(1);
        Assert.Same(tab.Rows[1], tab.SelectedRow);
        tab.ShowSegment(null);
        Assert.Null(tab.SelectedRow);
        Assert.Single(chosen);
    }

    [Fact]
    public async Task ShowSegment_ForASegmentTheTranscriptLacks_SelectsNothing()
    {
        sender.View = SpeechView("en", (0, "First"));
        var tab = Create();
        await tab.LoadAsync(item);

        tab.ShowSegment(7);

        Assert.Null(tab.SelectedRow);
    }

    [Fact]
    public async Task Copy_PutsTimedLinesOnTheClipboard_AndConfirms()
    {
        sender.View = SpeechView("en", (0, "First"), (74, "Second"));
        var tab = Create();
        await tab.LoadAsync(item);

        await tab.CopyCommand.ExecuteAsync(null);

        Assert.Equal($"[0:00] First{Environment.NewLine}[1:14] Second", clipboard.Text);
        Assert.Equal("Copied", tab.CopyLabel);
    }

    [Theory]
    [InlineData(TranscriptTabState.NoSpeech, "No speech detected", false)]
    [InlineData(TranscriptTabState.NoAudio, "This video has no audio track", false)]
    [InlineData(TranscriptTabState.FfmpegMissing, "Transcripts need FFmpeg", true)]
    [InlineData(TranscriptTabState.NoModel, "Transcripts need a speech model", true)]
    [InlineData(TranscriptTabState.SwitchedOff, "Transcription is switched off.", false)]
    [InlineData(TranscriptTabState.NotYet, "This video hasn't been transcribed yet.", false)]
    [InlineData(TranscriptTabState.Failed, "Couldn't transcribe this video.", true)]
    public async Task Load_AStatePage_NamesTheStateAndNoLines(TranscriptTabState state, string title, bool warning)
    {
        sender.View = new ItemTranscriptView(state);
        var tab = Create();

        await tab.LoadAsync(item);

        Assert.True(tab.HasState);
        Assert.False(tab.HasTranscript);
        Assert.Empty(tab.Rows);
        Assert.Equal(title, tab.StateTitle);
        Assert.Equal(warning, tab.IsWarning);
    }

    [Theory]
    [InlineData(TranscriptTabState.NotYet, true, "Transcribe now")]
    [InlineData(TranscriptTabState.SwitchedOff, true, "Transcribe now")]
    [InlineData(TranscriptTabState.Failed, true, "Try again")]
    [InlineData(TranscriptTabState.NoSpeech, false, "Transcribe now")]
    [InlineData(TranscriptTabState.FfmpegMissing, false, "Transcribe now")]
    [InlineData(TranscriptTabState.NoModel, false, "Transcribe now")]
    public async Task TranscribeNow_IsOfferedWhereTheVideoCanBeQueued(TranscriptTabState state, bool offered, string label)
    {
        sender.View = new ItemTranscriptView(state);
        var tab = Create();

        await tab.LoadAsync(item);

        Assert.Equal(offered, tab.CanTranscribeNow);
        Assert.Equal(label, tab.TranscribeLabel);
    }

    [Fact]
    public async Task FfmpegMissing_OffersTheLinkAndTheFolder_AndNoModelOffersTheSettings()
    {
        var tab = Create();
        sender.View = new ItemTranscriptView(TranscriptTabState.FfmpegMissing);
        await tab.LoadAsync(item);
        Assert.True(tab.IsFfmpegMissing);
        Assert.False(tab.IsNoModel);
        Assert.Contains("Redo videos", tab.StateBody, StringComparison.Ordinal);

        sender.View = new ItemTranscriptView(TranscriptTabState.NoModel);
        await tab.LoadAsync(item);
        Assert.True(tab.IsNoModel);
        Assert.False(tab.IsFfmpegMissing);
    }

    [Fact]
    public async Task TranscribeNow_QueuesTheTranscriptAnalyzerOfTheVideoOnly()
    {
        sender.View = new ItemTranscriptView(TranscriptTabState.NotYet);
        var tab = Create();
        await tab.LoadAsync(item);

        await tab.TranscribeNowCommand.ExecuteAsync(null);

        var command = Assert.Single(sender.Queued);
        Assert.Equal([item], command.ItemIds);
        Assert.Equal([AnalyzerKeys.Transcript], command.Analyzers);
    }

    [Fact]
    public async Task LoadingNothing_ClearsTheTab()
    {
        sender.View = SpeechView("en", (0, "First"));
        var tab = Create();
        await tab.LoadAsync(item);

        await tab.LoadAsync(null);

        Assert.Equal(TranscriptTabState.None, tab.State);
        Assert.Empty(tab.Rows);
        Assert.False(tab.HasTranscript);
        Assert.False(tab.HasState);
    }

    [Fact]
    public async Task Load_QueryFails_ShowsNothingInsteadOfAWrongState()
    {
        sender.View = SpeechView("en", (0, "First"));
        var tab = Create();
        await tab.LoadAsync(item);
        sender.Failure = new InvalidOperationException("library closed");

        await tab.LoadAsync(item);

        Assert.Equal(TranscriptTabState.None, tab.State);
        Assert.Empty(tab.Rows);
    }

    private static ItemTranscriptView SpeechView(string? language, params (int Seconds, string Text)[] lines)
    {
        var id = Id<MediaItem>.New();
        var run = AnalysisRun.Start(id, AnalyzerKeys.Transcript, ModelRegistration.Create("local", "whisper", "1", null, null, DateTimeOffset.UnixEpoch), null, DateTimeOffset.UnixEpoch);
        var transcript = ItemTranscript.For(run, TranscriptKind.Speech, language, [.. lines.Select(line => (TimeSpan.FromSeconds(line.Seconds), TimeSpan.FromSeconds(line.Seconds + 4), line.Text))], DateTimeOffset.UnixEpoch);
        return new ItemTranscriptView(TranscriptTabState.Transcript, transcript);
    }

    private TranscriptTabViewModel Create() => new(sender, TestLocalizer.EnUs(), clipboard);

    private sealed class TranscriptSender : FakeSender
    {
        public ItemTranscriptView View { get; set; } = ItemTranscriptView.Empty;

        public Exception? Failure { get; set; }

        public List<AnalyzeItemsCommand> Queued { get; } = [];

        protected override object? Handle(object request)
        {
            switch (request)
            {
                case GetItemTranscriptQuery:
                    return Failure is { } failure ? throw failure : View;
                case AnalyzeItemsCommand command:
                    Queued.Add(command);
                    return Id<ProcessingJob>.New();
                default:
                    return base.Handle(request);
            }
        }
    }
}
