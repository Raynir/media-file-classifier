using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Hardware;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.Ui.Tests.Models;
using MediaFileClassifier.Ui.ViewModels.Models;
using MediaFileClassifier.Ui.ViewModels.Setup;
using MediaFileClassifier.UseCases.Ai.Endpoints;
using MediaFileClassifier.UseCases.Libraries;
using MediaFileClassifier.UseCases.Libraries.AddLibraryFolders;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediaFileClassifier.UseCases.Libraries.ValidateLibraryLocation;
using MediaFileClassifier.UseCases.Models.DownloadModel;
using MediaFileClassifier.UseCases.Models.GetModelOffer;
using MediaFileClassifier.UseCases.Models.RecommendModelTier;
using MediaFileClassifier.UseCases.Settings.SetSettingValue;

namespace MediaFileClassifier.Ui.Tests.Setup;

/// <summary>
/// Tests for the setup wizard's steps (E19-S07-T02, D845-D848): the hardware step's tier cards and what Next saves,
/// the models step's choices and background downloads through the model banner, the local server step that joins only
/// when a server answers, and the library step built on the create-library fields.
/// </summary>
public sealed class SetupWizardStepsTests
{
    private const long SearchSize = 900L << 20;
    private const long OcrSize = 12L << 20;
    private const long DescriberSize = 1100L << 20;

    private readonly Localizer localizer = TestLocalizer.EnUs();
    private readonly WizardSender sender = new();

