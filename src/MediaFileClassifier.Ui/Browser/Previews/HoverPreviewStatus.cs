using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.Ui.ViewModels.Settings;

namespace MediaFileClassifier.Ui.Browser.Previews;

/// <summary>
/// Says under "Play previews on hover" that Windows' animation effects are off, which stops the previews whatever the
/// setting says (E14-S09).
/// </summary>
public sealed class HoverPreviewStatus : ISettingStatus
{
    private static readonly Uri WindowsSettings = new("ms-settings:easeofaccess-visualeffects");

    private readonly Localizer localizer;
    private readonly ILinkLauncher links;
    private readonly IAnimationSettings? animations;

    /// <summary>
    /// Initializes a new instance of the <see cref="HoverPreviewStatus"/> class.
    /// </summary>
    /// <param name="localizer">The texts.</param>
    /// <param name="links">Opens Windows' settings.</param>
    /// <param name="animations">Windows' animation setting; without one animations count as on.</param>
    public HoverPreviewStatus(Localizer localizer, ILinkLauncher links, IAnimationSettings? animations = null)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(links);
        this.localizer = localizer;
        this.links = links;
        this.animations = animations;
        if (animations is not null)
        {
            animations.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public SettingDefinition Setting => BrowserSettings.HoverPreviews;

    /// <inheritdoc />
    public bool CanChange => true;

    /// <inheritdoc />
    public string? Text => IsOffInWindows ? localizer.Get("Setting_HoverPreviews_AnimationsOff") : null;

    /// <inheritdoc />
    public string? LinkLabel => IsOffInWindows ? localizer.Get("Setting_HoverPreviews_Open") : null;

    private bool IsOffInWindows => animations?.AreAnimationsEnabled == false;

    /// <inheritdoc />
    public Task OpenLinkAsync() => links.OpenAsync(WindowsSettings);
}
