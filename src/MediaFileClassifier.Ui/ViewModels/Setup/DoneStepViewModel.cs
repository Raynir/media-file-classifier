using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Platform;

namespace MediaFileClassifier.Ui.ViewModels.Setup;

/// <summary>
/// The last step (D848): one line per earlier step with its result, e.g. the download progress, or that it was
/// skipped. When FFmpeg wasn't found, it also says that videos need it and opens the folder to put it in (MFC-1166).
/// </summary>
/// <param name="localizer">UI strings.</param>
/// <param name="server">The local server step, to say when no server was found, or <see langword="null"/>.</param>
/// <param name="capabilities">Tells whether FFmpeg was found, or <see langword="null"/> to say nothing about it.</param>
/// <param name="paths">The app's folders, for the folder to put FFmpeg in, or <see langword="null"/>.</param>
/// <param name="folderLauncher">Opens that folder, or <see langword="null"/>.</param>
public sealed partial class DoneStepViewModel(
    Localizer localizer,
    WizardStepViewModel? server = null,
    ICapabilityService? capabilities = null,
    IAppPaths? paths = null,
    IFolderLauncher? folderLauncher = null) : WizardStepViewModel(WizardStepId.Done, localizer)
{
    /// <inheritdoc />
    public override string Title => Localizer.Get("Wizard_Done_Title");

    /// <summary>
    /// Gets a value indicating whether the FFmpeg notice shows: FFmpeg wasn't found and the folder to put it in is known.
    /// </summary>
    [ObservableProperty]
    public partial bool IsFfmpegMissing { get; private set; }

    /// <summary>
    /// Gets the notice's heading.
    /// </summary>
    public string FfmpegTitle => Localizer.Get("Wizard_Done_FfmpegTitle");

    /// <summary>
    /// Gets how to install FFmpeg.
    /// </summary>
    public string FfmpegHowTo => Localizer.Get("Wizard_Done_FfmpegHowTo");

    /// <summary>
    /// Gets the folder to put FFmpeg in, which app updates don't touch.
    /// </summary>
    public string FfmpegFolder => paths?.FfmpegDirectory ?? string.Empty;

    /// <summary>
    /// Gets the label of the button that opens that folder.
    /// </summary>
    public string OpenFfmpegFolderLabel => Localizer.Get("Wizard_Done_FfmpegFolder");

    /// <summary>
    /// Lists what the earlier steps did.
    /// </summary>
    /// <param name="steps">The wizard's steps, this one included.</param>
    public void Summarize(IEnumerable<WizardStepViewModel> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        IsFfmpegMissing = paths is not null && folderLauncher is not null && capabilities?.Get(KnownCapabilities.VideoAnalysis).IsAvailable == false;
        Lines.Clear();
        foreach (var step in steps.Where(step => step.Id is not (WizardStepId.Welcome or WizardStepId.Done)))
        {
            Lines.Add(step.IsSkipped ? step.SkippedResult ?? Localizer.Format("Wizard_Done_StepSkipped", step.Name) : step.Result ?? Localizer.Format("Wizard_Done_StepDone", step.Name));
        }

        // The local server step exists only when a server was found (D847); without it, the page says so.
        if (server is { IsIncluded: false })
        {
            Lines.Add(Localizer.Get("Wizard_Server_None"));
        }
    }

    [RelayCommand]
    private Task OpenFfmpegFolderAsync() => folderLauncher?.OpenFolderAsync(FfmpegFolder) ?? Task.CompletedTask;
}
