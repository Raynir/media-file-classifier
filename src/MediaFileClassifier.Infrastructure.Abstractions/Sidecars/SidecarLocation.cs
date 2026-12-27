namespace MediaFileClassifier.Infrastructure.Abstractions.Sidecars;

/// <summary>
/// The sidecar paths of one media file. The two differ when <c>photo.xmp</c> can belong to more than one file: it is
/// still readable, but changes go to a new <c>photo.jpg.xmp</c>.
/// </summary>
/// <param name="ReadPath">The existing sidecar, or null if there is none.</param>
/// <param name="WritePath">The sidecar to update, or to create if it doesn't exist.</param>
public sealed record SidecarLocation(string? ReadPath, string WritePath);
