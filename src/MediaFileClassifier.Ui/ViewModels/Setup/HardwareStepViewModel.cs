using MediaFileClassifier.Infrastructure.Abstractions.Hardware;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Models.RecommendModelTier;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Setup;

/// <summary>
/// The hardware step (D845): what was detected and the model tier that suits it (E19-S03-T04). The tier cards and
/// saving the choice come with E19-S07-T02 (MFC-898); until then the step says what it found and recommends.
/// </summary>
public sealed class HardwareStepViewModel : WizardStepViewModel
{
    private readonly ISender sender;
    private readonly ILogger logger;
    private bool detected;

    /// <summary>
    /// Initializes a new instance of the <see cref="HardwareStepViewModel"/> class.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    /// <param name="sender">Sends the recommendation query.</param>
    /// <param name="logger">Logger.</param>
    public HardwareStepViewModel(Localizer localizer, ISender sender, ILogger? logger = null)
        : base(WizardStepId.Hardware, localizer)
    {
        this.sender = sender;
        this.logger = logger ?? NullLogger.Instance;
    }

    /// <inheritdoc />
    public override string Title => Localizer.Get("Wizard_Hardware_Title");

    /// <inheritdoc />
    public override string Intro => Localizer.Get("Wizard_Hardware_Intro");

    /// <summary>
    /// Gets the recommendation, once detection ended, or <see langword="null"/>.
    /// </summary>
    public TierRecommendation? Recommendation { get; private set; }

    /// <inheritdoc />
    public override async Task EnterAsync()
    {
        if (detected)
        {
            return;
        }

        Lines.Clear();
        Lines.Add(Localizer.Get("Wizard_Hardware_Detecting"));
        try
        {
            Recommendation = await sender.Send(new RecommendModelTierQuery());
            detected = true;
        }
        catch (Exception ex)
        {
            // Detection never blocks the wizard: the processor works everywhere. Entering the step again tries again.
            logger.LogWarning(ex, "Hardware detection for the setup wizard failed");
            Recommendation = null;
        }

        Show();
    }

    private void Show()
    {
        Lines.Clear();
        if (Recommendation is not { Hardware: { } hardware } recommendation)
        {
            Lines.Add(Localizer.Get("Wizard_Hardware_Failed"));
            return;
        }

        var memory = Format.FileSize(hardware.TotalMemoryBytes, Localizer.Culture);
        Lines.Add(recommendation.Gpu is { } gpu && recommendation.Provider != ExecutionProvider.Cpu
            ? Localizer.Format("Wizard_Hardware_Found", Localizer.Format("Wizard_Hardware_Gpu", gpu.Name, Format.FileSize(gpu.DedicatedMemoryBytes, Localizer.Culture), memory))
            : Localizer.Format("Wizard_Hardware_NoGpu", hardware.LogicalProcessorCount, memory));
        if (recommendation.Tiers.FirstOrDefault(tier => tier.IsRecommended) is { } tier)
        {
            Lines.Add(Localizer.Format("Wizard_Hardware_RecommendedTier", tier.DisplayName, Format.FileSize(tier.Size, Localizer.Culture)));
        }

        Lines.Add(Localizer.Get("Wizard_Hardware_Later"));
    }
}
