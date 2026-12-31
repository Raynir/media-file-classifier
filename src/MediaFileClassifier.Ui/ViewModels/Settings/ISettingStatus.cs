using MediaFileClassifier.Infrastructure.Abstractions.Settings;

namespace MediaFileClassifier.Ui.ViewModels.Settings;

/// <summary>
/// What a generated setting depends on outside the app, shown below its help text.
/// </summary>
public interface ISettingStatus
{
    /// <summary>
    /// Raised on the UI thread when the other members may have changed.
    /// </summary>
    event EventHandler? Changed;

    /// <summary>
    /// Gets the setting.
    /// </summary>
    SettingDefinition Setting { get; }

    /// <summary>
    /// Gets a value indicating whether the setting can be changed.
    /// </summary>
    bool CanChange { get; }

    /// <summary>
    /// Gets what keeps the setting from having an effect, or <see langword="null"/> for nothing.
    /// </summary>
    string? Text { get; }

    /// <summary>
    /// Gets the label of the link that helps, or <see langword="null"/> for none.
    /// </summary>
    string? LinkLabel { get; }

    /// <summary>
    /// Opens the link.
    /// </summary>
    /// <returns>A task that completes when it was opened.</returns>
    Task OpenLinkAsync();
}
