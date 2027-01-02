namespace MediaFileClassifier.Infrastructure.Abstractions.Settings;

/// <summary>What the guide window remembers (D1518).</summary>
/// <param name="Topic">ID of the last topic shown.</param>
/// <param name="Placement">The window's last place and size.</param>
public sealed record GuideState(string? Topic, WindowPlacement? Placement);
