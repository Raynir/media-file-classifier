using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Playback;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Playback;

namespace MediaFileClassifier.Ui.ViewModels.Settings;

/// <summary>
/// One entry of the "Video player" list.
/// </summary>
/// <param name="Kind">The player.</param>
/// <param name="Label">Its name, with "(not found)" when it isn't installed.</param>
public sealed record VideoPlayerOption(VideoPlayerKind Kind, string Label);

/// <summary>
/// The "Video player" setting (E14-S10): the player, its program, a custom player's arguments, and a test.
/// </summary>
public sealed partial class VideoPlayerSettingViewModel : ViewModelBase
{
    /// <summary>
    /// Where the test starts.
    /// </summary>
    public static readonly TimeSpan TestMoment = TimeSpan.FromSeconds(10);

    // The moment of the "Runs:" example.
    private static readonly TimeSpan ExampleMoment = TimeSpan.FromSeconds(84);

    private readonly ISettingsStore store;
    private readonly Localizer localizer;
    private readonly IExternalPlayers? players;
    private readonly VideoPlayerLauncher launcher;
    private readonly IFileDialogs? dialogs;
    private readonly IPlatformServices? platform;
    private readonly Dictionary<VideoPlayerKind, string?> found = [];
    private bool isLoading;
    private bool isSaving;

    /// <summary>
    /// Initializes a new instance of the <see cref="VideoPlayerSettingViewModel"/> class, and looks for the players.
    /// </summary>
    /// <param name="store">The player settings.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="launcher">Starts the test.</param>
    /// <param name="players">Finds the players; without them only the default app is offered.</param>
    /// <param name="dialogs">Asks for the program.</param>
    /// <param name="platform">Asks for a video to test with.</param>
    public VideoPlayerSettingViewModel(
        ISettingsStore store,
        Localizer localizer,
        VideoPlayerLauncher launcher,
        IExternalPlayers? players = null,
        IFileDialogs? dialogs = null,
        IPlatformServices? platform = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(localizer);

        this.store = store;
        this.localizer = localizer;
        this.launcher = launcher;
        this.players = players;
        this.dialogs = dialogs;
        this.platform = platform;

        store.Changed += (_, e) =>
        {
            if (e.Setting == KnownSettings.VideoPlayer || e.Setting == KnownSettings.VideoPlayerPath
                || e.Setting == KnownSettings.VideoPlayerName || e.Setting == KnownSettings.VideoPlayerArguments)
            {
                // Read now: a posted load runs after the save is over.
                var outside = !isSaving;
                if (Dispatcher.UIThread.CheckAccess())
                {
                    Reload(outside);
                }
                else
                {
                    Dispatcher.UIThread.Post(() => Reload(outside));
                }
            }
        };
        localizer.Changed += (_, _) => Load();

        Refresh();
    }

    /// <summary>
    /// Gets the players to choose from.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<VideoPlayerOption> Options { get; private set; } = [];

    /// <summary>
    /// Gets or sets the chosen player.
    /// </summary>
    [ObservableProperty]
    public partial VideoPlayerOption? Selected { get; set; }

