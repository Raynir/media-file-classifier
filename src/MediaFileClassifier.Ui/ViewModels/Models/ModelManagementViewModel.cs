using System.Collections.ObjectModel;
using System.Data.Common;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Models;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.Ui.Processing;
using MediaFileClassifier.UseCases.Models.GetModels;
using MediaFileClassifier.UseCases.Models.Speech;
using MediaFileClassifier.UseCases.Settings.SetSettingValue;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Models;

/// <summary>
/// The model management section of the AI &amp; Models settings (E17-S08-T01): every tier of every catalogue model,
/// installed or not, and installed models the catalogue doesn't know. Each row can be downloaded, imported, verified or
/// deleted. The list follows the model store.
/// </summary>
public sealed partial class ModelManagementViewModel : ViewModelBase, IDisposable
{
    private readonly ISender sender;
    private readonly IModelDialogs dialogs;
    private readonly Localizer localizer;
    private readonly IModelAvailability? availability;
    private readonly IModelStore? store;
    private readonly IFolderLauncher? folderLauncher;
    private readonly ISettingsStore? settings;
    private readonly ILogger logger;
    private readonly HeldAnalysisNotifier? held;
    private int refreshes;
    private int speechRefreshes;

    /// <summary>
    /// Initializes a new instance of the <see cref="ModelManagementViewModel"/> class.
    /// </summary>
    /// <param name="sender">Sends use case requests.</param>
    /// <param name="dialogs">The consent and file dialogs.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="availability">Tells when models are installed or deleted, or <see langword="null"/> where the app runs without AI.</param>
    /// <param name="store">The model store, whose folder the section can open, or <see langword="null"/> where the app runs without AI.</param>
    /// <param name="folderLauncher">Opens folders in the file manager, or <see langword="null"/> if the platform can't.</param>
    /// <param name="settings">The settings store, whose speech model setting the section follows, or <see langword="null"/>.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="held">Tells when the videos queued to be transcribed again have to wait for a limit.</param>
    public ModelManagementViewModel(
        ISender sender,
        IModelDialogs dialogs,
        Localizer localizer,
        IModelAvailability? availability = null,
        IModelStore? store = null,
        IFolderLauncher? folderLauncher = null,
        ILogger<ModelManagementViewModel>? logger = null,
        ISettingsStore? settings = null,
        HeldAnalysisNotifier? held = null)
    {
        this.held = held;
        this.sender = sender;
        this.dialogs = dialogs;
        this.localizer = localizer;
        this.availability = availability;
        this.store = store;
        this.folderLauncher = folderLauncher;
        this.settings = settings;
        this.logger = logger ?? (ILogger)NullLogger.Instance;
        localizer.Changed += OnLocalizerChanged;
        if (settings is not null)
        {
            settings.Changed += OnSettingChanged;
        }

        if (availability is not null)
        {
            availability.Changed += OnModelsChanged;
            Dispatcher.UIThread.Post(() => _ = RefreshAsync());
        }
    }

    /// <summary>
    /// Gets the models, one row per tier.
    /// </summary>
    public ObservableCollection<ModelRowViewModel> Rows { get; } = [];

    /// <summary>
    /// Gets the Whisper sizes, one row each (E06-S09-T05, D891).
    /// </summary>
    public ObservableCollection<ModelRowViewModel> SpeechRows { get; } = [];

