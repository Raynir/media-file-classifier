using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Models;
using MediaFileClassifier.UseCases.Models.DownloadModel;
using MediaFileClassifier.UseCases.Models.GetModelOffer;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Setup;

/// <summary>
/// Where a model of the models step is.
/// </summary>
public enum ModelChoiceState
{
    /// <summary>Not installed, and not downloading.</summary>
    Available,

    /// <summary>Downloading.</summary>
    Downloading,

    /// <summary>Installed.</summary>
    Installed,

    /// <summary>The download failed or was cancelled.</summary>
    Failed,
}

/// <summary>
/// A model row of the models step (D846): name, size, license and source as the consent window shows them (D032), and
/// whether the user wants it. The search model is required; the others are optional.
/// </summary>
public sealed partial class ModelChoiceViewModel : ViewModelBase
{
    private readonly Localizer localizer;

    /// <summary>
    /// Initializes a new instance of the <see cref="ModelChoiceViewModel"/> class.
    /// </summary>
    /// <param name="purpose">What the model does.</param>
    /// <param name="offer">What would be downloaded.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="isRequired">Whether search needs it, so it can't be unticked.</param>
    /// <param name="isSelected">Whether it's ticked at first.</param>
    /// <param name="hint">A line under the name, or <see langword="null"/>.</param>
    public ModelChoiceViewModel(ModelPurpose purpose, ModelOffer offer, Localizer localizer, bool isRequired, bool isSelected, string? hint = null)
    {
        ArgumentNullException.ThrowIfNull(offer);
        ArgumentNullException.ThrowIfNull(localizer);
        this.localizer = localizer;
        Purpose = purpose;
        Name = localizer.Format("Wizard_Model_" + purpose, offer.DisplayName);
        Size = offer.Size;
        SizeText = Format.FileSize(offer.Size, localizer.Culture);
        License = offer.License;
        LicenseUrl = offer.LicenseUrl;
        SourceHost = offer.Source.Host;
        IsRequired = isRequired;
        Hint = hint;
        State = offer.IsInstalled ? ModelChoiceState.Installed : ModelChoiceState.Available;
        IsSelected = isRequired || isSelected || offer.IsInstalled;
    }

    /// <summary>Gets what the model does.</summary>
    public ModelPurpose Purpose { get; }

    /// <summary>Gets the row's name, e.g. "Search model (SigLIP 2)".</summary>
    public string Name { get; }

    /// <summary>Gets the download size in bytes.</summary>
    public long Size { get; }

    /// <summary>Gets the download size, e.g. "0.9 GB".</summary>
    public string SizeText { get; }

    /// <summary>Gets the license name.</summary>
    public string License { get; }

    /// <summary>Gets the license text's address.</summary>
    public Uri LicenseUrl { get; }

    /// <summary>Gets the host the files come from, e.g. huggingface.co.</summary>
    public string SourceHost { get; }

    /// <summary>Gets a value indicating whether search needs the model, so it can't be unticked.</summary>
    public bool IsRequired { get; }

    /// <summary>Gets a line under the name, e.g. "Not needed if you use a local AI server.", or <see langword="null"/>.</summary>
    public string? Hint { get; }

    /// <summary>Gets a value indicating whether the row has a hint.</summary>
    public bool HasHint => !string.IsNullOrEmpty(Hint);

    /// <summary>
    /// Gets or sets a value indicating whether the model is wanted.
    /// </summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>
    /// Gets or sets where the model is.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status), nameof(CanChange), nameof(IsInstalled))]
    public partial ModelChoiceState State { get; set; }

    /// <summary>
    /// Gets or sets the download progress, from 0 to 1.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status))]
    public partial double Fraction { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the step has started its downloads, so the ticks are fixed.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChange))]
    public partial bool IsLocked { get; set; }

    /// <summary>Gets a value indicating whether the model is installed.</summary>
    public bool IsInstalled => State == ModelChoiceState.Installed;

    /// <summary>Gets a value indicating whether the tick can change.</summary>
    public bool CanChange => !IsRequired && !IsLocked && State == ModelChoiceState.Available;

    /// <summary>
    /// Gets the row's status: "Required", "Installed", "42 %", "Couldn't download", or nothing.
    /// </summary>
    public string Status => State switch
    {
        ModelChoiceState.Installed => localizer.Get("Wizard_Model_Installed"),
        ModelChoiceState.Downloading => localizer.Format("Wizard_Model_Percent", (int)(Fraction * 100)),
        ModelChoiceState.Failed => localizer.Get("Wizard_Model_Failed"),
        _ => IsRequired ? localizer.Get("Wizard_Model_Required") : string.Empty,
    };
}

