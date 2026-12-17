using MediaFileClassifier.Infrastructure.Abstractions.Hardware;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Setup;
using MediaFileClassifier.Ui.ViewModels.Setup;
using MediaFileClassifier.UseCases.Models.RecommendModelTier;

namespace MediaFileClassifier.Ui.Tests.Setup;

/// <summary>
/// Tests for the setup wizard's framework (E19-S07-T01, D843, D844, D849): every step can be skipped, Back returns,
/// "Skip setup" ends it, a first run resumes where it was left and records when it's completed, and a rerun starts at
/// Hardware without the welcome and library steps.
/// </summary>
public sealed class SetupWizardViewModelTests
{
    private readonly InMemorySettingsStore store = new();
    private readonly Localizer localizer = TestLocalizer.EnUs();

    [Fact]
    public async Task FirstRun_EveryStepCanBeSkipped_TheDonePageListsThem_AndFinishingCompletesSetup()
    {
        var wizard = Create(SetupWizardMode.FirstRun);
        var finished = 0;
        wizard.Finished += (_, _) => finished++;
        await wizard.StartAsync();

        Assert.Equal(["Welcome", "Hardware", "Models", "Library", "Done"], wizard.Steps.Select(step => step.Name));
        Assert.False(wizard.CanGoBack);
        while (!wizard.IsLastStep)
        {
            Assert.True(wizard.SkipCommand.CanExecute(null));
            await wizard.SkipCommand.ExecuteAsync(null);
        }

        Assert.All(wizard.Steps.Take(4), step => Assert.Equal((WizardStepState.Skipped, "Skipped"), (step.State, step.Caption)));
        Assert.Equal(["Hardware: skipped", "Models: skipped", "Library: skipped"], wizard.Current!.Lines);
        Assert.False(wizard.CanGoBack);
        Assert.False(wizard.NextCommand.CanExecute(null));
        Assert.Equal("Create or open a library", wizard.FinishLabel);
        Assert.False(store.Get(SetupWizardSettings.Completed));

        wizard.FinishWizardCommand.Execute(null);

        Assert.Equal(1, finished);
        Assert.True(store.Get(SetupWizardSettings.Completed));
        Assert.Equal(string.Empty, store.Get(SetupWizardSettings.Step));
    }

    [Fact]
    public async Task Next_AppliesTheStep_AStepThatRefusesStays_AndBackKeepsWhatWasDone()
    {
        var hardware = new TestStep(WizardStepId.Hardware, localizer) { Accepts = false };
        var wizard = Create(SetupWizardMode.FirstRun, hardware: hardware);
        await wizard.StartAsync();
        await wizard.NextCommand.ExecuteAsync(null);

        await wizard.NextCommand.ExecuteAsync(null);
        Assert.Equal((WizardStepId.Hardware, 1), (wizard.Current!.Id, hardware.Applied));
        Assert.Equal("Step 2 of 5, Hardware", wizard.StepOf);

        hardware.Accepts = true;
        await wizard.NextCommand.ExecuteAsync(null);
        Assert.Equal((WizardStepId.Models, WizardStepState.Done), (wizard.Current!.Id, hardware.State));

        await wizard.BackCommand.ExecuteAsync(null);
        Assert.Equal(WizardStepId.Hardware, wizard.Current!.Id);
        Assert.Equal(WizardStepState.Pending, wizard.Steps[2].State);
        await wizard.BackCommand.ExecuteAsync(null);
        Assert.Equal(WizardStepId.Welcome, wizard.Current!.Id);
        Assert.False(wizard.CanGoBack);
        Assert.Equal(2, hardware.Entered);
    }

