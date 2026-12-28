using MediaFileClassifier.Domain.Libraries;

namespace MediaFileClassifier.Ui.ViewModels.Libraries;

/// <summary>
/// A choice of a folder's sidecar picker (DNEW-565).
/// </summary>
/// <param name="Mode">The mode.</param>
/// <param name="Label">Its name.</param>
public sealed record SidecarModeOption(SidecarMode Mode, string Label);
