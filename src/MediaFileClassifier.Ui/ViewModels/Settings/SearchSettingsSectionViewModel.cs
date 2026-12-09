using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Search.History;
using MediaFileClassifier.UseCases.Search.History.ClearRecentSearches;
using MediatR;

namespace MediaFileClassifier.Ui.ViewModels.Settings;

/// <summary>
/// The recent searches in the Settings "Search" page (E09-S08-T03, D779, D780): "Remember recent searches" (an app
/// setting, on by default) and "Clear history…" (the open library's history). The questions are asked in place, as the
/// popup's "Clear all" asks: turning remembering off asks what to do with the searches already kept, and clearing asks
/// once.
/// </summary>
public sealed partial class SearchSettingsSectionViewModel : ViewModelBase, IDisposable
{
    private readonly ISettingsStore store;
    private readonly ILibrarySession session;
    private readonly ISender sender;
    private readonly Localizer localizer;
    private readonly Action<Action> post;
    private bool updating;

    /// <summary>
    /// Initializes a new instance of the <see cref="SearchSettingsSectionViewModel"/> class.
    /// </summary>
    /// <param name="store">Reads and writes the setting.</param>
    /// <param name="session">Holds the open library, whose history is cleared.</param>
    /// <param name="sender">Clears the history.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="post">Runs an action on the UI thread, or <see langword="null"/> for the Avalonia dispatcher.</param>
    public SearchSettingsSectionViewModel(ISettingsStore store, ILibrarySession session, ISender sender, Localizer localizer, Action<Action>? post = null)
    {
        this.store = store;
        this.session = session;
        this.sender = sender;
        this.localizer = localizer;
        this.post = post ?? (action => Dispatcher.UIThread.Post(action));
        RememberRecent = store.Get(SearchHistorySettings.RememberRecent);
        HasLibrary = session.Current is not null;
        store.Changed += OnSettingChanged;
        session.CurrentChanged += OnLibraryChanged;
    }

    /// <summary>
    /// Gets or sets a value indicating whether searches are remembered. Turning it off is stored only when the user
    /// answers <see cref="IsAskingDisable"/> with "Delete them" or "Keep them"; "Cancel" turns it back on.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOff))]
    public partial bool RememberRecent { get; set; }

    /// <summary>
    /// Gets a value indicating whether a library is open, so there is a history to clear.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AskClearCommand))]
    public partial bool HasLibrary { get; private set; }

    /// <summary>
    /// Gets a value indicating whether "Also delete the existing recent searches?" is asked.
    /// </summary>
    [ObservableProperty]
    public partial bool IsAskingDisable { get; private set; }

    /// <summary>
    /// Gets a value indicating whether "Clear all recent searches?" is asked.
    /// </summary>
    [ObservableProperty]
    public partial bool IsAskingClear { get; private set; }

    /// <summary>
    /// Gets what the last change did, such as "Recent searches cleared.", or an empty text.
    /// </summary>
    [ObservableProperty]
    public partial string Status { get; private set; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether remembering is off: "Recent searches are off." shows under the box.
    /// </summary>
    public bool IsOff => !RememberRecent && !IsAskingDisable;

    /// <summary>
    /// Gets the task of the last clearing, for tests.
    /// </summary>
    internal Task Clearing { get; private set; } = Task.CompletedTask;

    /// <inheritdoc />
    public void Dispose()
    {
        store.Changed -= OnSettingChanged;
        session.CurrentChanged -= OnLibraryChanged;
    }

    [RelayCommand(CanExecute = nameof(HasLibrary))]
    private void AskClear()
    {
        Status = string.Empty;
        IsAskingDisable = false;
        IsAskingClear = true;
    }

    [RelayCommand]
    private void ConfirmClear()
    {
        IsAskingClear = false;
        Clearing = ClearAsync();
    }

    [RelayCommand]
    private void CancelClear() => IsAskingClear = false;

    [RelayCommand]
    private void DeleteThem()
    {
        IsAskingDisable = false;
        TurnOff();
        Clearing = ClearAsync();
    }

    [RelayCommand]
    private void KeepThem()
    {
        IsAskingDisable = false;
        TurnOff();
    }

    [RelayCommand]
    private void CancelDisable()
    {
        IsAskingDisable = false;
        Show(true);
    }

    partial void OnRememberRecentChanged(bool value)
    {
        if (updating)
        {
            return;
        }

        Status = string.Empty;
        if (value)
        {
            IsAskingDisable = false;
            store.SetValue(SearchHistorySettings.RememberRecent, true);
            return;
        }

        // The box shows what the user did, but nothing is stored (recording goes on) until they say what to do with
        // the history already kept.
        IsAskingClear = false;
        IsAskingDisable = true;
        OnPropertyChanged(nameof(IsOff));
    }

    partial void OnIsAskingDisableChanged(bool value) => OnPropertyChanged(nameof(IsOff));

    private void TurnOff()
    {
        Show(false);
        store.SetValue(SearchHistorySettings.RememberRecent, false);
    }

    private void Show(bool value)
    {
        updating = true;
        try
        {
            RememberRecent = value;
        }
        finally
        {
            updating = false;
        }
    }

    private async Task ClearAsync()
    {
        try
        {
            await sender.Send(new ClearRecentSearchesCommand()).ConfigureAwait(true);
            Status = localizer.Get("Settings_Search_Cleared");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The library closed meanwhile, or its database can't be written: say so rather than "cleared".
            Status = localizer.Get("Settings_Search_ClearFailed");
        }
    }

    private void OnSettingChanged(object? sender, SettingChangedEventArgs e)
    {
        if (e.Setting.Key == SearchHistorySettings.RememberRecent.Key)
        {
            post(() =>
            {
                if (!IsAskingDisable)
                {
                    Show(store.Get(SearchHistorySettings.RememberRecent));
                    OnPropertyChanged(nameof(IsOff));
                }
            });
        }
    }

    private void OnLibraryChanged(object? sender, EventArgs e) => post(() =>
    {
        HasLibrary = session.Current is not null;
        IsAskingClear = false;
        Status = string.Empty;
    });
}