    /// <summary>
    /// Gets or sets a custom player's name.
    /// </summary>
    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the program's path.
    /// </summary>
    [ObservableProperty]
    public partial string Program { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a custom player's arguments.
    /// </summary>
    [ObservableProperty]
    public partial string Arguments { get; set; } = string.Empty;

    /// <summary>
    /// Gets why the program wasn't saved, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? ProgramError { get; private set; }

    /// <summary>
    /// Gets why the arguments weren't saved, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? ArgumentsError { get; private set; }

    /// <summary>
    /// Gets what the arguments lack that doesn't stop them being saved, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? ArgumentsNote { get; private set; }

    /// <summary>
    /// Gets why the test didn't start, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? TestError { get; private set; }

    /// <summary>
    /// Gets a value indicating whether there is a player to test.
    /// </summary>
    public bool CanTest => Kind != VideoPlayerKind.Default;

    /// <summary>
    /// Gets a value indicating whether the custom player's fields show.
    /// </summary>
    public bool IsCustom => Kind == VideoPlayerKind.Custom;

    /// <summary>
    /// Gets a value indicating whether a known player's program shows.
    /// </summary>
    public bool ShowsFoundProgram => IsPreset && Program.Length > 0 && players?.Exists(Program) == true;

    /// <summary>
    /// Gets a value indicating whether a known player's program has to be chosen.
    /// </summary>
    public bool ShowsChooseProgram => IsPreset && !ShowsFoundProgram;

    /// <summary>
    /// Gets what a custom player runs, for an example video, or <see langword="null"/>.
    /// </summary>
    public string? RunsText
    {
        get
        {
            if (!IsCustom || Program.Length == 0
                || ExternalPlayerTemplate.Check(Arguments).Problem != ExternalPlayerTemplateProblem.None)
            {
                return null;
            }

            var arguments = ExternalPlayerTemplate.Fill(Arguments, @"D:\Videos\Example clip.mp4", ExampleMoment)
                .Select(argument => argument.Length == 0 || argument.Any(char.IsWhiteSpace) ? $"\"{argument}\"" : argument);
            return localizer.Format("Player_Runs", $"{Path.GetFileName(Program)} {string.Join(' ', arguments)}");
        }
    }

    private VideoPlayerKind Kind => store.Get(KnownSettings.VideoPlayer);

    private bool IsPreset => ExternalPlayerTemplate.Preset(Kind) is not null;

    /// <summary>
    /// Looks for the players again, as the settings page opens; a chosen player whose program is gone gets the one found.
    /// </summary>
    public void Refresh()
    {
        foreach (var kind in new[] { VideoPlayerKind.Vlc, VideoPlayerKind.Mpv, VideoPlayerKind.Mpchc })
        {
            found[kind] = players?.Find(kind);
        }

        if (found.GetValueOrDefault(Kind) is { } path && players?.Exists(store.Get(KnownSettings.VideoPlayerPath)) != true)
        {
            Save(KnownSettings.VideoPlayerPath, path);
        }

        Load();
    }

    private void Save(SettingDefinition setting, object value)
    {
        isSaving = true;
        try
        {
            store.SetValue(setting, value);
        }
        finally
        {
            isSaving = false;
        }
    }

    // A change from elsewhere, e.g. "reset to defaults", drops what was typed and couldn't be saved.
    private void Reload(bool outside)
    {
        if (outside)
        {
            ProgramError = null;
            ArgumentsError = null;
            TestError = null;
        }

        Load();
    }

    private void Load()
    {
        isLoading = true;
        try
        {
            VideoPlayerOption[] options = [.. Enum.GetValues<VideoPlayerKind>()
                .Where(kind => kind == VideoPlayerKind.Default || players is not null)
                .Select(kind => new VideoPlayerOption(kind, Label(kind)))];

            // The same list stays, so the box doesn't lose its choice while it is being made.
            if (!Options.SequenceEqual(options))
            {
                Options = options;
            }

            Selected = Options.FirstOrDefault(option => option.Kind == Kind) ?? Options[0];

            // A field with an error keeps what was typed.
            if (ProgramError is null)
            {
                Program = store.Get(KnownSettings.VideoPlayerPath);
            }

            if (ArgumentsError is null)
            {
                Arguments = store.Get(KnownSettings.VideoPlayerArguments);
            }

            Name = store.Get(KnownSettings.VideoPlayerName);

            // Custom chosen from the default app has no arguments yet.
            if (IsCustom && Arguments.Length == 0)
            {
                ArgumentsError = localizer.Get("Player_NeedsFile");
            }
        }
        finally
        {
            isLoading = false;
        }

        UpdateArgumentsNote();
        OnPropertyChanged(nameof(CanTest));
        OnPropertyChanged(nameof(IsCustom));
        OnPropertyChanged(nameof(ShowsFoundProgram));
        OnPropertyChanged(nameof(ShowsChooseProgram));
        OnPropertyChanged(nameof(RunsText));
    }

    private string Label(VideoPlayerKind kind)
    {
        var label = localizer.Get(KnownSettings.VideoPlayer.OptionLabelKey(kind));
        return found.TryGetValue(kind, out var path) && path is null
            ? localizer.Format("Player_OptionNotFound", label)
            : label;
    }

    partial void OnSelectedChanged(VideoPlayerOption? value)
    {
        if (isLoading || value is null || value.Kind == Kind)
        {
            return;
        }

        var previous = Kind;
        ProgramError = null;
        ArgumentsError = null;
        TestError = null;
        if (ExternalPlayerTemplate.Preset(value.Kind) is not null)
        {
            Save(KnownSettings.VideoPlayerPath, found.GetValueOrDefault(value.Kind) ?? string.Empty);
        }
        else if (value.Kind == VideoPlayerKind.Custom && ExternalPlayerTemplate.Preset(previous) is { } preset)
        {
            // Custom starts from the player that was chosen.
            Save(KnownSettings.VideoPlayerArguments, preset);
            Save(KnownSettings.VideoPlayerName, localizer.Get(KnownSettings.VideoPlayer.OptionLabelKey(previous)));
        }

        Save(KnownSettings.VideoPlayer, value.Kind);
        Load();
    }

    partial void OnNameChanged(string value)
    {
        if (!isLoading && value.Length <= KnownSettings.MaxVideoPlayerNameLength)
        {
            Save(KnownSettings.VideoPlayerName, value);
        }
    }

    partial void OnProgramChanged(string value)
    {
        if (isLoading)
        {
            return;
        }

        var path = value.Trim().Trim('"');
        ProgramError = path.Length == 0 || path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? null
            : localizer.Get("Player_NotExe");
        TestError = null;
        if (ProgramError is null)
        {
            Save(KnownSettings.VideoPlayerPath, path);
        }

        OnPropertyChanged(nameof(RunsText));
    }

    partial void OnArgumentsChanged(string value)
    {
        if (isLoading)
        {
            return;
        }

        var check = ExternalPlayerTemplate.Check(value);
        ArgumentsError = value.Length == 0 && !IsCustom ? null : check.Problem switch
        {
            ExternalPlayerTemplateProblem.MissingFile => localizer.Get("Player_NeedsFile"),
            ExternalPlayerTemplateProblem.UnbalancedQuotes => localizer.Get("Player_MissingQuote"),
            ExternalPlayerTemplateProblem.UnknownPlaceholder => localizer.Format("Player_UnknownPlaceholder", check.Placeholder!),
            _ => null,
        };
        TestError = null;
        if (ArgumentsError is null)
        {
            Save(KnownSettings.VideoPlayerArguments, value);
        }

        UpdateArgumentsNote();
        OnPropertyChanged(nameof(RunsText));
    }

    private void UpdateArgumentsNote()
    {
        var check = ExternalPlayerTemplate.Check(Arguments);
        ArgumentsNote = IsCustom && check is { Problem: ExternalPlayerTemplateProblem.None, HasTime: false }
            ? localizer.Get("Player_NoTime")
            : null;
    }

    [RelayCommand]
    private async Task BrowseAsync()
    {
        if (dialogs is null)
        {
            return;
        }

        var path = await dialogs.PickOpenFileAsync(new OpenFileRequest(
            localizer.Get("Player_PickProgramTitle"), [new FileTypeFilter(localizer.Get("Player_Programs"), ["*.exe"])]));
        if (path is not null)
        {
            Program = path;
        }
    }

    [RelayCommand]
    private async Task TestAsync()
    {
        TestError = null;
        if (platform is null)
        {
            return;
        }

        var videos = await platform.PickFilesAsync(new FilePickerRequest(
            localizer.Get("Player_PickVideoTitle"),
            AllowMultiple: false,
            [new FileTypeFilter(localizer.Get("Player_Videos"), ["*.mp4", "*.mkv", "*.mov", "*.avi", "*.webm", "*.wmv", "*.m4v"])]));
        if (videos.Count == 0)
        {
            return;
        }

        // Said here, not in a toast: the settings window is in front.
        var name = launcher.PlayerName;
        TestError = await launcher.TryStartAsync(videos[0], TestMoment) switch
        {
            ExternalPlayerStart.ProgramNotFound => localizer.Format("Player_NotFound", name),
            ExternalPlayerStart.CouldNotStart => localizer.Format("Player_CouldNotStart", name),
            _ => null,
        };
    }
}
