using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Abstractions.Updates;

namespace MediaFileClassifier.UseCases.Updates;

/// <summary>
/// The settings of auto-update (E19-S05, D840). The first two show in Settings › Updates; the first-run wizard's privacy
/// step shows <see cref="CheckAutomatically"/> too (D850). The others are the updater's own memory and aren't listed.
/// </summary>
public static class UpdateSettings
{
    /// <summary>
    /// Whether the app checks for updates when it starts and once a day. Checking never installs anything.
    /// </summary>
    public static readonly BooleanSetting CheckAutomatically = new(
        "updates.checkAutomatically", SettingScope.App, SettingCategories.Updates, "Setting_UpdateCheck", defaultValue: true)
    {
        HelpKey = "Setting_UpdateCheck_Help",
        Order = 100,
    };

    /// <summary>
    /// The release channel: Stable, or Beta for prereleases too (D865).
    /// </summary>
    public static readonly ChoiceSetting<UpdateChannel> Channel = new(
        "updates.channel", SettingScope.App, SettingCategories.Updates, "Setting_UpdateChannel", UpdateChannel.Stable)
    {
        HelpKey = "Setting_UpdateChannel_Help",
        Order = 200,
    };

    /// <summary>
    /// The version the user chose to skip (D841), or empty.
    /// </summary>
    public static readonly TextSetting SkippedVersion = new(
        "updates.skippedVersion", SettingScope.App, SettingCategories.Updates, "Setting_UpdateSkipped", defaultValue: string.Empty);

    /// <summary>
    /// The newest version a toast announced, so each release is announced once (D837), or empty.
    /// </summary>
    public static readonly TextSetting AnnouncedVersion = new(
        "updates.announcedVersion", SettingScope.App, SettingCategories.Updates, "Setting_UpdateAnnounced", defaultValue: string.Empty);

    /// <summary>
    /// When the last check succeeded, in the round-trip format, or empty.
    /// </summary>
    public static readonly TextSetting LastCheckedAt = new(
        "updates.lastCheckedAt", SettingScope.App, SettingCategories.Updates, "Setting_UpdateLastChecked", defaultValue: string.Empty);

    /// <summary>
    /// The version that ran last, so the first start of a new one says "Updated to …" (D842), or empty.
    /// </summary>
    public static readonly TextSetting LastRunVersion = new(
        "updates.lastRunVersion", SettingScope.App, SettingCategories.Updates, "Setting_UpdateLastRun", defaultValue: string.Empty);

    /// <summary>
    /// The version an exit handed to the installer to apply, so the next start can tell whether it worked (D841), or
    /// empty.
    /// </summary>
    public static readonly TextSetting ApplyingVersion = new(
        "updates.applyingVersion", SettingScope.App, SettingCategories.Updates, "Setting_UpdateApplying", defaultValue: string.Empty);
}
