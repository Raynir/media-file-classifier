using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using MediaFileClassifier.Infrastructure.Abstractions.Hardware;
using MediaFileClassifier.Testing.AI;
using MediaFileClassifier.Testing.Hardware;
using MediaFileClassifier.UseCases.Models;
using MediaFileClassifier.UseCases.Models.DownloadModel;
using MediaFileClassifier.UseCases.Models.GetModelOffer;
using MediaFileClassifier.UseCases.Models.RecommendModelTier;

namespace MediaFileClassifier.UseCases.Tests.Models;

/// <summary>
/// Tests for automatic tier selection (E19-S03-T04): a CPU-only computer and a computer with a suitable graphics card
/// each get the tier that suits them, in the setup wizard's hardware step and in the first-use download, without the
/// user choosing; a choice in the hardware settings still wins.
/// </summary>
public sealed class ModelTierAdvisorTests
{
    private static readonly GpuInfo Gpu = new("NVIDIA GeForce RTX 4060", "NVIDIA", 8L << 30);

    private static readonly ModelCatalogEntry Embedding = new(
        "siglip2",
        "1.0",
        "SigLIP 2",
        ModelPurpose.Embedding,
        "Apache-2.0",
        new Uri("https://example.com/license"),
        new Uri("https://example.com/siglip2"),
        "standard",
        [
            new ModelTier("standard", "Standard", [File(1600)]),
            new ModelTier("compact", "Compact", [File(900)]) { Precision = "fp16-text", PreferredExecutionProvider = ExecutionProvider.DirectMl },
        ]);

    private static readonly ModelCatalogEntry Ocr = new(
        "ocr",
        "1.0",
        "RapidOCR",
        ModelPurpose.Ocr,
        "Apache-2.0",
        new Uri("https://example.com/license"),
        new Uri("https://example.com/ocr"),
        "standard",
        [new ModelTier("standard", "Standard", [File(12)])]);