    [Theory]
    [InlineData(ExecutionProvider.Cpu, null, "No graphics card found. We'll use the processor (8 cores) · 16.0 GB memory.", "standard")]
    [InlineData(ExecutionProvider.DirectMl, "RTX 4060", "We found: RTX 4060 · 8.0 GB graphics memory · 16.0 GB memory", "compact")]
    public async Task Hardware_ShowsWhatItFound_AndPreselectsTheRecommendedTier(ExecutionProvider provider, string? gpu, string found, string tier)
    {
        sender.Recommendation = Recommendation(provider, gpu, tier);
        var step = new HardwareStepViewModel(localizer, sender);

        await step.EnterAsync();

        Assert.False(step.IsDetecting);
        Assert.Equal(found, step.Status);
        Assert.Equal(["standard", "compact"], step.Tiers.Select(card => card.TierId));
        Assert.Equal(tier, step.SelectedTier?.TierId);
        Assert.True(step.SelectedTier!.IsRecommended);
        var compact = step.Tiers[1];
        if (provider == ExecutionProvider.Cpu)
        {
            Assert.False(compact.IsEnabled);
            Assert.Equal("Needs a graphics card", compact.Caption);
        }
        else
        {
            Assert.True(compact.IsEnabled);
            Assert.StartsWith("Fastest on your graphics card.", compact.Caption, StringComparison.Ordinal);
            Assert.StartsWith("Compact tier, recommended, ", compact.AutomationName, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Hardware_DetectionFails_UsesTheProcessor_AndSavesNothing()
    {
        var step = new HardwareStepViewModel(localizer, sender);

        await step.EnterAsync();
        Assert.True(await step.ApplyAsync());

        Assert.Equal("We couldn't read your hardware. We'll use the processor, which works everywhere.", step.Status);
        Assert.Empty(step.Tiers);
        Assert.Empty(sender.Settings);
    }

    [Fact]
    public async Task Hardware_DetectionFailed_IsTriedAgainWhenTheStepIsEnteredAgain()
    {
        var step = new HardwareStepViewModel(localizer, sender);
        step.Detect();
        await step.EnterAsync();
        Assert.Empty(step.Tiers);
        Assert.Null(step.Recommendation);

        sender.Recommendation = Recommendation(ExecutionProvider.DirectMl, "RTX 4060", "compact");
        await step.EnterAsync();

        Assert.Equal(2, step.Tiers.Count);
        Assert.Equal("compact", step.SelectedTier?.TierId);
    }

    [Theory]
    [InlineData("compact", ModelTierChoice.Automatic)]
    [InlineData("standard", ModelTierChoice.Standard)]
    public async Task Hardware_Next_SavesAutomaticForTheRecommendation_ElseTheChosenTier(string chosen, ModelTierChoice saved)
    {
        sender.Recommendation = Recommendation(ExecutionProvider.DirectMl, "RTX 4060", "compact");
        var step = new HardwareStepViewModel(localizer, sender);
        step.Detect();
        await step.EnterAsync();

        step.SelectedTier = step.Tiers.Single(card => card.TierId == chosen);
        Assert.True(await step.ApplyAsync());

        var (setting, value) = Assert.Single(sender.Settings);
        Assert.Equal(HardwareSettings.ModelTier, setting);
        Assert.Equal(saved, value);
        Assert.Equal($"Hardware: {step.SelectedTier.Name} tier", step.Result);
    }

    [Fact]
    public async Task Models_ListsSearchRequired_OcrTicked_DescriptionsUnticked_AndNextWaitsForTheDownload()
    {
        using var step = CreateModels(out _);

        await step.EnterAsync();

        Assert.Equal([ModelPurpose.Embedding, ModelPurpose.Ocr, ModelPurpose.Describer], step.Models.Select(model => model.Purpose));
        Assert.Equal([true, true, false], step.Models.Select(model => model.IsSelected));
        Assert.False(step.Models[0].CanChange);
        Assert.Equal("Required", step.Models[0].Status);
        Assert.Equal("Not needed if you use a local AI server.", step.Models[2].Hint);
        Assert.Equal(Format.FileSize(SearchSize + OcrSize, localizer.Culture), step.Total);
        Assert.Equal($"Download {step.Total}", step.DownloadLabel);
        Assert.Equal("Source: huggingface.co. Files are checked after downloading.", step.Source);
        Assert.False(step.CanGoNext);

        step.Models[2].IsSelected = true;
        Assert.Equal(Format.FileSize(SearchSize + OcrSize + DescriberSize, localizer.Culture), step.Total);
    }

    [Fact]
    public async Task Models_Download_GetsTheSearchModelThroughTheBanner_AndTheTickedOthers_WithoutAskingAgain()
    {
        var download = new TaskCompletionSource();
        sender.OnSearchDownload = () => download.Task;
        using var step = CreateModels(out var banner);
        await step.EnterAsync();

        step.DownloadCommand.Execute(null);

        // Next is enabled at once; the footer strip shows while the search model downloads.
        Assert.True(step.CanGoNext);
        Assert.False(step.CanDownload);
        Assert.True(step.IsDownloading);
        Assert.True(step.ShowsStrip);
        Assert.StartsWith("Downloading models", step.StripText, StringComparison.Ordinal);
        Assert.Equal(ModelBannerState.Downloading, banner.State);
        Assert.StartsWith("Models: downloading in the background", step.Result, StringComparison.Ordinal);

        download.SetResult();
        await TestWait.UntilAsync(() => !step.IsDownloading, () => "!step.IsDownloading");

        Assert.Equal([ModelPurpose.Embedding, ModelPurpose.Ocr], sender.Downloaded.Order());
        Assert.All(step.Models.Take(2), model => Assert.True(model.IsInstalled));
        Assert.Equal(ModelChoiceState.Available, step.Models[2].State);
        Assert.Equal(ModelBannerState.Hidden, banner.State);
        Assert.Equal("Models ready", step.StripText);
        Assert.Equal("Models: ready", step.Result);
    }

    [Fact]
    public async Task Models_DownloadFails_SaysSo_AndRetryGetsOnlyTheFailedModel()
    {
        sender.FailOcr = true;
        using var step = CreateModels(out _);
        await step.EnterAsync();

        step.DownloadCommand.Execute(null);
        await TestWait.UntilAsync(() => !step.IsDownloading, () => "!step.IsDownloading");

        Assert.True(step.IsFailed);
        Assert.Equal("Couldn't download the models.", step.StripText);
        Assert.Equal("Models: couldn't download. The banner offers to try again.", step.Result);
        Assert.True(step.RetryCommand.CanExecute(null));

        sender.FailOcr = false;
        step.RetryCommand.Execute(null);
        await TestWait.UntilAsync(() => !step.IsDownloading, () => "!step.IsDownloading");

        Assert.False(step.IsFailed);
        Assert.Equal([ModelPurpose.Embedding, ModelPurpose.Ocr, ModelPurpose.Ocr], sender.Downloaded.Order());
    }

    [Fact]
    public async Task Models_AllInstalled_NextGoesOnWithoutADownload()
    {
        sender.Installed = true;
        using var step = CreateModels(out _);

        await step.EnterAsync();

        Assert.True(step.AllInstalled);
        Assert.False(step.CanDownload);
        Assert.True(step.CanGoNext);
        Assert.Equal("Models: ready", step.SkippedResult);
    }

    [Fact]
    public async Task Models_Skipped_TheDonePageSaysHowToGetThemLater()
    {
        using var step = CreateModels(out _);
        await step.EnterAsync();

        Assert.Equal("Models: skipped. You can download them from the banner or Settings.", step.SkippedResult);
    }

    [Fact]
    public async Task Server_LmStudioFound_JoinsTheWizard_AndNextSavesItOnce()
    {
        sender.LmStudioModels = ["qwen2.5-vl-7b-instruct", "gemma-3"];
        var step = new ServerStepViewModel(localizer, sender);

        step.Detect();
        await step.Detection;

        Assert.True(step.IsIncluded);
        Assert.Equal("LM Studio found on this computer", step.Title);
        Assert.False(step.HasChoice);
        Assert.Equal("qwen2.5-vl-7b-instruct", step.SelectedServer?.SelectedModel);

        step.SelectedServer!.SelectedModel = "gemma-3";
        Assert.True(await step.ApplyAsync());
        Assert.True(await step.ApplyAsync());

        var saved = Assert.Single(sender.SavedEndpoints);
        Assert.Equal(("LM Studio", IAiEndpointService.LmStudioBaseUrl, "gemma-3"), (saved.Name, saved.BaseUrl, saved.Model));
        Assert.Equal("Local server: LM Studio will describe your pictures", step.Result);
    }

    [Fact]
    public async Task Server_BothFound_EachIsACard_UncheckingUseSavesNothing()
    {
        sender.LmStudioModels = ["a"];
        sender.OllamaModels = ["b"];
        var step = new ServerStepViewModel(localizer, sender);
        step.Detect();
        await step.Detection;

        Assert.True(step.HasChoice);
        Assert.Equal(["LM Studio", "Ollama"], step.Servers.Select(server => server.Name));

        step.UseServer = false;
        Assert.True(await step.ApplyAsync());

        Assert.Empty(sender.SavedEndpoints);
        Assert.Equal("Local server: skipped", step.Result);
    }

    [Fact]
    public async Task Server_NoneFound_OrAlreadyAnEndpoint_TheStepStaysOut_AndDoneSaysSo()
    {
        sender.LmStudioModels = ["a"];
        sender.Existing = [new AiEndpointSettings("e1", "Mine", "http://localhost:1234/v1", "a")];
        var step = new ServerStepViewModel(localizer, sender);
        step.Detect();
        await step.Detection;

        Assert.False(step.IsIncluded);

        var done = new DoneStepViewModel(localizer, step);
        done.Summarize([done]);
        Assert.Equal("No local AI server found. You can add one later in Settings.", Assert.Single(done.Lines));
    }

    [Fact]
    public async Task Library_UsesTheSharedFields_CreatesTheLibraryAndAddsTheFolders()
    {
        var platform = new FakePlatformServices();
        var step = new LibraryStepViewModel(localizer, sender, platform, new Locations());
        Assert.Equal("Create library", step.NextLabel);
        Assert.False(step.CanGoNext);

        step.Fields.Name = "My photos";
        await TestWait.UntilAsync(() => step.CanGoNext, () => "step.CanGoNext");
        platform.Folders.Enqueue(new FolderHandle(@"D:\Photos", "Photos"));
        platform.Folders.Enqueue(new FolderHandle(@"E:\Videos", "Videos"));
        await step.AddFolderCommand.ExecuteAsync(null);
        await step.AddFolderCommand.ExecuteAsync(null);
        step.RemoveFolderCommand.Execute(step.Folders[1]);
        Assert.Equal("Create library and start", step.NextLabel);

        Assert.True(await step.ApplyAsync());
        Assert.True(await step.ApplyAsync());

        Assert.Equal(1, sender.LibrariesCreated);
        Assert.Equal([@"D:\Photos"], Assert.Single(sender.AddedFolders).Select(folder => folder.Id));
        Assert.True(step.IsCreated);
        Assert.False(step.Fields.IsEditable);
        Assert.False(step.AddFolderCommand.CanExecute(null));
        Assert.Equal("Library \"My photos\": importing your folders…", step.Result);
    }

    [Fact]
    public async Task Library_CreateFails_StaysOnTheStep_WithTheDialogsMessage()
    {
        sender.CreateError = LibraryLocationError.NotWritable;
        var step = new LibraryStepViewModel(localizer, sender, new FakePlatformServices(), new Locations());
        step.Fields.Name = "My photos";
        await TestWait.UntilAsync(() => step.CanGoNext, () => "step.CanGoNext");

        Assert.False(await step.ApplyAsync());

        Assert.Equal(step.Fields.Message(LibraryLocationError.NotWritable), step.Fields.Error);
        Assert.True(step.Fields.IsEditable);
        Assert.Null(step.Result);
    }

    private static TierRecommendation Recommendation(ExecutionProvider provider, string? gpu, string tier) => new(
        provider,
        gpu is null ? null : new GpuInfo(gpu, "NVIDIA", 8L << 30),
        new HardwareProfile("X64", 8, 16L << 30, []),
        tier,
        null,
        [
            new TierOption("standard", "Standard", 1600L << 20, tier == "standard", true, false),
            new TierOption("compact", "Compact", 900L << 20, tier == "compact", provider != ExecutionProvider.Cpu, false),
        ]);

    private ModelsStepViewModel CreateModels(out ModelBannerViewModel banner)
    {
        banner = new ModelBannerViewModel(sender, new FakeModelDialogs(), localizer);
        return new ModelsStepViewModel(localizer, sender, banner, new ManualClock());
    }

    private sealed class Locations : ILibraryLocations
    {
        public string DefaultParentDirectory => @"C:\Libraries";

        public LibraryLocationInfo Inspect(string parentDirectory, string libraryName) => new(true, null, false, false);

        public bool IsAvailable(string libraryDirectory) => true;
    }

    private sealed class WizardSender : FakeSender
    {
        public TierRecommendation? Recommendation { get; set; }

        public List<(SettingDefinition Setting, object Value)> Settings { get; } = [];

        public bool Installed { get; set; }

        public bool FailOcr { get; set; }

        public Func<Task>? OnSearchDownload { get; set; }

        public List<ModelPurpose> Downloaded { get; } = [];

        public IReadOnlyList<string> LmStudioModels { get; set; } = [];

        public IReadOnlyList<string> OllamaModels { get; set; } = [];

        public IReadOnlyList<AiEndpointSettings> Existing { get; set; } = [];

        public List<AiEndpointSettings> SavedEndpoints { get; } = [];

        public LibraryLocationError? CreateError { get; set; }

        public int LibrariesCreated { get; private set; }

        public List<IReadOnlyList<FolderHandle>> AddedFolders { get; } = [];

        private HashSet<ModelPurpose> InstalledModels { get; } = [];

        public override async Task<TResponse> Send<TResponse>(MediatR.IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is DownloadModelCommand { Purpose: ModelPurpose.Embedding } && OnSearchDownload is { } wait)
            {
                await wait();
            }

            return await base.Send(request, cancellationToken);
        }

        protected override object? Handle(object request)
        {
            switch (request)
            {
                case RecommendModelTierQuery:
                    return Recommendation;
                case SetSettingValueCommand set:
                    Settings.Add((set.Setting, set.Value));
                    return SetSettingValueResult.Stored;
                case GetModelOfferQuery offer:
                    var size = offer.Purpose switch { ModelPurpose.Embedding => SearchSize, ModelPurpose.Ocr => OcrSize, _ => DescriberSize };
                    return new ModelOffer(offer.Purpose.ToString(), size, "Apache-2.0", new Uri("https://example.org/license"), new Uri("https://huggingface.co/x"), Installed || InstalledModels.Contains(offer.Purpose));
                case DownloadModelCommand download:
                    Downloaded.Add(download.Purpose);
                    if (download.Purpose == ModelPurpose.Ocr && FailOcr)
                    {
                        throw new ModelDownloadException(ModelDownloadFailure.Network, "offline");
                    }

                    InstalledModels.Add(download.Purpose);
                    return null;
                case ListAiEndpointsQuery:
                    return Existing;
                case DetectLmStudioQuery:
                    return Result(LmStudioModels);
                case TestAiEndpointQuery:
                    return Result(OllamaModels);
                case SaveAiEndpointCommand save:
                    SavedEndpoints.Add(save.Endpoint);
                    return save.Endpoint;
                case ValidateLibraryLocationQuery validate:
                    return string.IsNullOrWhiteSpace(validate.Name) ? LibraryLocationError.NameMissing : null;
                case CreateLibraryCommand:
                    LibrariesCreated++;
                    return new CreateLibraryResult(CreateError, null);
                case AddLibraryFoldersCommand add:
                    AddedFolders.Add(add.Folders);
                    return new AddLibraryFoldersResult([], [], []);
                default:
                    return base.Handle(request);
            }
        }

        private static EndpointTestResult Result(IReadOnlyList<string> models) =>
            new(models.Count > 0 ? EndpointTestStatus.Connected : EndpointTestStatus.Unreachable, models);
    }
}
