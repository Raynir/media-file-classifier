#pragma warning disable RS0030 // wall-clock reads in test data or the real clock for the code under test, MFC-1137
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.AI;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Errors;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Frames;
using MediaFileClassifier.Infrastructure.Abstractions.Images;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Media.Frames;
using MediaFileClassifier.Infrastructure.Tests.Import;
using MediaFileClassifier.Infrastructure.Tests.Media;
using MediaFileClassifier.Testing.AI;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Media;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Analysis.AnalyzeItems;
using MediaFileClassifier.UseCases.Analysis.GetAnalysisProfile;
using MediaFileClassifier.UseCases.Analysis.GetDescriberFields;
using MediaFileClassifier.UseCases.Analysis.Pipeline;
using MediaFileClassifier.UseCases.Analysis.UpdateAnalysisProfile;
using MediaFileClassifier.UseCases.Import.RetryFailedItems;
using MediaFileClassifier.UseCases.Libraries.CheckFolderAvailability;
using MediaFileClassifier.UseCases.Maintenance.RedoPictures;
using MediaFileClassifier.UseCases.Metadata;
using MediaFileClassifier.UseCases.Review.ReanalyzeItems;
using MediaFileClassifier.UseCases.Review.ReviewItems;
using MediaFileClassifier.UseCases.Review.UndoReviewAction;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Infrastructure.Tests.Analysis;