    /// <summary>
    /// Gets the line under the Whisper sizes: which one is in use, or that none is.
    /// </summary>
    [ObservableProperty]
    public partial string SpeechSummary { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the offer to transcribe the videos that another size transcribed, or an empty string.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOtherModelVideos))]
    public partial string OtherModelText { get; private set; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether the re-transcribe offer shows.
    /// </summary>
    public bool HasOtherModelVideos => OtherModelText.Length > 0;

    /// <summary>
    /// Gets the error of the last refresh, or an empty string.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLoadError))]
    public partial string LoadError { get; private set; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether the list couldn't be read.
    /// </summary>
    public bool HasLoadError => LoadError.Length > 0;

    /// <summary>
    /// Gets a value indicating whether the model folder can be opened in the file manager.
    /// </summary>
    public bool CanOpenFolder => store is not null && folderLauncher is not null;

    /// <summary>
    /// Reads the list again. Rows that are downloading, verifying or deleting keep their state.
    /// </summary>
    /// <returns>A task that completes when the list is up to date.</returns>
    public async Task RefreshAsync()
    {
        var refresh = ++refreshes;
        IReadOnlyList<ModelListEntry> entries;
        try
        {
            entries = await sender.Send(new GetModelsQuery());
        }
        catch (Exception ex) when (ex is ModelStoreException or IOException or UnauthorizedAccessException)
        {
            LogRefreshFailed(ex);
            LoadError = localizer.Get("Models_LoadFailed");
            return;
        }

        if (refresh != refreshes)
        {
            // A later refresh started meanwhile; its result is newer.
            return;
        }

        LoadError = string.Empty;
        Sync(Rows, [.. entries.Where(entry => entry.Purpose != ModelPurpose.Transcription)]);
        Sync(SpeechRows, [.. entries.Where(entry => entry.Purpose == ModelPurpose.Transcription)]);
        await RefreshSpeechAsync().ConfigureAwait(true);
    }

    // Rebuilds a row list in the query's order without replacing the row objects, so focus and state survive.
    private void Sync(ObservableCollection<ModelRowViewModel> rows, List<ModelListEntry> entries)
    {
        var keep = new List<ModelRowViewModel>(entries.Count);
        foreach (var entry in entries)
        {
            var row = rows.FirstOrDefault(row => row.Matches(entry));
            if (row is null)
            {
                row = new ModelRowViewModel(entry, sender, dialogs, localizer, logger) { UseRequested = OnUseRequested };
            }
            else
            {
                row.Update(entry);
            }

            keep.Add(row);
        }

        for (var index = 0; index < keep.Count; index++)
        {
            var current = rows.IndexOf(keep[index]);
            if (current < 0)
            {
                rows.Insert(index, keep[index]);
            }
            else if (current != index)
            {
                rows.Move(current, index);
            }
        }

        while (rows.Count > keep.Count)
        {
            rows[^1].Dispose();
            rows.RemoveAt(rows.Count - 1);
        }
    }

    // Marks the size in use and the recommended one, and offers to transcribe again what another size transcribed.
    private async Task RefreshSpeechAsync()
    {
        if (SpeechRows.Count == 0)
        {
            return;
        }

        var refresh = ++speechRefreshes;
        SpeechModelState state;
        try
        {
            state = await sender.Send(new GetSpeechModelStateQuery());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or DbException)
        {
            LogRefreshFailed(ex);
            return;
        }

        if (refresh != speechRefreshes)
        {
            return;
        }

        foreach (var row in SpeechRows)
        {
            row.IsInUse = row.Entry.IsInstalled && row.Entry.ModelId == state.ModelId;
            row.IsRecommended = row.Entry.ModelId == state.RecommendedModelId;
            row.RefreshInUse();
        }

        var inUse = SpeechRows.FirstOrDefault(row => row.IsInUse);
        SpeechSummary = inUse is null ? localizer.Get("Models_Speech_None") : localizer.Format("Models_Speech_InUse", inUse.Name);
        OtherModelText = state.OtherModelVideos switch
        {
            0 => string.Empty,
            1 => localizer.Get("Models_Speech_Outdated_One"),
            var count => localizer.Format("Models_Speech_Outdated_Other", Format.Number(count)),
        };
    }

    private void OnUseRequested(ModelRowViewModel row) => _ = UseAsync(row);

    private async Task UseAsync(ModelRowViewModel row)
    {
        if (!row.CanSelect)
        {
            return;
        }

        try
        {
            await sender.Send(new SetSettingValueCommand(SpeechSettings.Model, row.Entry.ModelId));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or DbException)
        {
            LogRefreshFailed(ex);
        }

        // Also after a failure, so the radio the user clicked goes back to the size that is really in use.
        await RefreshSpeechAsync();
    }

    [RelayCommand]
    private async Task RetranscribeAsync()
    {
        OtherModelText = string.Empty;
        try
        {
            var result = await sender.Send(new RetranscribeVideosCommand());
            if (result.JobId is { } jobId)
            {
                held?.Queued(jobId, result.ItemCount);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or DbException)
        {
            LogRefreshFailed(ex);
        }
    }

    // Later hides the offer; the profile page's outdated count still includes these videos.
    [RelayCommand]
    private void HideRetranscribe() => OtherModelText = string.Empty;

    /// <inheritdoc />
    public void Dispose()
    {
        if (availability is not null)
        {
            availability.Changed -= OnModelsChanged;
        }

        localizer.Changed -= OnLocalizerChanged;
        if (settings is not null)
        {
            settings.Changed -= OnSettingChanged;
        }

        foreach (var row in Rows.Concat(SpeechRows))
        {
            row.Dispose();
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenFolder))]
    private async Task OpenFolderAsync()
    {
        if (store is null || folderLauncher is null)
        {
            return;
        }

        try
        {
            await folderLauncher.OpenFolderAsync(store.RootDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogOpenFolderFailed(ex);
        }
    }

    private void OnModelsChanged(object? sender, EventArgs e) => UiDispatch.Post(() => _ = RefreshAsync());

    private void OnSettingChanged(object? sender, SettingChangedEventArgs e)
    {
        if (e.Setting == SpeechSettings.Model)
        {
            UiDispatch.Post(() => _ = RefreshSpeechAsync());
        }
    }

    private void OnLocalizerChanged(object? sender, EventArgs e)
    {
        foreach (var row in Rows.Concat(SpeechRows))
        {
            row.RefreshTexts();
        }

        _ = RefreshSpeechAsync();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Opening the models folder failed")]
    private partial void LogOpenFolderFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Listing the models failed")]
    private partial void LogRefreshFailed(Exception exception);
}