    [Fact]
    public async Task FirstRun_RecordsTheStep_AndANewWizardResumesThere()
    {
        var wizard = Create(SetupWizardMode.FirstRun);
        await wizard.StartAsync();
        await wizard.NextCommand.ExecuteAsync(null);
        await wizard.SkipCommand.ExecuteAsync(null);
        Assert.Equal("Models", store.Get(SetupWizardSettings.Step));

        var resumed = Create(SetupWizardMode.FirstRun);
        await resumed.StartAsync(WizardStepId.Models);

        Assert.Equal(WizardStepId.Models, resumed.Current!.Id);
        Assert.Equal([WizardStepState.Done, WizardStepState.Done], resumed.Steps.Take(2).Select(step => step.State));
        Assert.True(resumed.CanGoBack);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task SkipSetup_EndsTheWizardFromAnyStep_AndCompletesSetup(int skips)
    {
        var wizard = Create(SetupWizardMode.FirstRun);
        var finished = false;
        wizard.Finished += (_, _) => finished = true;
        await wizard.StartAsync();
        for (var i = 0; i < skips; i++)
        {
            await wizard.SkipCommand.ExecuteAsync(null);
        }

        wizard.SkipSetupCommand.Execute(null);

        Assert.True(finished);
        Assert.True(store.Get(SetupWizardSettings.Completed));
    }

    [Fact]
    public async Task Rerun_StartsAtHardware_WithoutWelcomeAndLibrary_AndClosesWithoutRecordingAnything()
    {
        var wizard = Create(SetupWizardMode.Rerun);
        await wizard.StartAsync();

        Assert.Equal(["Hardware", "Models", "Done"], wizard.Steps.Select(step => step.Name));
        Assert.Equal(WizardStepId.Hardware, wizard.Current!.Id);
        await wizard.SkipCommand.ExecuteAsync(null);
        await wizard.NextCommand.ExecuteAsync(null);
        Assert.Equal(("Close", "Step 3 of 3, Done"), (wizard.FinishLabel, wizard.StepOf));

        wizard.FinishWizardCommand.Execute(null);

        Assert.False(store.Get(SetupWizardSettings.Completed));
        Assert.Equal(string.Empty, store.Get(SetupWizardSettings.Step));
    }

    [Fact]
    public async Task ServerStep_JoinsTheStepList_OnceIncluded()
    {
        var server = new TestStep(WizardStepId.Server, localizer) { IsIncluded = false };
        var wizard = Create(SetupWizardMode.FirstRun, server: server);
        await wizard.StartAsync();
        Assert.DoesNotContain(server, wizard.Steps);

        server.IsIncluded = true;

        Assert.Equal(["Welcome", "Hardware", "Models", "Local server", "Library", "Done"], wizard.Steps.Select(step => step.Name));
        Assert.Equal("Step 1 of 6, Welcome", wizard.StepOf);
    }

    [Fact]
    public async Task DonePage_WithALibraryOpen_GoesToIt()
    {
        var wizard = new SetupWizardViewModel(SetupWizardMode.FirstRun, Steps(), store, localizer, () => true);
        await wizard.StartAsync(WizardStepId.Done);

        Assert.Equal("Go to my library", wizard.FinishLabel);
        Assert.Equal(["Hardware: set up", "Models: set up", "Library: set up"], wizard.Current!.Lines);
    }

    [Theory]
    [InlineData(ExecutionProvider.Cpu, null, "No graphics card found. We'll use the processor (8 cores) · 16.0 GB memory.", "Standard")]
    [InlineData(ExecutionProvider.DirectMl, "RTX 4060", "We found: RTX 4060 · 8.0 GB graphics memory · 16.0 GB memory", "Compact")]
    public async Task HardwareStep_SaysWhatItFound_AndTheRecommendedTier(ExecutionProvider provider, string? gpu, string found, string tier)
    {
        var recommendation = new TierRecommendation(
            provider,
            gpu is null ? null : new GpuInfo(gpu, "NVIDIA", 8L << 30),
            new HardwareProfile("X64", 8, 16L << 30, []),
            tier.ToLowerInvariant(),
            null,
            [
                new TierOption("standard", "Standard", 1600L << 20, tier == "Standard", true, false),
                new TierOption("compact", "Compact", 900L << 20, tier == "Compact", provider != ExecutionProvider.Cpu, false),
            ]);
        var step = new HardwareStepViewModel(localizer, new RecommendingSender(recommendation));

        await step.EnterAsync();

        Assert.Equal(found, step.Lines[0]);
        Assert.StartsWith($"Recommended: {tier} tier", step.Lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task HardwareStep_DetectionFails_UsesTheProcessor()
    {
        var step = new HardwareStepViewModel(localizer, new RecommendingSender(null));

        await step.EnterAsync();

        Assert.Equal("We couldn't read your hardware. We'll use the processor, which works everywhere.", Assert.Single(step.Lines));
    }

    private SetupWizardViewModel Create(SetupWizardMode mode, WizardStepViewModel? hardware = null, WizardStepViewModel? server = null) =>
        new(mode, Steps(hardware, server), store, localizer);

    private List<WizardStepViewModel> Steps(WizardStepViewModel? hardware = null, WizardStepViewModel? server = null) =>
    [
        new TestStep(WizardStepId.Welcome, localizer),
        hardware ?? new TestStep(WizardStepId.Hardware, localizer),
        new TestStep(WizardStepId.Models, localizer),
        server ?? new TestStep(WizardStepId.Server, localizer) { IsIncluded = false },
        new TestStep(WizardStepId.Library, localizer),
        new DoneStepViewModel(localizer),
    ];

    private sealed class TestStep(WizardStepId id, Localizer localizer) : WizardStepViewModel(id, localizer)
    {
        public bool Accepts { get; set; } = true;

        public int Applied { get; private set; }

        public int Entered { get; private set; }

        public override string Title => Name;

        public override Task EnterAsync()
        {
            Entered++;
            return Task.CompletedTask;
        }

        public override Task<bool> ApplyAsync()
        {
            Applied++;
            return Task.FromResult(Accepts);
        }
    }

    private sealed class RecommendingSender(TierRecommendation? recommendation) : FakeSender
    {
        protected override object? Handle(object request) => request is RecommendModelTierQuery ? recommendation : base.Handle(request);
    }
}
