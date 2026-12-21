using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;

/// <summary>
/// What a library package holds (E07-S08): the whole library, selected folders or a selection.
/// </summary>
public enum PackageScope
{
    /// <summary>
    /// Every item that isn't excluded, every folder, collection and saved search.
    /// </summary>
    Library,

    /// <summary>
    /// The items of the chosen folders, and what they refer to.
    /// </summary>
    Folders,

    /// <summary>
    /// The chosen items, and what they refer to.
    /// </summary>
    Selection,
}

/// <summary>
/// Which embeddings a package holds (D074).
/// </summary>
public enum PackageEmbeddings
{
    /// <summary>
    /// None: the target device embeds the items again.
    /// </summary>
    None,

    /// <summary>
    /// Only the active search model's, the default.
    /// </summary>
    ActiveModel,

    /// <summary>
    /// Every model's.
    /// </summary>
    AllModels,
}

/// <summary>
/// The choices of an export.
/// </summary>
/// <param name="Scope">What is exported.</param>
/// <param name="Embeddings">Which embeddings are included.</param>
/// <param name="FolderIds">The folders, for <see cref="PackageScope.Folders"/>.</param>
/// <param name="ItemIds">The items, for <see cref="PackageScope.Selection"/>.</param>
public sealed record LibraryPackageOptions(
    PackageScope Scope = PackageScope.Library,
    PackageEmbeddings Embeddings = PackageEmbeddings.ActiveModel,
    IReadOnlyList<Id<IndexedFolder>>? FolderIds = null,
    IReadOnlyList<Id<MediaItem>>? ItemIds = null)
{
    /// <summary>
    /// Gets the options of a whole-library export with the active model's embeddings.
    /// </summary>
    public static LibraryPackageOptions Default { get; } = new();

    /// <summary>
    /// Gets the manifest value of a scope.
    /// </summary>
    /// <param name="scope">The scope.</param>
    /// <returns><c>library</c>, <c>folders</c> or <c>selection</c>.</returns>
    public static string ToManifestValue(PackageScope scope) => scope switch
    {
        PackageScope.Library => "library",
        PackageScope.Folders => "folders",
        PackageScope.Selection => "selection",
        _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "Unknown package scope."),
    };

    /// <summary>
    /// Reads a scope from its manifest value.
    /// </summary>
    /// <param name="value">The manifest value.</param>
    /// <returns>The scope, or <see langword="null"/> when the value isn't one.</returns>
    public static PackageScope? FromManifestValue(string? value) => value switch
    {
        "library" => PackageScope.Library,
        "folders" => PackageScope.Folders,
        "selection" => PackageScope.Selection,
        _ => null,
    };
}
