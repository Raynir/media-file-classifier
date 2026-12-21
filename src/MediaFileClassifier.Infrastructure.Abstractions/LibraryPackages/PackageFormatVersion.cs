using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;

/// <summary>
/// A library package format version, <c>MAJOR.MINOR</c> (D075). It's independent of the library schema version.
/// </summary>
/// <param name="Major">Bumped by breaking changes.</param>
/// <param name="Minor">Bumped by additive changes.</param>
public readonly record struct PackageFormatVersion(int Major, int Minor)
{
    /// <summary>
    /// Parses <c>MAJOR.MINOR</c>, e.g. <c>1.0</c>.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="version">The version, when it parses.</param>
    /// <returns>Whether the text is a version.</returns>
    public static bool TryParse([NotNullWhen(true)] string? text, out PackageFormatVersion version)
    {
        version = default;
        var parts = text?.Split('.');
        if (parts is not { Length: 2 }
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor))
        {
            return false;
        }

        version = new PackageFormatVersion(major, minor);
        return true;
    }

    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}");
}