/// <summary>
/// Tests for the analysis pipeline (E06-S01-T03 to T05): items imported into a real library and analyzed by the real
/// scheduler with fake providers, so no model is needed. Success, partial failure, cancellation and unavailable providers.
/// </summary>
public sealed class AnalysisPipelineTests : IAsyncDisposable
{
    private ImportTestBed? bed;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        if (bed is not null)
        {
            await bed.DisposeAsync();
        }
    }

    [Fact]
    public async Task FullProfile_OnTheSampleImages_StoresEveryResultWithProvenance()
    {
        var describer = new FakeImageDescriber(describe: (_, _) => new ImageDescription(
            "A title",
            "A description.",
            "A summary.",
            [.. Enumerable.Range(0, 30).Select(index => $"tag {index}")],
            ["dog"],
            ["beach"],
            ["running"],
            ["joy"]));
        var ocr = new FakeOcrProvider(recognize: _ => "HELLO");
        var items = await ImportAsync(
            [new FakeEmbeddingProvider(), describer, ocr],
            SampleMedia.JpegWithExif,
            SampleMedia.JpegWithIccAndOffset,
            SampleMedia.PngWithAlpha,
            SampleMedia.WebP,
            SampleMedia.StaticGif,
            SampleMedia.ImageWithText);

        await AnalyzeAsync(items);

        foreach (var item in items)
        {
            var stored = await bed!.Library.Items.GetAsync(item.Id, Token);
            Assert.Equal(MediaItemStatus.Indexed, stored!.Status);
            var states = await bed.Library.AnalyzerStates.GetForItemAsync(item.Id, Token);
            Assert.Equal(4, states.Count);
            Assert.Equal(AnalyzerStatus.NotApplicable, states.Single(state => state.Analyzer == AnalyzerKeys.Transcript).Status);
            Assert.All(states.Where(state => state.Analyzer != AnalyzerKeys.Transcript), state => Assert.Equal(AnalyzerStatus.Done, state.Status));
            Assert.Single(await bed.Library.Embeddings.GetAsync(item.Id, Token));

            var metadata = await bed.Library.Metadata.GetAsync(item.Id, Token);
            var describerRun = Assert.Single(metadata.Runs, run => run.Analyzer == AnalyzerKeys.Describer);
            Assert.Equal(describer.Model.ProviderId, describerRun.ProviderId);
            Assert.Equal("fake-1", describerRun.PromptVersion);
            Assert.Equal(describerRun.Id, states.Single(state => state.Analyzer == AnalyzerKeys.Describer).RunId);
            Assert.Equal("A title", metadata.GetEffectiveValue(DescriptiveField.Title)?.Value.Text);
            Assert.Equal(["dog"], metadata.GetEffectiveValue(DescriptiveField.Objects)?.Value.Items);
            Assert.Equal(AnalysisProfile.DefaultMaxTags, metadata.GetEffectiveTags().Count);
            Assert.Equal("HELLO", metadata.GetEffectiveValue(DescriptiveField.OcrText)?.Value.Text);
        }

        Assert.Equal(items.Count, describer.Calls);
        var models = await bed!.Library.Models.GetAllAsync(Token);
        Assert.Contains(models, model => describer.Model.Matches(model));
        Assert.Contains(models, model => ocr.Model.Matches(model));

        // One entry of the edit history per analyzer, with the job that ran them.
        var logged = await bed.Library.MetadataHistory.GetOperationsAsync([MetadataOperationKind.Analysis], 0, 100, Token);
        Assert.NotNull(Assert.Single(logged.Select(operation => operation.JobId).Distinct()));
        Assert.Single(logged, operation => operation.Detail?.Analyzer == AnalyzerKeys.Describer || operation.ItemCount == items.Count);
    }

    [Fact]
    public async Task Describer_NormalisesTags_BeforeStoringThem()
    {
        var describer = new FakeImageDescriber(describe: (_, _) => new ImageDescription(
            "A title",
            "A description.",
            "A summary.",
            ["Dogs", "dog", " Dog ", "photo", "Beaches"],
            [],
            [],
            [],
            []));
        var items = await ImportAsync([new FakeEmbeddingProvider(), describer], SampleMedia.JpegWithExif);

        await AnalyzeAsync(items);

        var metadata = await bed!.Library.Metadata.GetAsync(items[0].Id, Token);
        Assert.Equal(["dog", "beach"], metadata.GetEffectiveTags().Select(tag => tag.Tag.Value));
    }

    [Fact]
    public async Task Describer_StoresTheRussianFormsItWrote_ThroughNormalisation()
    {
        var describer = new FakeImageDescriber(describe: (_, _) => new ImageDescription(
            "Dog on a beach",
            "A description.",
            "A summary.",
            ["Dogs", "beach", "sand"],
            [],
            [],
            [],
            [])
        {
            TitleRu = "Собака на пляже",
            TagsRu = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["dogs"] = "Собака", ["beach"] = "Beach" },
        });
        var items = await ImportAsync([new FakeEmbeddingProvider(), describer], SampleMedia.JpegWithExif);

        await AnalyzeAsync(items);

        var metadata = await bed!.Library.Metadata.GetAsync(items[0].Id, Token);
        Assert.Equal("Собака на пляже", metadata.GetEffectiveValue(DescriptiveField.Title)?.Value.OtherForm);
        var tags = metadata.GetEffectiveTags().ToDictionary(tag => tag.Tag.Value);
        Assert.Equal(("собака", false), (tags["dog"].OtherForm, tags["dog"].IsOtherFormDerived));

        // A form equal to the tag isn't one: the dictionary's is used, marked as derived.
        Assert.Equal(("пляж", true), (tags["beach"].OtherForm, tags["beach"].IsOtherFormDerived));
        Assert.Equal(("песок", true), (tags["sand"].OtherForm, tags["sand"].IsOtherFormDerived));
    }

    [Fact]
    public async Task Animation_WithASingleImageDescriber_KeepsTheRussianForms_WhenMerging()
    {
        var describer = new FakeImageDescriber(describe: (image, _) => new ImageDescription(
            $"Title of {image.Name}",
            "A description.",
            "A summary.",
            ["Dogs", "ball"],
            [],
            [],
            [],
            [])
        {
            TitleRu = $"Кадр {image.Name}",
            TagsRu = new Dictionary<string, string> { ["Dogs"] = "пёсик" },
        });
        var items = await ImportAsync([new FakeEmbeddingProvider(), describer], SampleMedia.AnimatedGif);

        await AnalyzeAsync(items, [AnalyzerKeys.Describer]);

        var metadata = await bed!.Library.Metadata.GetAsync(items[0].Id, Token);
        Assert.StartsWith("Кадр frame ", metadata.GetEffectiveValue(DescriptiveField.Title)?.Value.OtherForm, StringComparison.Ordinal);
        var tags = metadata.GetEffectiveTags().ToDictionary(tag => tag.Tag.Value);
        Assert.Equal(("пёсик", false), (tags["dog"].OtherForm, tags["dog"].IsOtherFormDerived));
        Assert.True(tags["ball"].IsOtherFormDerived);
    }

    [Fact]
    public async Task Describer_StoresOnlyTheFieldsItDeclares()
    {
        var describer = new FakeImageDescriber(
            describe: (_, _) => FullDescription("A title"),
            supportedFields: DescriberFields.Description | DescriberFields.Tags | DescriberFields.Objects);
        var items = await ImportAsync([new FakeEmbeddingProvider(), describer], SampleMedia.JpegWithExif);

        await AnalyzeAsync(items);

        var metadata = await bed!.Library.Metadata.GetAsync(items[0].Id, Token);
        Assert.Equal(
            [DescriptiveField.Description, DescriptiveField.Objects],
            metadata.GetEffectiveValues().Where(value => value.Source == MetadataSource.AI).Select(value => value.Field).Order());
        Assert.Equal(["dog"], metadata.GetEffectiveTags().Select(tag => tag.Tag.Value));
    }

    [Fact]
    public async Task SwitchingDescriber_ChangesWhichFieldsArePopulated()
    {
        var full = new FakeImageDescriber(describe: (_, _) => FullDescription("Full"), modelName: "full");
        var captioner = new FakeImageDescriber(
            describe: (_, _) => FullDescription("Captioner"),
            modelName: "captioner",
            supportedFields: DescriberFields.Description | DescriberFields.Objects);
        var items = await ImportAsync([new FakeEmbeddingProvider(), full, captioner], SampleMedia.JpegWithExif);
        await UseDescriberAsync(full);
        await AnalyzeAsync(items);

        await UseDescriberAsync(captioner);
        await AnalyzeAsync(items, [AnalyzerKeys.Describer]);

        Assert.Equal(AnalyzerStatus.Done, (await StateAsync(items[0], AnalyzerKeys.Describer)).Status);
        var metadata = await bed!.Library.Metadata.GetAsync(items[0].Id, Token);
        Assert.Equal(
            [DescriptiveField.Description, DescriptiveField.Objects],
            metadata.GetEffectiveValues().Where(value => value.Source == MetadataSource.AI).Select(value => value.Field).Order());
        Assert.Equal("Captioner description.", metadata.GetEffectiveValue(DescriptiveField.Description)?.Value.Text);
        Assert.Empty(metadata.GetEffectiveTags());
        Assert.Equal(DescriberFields.Description | DescriberFields.Objects, await bed.Sender.Send(new GetDescriberFieldsQuery(), Token));
        var choices = (await bed.Sender.Send(new GetAnalysisProfileQuery(), Token))!.Analyzers.Single(choice => choice.Analyzer == AnalyzerKeys.Describer);
        Assert.Equal(DescriberFields.All, choices.Providers.Single(provider => provider.Id == full.Id).DescriberFields);
    }

    [Fact]
    public async Task Animation_WithASingleImageDescriber_IsDescribedFrameByFrame_AndMerged()
    {
        var describer = new FakeImageDescriber(describe: (image, _) => new ImageDescription(
            $"Title of {image.Name}",
            $"Description of {image.Name}.",
            $"Summary of {image.Name}.",
            ["Dogs", $"only {image.Name}"],
            ["ball"],
            [],
            [],
            []));
        var items = await ImportAsync([new FakeEmbeddingProvider(), describer], SampleMedia.AnimatedGif);

        await AnalyzeAsync(items, [AnalyzerKeys.Describer]);

        // Several keyframes, at most four described; the texts are one frame's, the lists and tags merged.
        Assert.InRange(describer.Calls, 2, 4);
        var metadata = await bed!.Library.Metadata.GetAsync(items[0].Id, Token);
        Assert.StartsWith("Title of frame ", metadata.GetEffectiveValue(DescriptiveField.Title)?.Value.Text, StringComparison.Ordinal);
        Assert.Equal(["ball"], metadata.GetEffectiveValue(DescriptiveField.Objects)?.Value.Items);
        var tags = metadata.GetEffectiveTags().Select(tag => tag.Tag.Value).ToList();
        Assert.Equal("dog", tags[0]);
        Assert.Equal(describer.Calls + 1, tags.Count);
    }

    [Fact]
    public async Task Animation_WithASingleImageDescriber_LeavesOutAFrameItCantDescribe()
    {
        var calls = 0;
        var describer = new FakeImageDescriber(describe: (image, _) => Interlocked.Increment(ref calls) == 1
            ? throw new AiProviderException(AiFailureKind.InvalidOutput, "fake:describe", "Unusable answer.")
            : FullDescription($"Title of {image.Name}"));
        var items = await ImportAsync([new FakeEmbeddingProvider(), describer], SampleMedia.AnimatedGif);

        await AnalyzeAsync(items, [AnalyzerKeys.Describer]);

        Assert.InRange(calls, 2, 4);
        Assert.Equal(AnalyzerStatus.Done, (await StateAsync(items[0], AnalyzerKeys.Describer)).Status);
        var metadata = await bed!.Library.Metadata.GetAsync(items[0].Id, Token);
        Assert.StartsWith("Title of frame ", metadata.GetEffectiveValue(DescriptiveField.Title)?.Value.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Animation_WithASingleImageDescriber_FailsWhenNoFrameCanBeDescribed()
    {
        var describer = new FakeImageDescriber(FakeProviderBehavior.AlwaysFailing(AiFailureKind.InvalidOutput));
        var items = await ImportAsync([new FakeEmbeddingProvider(), describer], SampleMedia.AnimatedGif);

        await AnalyzeAsync(items, [AnalyzerKeys.Describer]);

        var state = await StateAsync(items[0], AnalyzerKeys.Describer);
        Assert.Equal(AnalyzerStatus.Failed, state.Status);
        Assert.Equal(nameof(AiFailureKind.InvalidOutput), state.FailureKind);
        Assert.InRange(describer.Calls, 2, 4);
    }

    [Fact]
    public async Task Animation_WithASingleImageDescriber_StopsAtOnce_WhenTheServerIsDown()
    {
        var describer = new FakeImageDescriber(FakeProviderBehavior.AlwaysFailing(AiFailureKind.Unreachable));
        var items = await ImportAsync(
            [new FakeEmbeddingProvider(), describer],
            services => services.AddSingleton<IProviderCircuitBreaker>(new OpenBreaker(null)),
            SampleMedia.AnimatedGif);

        await AnalyzeAsync(items, [AnalyzerKeys.Describer]);

        // One call per attempt: the other frames aren't tried once the server fails.
        var state = await StateAsync(items[0], AnalyzerKeys.Describer);
        Assert.Equal(AnalyzerStatus.Failed, state.Status);
        Assert.Equal(nameof(AiFailureKind.Unreachable), state.FailureKind);
        Assert.Equal(5, describer.Calls);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    public async Task Clip_WithFewKeyframes_DescribesEachOfThem(int keyframes, int expectedCalls)
    {
        var describer = new FakeImageDescriber();
        var items = await ImportAsync(
            [new FakeEmbeddingProvider(), describer],
            services => services.AddSingleton<IFrameSampler>(provider => new FirstFramesSampler(ActivatorUtilities.CreateInstance<FrameSampler>(provider), keyframes)),
            SampleMedia.AnimatedGif);

        await AnalyzeAsync(items, [AnalyzerKeys.Describer]);

        Assert.Equal(expectedCalls, describer.Calls);
        Assert.Equal(AnalyzerStatus.Done, (await StateAsync(items[0], AnalyzerKeys.Describer)).Status);
    }

    [Theory]
    [InlineData(null, null, 16)]
    [InlineData(40, null, 40)]
    [InlineData(KeyframeSettings.NoVideoFrameLimit, null, ManyFramesSampler.Available)]
    [InlineData(KeyframeSettings.NoVideoFrameLimit, 16, 16)]
    public async Task ManyFrames_AreAllIndexed_ButTheDescriptionUsesAtMostSix(int? setting, int? itemLimit, int expected)
    {
        var describer = new FakeMultiImageDescriber(maxImages: 100);
        var items = await ImportWithFrameLimitAsync(describer, setting);

        await AnalyzeAsync(items, [AnalyzerKeys.Embedding, AnalyzerKeys.Describer], itemLimit);

        Assert.Equal(expected, (await bed!.Library.Keyframes.GetForItemAsync(items[0].Id, Token)).Count);
        Assert.Equal(AnalyzerStatus.Done, (await StateAsync(items[0], AnalyzerKeys.Embedding)).Status);
        Assert.Equal(6, Assert.Single(describer.Requests).Images.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RetryFailedItems_KeepsTheFrameLimitOfTheFailedAnalysis(bool inTheSameJob)
    {
        var items = await ImportWithFrameLimitAsync(new FakeImageDescriber(), KeyframeSettings.NoVideoFrameLimit, FakeProviderBehavior.AlwaysFailing(AiFailureKind.Unreachable));
        var jobId = await AnalyzeAsync(items, [AnalyzerKeys.Embedding], maxFrames: 16);
        Assert.Equal(MediaItemStatus.Error, (await bed!.Library.Items.GetAsync(items[0].Id, Token))!.Status);

        var result = await bed.Sender.Send(new RetryFailedItemsCommand(inTheSameJob ? jobId : null), Token);
        await bed.WaitUntilIdleAsync();

        Assert.Equal(1, result.Retried);
        var payload = (await bed.Library.Jobs.GetLatestPayloadsAsync([items[0].Id], AnalysisStages.Item, Token))[items[0].Id];
        Assert.Equal("""{"maxFrames":16}""", payload);
        Assert.Equal(16, (await bed.Library.Keyframes.GetForItemAsync(items[0].Id, Token)).Count);
    }

    [Fact]
    public async Task ManyFrames_WithASingleImageDescriber_DescribeAtMostFour()
    {
        var describer = new FakeImageDescriber();
        var items = await ImportWithFrameLimitAsync(describer, KeyframeSettings.NoVideoFrameLimit);

        await AnalyzeAsync(items, [AnalyzerKeys.Describer]);

        Assert.Equal(4, describer.Calls);
    }

    [Fact]
    public async Task Animation_WithAMultiImageDescriber_IsDescribedInOneRequest()
    {
        var describer = new FakeMultiImageDescriber(maxImages: 3);
        var items = await ImportAsync([new FakeEmbeddingProvider(), describer], SampleMedia.AnimatedGif);

        await AnalyzeAsync(items, [AnalyzerKeys.Describer]);

        var (images, options) = Assert.Single(describer.Requests);
        Assert.InRange(images.Count, 2, 3);
        Assert.All(images, image => Assert.True(Math.Max(image.PixelWidth ?? 0, image.PixelHeight ?? 0) <= 512));
        Assert.Equal(images.Count, options.FrameCount);
        Assert.Null(options.Context);
        var metadata = await bed!.Library.Metadata.GetAsync(items[0].Id, Token);
        Assert.Equal($"Clip of {images.Count}", metadata.GetEffectiveValue(DescriptiveField.Title)?.Value.Text);
    }

    [Fact]
    public async Task StillImage_WithAMultiImageDescriber_IsSentAlone()
    {
        var describer = new FakeMultiImageDescriber();
        var items = await ImportAsync([new FakeEmbeddingProvider(), describer], SampleMedia.JpegWithExif);

        await AnalyzeAsync(items, [AnalyzerKeys.Describer]);

        var (images, options) = Assert.Single(describer.Requests);
        Assert.Single(images);
        Assert.Equal(1, options.FrameCount);
        Assert.Null(options.Context);
    }

    [Fact]
    public async Task OcrFailsAlone_ItemIsIndexed_WithARetryableOcrFailure()
    {
        // A breaker that never opens, so the scheduler retries the transient failure and then gives up.
        var describer = new FakeImageDescriber();
        var ocrProvider = new FakeOcrProvider(FakeProviderBehavior.AlwaysFailing(AiFailureKind.Unreachable));
        var items = await ImportAsync(
            [new FakeEmbeddingProvider(), describer, ocrProvider],
            services => services.AddSingleton<IProviderCircuitBreaker>(new OpenBreaker(null)),
            SampleMedia.JpegWithExif);

        var jobId = await AnalyzeAsync(items);

        var item = items[0];
        var ocr = await StateAsync(item, AnalyzerKeys.Ocr);
        Assert.Equal(AnalyzerStatus.Failed, ocr.Status);
        Assert.True(ocr.IsRetryable);
        Assert.Equal(nameof(AiFailureKind.Unreachable), ocr.FailureKind);
        Assert.Equal(MediaItemStatus.Indexed, (await bed!.Library.Items.GetAsync(item.Id, Token))!.Status);
        Assert.Equal(AnalyzerStatus.Done, (await StateAsync(item, AnalyzerKeys.Describer)).Status);

        // Five attempts; the retries ran only OCR.
        Assert.Equal(5, ocrProvider.Calls);
        Assert.Equal(1, describer.Calls);
        Assert.Equal(WorkItemState.Failed, Assert.Single(await bed.Library.Jobs.GetWorkItemsAsync(jobId, Token)).State);
    }

    [Fact]
    public async Task EmbeddingFails_OthersAreStored_AndTheItemFailsOnlyWhenTheSchedulerGivesUp()
    {
        var items = await ImportAsync(
            [new FakeEmbeddingProvider(FakeProviderBehavior.AlwaysFailing(AiFailureKind.InvalidInput)), new FakeImageDescriber(), new FakeOcrProvider()],
            SampleMedia.JpegWithExif);

        var jobId = await AnalyzeAsync(items);

        var item = items[0];
        var embedding = await StateAsync(item, AnalyzerKeys.Embedding);
        Assert.Equal(AnalyzerStatus.Failed, embedding.Status);
        Assert.False(embedding.IsRetryable);
        Assert.Equal(AnalyzerStatus.Done, (await StateAsync(item, AnalyzerKeys.Describer)).Status);
        Assert.Equal(AnalyzerStatus.Done, (await StateAsync(item, AnalyzerKeys.Ocr)).Status);
        Assert.Equal(WorkItemState.Failed, Assert.Single(await bed!.Library.Jobs.GetWorkItemsAsync(jobId, Token)).State);

        // A permanent failure isn't retried: the scheduler calls OnFailedAsync at once.
        var failed = (await bed.Library.Items.GetAsync(item.Id, Token))!;
        Assert.Equal(MediaItemStatus.Error, failed.Status);
        Assert.Equal(AnalysisStages.EmbeddingError, failed.Error?.Stage);
        Assert.True(failed.Error?.IsPermanent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RetryFailedItems_AnalyzesAnItemWhoseEmbeddingFailed_InAnAnalysisJob(bool inTheSameJob)
    {
        // The embedding keeps failing transiently until the provider is back, then the item is Error (not permanent).
        var failing = true;
        var embedder = new FakeEmbeddingProvider(imageKey: _ => failing
            ? throw new AiProviderException(AiFailureKind.Unreachable, "fake:fake-embedder", "down")
            : "picture");
        var items = await ImportAsync(
            [embedder, new FakeImageDescriber(), new FakeOcrProvider()],
            services => services.AddSingleton<IProviderCircuitBreaker>(new OpenBreaker(null)),
            SampleMedia.JpegWithExif);
        var jobId = await AnalyzeAsync(items);
        var failed = (await bed!.Library.Items.GetAsync(items[0].Id, Token))!;
        Assert.Equal(MediaItemStatus.Error, failed.Status);
        Assert.False(failed.Error?.IsPermanent);

        failing = false;
        var result = await bed.Sender.Send(new RetryFailedItemsCommand(inTheSameJob ? jobId : null), Token);
        await bed.WaitUntilIdleAsync();

        Assert.Equal(1, result.Retried);
        Assert.Equal(MediaItemStatus.Indexed, (await bed.Library.Items.GetAsync(items[0].Id, Token))!.Status);
        Assert.Equal(AnalyzerStatus.Done, (await StateAsync(items[0], AnalyzerKeys.Embedding)).Status);
        var work = await bed.Library.Jobs.GetWorkItemsAsync(jobId, Token);
        Assert.Equal(inTheSameJob ? 2 : 1, work.Count);
        Assert.All(work, workItem => Assert.Equal(AnalysisStages.Item, workItem.Stage));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ItemInAFolderGoneSinceImport_IsParkedUntouched_AndAnalyzedOnceTheFolderIsBack(bool markedOffline)
    {
        // MFC-1004: the folder was deleted or unplugged after the import. Marked Offline when the library opened, or
        // found gone by the work itself.
        var items = await ImportAsync([new FakeEmbeddingProvider(), new FakeImageDescriber(), new FakeOcrProvider()], SampleMedia.JpegWithExif);
        var away = bed!.Root + "-away";
        Directory.Move(bed.Root, away);
        if (markedOffline)
        {
            await bed.Sender.Send(new CheckFolderAvailabilityCommand(), Token);
        }

        var jobId = (await bed.Sender.Send(new AnalyzeItemsCommand([.. items.Select(item => item.Id)]), Token))!.Value;
        var parked = Assert.Single(await TestWait.UntilAsync(
            token => bed.Library.Jobs.GetWorkItemsAsync(jobId, token),
            items => items is [{ IsParked: true }],
            items => $"the work item to be parked; {items.Count} items, {items.Count(item => item.IsParked)} parked"));

        Assert.Equal(0, parked.RetryCount);
        Assert.Equal(1, parked.AttemptCount);
        Assert.Contains("offline", parked.LastError, StringComparison.Ordinal);
        Assert.Equal(MediaItemStatus.Pending, (await bed.Library.Items.GetAsync(items[0].Id, Token))!.Status);
        Assert.Empty(await bed.Library.AnalyzerStates.GetForItemAsync(items[0].Id, Token));
        Assert.Equal(FolderStatus.Offline, (await bed.Library.Folders.GetAsync(bed.Folder.Id, Token))!.Status);

        Directory.Move(away, bed.Root);
        await bed.Sender.Send(new CheckFolderAvailabilityCommand(), Token);
        await bed.WaitUntilIdleAsync();

        Assert.Equal(MediaItemStatus.Indexed, (await bed.Library.Items.GetAsync(items[0].Id, Token))!.Status);
        Assert.Equal(WorkItemState.Completed, Assert.Single(await bed.Library.Jobs.GetWorkItemsAsync(jobId, Token)).State);
    }

    [Fact]
    public async Task HeicWithoutTheCodec_StaysPending_AndIsIndexedOnceTheCodecIsThere()
    {
        var codec = new FakePlatformCodec();
        codec.Missing.Add(PlatformImageFormat.Heic);
        var items = await ImportAsync(
            [new FakeEmbeddingProvider(), new FakeImageDescriber(), new FakeOcrProvider()],
            services => services.AddSingleton<IPlatformImageCodec>(codec),
            SampleMedia.Heic);
        var item = Assert.Single(items);

        await AnalyzeAsync(items);

        Assert.Equal(MediaItemStatus.Pending, (await bed!.Library.Items.GetAsync(item.Id, Token))!.Status);
        var state = await StateAsync(item, AnalyzerKeys.Embedding);
        Assert.Equal((AnalyzerStatus.Failed, AnalyzerReasons.DecoderUnavailable, true), (state.Status, state.ReasonCode, state.IsRetryable));

        codec.Missing.Clear();
        await AnalyzeAsync(items);

        Assert.Equal(MediaItemStatus.Indexed, (await bed.Library.Items.GetAsync(item.Id, Token))!.Status);
        Assert.Equal(AnalyzerStatus.Done, (await StateAsync(item, AnalyzerKeys.Embedding)).Status);
    }

    [Fact]
    public async Task HeicRedoneWithTheCodec_WithoutTheEmbedding_IsAnalyzedAgain()
    {
        var codec = new FakePlatformCodec();
        codec.Missing.Add(PlatformImageFormat.Heic);
        var items = await ImportAsync(
            [new FakeEmbeddingProvider(), new FakeImageDescriber(), new FakeOcrProvider()],
            services => services.AddSingleton<IPlatformImageCodec>(codec),
            SampleMedia.Heic);
        var item = Assert.Single(items);
        var profile = AnalysisProfile.Default.With(new AnalyzerSettings(AnalyzerKeys.Embedding) { Enabled = false });
        await bed!.Sender.Send(new UpdateAnalysisProfileCommand(profile), Token);
        await AnalyzeAsync(items);

        // Without the embedding to wait for, the item is Indexed although it has no description.
        Assert.Equal(MediaItemStatus.Indexed, (await bed.Library.Items.GetAsync(item.Id, Token))!.Status);
        Assert.Equal(AnalyzerReasons.DecoderUnavailable, (await StateAsync(item, AnalyzerKeys.Describer)).ReasonCode);

        codec.Missing.Clear();
        bed.Get<ICapabilityService>().SetAvailable(KnownCapabilities.HeicImages);
        await bed.Library.UpdateSettingsAsync(current => current with { AnalyzeAutomatically = true }, Token);
        Assert.Equal(1, await bed.Sender.Send(new RedoPicturesCommand(), Token));

        await TestWait.UntilAsync(
            _ => StateAsync(item, AnalyzerKeys.Describer),
            state => state.Status == AnalyzerStatus.Done,
            state => $"the describer is {state.Status} ({state.ReasonCode})");
    }

    [Fact]
    public async Task ItemWhoseSubfolderWasDeleted_FailsAtOnce_AsAPermanentFailure()
    {
        // The folder is still there, only the file's directory is gone: retrying won't bring the file back.
        bed = await ImportTestBed.CreateAsync(configure: services =>
            services.AddSingleton<IAiProviderRegistry>(new AiProviderRegistry([new FakeEmbeddingProvider(), new FakeImageDescriber(), new FakeOcrProvider()], TimeProvider.System)));
        bed.Copy(SampleMedia.JpegWithExif, Path.Combine("trip", "photo.jpg"));
        await bed.ImportAsync();
        await bed.WaitUntilIdleAsync();
        var item = Assert.Single(await bed.ItemsAsync());
        TemporaryFolder.Delete(Path.Combine(bed.Root, "trip"));

        var jobId = await AnalyzeAsync([item]);

        var workItem = Assert.Single(await bed.Library.Jobs.GetWorkItemsAsync(jobId, Token));
        Assert.Equal(WorkItemState.Failed, workItem.State);
        Assert.Equal(ErrorCategory.Permanent, workItem.ErrorCategory);
        Assert.Equal(1, workItem.AttemptCount);
        var failed = (await bed.Library.Items.GetAsync(item.Id, Token))!;
        Assert.Equal(MediaItemStatus.Error, failed.Status);
        Assert.Equal(FolderStatus.Online, (await bed.Library.Folders.GetAsync(bed.Folder.Id, Token))!.Status);
    }

    [Fact]
    public async Task ProviderPausedByItsBreaker_IsNotCalled_AndTheWorkItemIsParked()
    {
        var describer = new FakeImageDescriber();
        var breaker = new OpenBreaker(describer.Id);
        var items = await ImportAsync(
            [new FakeEmbeddingProvider(), describer, new FakeOcrProvider()],
            services => services.AddSingleton<IProviderCircuitBreaker>(breaker),
            SampleMedia.JpegWithExif);

        var jobId = await AnalyzeAsync(items);

        var item = items[0];
        Assert.Equal(0, describer.Calls);
        var state = await StateAsync(item, AnalyzerKeys.Describer);
        Assert.Equal(AnalyzerStatus.Skipped, state.Status);
        Assert.Equal(AnalyzerReasons.ProviderUnavailable, state.ReasonCode);
        Assert.Equal(AnalyzerStatus.Done, (await StateAsync(item, AnalyzerKeys.Ocr)).Status);
        Assert.Equal(MediaItemStatus.Indexed, (await bed!.Library.Items.GetAsync(item.Id, Token))!.Status);
        Assert.Contains("unavailable", Assert.Single(await bed.Library.Jobs.GetWorkItemsAsync(jobId, Token)).LastError, StringComparison.Ordinal);
        Assert.Contains("fake:ocr", breaker.Successes);
    }

    [Fact]
    public async Task NoDescriberInTheProfile_PrefersAServerDescriber_OverAnInProcessOne()
    {
        var inProcess = new FakeImageDescriber(modelName: "in-process") { Kind = AiProviderKind.Onnx };
        var server = new FakeImageDescriber(modelName: "server");
        var items = await ImportAsync([new FakeEmbeddingProvider(), inProcess, server], SampleMedia.JpegWithExif);

        await AnalyzeAsync(items, [AnalyzerKeys.Describer]);

        Assert.Equal(0, inProcess.Calls);
        Assert.Equal(1, server.Calls);
    }

    [Fact]
    public async Task NoServerDescriber_TheInProcessOneDescribes()
    {
        var inProcess = new FakeImageDescriber(modelName: "in-process") { Kind = AiProviderKind.Onnx };
        var items = await ImportAsync([new FakeEmbeddingProvider(), inProcess], SampleMedia.JpegWithExif);

        await AnalyzeAsync(items, [AnalyzerKeys.Describer]);

        Assert.Equal(1, inProcess.Calls);
        Assert.Equal(AnalyzerStatus.Done, (await StateAsync(items[0], AnalyzerKeys.Describer)).Status);
    }

    [Fact]
    public async Task ServerDescriberPaused_ItemsWaitForIt_InsteadOfFallingBackToTheInProcessOne()
    {
        var inProcess = new FakeImageDescriber(modelName: "in-process") { Kind = AiProviderKind.Onnx };
        var server = new FakeImageDescriber(modelName: "server");
        var items = await ImportAsync(
            [new FakeEmbeddingProvider(), inProcess, server],
            services => services.AddSingleton<IProviderCircuitBreaker>(new OpenBreaker(server.Id)),
            SampleMedia.JpegWithExif);

        await AnalyzeAsync(items, [AnalyzerKeys.Describer]);

        Assert.Equal(0, inProcess.Calls);
        Assert.Equal(AnalyzerReasons.ProviderUnavailable, (await StateAsync(items[0], AnalyzerKeys.Describer)).ReasonCode);
    }

    [Fact]
    public async Task InProcessDescriberNamedInTheProfile_IsUsed_ThoughAServerDescriberExists()
    {
        var inProcess = new FakeImageDescriber(modelName: "in-process") { Kind = AiProviderKind.Onnx };
        var server = new FakeImageDescriber(modelName: "server");
        var items = await ImportAsync([new FakeEmbeddingProvider(), inProcess, server], SampleMedia.JpegWithExif);
        await UseDescriberAsync(inProcess);

        await AnalyzeAsync(items, [AnalyzerKeys.Describer]);

        Assert.Equal(1, inProcess.Calls);
        Assert.Equal(0, server.Calls);
    }

    [Fact]
    public async Task NoDescriberOrOcrProvider_SkipsThem_AndTheItemIsIndexed()
    {
        var items = await ImportAsync(
            [new FakeEmbeddingProvider(), new FakeImageDescriber { IsSupportedOnCurrentPlatform = false }],
            SampleMedia.JpegWithExif);

        await AnalyzeAsync(items);

        var item = items[0];
        Assert.Equal(AnalyzerReasons.UnsupportedPlatform, (await StateAsync(item, AnalyzerKeys.Describer)).ReasonCode);
        Assert.Equal(AnalyzerReasons.NoProvider, (await StateAsync(item, AnalyzerKeys.Ocr)).ReasonCode);
        Assert.Equal(MediaItemStatus.Indexed, (await bed!.Library.Items.GetAsync(item.Id, Token))!.Status);
    }

    [Theory]
    [InlineData(true, 0.8, 0.8)]
    [InlineData(false, 0.8, null)]
    [InlineData(true, null, null)]
    public async Task OcrConfidence_IsStoredOnlyWhenTheProviderDeclaresAndReportsIt(bool declares, double? reported, double? expected)
    {
        var ocr = new FakeOcrProvider(recognize: _ => "SIGN", confidence: reported, declaresConfidence: declares);
        var items = await ImportAsync([new FakeEmbeddingProvider(), new FakeImageDescriber(), ocr], SampleMedia.JpegWithExif);

        await AnalyzeAsync(items);

        var metadata = await bed!.Library.Metadata.GetAsync(items[0].Id, Token);
        Assert.Equal(expected, metadata.GetEffectiveValue(DescriptiveField.OcrText)?.Confidence);
    }

    [Fact]
    public async Task DescriberValues_HaveNoConfidence_BecauseNoDescriberDeclaresIt()
    {
        var items = await ImportAsync([new FakeEmbeddingProvider(), new FakeImageDescriber(), new FakeOcrProvider()], SampleMedia.JpegWithExif);

        await AnalyzeAsync(items);

        var metadata = await bed!.Library.Metadata.GetAsync(items[0].Id, Token);
        Assert.Null(metadata.GetEffectiveValue(DescriptiveField.Title)?.Confidence);
        Assert.All(metadata.GetEffectiveTags(), tag => Assert.Null(tag.Confidence));
    }

    [Theory]
    [InlineData(true, "none", 0, "")]
    [InlineData(true, "some", 1, "SIGN")]
    [InlineData(true, "missing", 1, "SIGN")]
    [InlineData(false, "none", 1, "SIGN")]
    public async Task PreFilterWithDetector_SkipsTheProviderOnlyWhenTheDetectorFindsNoText(bool preFilter, string detected, int expectedCalls, string expectedText)
    {
        var ocr = new FakeOcrProvider(recognize: _ => "SIGN");
        var detector = new FakeDetectingOcrProvider(_ => detected switch
        {
            "some" => true,
            "none" => false,
            _ => throw new AiProviderException(AiFailureKind.ModelMissing, "fake:ocr-detector", "not installed"),
        });
        var items = await ImportAsync([new FakeEmbeddingProvider(), new FakeImageDescriber(), ocr, detector], SampleMedia.JpegWithExif);
        var profile = AnalysisProfile.Default.With(new AnalyzerSettings(AnalyzerKeys.Ocr) { ProviderId = ocr.Id, PreFilterWithDetector = preFilter });
        await bed!.Sender.Send(new UpdateAnalysisProfileCommand(profile), Token);

        await AnalyzeAsync(items);

        Assert.Equal(expectedCalls, ocr.Calls);
        Assert.Equal(preFilter ? 1 : 0, detector.DetectorCalls);
        Assert.Equal(AnalyzerStatus.Done, (await StateAsync(items[0], AnalyzerKeys.Ocr)).Status);
        var metadata = await bed.Library.Metadata.GetAsync(items[0].Id, Token);
        Assert.Equal(expectedText.Length == 0 ? null : expectedText, metadata.GetEffectiveValue(DescriptiveField.OcrText)?.Value.Text);
    }

    [Fact]
    public async Task DisabledAnalyzer_IsSkipped()
    {
        var describer = new FakeImageDescriber();
        var items = await ImportAsync([new FakeEmbeddingProvider(), describer, new FakeOcrProvider()], SampleMedia.JpegWithExif);
        var profile = AnalysisProfile.Default.With(new AnalyzerSettings(AnalyzerKeys.Describer) { Enabled = false });
        await bed!.Sender.Send(new UpdateAnalysisProfileCommand(profile), Token);

        await AnalyzeAsync(items);

        Assert.Equal(AnalyzerReasons.Disabled, (await StateAsync(items[0], AnalyzerKeys.Describer)).ReasonCode);
        Assert.Equal(0, describer.Calls);
    }

    [Fact]
    public async Task DescriberModelMissing_IsSkippedAndRetryable()
    {
        var items = await ImportAsync(
            [new FakeEmbeddingProvider(), new FakeImageDescriber(FakeProviderBehavior.AlwaysFailing(AiFailureKind.ModelMissing)), new FakeOcrProvider()],
            SampleMedia.JpegWithExif);

        await AnalyzeAsync(items);

        var state = await StateAsync(items[0], AnalyzerKeys.Describer);
        Assert.Equal(AnalyzerReasons.ModelMissing, state.ReasonCode);
        Assert.True(state.IsRetryable);
        Assert.Equal(MediaItemStatus.Indexed, (await bed!.Library.Items.GetAsync(items[0].Id, Token))!.Status);
    }

    [Fact]
    public async Task RetryOfTheWorkItem_RunsOnlyWhatDidntFinish()
    {
        var attempts = 0;
        var describer = new FakeImageDescriber();
        var ocr = new FakeOcrProvider(recognize: _ => Interlocked.Increment(ref attempts) == 1
            ? throw new AiProviderException(AiFailureKind.Timeout, "fake:ocr", "slow")
            : "text");
        var items = await ImportAsync([new FakeEmbeddingProvider(), describer, ocr], SampleMedia.JpegWithExif);

        var jobId = await AnalyzeAsync(items);

        Assert.Equal(1, describer.Calls);
        Assert.Equal(2, ocr.Calls);
        Assert.Equal(AnalyzerStatus.Done, (await StateAsync(items[0], AnalyzerKeys.Ocr)).Status);
        Assert.Equal(WorkItemState.Completed, Assert.Single(await bed!.Library.Jobs.GetWorkItemsAsync(jobId, Token)).State);
        Assert.Equal(MediaItemStatus.Indexed, (await bed.Library.Items.GetAsync(items[0].Id, Token))!.Status);
    }

    [Fact]
    public async Task StagedReanalysis_StoresStagedRuns_AndChangesNoEffectiveValue()
    {
        var items = await ImportAsync([new FakeEmbeddingProvider(), new FakeImageDescriber(), new FakeOcrProvider(recognize: _ => "text")], SampleMedia.JpegWithExif);
        await AnalyzeAsync(items);
        var before = await bed!.Library.Metadata.GetAsync(items[0].Id, Token);

        var jobId = await bed.Sender.Send(new AnalyzeItemsCommand([items[0].Id], [AnalyzerKeys.Describer, AnalyzerKeys.Ocr]) { Staged = true }, Token);
        await bed.WaitUntilIdleAsync();

        var after = await bed.Library.Metadata.GetAsync(items[0].Id, Token);
        Assert.True(AnalysisStages.IsStaged((await bed.Library.Jobs.GetJobAsync(jobId!.Value, Token))!.Description));
        Assert.NotNull(after.GetStagedRun(AnalyzerKeys.Describer));
        Assert.NotNull(after.GetStagedRun(AnalyzerKeys.Ocr));
        Assert.Equal(before.GetActiveRun(AnalyzerKeys.Describer)!.Id, after.GetActiveRun(AnalyzerKeys.Describer)!.Id);
        Assert.Equal(before.GetEffectiveValues(), after.GetEffectiveValues());
        Assert.Equal(before.GetEffectiveTags(), after.GetEffectiveTags());
    }

    [Fact]
    public async Task ReanalyzeFromReview_PutsAnAcceptedItemBackInTheQueue_WithTheNewRun_EvenWhenNothingChanged()
    {
        var items = await ImportAsync([new FakeEmbeddingProvider(), new FakeImageDescriber(), new FakeOcrProvider(recognize: _ => "text")], SampleMedia.JpegWithExif);
        await AnalyzeAsync(items);
        await bed!.Sender.Send(new ReviewItemsCommand([items[0].Id], ReviewAction.Accept), Token);
        var before = await bed.Library.Metadata.GetAsync(items[0].Id, Token);
        Assert.Equal(ReviewStatus.Reviewed, (await bed.Library.Items.GetAsync(items[0].Id, Token))!.ReviewStatus);

        var result = await bed.Sender.Send(new ReanalyzeItemsCommand([items[0].Id]), Token);
        await bed.WaitUntilIdleAsync();

        var job = (await bed.Library.Jobs.GetJobAsync(result.JobId!.Value, Token))!;
        var item = (await bed.Library.Items.GetAsync(items[0].Id, Token))!;
        var after = await bed.Library.Metadata.GetAsync(items[0].Id, Token);
        Assert.Equal((int)JobPriority.UserAction, job.Priority);
        Assert.Equal([items[0].Id], result.ItemIds);
        Assert.Equal(ReviewStatus.Unreviewed, item.ReviewStatus);
        Assert.Null(item.ReviewOutcome);
        Assert.NotEqual(before.GetActiveRun(AnalyzerKeys.Describer)!.Id, after.GetActiveRun(AnalyzerKeys.Describer)!.Id);
    }

    [Fact]
    public async Task UndoReanalyzeFromReview_BeforeItRuns_CancelsTheJob_AndTheItemStaysAsItWas()
    {
        var items = await ImportAsync([new FakeEmbeddingProvider(), new FakeImageDescriber(), new FakeOcrProvider(recognize: _ => "text")], SampleMedia.JpegWithExif);
        await AnalyzeAsync(items);
        await bed!.Sender.Send(new ReviewItemsCommand([items[0].Id], ReviewAction.Accept), Token);
        var before = await bed.Library.Metadata.GetAsync(items[0].Id, Token);
        var scheduler = bed.Jobs.Current!;
        scheduler.Pause();

        var queued = await bed.Sender.Send(new ReanalyzeItemsCommand([items[0].Id]), Token);
        var undone = await bed.Sender.Send(new UndoReviewActionCommand(), Token);
        scheduler.Resume();
        await bed.WaitUntilIdleAsync();

        Assert.Equal(ReviewUndoAction.Reanalyze, undone.Action);
        Assert.Equal(ProcessingJobState.Cancelled, (await bed.Library.Jobs.GetJobAsync(queued.JobId!.Value, Token))!.State);
        var item = (await bed.Library.Items.GetAsync(items[0].Id, Token))!;
        Assert.Equal((ReviewStatus.Reviewed, ReviewOutcome.Accepted), (item.ReviewStatus, item.ReviewOutcome));
        Assert.Equal(before.GetActiveRun(AnalyzerKeys.Describer)!.Id, (await bed.Library.Metadata.GetAsync(items[0].Id, Token)).GetActiveRun(AnalyzerKeys.Describer)!.Id);
    }

    [Fact]
    public async Task PlainReanalysis_WithTheSameResults_LeavesAnAcceptedItemReviewed()
    {
        var items = await ImportAsync([new FakeEmbeddingProvider(), new FakeImageDescriber(), new FakeOcrProvider(recognize: _ => "text")], SampleMedia.JpegWithExif);
        await AnalyzeAsync(items);
        await bed!.Sender.Send(new ReviewItemsCommand([items[0].Id], ReviewAction.Accept), Token);

        await bed.Sender.Send(new AnalyzeItemsCommand([items[0].Id]), Token);
        await bed.WaitUntilIdleAsync();

        var item = (await bed.Library.Items.GetAsync(items[0].Id, Token))!;
        Assert.Equal(ReviewStatus.Reviewed, item.ReviewStatus);
        Assert.Equal(ReviewOutcome.Accepted, item.ReviewOutcome);
    }

    [Fact]
    public async Task OcrOnlyRun_LeavesTheItemsStatusAlone()
    {
        var ocr = new FakeOcrProvider(recognize: _ => "text");
        // An embedding that fails for good puts the item in Error; a retry of OCR alone doesn't change that.
        var items = await ImportAsync(
            [new FakeEmbeddingProvider(FakeProviderBehavior.AlwaysFailing(AiFailureKind.InvalidInput)), new FakeImageDescriber(), ocr],
            SampleMedia.JpegWithExif);
        await AnalyzeAsync(items);
        Assert.Equal(MediaItemStatus.Error, (await bed!.Library.Items.GetAsync(items[0].Id, Token))!.Status);
        var describer = await StateAsync(items[0], AnalyzerKeys.Describer);

        await AnalyzeAsync(items, [AnalyzerKeys.Ocr]);

        Assert.Equal(MediaItemStatus.Error, (await bed.Library.Items.GetAsync(items[0].Id, Token))!.Status);
        Assert.Equal(2, ocr.Calls);
        Assert.Equal(describer, await StateAsync(items[0], AnalyzerKeys.Describer));
    }

    [Fact]
    public async Task FileGone_FailsTheItemOnlyWhenTheRunIncludesTheEmbedding()
    {
        var items = await ImportAsync([new FakeEmbeddingProvider(), new FakeImageDescriber(), new FakeOcrProvider()], SampleMedia.JpegWithExif);
        await AnalyzeAsync(items);
        File.Delete(Path.Combine(bed!.Root, Path.GetFileName(SampleMedia.JpegWithExif)));

        var ocrOnly = Assert.Single(await bed.Library.Jobs.GetWorkItemsAsync(await AnalyzeAsync(items, [AnalyzerKeys.Ocr]), Token));
        Assert.Equal(WorkItemState.Failed, ocrOnly.State);
        Assert.Equal(MediaItemStatus.Indexed, (await bed.Library.Items.GetAsync(items[0].Id, Token))!.Status);

        Assert.Equal(WorkItemState.Failed, Assert.Single(await bed.Library.Jobs.GetWorkItemsAsync(await AnalyzeAsync(items), Token)).State);
        var failed = (await bed.Library.Items.GetAsync(items[0].Id, Token))!;
        Assert.Equal(MediaItemStatus.Error, failed.Status);
        Assert.Equal(AnalysisStages.Item, failed.Error?.Stage);
    }

    [Fact]
    public async Task Cancelled_KeepsTheFinishedResults_AndLeavesTheItemPending()
    {
        var describer = new FakeImageDescriber(new FakeProviderBehavior { Latency = TimeSpan.FromMinutes(5) });
        var items = await ImportAsync([new FakeEmbeddingProvider(), describer, new FakeOcrProvider()], SampleMedia.JpegWithExif);
        var jobId = await bed!.Sender.Send(new AnalyzeItemsCommand([items[0].Id]), Token);

        await TestWait.UntilAsync(() => describer.Calls > 0, () => "the describer to start");

        await bed.Jobs.Current!.CancelJobAsync(jobId!.Value, Token);
        await bed.WaitUntilIdleAsync();

        var states = await bed.Library.AnalyzerStates.GetForItemAsync(items[0].Id, Token);
        Assert.Equal(AnalyzerKeys.Embedding, Assert.Single(states).Analyzer);
        Assert.Single(await bed.Library.Embeddings.GetAsync(items[0].Id, Token));
        Assert.Equal(MediaItemStatus.Pending, (await bed.Library.Items.GetAsync(items[0].Id, Token))!.Status);
    }

    [Fact]
    public async Task Cancelled_WhileAClipIsDescribedFrameByFrame_StoresNoDescription()
    {
        var describer = new FakeImageDescriber(new FakeProviderBehavior { Latency = TimeSpan.FromMinutes(5) });
        var items = await ImportAsync([new FakeEmbeddingProvider(), describer], SampleMedia.AnimatedGif);
        var jobId = await bed!.Sender.Send(new AnalyzeItemsCommand([items[0].Id]), Token);

        await TestWait.UntilAsync(() => describer.Calls > 0, () => "the describer to start");

        await bed.Jobs.Current!.CancelJobAsync(jobId!.Value, Token);
        await bed.WaitUntilIdleAsync();

        // The cancellation isn't taken for a frame that can't be described: no other frame is tried.
        Assert.Equal(1, describer.Calls);
        Assert.DoesNotContain(await bed.Library.AnalyzerStates.GetForItemAsync(items[0].Id, Token), state => state.Analyzer == AnalyzerKeys.Describer);
        Assert.Equal(MediaItemStatus.Pending, (await bed.Library.Items.GetAsync(items[0].Id, Token))!.Status);
    }

    [Fact]
    public async Task AnimationOcr_NoisyWatermarkVariantsOnEveryFrame_AreStoredOnce()
    {
        string[] reads = ["LONGINES PARIS", "LONGlNES PARIS", "LONGINES PARlS", "LONGINES PARIS"];
        var calls = 0;
        var ocr = new FakeOcrProvider(recognize: _ => reads[Interlocked.Increment(ref calls) % reads.Length]);
        var items = await ImportAsync([new FakeEmbeddingProvider(), new FakeImageDescriber(), ocr], SampleMedia.AnimatedGif);

        await AnalyzeAsync(items, [AnalyzerKeys.Ocr]);

        Assert.True(ocr.Calls > 1, "The animation was read on one frame only.");
        var metadata = await bed!.Library.Metadata.GetAsync(items[0].Id, Token);
        Assert.Equal("LONGINES PARIS", metadata.GetEffectiveValue(DescriptiveField.OcrText)?.Value.Text);
    }

    [Fact]
    public async Task Animation_IsSampledOncePerAnalysis_ForEveryAnalyzer_AndItsPicturesAreTheStoredKeyframes()
    {
        // A regression guard (MFC-1008): the embedding, describer and OCR analyzers share one sampling of the item.
        CountingSampler? sampler = null;
        var describer = new FakeImageDescriber();
        var ocr = new FakeOcrProvider();
        var items = await ImportAsync(
            [new FakeEmbeddingProvider(), describer, ocr],
            services => services.AddSingleton<IFrameSampler>(provider => sampler = new CountingSampler(ActivatorUtilities.CreateInstance<FrameSampler>(provider))),
            SampleMedia.AnimatedGif);
        var before = sampler?.Calls ?? 0;

        await AnalyzeAsync(items);

        Assert.Equal(before + 1, sampler!.Calls);
        Assert.All(
            (await bed!.Library.AnalyzerStates.GetForItemAsync(items[0].Id, Token)).Where(state => state.Analyzer != AnalyzerKeys.Transcript),
            state => Assert.Equal(AnalyzerStatus.Done, state.Status));
        Assert.True(describer.Calls > 0 && ocr.Calls > 0, "Every analyzer read the keyframes.");
        var keyframes = await bed.Library.Keyframes.GetForItemAsync(items[0].Id, Token);
        Assert.NotEmpty(keyframes);
        var folder = Path.GetDirectoryName(bed.Library.Layout.GetKeyframeThumbnailPath(items[0].Id, 0))!;
        Assert.Equal(keyframes.Count, Directory.GetFiles(folder, LibraryLayout.KeyframeThumbnailSearchPattern(items[0].Id)).Length);

        // A second analysis samples the item again, once.
        await AnalyzeAsync(items);

        Assert.Equal(before + 2, sampler.Calls);
    }

    [Fact]
    public async Task AnimationWithoutFrames_BecauseFfmpegIsMissing_WaitsAsPending()
    {
        var sampler = new NoFramesSampler(FrameSamplingWarnings.FrameSamplingFfmpegUnavailable);
        var items = await ImportAsync(
            [new FakeEmbeddingProvider(), new FakeImageDescriber(), new FakeOcrProvider()],
            services => services.AddSingleton<IFrameSampler>(sampler),
            SampleMedia.AnimatedGif);

        var jobId = await AnalyzeAsync(items);

        var embedding = await StateAsync(items[0], AnalyzerKeys.Embedding);
        Assert.Equal(AnalyzerStatus.Failed, embedding.Status);
        Assert.Equal(FrameSamplingWarnings.FrameSamplingFfmpegUnavailable, embedding.ReasonCode);
        Assert.True(embedding.IsRetryable);
        Assert.Equal(AnalyzerReasons.NoFrames, (await StateAsync(items[0], AnalyzerKeys.Describer)).ReasonCode);
        Assert.Equal(MediaItemStatus.Pending, (await bed!.Library.Items.GetAsync(items[0].Id, Token))!.Status);
        Assert.Equal(WorkItemState.Completed, Assert.Single(await bed.Library.Jobs.GetWorkItemsAsync(jobId, Token)).State);
    }

    [Fact]
    public async Task AnimationWithoutFrames_BecauseItsStreamIsDamaged_FailsTheWorkItem()
    {
        var sampler = new NoFramesSampler(FrameSamplingWarnings.FrameSamplingFailed);
        var items = await ImportAsync(
            [new FakeEmbeddingProvider(), new FakeImageDescriber(), new FakeOcrProvider()],
            services => services.AddSingleton<IFrameSampler>(sampler),
            SampleMedia.AnimatedGif);

        var jobId = await AnalyzeAsync(items);

        Assert.Equal(FrameSamplingWarnings.FrameSamplingFailed, (await StateAsync(items[0], AnalyzerKeys.Embedding)).ReasonCode);
        Assert.Equal(WorkItemState.Failed, Assert.Single(await bed!.Library.Jobs.GetWorkItemsAsync(jobId, Token)).State);
    }

    [Fact]
    public async Task Animation_WhoseFramesDontFitTheDisk_FailsWithTheReason_KeepsItsResults_AndIsRetriedByTheUser()
    {
        FullDiskSampler? sampler = null;
        var items = await ImportAsync(
            [new FakeEmbeddingProvider(), new FakeImageDescriber(), new FakeOcrProvider()],
            services => services.AddSingleton<IFrameSampler>(provider => sampler = new FullDiskSampler(ActivatorUtilities.CreateInstance<FrameSampler>(provider))),
            SampleMedia.AnimatedGif);
        await AnalyzeAsync(items);
        var keyframes = await bed!.Library.Keyframes.GetForItemAsync(items[0].Id, Token);
        var title = (await bed.Library.Metadata.GetAsync(items[0].Id, Token)).GetEffectiveValue(DescriptiveField.Title)?.Value.Text;
        sampler!.IsFull = true;

        var jobId = await AnalyzeAsync(items);

        var workItem = Assert.Single(await bed.Library.Jobs.GetWorkItemsAsync(jobId, Token));
        Assert.Equal((WorkItemState.Failed, 0), (workItem.State, workItem.RetryCount));
        Assert.Contains("temporary folder has no room", workItem.LastError, StringComparison.Ordinal);
        foreach (var analyzer in new[] { AnalyzerKeys.Embedding, AnalyzerKeys.Describer, AnalyzerKeys.Ocr })
        {
            var state = await StateAsync(items[0], analyzer);
            Assert.Equal((AnalyzerStatus.Failed, FrameSamplingWarnings.FrameSamplingStorageFailed, true), (state.Status, state.ReasonCode, state.IsRetryable));
        }

        Assert.NotNull(title);
        Assert.Equal(title, (await bed.Library.Metadata.GetAsync(items[0].Id, Token)).GetEffectiveValue(DescriptiveField.Title)?.Value.Text);
        Assert.Equal(keyframes.Select(keyframe => keyframe.Id), (await bed.Library.Keyframes.GetForItemAsync(items[0].Id, Token)).Select(keyframe => keyframe.Id));

        sampler.IsFull = false;
        var result = await bed.Sender.Send(new RetryFailedItemsCommand(), Token);
        await bed.WaitUntilIdleAsync();

        Assert.Equal((1, 0), (result.Retried, result.Unchanged));
        Assert.Equal(MediaItemStatus.Indexed, (await bed.Library.Items.GetAsync(items[0].Id, Token))!.Status);
        Assert.Equal(AnalyzerStatus.Done, (await StateAsync(items[0], AnalyzerKeys.Embedding)).Status);
    }

    [Fact]
    public async Task Animation_WhoseFramesDontFitTheDisk_FailsAlsoWhenOnlyItsTextIsRead()
    {
        var items = await ImportAsync(
            [new FakeEmbeddingProvider(), new FakeOcrProvider()],
            services => services.AddSingleton<IFrameSampler>(new NoFramesSampler(FrameSamplingWarnings.FrameSamplingStorageFailed)),
            SampleMedia.AnimatedGif);

        var jobId = await AnalyzeAsync(items, [AnalyzerKeys.Ocr]);

        Assert.Equal(AnalyzerStatus.Failed, (await StateAsync(items[0], AnalyzerKeys.Ocr)).Status);
        Assert.Equal(WorkItemState.Failed, Assert.Single(await bed!.Library.Jobs.GetWorkItemsAsync(jobId, Token)).State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Animation_ReleasesItsFramesAfterTheLastAnalyzer_AlsoWhenOneFails(bool embeddingFails)
    {
        // The frames are read from the storage, so an analyzer that ran after the release would fail.
        var storage = new FakeFrameStorage();
        var ocr = new FakeOcrProvider();
        var items = await ImportAsync(
            embeddingFails ? [ocr] : [new FakeEmbeddingProvider(), ocr],
            services => services.AddSingleton<IFrameSampler>(provider => new StorageSampler(ActivatorUtilities.CreateInstance<FrameSampler>(provider), storage)),
            SampleMedia.AnimatedGif);

        await AnalyzeAsync(items);

        Assert.True(ocr.Calls > 0);
        Assert.Equal(AnalyzerStatus.Done, (await StateAsync(items[0], AnalyzerKeys.Ocr)).Status);
        Assert.True(storage.IsDisposed);
    }

    [Fact]
    public async Task Analysis_AnnouncesEachAnalyzedItemOnce_AndAReRunToo()
    {
        var published = new List<ItemsMetadataChanged>();
        var items = await ImportAsync(
            [new FakeEmbeddingProvider(), new FakeImageDescriber(), new FakeOcrProvider()],
            services => services.AddSingleton<INotificationHandler<ItemsMetadataChanged>>(new RecordingListener(published)),
            SampleMedia.JpegWithExif,
            SampleMedia.WebP);

        await AnalyzeAsync(items);

        Assert.Equal(items.Count, published.Count);
        Assert.All(published, notification => Assert.Equal(ItemMetadataChange.Analysis, notification.Change));
        Assert.Equivalent(items.Select(item => item.Id), published.SelectMany(notification => notification.ItemIds));

        published.Clear();
        await AnalyzeAsync(items);

        Assert.Equal(items.Count, published.Count);
    }

    [Fact]
    public async Task Analysis_WhenAListenerFails_StillStoresTheResultsAndIndexesTheItem()
    {
        var items = await ImportAsync(
            [new FakeEmbeddingProvider(), new FakeImageDescriber(), new FakeOcrProvider()],
            services => services.AddSingleton<INotificationHandler<ItemsMetadataChanged>>(new RecordingListener([], fail: true)),
            SampleMedia.JpegWithExif);

        var jobId = await AnalyzeAsync(items);

        Assert.Equal(WorkItemState.Completed, Assert.Single(await bed!.Library.Jobs.GetWorkItemsAsync(jobId, Token)).State);
        Assert.Equal(MediaItemStatus.Indexed, (await bed.Library.Items.GetAsync(items[0].Id, Token))!.Status);
    }

    private sealed class RecordingListener(List<ItemsMetadataChanged> published, bool fail = false) : INotificationHandler<ItemsMetadataChanged>
    {
        public Task Handle(ItemsMetadataChanged notification, CancellationToken cancellationToken)
        {
            if (fail)
            {
                throw new InvalidOperationException("A listener failed.");
            }

            lock (published)
            {
                published.Add(notification);
            }

            return Task.CompletedTask;
        }
    }

    private static ImageDescription FullDescription(string title) =>
        new(title, $"{title} description.", $"{title} summary.", ["dog"], ["ball"], ["park"], ["running"], ["joy"]);

    private async Task UseDescriberAsync(FakeImageDescriber describer)
    {
        var profile = AnalysisProfile.Default.With(new AnalyzerSettings(AnalyzerKeys.Describer) { ProviderId = describer.Id });
        await bed!.Sender.Send(new UpdateAnalysisProfileCommand(profile), Token);
    }

    private Task<IReadOnlyList<MediaItem>> ImportAsync(IAiProvider[] providers, params string[] files) =>
        ImportAsync(providers, null, files);

    private async Task<IReadOnlyList<MediaItem>> ImportAsync(IAiProvider[] providers, Action<IServiceCollection>? configure, params string[] files)
    {
        bed = await ImportTestBed.CreateAsync(configure: services =>
        {
            services.AddSingleton<IAiProviderRegistry>(new AiProviderRegistry(providers, TimeProvider.System));
            configure?.Invoke(services);
        });
        foreach (var file in files)
        {
            bed.Copy(file, Path.GetFileName(file));
        }

        await bed.ImportAsync();
        await bed.WaitUntilIdleAsync();
        var items = await bed.ItemsAsync();
        Assert.Equal(files.Length, items.Count);
        Assert.All(items, item => Assert.Equal(MediaItemStatus.Pending, item.Status));
        return items;
    }

    private Task<IReadOnlyList<MediaItem>> ImportWithFrameLimitAsync(IAiProvider describer, int? limit, FakeProviderBehavior? embedding = null)
    {
        var settings = new InMemorySettingsStore();
        if (limit is { } value)
        {
            settings.SetValue(KeyframeSettings.MaxVideoFrames, value);
        }

        return ImportAsync(
            [new FakeEmbeddingProvider(embedding), describer],
            services => services.AddSingleton<ISettingsStore>(settings).AddSingleton<IFrameSampler>(new ManyFramesSampler()).AddSingleton<IProviderCircuitBreaker>(new OpenBreaker(null)),
            SampleMedia.AnimatedGif);
    }

    private async Task<Id<ProcessingJob>> AnalyzeAsync(IReadOnlyList<MediaItem> items, IReadOnlyCollection<string>? analyzers = null, int? maxFrames = null)
    {
        var command = new AnalyzeItemsCommand([.. items.Select(item => item.Id)], analyzers)
        {
            ItemMaxFrames = maxFrames is { } limit ? items.ToDictionary(item => item.Id, _ => limit) : null,
        };
        var jobId = await bed!.Sender.Send(command, Token);
        await bed.WaitUntilIdleAsync();
        return Assert.NotNull(jobId);
    }

    private async Task<AnalyzerState> StateAsync(MediaItem item, string analyzer) =>
        Assert.Single(await bed!.Library.AnalyzerStates.GetForItemAsync(item.Id, Token), state => state.Analyzer == analyzer);

    private sealed class OpenBreaker(string? openProviderId) : IProviderCircuitBreaker
    {
        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public List<string> Successes { get; } = [];

        public IReadOnlyList<ProviderCircuitStatus> OpenCircuits => [];

        public bool IsOpen(string providerId) => providerId == openProviderId;

        public void RecordSuccess(string providerId)
        {
            lock (Successes)
            {
                Successes.Add(providerId);
            }
        }

        public bool RecordFailure(ClassifiedError error) => false;

        public Task CheckNowAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FirstFramesSampler(IFrameSampler inner, int count) : IFrameSampler
    {
        public async Task<FrameSample> SampleAsync(MediaContent content, MediaFormatDetection format, TechnicalMetadata metadata, FrameSamplingOptions options, CancellationToken cancellationToken)
        {
            var sample = await inner.SampleAsync(content, format, metadata, options, cancellationToken);
            return sample with { Frames = [.. sample.Frames.Take(count)] };
        }
    }

    // A long video: it has more frames than any limit but none.
    private sealed class ManyFramesSampler : IFrameSampler
    {
        public const int Available = 300;

        public Task<FrameSample> SampleAsync(MediaContent content, MediaFormatDetection format, TechnicalMetadata metadata, FrameSamplingOptions options, CancellationToken cancellationToken)
        {
            var frames = Enumerable.Range(0, Math.Min(Available, options.MaxFrames)).Select(index => new SampledFrame
            {
                Index = index,
                Timestamp = TimeSpan.FromSeconds(index * 5),
                PerceptualHash = (ulong)index,
                Width = 4,
                Height = 2,
                Pixels = FramePixels.InMemory(Enumerable.Repeat((byte)index, 4 * 2 * 4).ToArray()),
            }).ToList();
            return Task.FromResult(new FrameSample { Frames = frames, FramesRead = frames.Count, Storage = new FakeFrameStorage() });
        }
    }

    private sealed class CountingSampler(IFrameSampler inner) : IFrameSampler
    {
        private int calls;

        public int Calls => Volatile.Read(ref calls);

        public Task<FrameSample> SampleAsync(MediaContent content, MediaFormatDetection format, TechnicalMetadata metadata, FrameSamplingOptions options, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            return inner.SampleAsync(content, format, metadata, options, cancellationToken);
        }
    }

    private sealed class StorageSampler(IFrameSampler inner, FakeFrameStorage storage) : IFrameSampler
    {
        public async Task<FrameSample> SampleAsync(MediaContent content, MediaFormatDetection format, TechnicalMetadata metadata, FrameSamplingOptions options, CancellationToken cancellationToken)
        {
            var sample = await inner.SampleAsync(content, format, metadata, options, cancellationToken);
            return sample with { Storage = storage, Frames = [.. sample.Frames.Select(frame => frame with { Pixels = storage.Hold(frame.Pixels) })] };
        }
    }

    private sealed class FullDiskSampler(IFrameSampler inner) : IFrameSampler
    {
        public bool IsFull { get; set; }

        public Task<FrameSample> SampleAsync(MediaContent content, MediaFormatDetection format, TechnicalMetadata metadata, FrameSamplingOptions options, CancellationToken cancellationToken) =>
            IsFull
                ? Task.FromResult(FrameSample.Failed(new ExtractionWarning(FrameSamplingWarnings.FrameSamplingStorageFailed, "There is not enough space on the disk.")))
                : inner.SampleAsync(content, format, metadata, options, cancellationToken);
    }

    private sealed class NoFramesSampler(string code) : IFrameSampler
    {
        public Task<FrameSample> SampleAsync(MediaContent content, MediaFormatDetection format, TechnicalMetadata metadata, FrameSamplingOptions options, CancellationToken cancellationToken) =>
            Task.FromResult(FrameSample.Failed(new ExtractionWarning(code)));
    }
}