/// <summary>
/// The models step (D846): a row per model with its size and license, the search model required, text in pictures
/// ticked and descriptions unticked (MFC-898, user 2026-12-17). Download is the consent: the search model downloads
/// through the model banner, so the banner carries it on after the wizard, and the others beside it. Next is enabled
/// as soon as the downloads start; the footer shows their progress from any step.
/// </summary>
public sealed partial class ModelsStepViewModel : WizardStepViewModel, IDisposable
{
    /// <summary>
    /// How long the footer says "Models ready" after the downloads ended.
    /// </summary>
    public static readonly TimeSpan ReadyDuration = TimeSpan.FromSeconds(3);

    private readonly ISender sender;
    private readonly ModelBannerViewModel banner;
    private readonly ILogger logger;
    private readonly UiTimer readyTimer;
    private readonly List<CancellationTokenSource> downloads = [];
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="ModelsStepViewModel"/> class.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    /// <param name="sender">Reads the offers and downloads the optional models.</param>
    /// <param name="banner">The model banner, which downloads and imports the search model.</param>
    /// <param name="clock">Times the "Models ready" message.</param>
    /// <param name="logger">Logger.</param>
    public ModelsStepViewModel(Localizer localizer, ISender sender, ModelBannerViewModel banner, TimeProvider? clock = null, ILogger? logger = null)
        : base(WizardStepId.Models, localizer)
    {
        ArgumentNullException.ThrowIfNull(banner);
        this.sender = sender;
        this.banner = banner;
        this.logger = logger ?? NullLogger.Instance;
        readyTimer = new UiTimer(clock ?? TimeProvider.System, ReadyDuration);
        readyTimer.Tick += (_, _) =>
        {
            readyTimer.Stop();
            ShowsReady = false;
        };
        banner.PropertyChanged += OnBannerChanged;
        CanGoNext = false;
    }

    /// <inheritdoc />
    public override string Title => Localizer.Get("Wizard_Models_Title");

    /// <inheritdoc />
    public override string Intro => Localizer.Get("Wizard_Models_Intro");

    /// <inheritdoc />
    public override string? Result => IsFailed
        ? Localizer.Get("Wizard_Done_ModelsFailed")
        : IsDownloading ? Localizer.Format("Wizard_Done_Models", Percent) : Localizer.Get("Wizard_Done_ModelsReady");

    /// <inheritdoc />
    public override string? SkippedResult => AllInstalled ? Localizer.Get("Wizard_Done_ModelsReady") : Localizer.Get("Wizard_Done_ModelsSkipped");

    /// <summary>
    /// Gets the model rows.
    /// </summary>
    public ObservableCollection<ModelChoiceViewModel> Models { get; } = [];

