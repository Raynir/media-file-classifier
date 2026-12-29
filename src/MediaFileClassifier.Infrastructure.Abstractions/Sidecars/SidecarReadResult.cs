namespace MediaFileClassifier.Infrastructure.Abstractions.Sidecars;

/// <summary>
/// The content of a sidecar, as far as the app knows it.
/// </summary>
/// <param name="Status">Whether the sidecar was read. The values are empty in every case but <see cref="SidecarReadStatus.Read"/>.</param>
/// <param name="Path">The sidecar, or null if there is none.</param>
public sealed record SidecarReadResult(SidecarReadStatus Status, string? Path)
{
    /// <summary>
    /// Gets the title, in the default language, or null if there is none.
    /// </summary>
    public string? Title { get; init; }

    /// <summary>
    /// Gets the description, in the default language, or null if there is none.
    /// </summary>
    public string? Description { get; init; }

    /// <summary>
    /// Gets the keywords as the sidecar has them, without blank ones.
    /// </summary>
    public IReadOnlyList<string> Keywords { get; init; } = [];
}
