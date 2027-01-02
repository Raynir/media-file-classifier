namespace MediaFileClassifier.Infrastructure.Abstractions.Settings;

/// <summary>
/// App-level settings, stored as JSON in the app-data folder. Per-library settings live in the library database (E01-S03).
/// </summary>
public sealed record AppSettings
{
    /// <summary>
    /// Schema version written by this build. Version 2 moved the AI endpoint into <see cref="Values"/>.
    /// </summary>
    public const int CurrentSchemaVersion = 2;

    /// <summary>
    /// Schema version of the stored file, for future migrations.
    /// </summary>
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>
    /// Last main window placement, or <c>null</c> to use the default. Used on a monitor setup that
    /// <see cref="MainWindowPlacements"/> doesn't know.
    /// </summary>
    public WindowPlacement? MainWindow { get; init; }

    /// <summary>
    /// Main window placements for the last few monitor setups, most recent first, or <c>null</c> if none.
    /// </summary>
    public IReadOnlyList<MonitorPlacement>? MainWindowPlacements { get; init; }

    /// <summary>
    /// Main window panel layout, or <c>null</c> to use the default.
    /// </summary>
    public MainWindowLayout? MainWindowLayout { get; init; }

    /// <summary>
    /// Folder of the library opened last, or <c>null</c> if none.
    /// </summary>
    public string? LastLibraryPath { get; init; }

    /// <summary>
    /// Recently created or opened libraries, most recent first, or <c>null</c> if none (E02-S02).
    /// </summary>
    public IReadOnlyList<RecentLibrary>? RecentLibraries { get; init; }

    /// <summary>
    /// Values of the registered app-scope settings (E17-S01). Read and write them through <see cref="ISettingsStore"/>.
    /// </summary>
    /// <remarks>
    /// The JSON source generator sets a property missing from the file to <c>null</c>, so the setter maps that to empty.
    /// </remarks>
    public SettingValues Values
    {
        get;
        init => field = value ?? SettingValues.Empty;
    }

    = SettingValues.Empty;

    /// <summary>
    /// The OpenAI-compatible endpoints the user configured, or <c>null</c> if none were saved yet (E17-S02-T02).
    /// Added without a schema bump: a file without it reads as <c>null</c>. API keys aren't stored.
    /// </summary>
    public IReadOnlyList<AiEndpointSettings>? AiEndpoints { get; init; }

    /// <summary>
    /// Gets the AI tag normalisation overrides (E06-S04-T05). Added without a schema bump: a file without it reads as
    /// the defaults.
    /// </summary>
    public TagSettings Tags
    {
        get;
        init => field = value ?? new();
    }

    = new();

    /// <summary>
    /// Gets a value indicating whether the editors' "My fields" section is closed (E07-S06-T03). Added without a schema
    /// bump: a file without it reads as open.
    /// </summary>
    public bool MyFieldsCollapsed { get; init; }

    /// <summary>
    /// Gets a value indicating whether the full-screen viewer fills the app window instead of the screen (E14-S08).
    /// Added without a schema bump: a file without it reads as full screen.
    /// </summary>
    public bool ViewerInWindow { get; init; }

    /// <summary>
    /// Gets a value indicating whether the full-screen viewer's metadata panel is open (E14-S08). Added without a
    /// schema bump: a file without it reads as closed.
    /// </summary>
    public bool ViewerMetadata { get; init; }

    /// <summary>
    /// Gets how long a picture stays in the full-screen viewer's slideshow, in seconds; 0 until chosen, which means 5.
    /// </summary>
    public int ViewerSlideshowSeconds { get; init; }

    /// <summary>
    /// Gets a value indicating whether the operating system has said once that the hidden app goes on working (E05-S07).
    /// </summary>
    public bool HiddenNoticeShown { get; init; }

    /// <summary>
    /// Gets what the guide window remembers, or <see langword="null"/> before it was first opened.
    /// </summary>
    public GuideState? Guide { get; init; }
}