    /// <summary>
    /// Gets the hosts the files come from, e.g. "Source: huggingface.co. Files are checked after downloading.".
    /// </summary>
    [ObservableProperty]
    public partial string Source { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the size of the ticked models still to download, e.g. "1.0 GB".
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DownloadLabel))]
    public partial string Total { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the download button's text, e.g. "Download 1.0 GB".
    /// </summary>
    public string DownloadLabel => Localizer.Format("Wizard_Models_Download", Total);

    /// <summary>
    /// Gets a value indicating whether the downloads were started, or the files imported.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownload))]
    [NotifyCanExecuteChangedFor(nameof(DownloadCommand), nameof(ImportCommand))]
    public partial bool IsStarted { get; private set; }

    /// <summary>
    /// Gets a value indicating whether every model is installed, so the button gives way to "Models are installed".
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownload))]
    [NotifyCanExecuteChangedFor(nameof(DownloadCommand), nameof(ImportCommand))]
    public partial bool AllInstalled { get; private set; }

    /// <summary>
    /// Gets a value indicating whether Download and Import show.
    /// </summary>
    public bool CanDownload => !IsStarted && !AllInstalled;

    /// <summary>
    /// Gets a value indicating whether a download runs: the footer shows its strip.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StripText), nameof(ShowsStrip))]
    public partial bool IsDownloading { get; private set; }

    /// <summary>
    /// Gets a value indicating whether a download failed: the step shows the error, with Retry and Import.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StripText), nameof(ShowsStrip))]
    [NotifyCanExecuteChangedFor(nameof(RetryCommand))]
    public partial bool IsFailed { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the footer says "Models ready", for a few seconds after the downloads ended.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StripText), nameof(ShowsStrip))]
    public partial bool ShowsReady { get; private set; }

    /// <summary>
    /// Gets the downloads' progress, from 0 to 100.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StripText), nameof(StripName))]
    public partial int Percent { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the footer's strip shows.
    /// </summary>
    public bool ShowsStrip => IsDownloading || IsFailed || ShowsReady;

    /// <summary>
    /// Gets the footer strip's text: "Downloading models 42 %", "Models ready" or the failure.
    /// </summary>
    public string StripText => IsDownloading
        ? Localizer.Format("Wizard_Models_Strip", Percent)
        : IsFailed ? Localizer.Get("Wizard_Models_Failed") : ShowsReady ? Localizer.Get("Wizard_Models_Ready") : string.Empty;

    /// <summary>
    /// Gets the progress bar's name for screen readers, e.g. "Downloading models, 42 percent".
    /// </summary>
    public string StripName => Localizer.Format("Wizard_Models_StripName", Percent);

    /// <inheritdoc />
    public override async Task EnterAsync()
    {
        // Read again each time until the downloads start: Back on the hardware step may have changed the tier.
        if (IsStarted)
        {
            return;
        }

        try
        {
            var embedding = await sender.Send(new GetModelOfferQuery(ModelPurpose.Embedding));
            var ocr = await sender.Send(new GetModelOfferQuery(ModelPurpose.Ocr));
            var describer = await sender.Send(new GetModelOfferQuery(ModelPurpose.Describer));
            Models.Clear();
            if (embedding is not null)
            {
                Models.Add(Watch(new ModelChoiceViewModel(ModelPurpose.Embedding, embedding, Localizer, isRequired: true, isSelected: true)));
            }

            if (ocr is not null)
            {
                Models.Add(Watch(new ModelChoiceViewModel(ModelPurpose.Ocr, ocr, Localizer, isRequired: false, isSelected: true)));
            }

            if (describer is not null)
            {
                Models.Add(Watch(new ModelChoiceViewModel(ModelPurpose.Describer, describer, Localizer, isRequired: false, isSelected: false, Localizer.Get("Wizard_Model_DescriberHint"))));
            }

            var hosts = new[] { embedding, ocr, describer }.OfType<ModelOffer>().Select(offer => offer.Source.Host).Distinct(StringComparer.OrdinalIgnoreCase);
            Source = Localizer.Format("Wizard_Models_Source", string.Join(", ", hosts));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            // Without the offers the step can't download; Skip still leaves the banner, which offers it again.
            LogLoadFailed(ex);
        }

        Update();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // The downloads carry on after the wizard (D846): the banner shows the search model's, the others finish quietly.
        disposed = true;
        banner.PropertyChanged -= OnBannerChanged;
        readyTimer.Dispose();
    }

    [RelayCommand(CanExecute = nameof(CanDownload))]
    private void Download()
    {
        IsStarted = true;
        foreach (var model in Models.Where(model => model.IsSelected && model.State == ModelChoiceState.Available))
        {
            _ = RunAsync(model);
        }

        Update();
    }

    [RelayCommand(CanExecute = nameof(CanDownload))]
    private async Task ImportAsync()
    {
        await banner.ImportCommand.ExecuteAsync(null);
        if (banner.State == ModelBannerState.Hidden && Models.FirstOrDefault(model => model.Purpose == ModelPurpose.Embedding) is { } search)
        {
            // Import covers the search model only: a ticked model still to fetch keeps its Download button.
            search.State = ModelChoiceState.Installed;
        }

        Update();
    }

    [RelayCommand(CanExecute = nameof(IsFailed))]
    private void Retry()
    {
        IsFailed = false;
        foreach (var model in Models.Where(model => model.IsSelected && model.State == ModelChoiceState.Failed))
        {
            _ = RunAsync(model);
        }

        Update();
    }

    [RelayCommand]
    private void Cancel()
    {
        if (banner.IsDownloading)
        {
            banner.CancelDownloadCommand.Execute(null);
        }

        foreach (var download in downloads)
        {
            download.Cancel();
        }
    }

    private async Task RunAsync(ModelChoiceViewModel model)
    {
        model.Fraction = 0;
        model.State = ModelChoiceState.Downloading;
        Update();
        if (model.Purpose == ModelPurpose.Embedding)
        {
            try
            {
                await banner.StartDownloadAsync();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The banner shows download failures itself; anything else lands here, so the step says it failed.
                LogDownloadFailed(ex, model.Purpose);
            }

            model.State = banner.State == ModelBannerState.Hidden ? ModelChoiceState.Installed : ModelChoiceState.Failed;
        }
        else
        {
            var cancellation = new CancellationTokenSource();
            downloads.Add(cancellation);
            try
            {
                var progress = new Progress<ModelDownloadProgress>(value =>
                {
                    model.Fraction = value.Phase == ModelDownloadPhase.Installing ? 1 : value.Fraction;
                    Update();
                });
                await sender.Send(new DownloadModelCommand(model.Purpose, progress), cancellation.Token);
                model.State = ModelChoiceState.Installed;
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                model.State = ModelChoiceState.Failed;
            }
            catch (Exception ex) when (ex is ModelDownloadException or ModelStoreException or IOException or HttpRequestException or UnauthorizedAccessException)
            {
                LogDownloadFailed(ex, model.Purpose);
                model.State = ModelChoiceState.Failed;
            }
            finally
            {
                downloads.Remove(cancellation);
                cancellation.Dispose();
            }
        }

        var wasDownloading = IsDownloading;
        Update();
        if (wasDownloading && !IsDownloading && !IsFailed && !disposed)
        {
            ShowsReady = true;
            readyTimer.Start();
        }
    }

    private ModelChoiceViewModel Watch(ModelChoiceViewModel model)
    {
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ModelChoiceViewModel.IsSelected))
            {
                Update();
            }
        };
        return model;
    }

    private void Update()
    {
        AllInstalled = Models.Count > 0 && Models.Where(model => model.IsSelected).All(model => model.IsInstalled) && Models.Where(model => model.IsRequired).All(model => model.IsInstalled);
        if (AllInstalled && !IsStarted)
        {
            // Nothing to download (a rerun): Next goes on at once.
            CanGoNext = true;
        }
        else
        {
            CanGoNext = IsStarted;
        }

        foreach (var model in Models)
        {
            model.IsLocked = IsStarted;
        }

        var remaining = Models.Where(model => model.IsSelected && model.State == ModelChoiceState.Available).Sum(model => model.Size);
        Total = Format.FileSize(remaining, Localizer.Culture);

        var running = Models.Where(model => model.State == ModelChoiceState.Downloading).ToList();
        IsDownloading = running.Count > 0;
        IsFailed = !IsDownloading && Models.Any(model => model.IsSelected && model.State == ModelChoiceState.Failed);
        var size = running.Sum(model => model.Size);
        Percent = size == 0 ? 0 : (int)(running.Sum(model => model.Size * model.Fraction) / size * 100);
        if (IsDownloading || IsFailed)
        {
            readyTimer.Stop();
            ShowsReady = false;
        }
    }

    private void OnBannerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ModelBannerViewModel.ProgressPercent)
            || Models.FirstOrDefault(model => model.Purpose == ModelPurpose.Embedding && model.State == ModelChoiceState.Downloading) is not { } search)
        {
            return;
        }

        search.Fraction = banner.ProgressPercent / 100;
        Update();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The setup wizard couldn't read the model offers")]
    private partial void LogLoadFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The setup wizard couldn't download the {Purpose} model")]
    private partial void LogDownloadFailed(Exception exception, ModelPurpose purpose);
}
