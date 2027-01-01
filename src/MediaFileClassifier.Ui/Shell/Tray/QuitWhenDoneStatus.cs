using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.ViewModels.Settings;

namespace MediaFileClassifier.Ui.Shell.Tray;

/// <summary>
/// Turns off the setting <see cref="KnownSettings.QuitWhenDone"/> while closing the window never hides it for work that
/// remains (E05-S07).
/// </summary>
public sealed class QuitWhenDoneStatus : ISettingStatus
{
    private readonly ISettingsStore settings;

    /// <summary>
    /// Initializes a new instance of the <see cref="QuitWhenDoneStatus"/> class.
    /// </summary>
    /// <param name="settings">The settings.</param>
    public QuitWhenDoneStatus(ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        this.settings = settings;
        settings.Changed += (_, e) =>
        {
            if (e.Setting == KnownSettings.CloseWindow)
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        };
    }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public SettingDefinition Setting => KnownSettings.QuitWhenDone;

    /// <inheritdoc />
    public bool CanChange => HiddenWork.Applies(settings.Get(KnownSettings.CloseWindow));

    /// <inheritdoc />
    public string? Text => null;

    /// <inheritdoc />
    public string? LinkLabel => null;

    /// <inheritdoc />
    public Task OpenLinkAsync() => Task.CompletedTask;
}
