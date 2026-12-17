using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Infrastructure.Abstractions.Hardware;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Models.RecommendModelTier;
using MediaFileClassifier.UseCases.Settings.SetSettingValue;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Setup;

/// <summary>
/// A model tier card on the hardware step (D845): its name, what it suits and its download size, whether it's the
/// recommended one, and why it can't be chosen here.
/// </summary>
/// <param name="TierId">The catalogue's tier ID, e.g. <c>compact</c>.</param>
/// <param name="Name">The tier's name, e.g. "Compact".</param>
/// <param name="Caption">What it suits and its size, or why it can't run here.</param>
/// <param name="IsRecommended">Whether it's the recommended tier.</param>
/// <param name="IsEnabled">Whether it can run on this computer.</param>
/// <param name="AutomationName">The card's name for screen readers.</param>
public sealed record TierCardViewModel(string TierId, string Name, string Caption, bool IsRecommended, bool IsEnabled, string AutomationName);

/// <summary>
/// The hardware step (D845): what was detected, and a card per model tier with the one that suits this computer
/// preselected (E19-S03-T04). Next saves the choice in Settings › Hardware: Automatic when the recommendation is kept,
/// so the tier follows the hardware later, else the chosen tier. Skip leaves the setting as it is.
/// </summary>
public sealed partial class HardwareStepViewModel : WizardStepViewModel
{
    private readonly ISender sender;
    private readonly ILogger logger;
    private Task<TierRecommendation?>? detection;
    private bool shown;

    /// <summary>
    /// Initializes a new instance of the <see cref="HardwareStepViewModel"/> class.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    /// <param name="sender">Sends the recommendation query and saves the choice.</param>
    /// <param name="logger">Logger.</param>
    public HardwareStepViewModel(Localizer localizer, ISender sender, ILogger? logger = null)
        : base(WizardStepId.Hardware, localizer)
    {
        this.sender = sender;
        this.logger = logger ?? NullLogger.Instance;
        IsDetecting = true;
        Status = localizer.Get("Wizard_Hardware_Detecting");
    }

    /// <inheritdoc />
    public override string Title => Localizer.Get("Wizard_Hardware_Title");

    /// <inheritdoc />
    public override string Intro => Localizer.Get("Wizard_Hardware_Intro");

    /// <inheritdoc />
    public override string? Result => SelectedTier is { } tier ? Localizer.Format("Wizard_Done_Hardware", tier.Name) : null;

    /// <summary>
    /// Gets the recommendation, once detection ended, or <see langword="null"/>.
    /// </summary>
    public TierRecommendation? Recommendation { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the hardware is still being looked at.
    /// </summary>
    [ObservableProperty]
    public partial bool IsDetecting { get; private set; }

    /// <summary>
    /// Gets what was found, e.g. "We found: NVIDIA GeForce RTX 4060 · 8 GB graphics memory · 32 GB memory".
    /// </summary>
    [ObservableProperty]
    public partial string Status { get; private set; }

    /// <summary>
    /// Gets the tier cards, in catalogue order.
    /// </summary>
    public ObservableCollection<TierCardViewModel> Tiers { get; } = [];

    /// <summary>
    /// Gets or sets the chosen tier.
    /// </summary>
    [ObservableProperty]
    public partial TierCardViewModel? SelectedTier { get; set; }

    /// <summary>
    /// Starts looking at the hardware, once: the wizard calls it when it opens, so the result is usually there when the
    /// step shows (D845).
    /// </summary>
    public void Detect() => detection ??= DetectAsync();

    /// <inheritdoc />
    public override async Task EnterAsync()
    {
        Detect();
        Recommendation = await detection!;
        if (shown)
        {
            return;
        }

        shown = true;
        Show();
        if (Recommendation is null)
        {
            // Detection failed: entering the step again tries again.
            detection = null;
            shown = false;
        }
    }

    /// <inheritdoc />
    public override async Task<bool> ApplyAsync()
    {
        if (SelectedTier is not { IsEnabled: true } tier || Recommendation is null)
        {
            return true;
        }

        var choice = tier.TierId == Recommendation.RecommendedTierId
            ? ModelTierChoice.Automatic
            : Enum.GetValues<ModelTierChoice>().FirstOrDefault(value => HardwareSettings.TierIdOf(value) == tier.TierId);
        try
        {
            var result = await sender.Send(new SetSettingValueCommand(HardwareSettings.ModelTier, choice));
            if (!result.Succeeded)
            {
                LogSaveFailed(result.Error?.MessageKey);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // The settings file can't be written: the tier stays automatic, which suits the hardware anyway.
            LogSaveFailed(ex.Message);
        }

        return true;
    }

    private async Task<TierRecommendation?> DetectAsync()
    {
        try
        {
            return await sender.Send(new RecommendModelTierQuery());
        }
        catch (Exception ex)
        {
            // Detection never blocks the wizard: the processor works everywhere.
            LogDetectionFailed(ex);
            return null;
        }
    }

    private void Show()
    {
        IsDetecting = false;
        Tiers.Clear();
        if (Recommendation is not { } recommendation)
        {
            Status = Localizer.Get("Wizard_Hardware_Failed");
            return;
        }

        if (recommendation.Hardware is not { } hardware)
        {
            Status = Localizer.Get("Wizard_Hardware_Failed");
        }
        else
        {
            var memory = Format.FileSize(hardware.TotalMemoryBytes, Localizer.Culture);
            Status = recommendation.Gpu is { } gpu && recommendation.Provider != ExecutionProvider.Cpu
                ? Localizer.Format("Wizard_Hardware_Found", Localizer.Format("Wizard_Hardware_Gpu", gpu.Name, Format.FileSize(gpu.DedicatedMemoryBytes, Localizer.Culture), memory))
                : Localizer.Format("Wizard_Hardware_NoGpu", hardware.LogicalProcessorCount, memory);
        }

        foreach (var tier in recommendation.Tiers)
        {
            Tiers.Add(Card(tier));
        }

        // The tier chosen in the settings earlier (a rerun), else the recommended one.
        var preselected = recommendation.ConfiguredTierId ?? recommendation.RecommendedTierId;
        SelectedTier = Tiers.FirstOrDefault(card => card.TierId == preselected && card.IsEnabled)
            ?? Tiers.FirstOrDefault(card => card.IsRecommended)
            ?? Tiers.FirstOrDefault(card => card.IsEnabled);
    }

    private TierCardViewModel Card(TierOption tier)
    {
        var name = Localizer.Find("Hardware_Tier_" + CultureInfo.InvariantCulture.TextInfo.ToTitleCase(tier.TierId)) ?? tier.DisplayName;
        var size = Format.FileSize(tier.Size, Localizer.Culture);
        var caption = !tier.CanRun
            ? Localizer.Get("Wizard_Tier_NeedsGpu")
            : Localizer.Format(tier.TierId == HardwareSettings.TierIdOf(ModelTierChoice.Compact) ? "Wizard_Tier_Compact_Gpu" : "Wizard_Tier_Standard_Cpu", size);
        var automation = Localizer.Format(tier.IsRecommended ? "Wizard_Tier_NameRecommended" : "Wizard_Tier_Name", name, caption);
        return new TierCardViewModel(tier.TierId, name, caption, tier.IsRecommended, tier.CanRun, automation);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Hardware detection for the setup wizard failed")]
    private partial void LogDetectionFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Saving the setup wizard's model tier failed: {Reason}")]
    private partial void LogSaveFailed(string? reason);
}
