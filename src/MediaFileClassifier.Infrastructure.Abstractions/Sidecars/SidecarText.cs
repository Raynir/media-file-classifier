namespace MediaFileClassifier.Infrastructure.Abstractions.Sidecars;

/// <summary>
/// What to do with a text field of a sidecar: set it, clear it, or keep what another tool wrote. A field that is only
/// empty in the library is kept; clearing is for a value the user removed.
/// </summary>
public sealed record SidecarText
{
    private SidecarText(string? value) => Value = value;

    /// <summary>
    /// Gets the change that leaves the field as it is.
    /// </summary>
    public static SidecarText Keep { get; } = new((string?)null);

    /// <summary>
    /// Gets the change that removes the field, in every language.
    /// </summary>
    public static SidecarText Clear { get; } = new(string.Empty);

    /// <summary>
    /// Gets the new text: null to keep the field, empty to clear it.
    /// </summary>
    public string? Value { get; }

    /// <summary>
    /// Creates a change that sets the field.
    /// </summary>
    /// <param name="value">The text, which can't be blank.</param>
    /// <returns>The change.</returns>
    public static SidecarText Set(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);

        return new SidecarText(value);
    }
}