    private readonly InMemoryModelStore store = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(ExecutionProvider.Cpu, "standard")]
    [InlineData(ExecutionProvider.DirectMl, "compact")]
    [InlineData(ExecutionProvider.Cuda, "compact")]
    public void Recommend_PicksTheTierThatSuitsTheProvider(ExecutionProvider provider, string expected) =>
        Assert.Equal(expected, ModelTierAdvisor.Recommend(Embedding, provider).TierId);

    [Fact]
    public void Recommend_NoTierSuits_GivesTheDefaultTier() =>
        Assert.Equal("standard", ModelTierAdvisor.Recommend(Ocr, ExecutionProvider.DirectMl).TierId);

    [Fact]
    public void Provider_TheHardwareSettingsChoice_WinsOverTheDetectedOne()
    {
        Assert.Equal(ExecutionProvider.DirectMl, new ModelTierAdvisor(new FakeProviders(ExecutionProvider.DirectMl)).Provider);
        Assert.Equal(ExecutionProvider.Cpu, new ModelTierAdvisor(new FakeProviders(ExecutionProvider.DirectMl), new FakeOverrides(ExecutionProvider.Cpu, null)).Provider);
        Assert.Equal(ExecutionProvider.Cpu, new ModelTierAdvisor().Provider);
    }

    [Fact]
    public async Task Recommendation_CpuOnlyComputer_RecommendsStandard_AndCompactCantRun()
    {
        var result = await Handler(new FakeProviders(ExecutionProvider.Cpu)).Handle(new RecommendModelTierQuery(), Token);

        Assert.NotNull(result);
        Assert.Equal((ExecutionProvider.Cpu, "standard", (string?)null), (result.Provider, result.RecommendedTierId, result.ConfiguredTierId));
        Assert.Null(result.Gpu);
        Assert.Equal(8, result.Hardware!.LogicalProcessorCount);
        Assert.Equal(
            [("standard", 1600L, true, true), ("compact", 900L, false, false)],
            result.Tiers.Select(tier => (tier.TierId, tier.Size, tier.IsRecommended, tier.CanRun)));
    }

    [Fact]
    public async Task Recommendation_GpuComputer_RecommendsCompact_AndBothCanRun()
    {
        store.Installed.Add(Installed("standard"));

        var result = await Handler(new FakeProviders(ExecutionProvider.DirectMl, Gpu)).Handle(new RecommendModelTierQuery(), Token);

        Assert.NotNull(result);
        Assert.Equal(("compact", Gpu), (result.RecommendedTierId, result.Gpu));
        Assert.Equal(
            [("standard", false, true, true), ("compact", true, true, false)],
            result.Tiers.Select(tier => (tier.TierId, tier.IsRecommended, tier.CanRun, tier.IsInstalled)));
    }

    [Fact]
    public async Task Recommendation_ShowsTheConfiguredTier_AndNoHardwareWhenItCouldntBeRead()
    {
        var handler = new RecommendModelTierQueryHandler(
            new SingleEntryModelCatalog(Embedding),
            store,
            new ModelTierAdvisor(new FakeProviders(ExecutionProvider.DirectMl, Gpu)),
            new FakeProviders(ExecutionProvider.DirectMl, Gpu),
            new FakeHardwareInfo(cpuCores: 0),
            new FakeOverrides(null, "standard"));

        var result = await handler.Handle(new RecommendModelTierQuery(), Token);

        Assert.Equal(("compact", "standard"), (result!.RecommendedTierId, result.ConfiguredTierId));
        Assert.Null(result.Hardware);
    }

    [Fact]
    public async Task Recommendation_NoEmbeddingModelInTheCatalogue_IsNull()
    {
        var handler = new RecommendModelTierQueryHandler(new SingleEntryModelCatalog(Ocr), store, new ModelTierAdvisor());

        Assert.Null(await handler.Handle(new RecommendModelTierQuery(), Token));
    }

    [Theory]
    [InlineData(ExecutionProvider.Cpu, null, "standard")]
    [InlineData(ExecutionProvider.DirectMl, null, "compact")]
    [InlineData(ExecutionProvider.DirectMl, "standard", "standard")]
    [InlineData(ExecutionProvider.Cpu, "huge", "standard")]
    public async Task FirstUseDownload_GetsTheTierForTheHardware_UnlessOneIsConfigured(ExecutionProvider detected, string? configured, string expected)
    {
        var downloader = new FakeDownloader();
        var advisor = new ModelTierAdvisor(new FakeProviders(detected), new FakeOverrides(null, configured));

        await new DownloadModelCommandHandler(new SingleEntryModelCatalog(Embedding), downloader, advisor: advisor).Handle(new DownloadModelCommand(ModelPurpose.Embedding, null), Token);

        Assert.Equal(expected, downloader.TierId);
    }

    [Fact]
    public async Task FirstUseDownload_TheConfiguredTierAppliesOnlyToTheEmbeddingModel()
    {
        var advisor = new ModelTierAdvisor(new FakeProviders(ExecutionProvider.Cpu), new FakeOverrides(null, "compact"));
        var ocr = Ocr with { Tiers = [.. Ocr.Tiers, new ModelTier("compact", "Compact", [File(5)])] };

        Assert.Equal("compact", advisor.ChooseDownload(Embedding, ExecutionProvider.Cpu).TierId);
        Assert.Equal("standard", advisor.ChooseDownload(ocr, ExecutionProvider.Cpu).TierId);
    }

    [Theory]
    [InlineData(ExecutionProvider.Cpu, 1600L)]
    [InlineData(ExecutionProvider.DirectMl, 900L)]
    public async Task Offer_ShowsTheSizeOfTheTierItWillDownload(ExecutionProvider detected, long size)
    {
        var handler = new GetModelOfferQueryHandler(new SingleEntryModelCatalog(Embedding), new FakeAvailability(), new ModelTierAdvisor(new FakeProviders(detected)));

        var offer = await handler.Handle(new GetModelOfferQuery(ModelPurpose.Embedding), Token);

        Assert.Equal(size, offer!.Size);
    }

    [Fact]
    public async Task Offer_WithoutAnAdvisor_ShowsTheDefaultTier()
    {
        var offer = await new GetModelOfferQueryHandler(new SingleEntryModelCatalog(Embedding), new FakeAvailability()).Handle(new GetModelOfferQuery(ModelPurpose.Embedding), Token);

        Assert.Equal(1600L, offer!.Size);
    }

    private static ModelCatalogFile File(long size) =>
        new("vision", "vision.onnx", new Uri("https://example.com/vision"), size, new string('a', 64));

    private static InstalledModel Installed(string tier) =>
        new("siglip2", "1.0", tier, "siglip2", "MIT", null, @"C:\models", [new InstalledModelFile("vision", "vision.onnx", 1, new string('a', 64))], "hash", DateTimeOffset.UnixEpoch);

    private RecommendModelTierQueryHandler Handler(FakeProviders providers) =>
        new(new SingleEntryModelCatalog(Embedding), store, new ModelTierAdvisor(providers), providers, new FakeHardwareInfo(providers.Detected, providers.Gpu));

    private sealed class FakeProviders(ExecutionProvider detected, GpuInfo? gpu = null) : IExecutionProviderStatus
    {
        public ExecutionProvider Detected => detected;

        public GpuInfo? Gpu => gpu;

        public IReadOnlyList<ExecutionProviderAvailability> GetProviders() => [new(ExecutionProvider.Cpu, null)];
    }

    private sealed class FakeOverrides(ExecutionProvider? provider, string? tierId) : IHardwareOverrides
    {
        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public ExecutionProvider? ExecutionProvider => provider;

        public string? TierId => tierId;
    }

    private sealed class FakeAvailability : IModelAvailability
    {
        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public Task<bool> IsInstalledAsync(ModelPurpose purpose, CancellationToken cancellationToken) => Task.FromResult(false);
    }

    private sealed class FakeDownloader : IModelDownloader
    {
        public string? TierId { get; private set; }

        public Task<InstalledModel> DownloadAsync(ModelCatalogEntry entry, string tierId, IProgress<ModelDownloadProgress>? progress, CancellationToken cancellationToken)
        {
            TierId = tierId;
            return Task.FromResult(Installed(tierId));
        }
    }
}
