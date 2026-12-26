using System.Collections.Concurrent;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.AI;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Search;
using MediaFileClassifier.Ui.Setup;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.Ui.ViewModels.Models;
using MediaFileClassifier.Ui.ViewModels.Setup;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Setup;

/// <summary>
/// End-to-end test of the wizard's steps (E19-S07-T02, Done when: a new user reaches working search without visiting
/// settings): on a fresh app the first run goes through hardware, models, the local server and the library, and "Go to
/// my library" opens the media with the search box focused, the search model installed and the server saved.
/// </summary>
public sealed class SetupWizardStepsFlowTests : IAsyncDisposable
{
    private readonly FakeAiEndpointService endpoints = new()
    {
        LmStudio = new(EndpointTestStatus.Connected, ["qwen2.5-vl-7b-instruct"]),
        Result = new(EndpointTestStatus.Unreachable, []),
    };

    private readonly FakeModels models = new();
    private readonly TestServices app;

    public SetupWizardStepsFlowTests()
    {
        app = TestServices.Build(fullStack: true, services => services
            .AddSingleton<IAiEndpointService>(endpoints)
            .AddSingleton<IModelAvailability>(models)
            .AddSingleton<IModelDownloader>(models));
    }

    private ShellRegions Regions => app.Services.GetRequiredService<ShellRegions>();

    [Fact]
    public Task FirstRun_ANewUserReachesSearch_WithoutVisitingSettings() => TestApp.RunAsync(async () =>
    {
        var searchFocused = 0;
        app.Services.GetRequiredService<SearchBarViewModel>().FocusRequested += (_, _) => searchFocused++;
        app.Services.GetRequiredService<LibraryShell>();
        await TestWait.UntilAsync(() => Regions.Browser is SetupWizardViewModel, () => $"Browser is {Regions.Browser}");
        var wizard = (SetupWizardViewModel)Regions.Browser!;

        // Welcome; the local server joins the step list once LM Studio answers.
        await NextAsync(wizard, WizardStepId.Hardware);
        await TestWait.UntilAsync(() => wizard.Steps.Any(step => step.Id == WizardStepId.Server), () => string.Join(",", wizard.Steps.Select(step => step.Id)));

        // Hardware: the CPU-only test host gets Standard, kept as Automatic.
        var hardware = Assert.IsType<HardwareStepViewModel>(wizard.Current);
        await TestWait.UntilAsync(() => !hardware.IsDetecting, () => hardware.Status);
        Assert.Equal("standard", hardware.SelectedTier?.TierId);
        await NextAsync(wizard, WizardStepId.Models);

        // Models: Download is the consent; Next is enabled at once.
        var step = Assert.IsType<ModelsStepViewModel>(wizard.Current);
        await TestWait.UntilAsync(() => step.Models.Count > 0, () => "the model rows");
        Assert.False(wizard.NextCommand.CanExecute(null));
        step.DownloadCommand.Execute(null);
        await NextAsync(wizard, WizardStepId.Server);

        // Local server: saved as an endpoint.
        await NextAsync(wizard, WizardStepId.Library);

        // Library: created and opened, with a folder.
        var library = Assert.IsType<LibraryStepViewModel>(wizard.Current);
        library.Fields.Location = app.Root;
        library.Fields.Name = "My photos";
        await TestWait.UntilAsync(() => wizard.NextCommand.CanExecute(null), () => library.Fields.Error ?? "validating");
        app.Platform.Folders.Enqueue(new FolderHandle(Directory.CreateDirectory(Path.Combine(app.Root, "Photos")).FullName, "Photos"));
        await library.AddFolderCommand.ExecuteAsync(null);
        await NextAsync(wizard, WizardStepId.Done);

        // The two downloads run side by side, so either may finish last.
        await TestWait.UntilAsync(
            () => models.Installed.Contains(ModelPurpose.Embedding) && models.Installed.Contains(ModelPurpose.Ocr),
            () => $"installed: {string.Join(",", models.Installed)}");
        Assert.Contains("Hardware: Standard tier", wizard.Current!.Lines);
        Assert.Contains("Local server: LM Studio will describe your pictures", wizard.Current.Lines);
        Assert.Contains("Library \"My photos\": importing your folders…", wizard.Current.Lines);
        Assert.Equal("Go to my library", wizard.FinishLabel);

        wizard.FinishWizardCommand.Execute(null);

        Assert.IsType<ThumbnailGridViewModel>(Regions.Browser);
        Assert.NotNull(app.Services.GetRequiredService<ILibrarySession>().Current);
        await TestWait.UntilAsync(() => searchFocused > 0, () => "the search box is focused");
        await TestWait.UntilAsync(
            () => app.Services.GetRequiredService<ModelBannerViewModel>().State == ModelBannerState.Hidden,
            () => $"the banner is {app.Services.GetRequiredService<ModelBannerViewModel>().State}");
        Assert.Equal(("LM Studio", "qwen2.5-vl-7b-instruct"), (Assert.Single(endpoints.Endpoints).Name, endpoints.Endpoints[0].Model));
        Assert.Equal([ModelPurpose.Embedding, ModelPurpose.Ocr], models.Installed.Order());
        Assert.True(app.Services.GetRequiredService<ISettingsStore>().Get(SetupWizardSettings.Completed));
        Assert.Equal(ModelTierChoice.Automatic, app.Services.GetRequiredService<ISettingsStore>().Get(HardwareSettings.ModelTier));
    });

    public ValueTask DisposeAsync() => app.DisposeAsync();

    private static async Task NextAsync(SetupWizardViewModel wizard, WizardStepId next)
    {
        await TestWait.UntilAsync(() => wizard.NextCommand.CanExecute(null), () => $"Next is off on {wizard.Current?.Id}");
        await wizard.NextCommand.ExecuteAsync(null);
        Assert.Equal(next, wizard.Current?.Id);
    }

    // Downloads install at once, and the availability says so (the real store and downloader need the network).
    private sealed class FakeModels : IModelAvailability, IModelDownloader
    {
        public event EventHandler? Changed;

        // A queue: a download may add on a pool thread while the test or the other download is at it.
        public ConcurrentQueue<ModelPurpose> Installed { get; } = [];

        public Task<bool> IsInstalledAsync(ModelPurpose purpose, CancellationToken cancellationToken) =>
            Task.FromResult(Installed.Contains(purpose));

        public Task<InstalledModel> DownloadAsync(ModelCatalogEntry entry, string tierId, IProgress<ModelDownloadProgress>? progress, CancellationToken cancellationToken)
        {
            Installed.Enqueue(entry.Purpose);
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.FromResult(new InstalledModel(entry.ModelId, entry.Version, tierId, entry.ModelId, "MIT", null, @"C:\models", [], "hash", DateTimeOffset.UnixEpoch));
        }
    }
}
