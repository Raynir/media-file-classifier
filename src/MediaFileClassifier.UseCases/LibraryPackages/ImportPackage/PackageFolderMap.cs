using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

namespace MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;

/// <summary>
/// How a package folder was mapped to a library folder (E07-S09-T02, user's choice 2026-12-21), in the order tried.
/// </summary>
public enum PackageFolderMappingSource
{
    /// <summary>
    /// Not mapped: the folder isn't in this library.
    /// </summary>
    None,

    /// <summary>
    /// The library has a folder with the package folder's ID (a package from this library).
    /// </summary>
    SameId,

    /// <summary>
    /// The library folder that holds most of the folder's automatically matched items.
    /// </summary>
    Items,

    /// <summary>
    /// The only library folder whose last name is the package folder's label, ignoring case.
    /// </summary>
    Name,
}

/// <summary>
/// Where a package folder is in the library. A subfolder path of the package folder becomes one of the library folder
/// by removing <see cref="StripPrefix"/> and adding <see cref="AddPrefix"/>: a package of <c>D:\Photos\2024</c> imported
/// into a library of <c>E:\Photos</c> adds <c>2024</c>, and the other way round it removes it.
/// </summary>
/// <param name="Folder">The package folder.</param>
/// <param name="TargetFolderId">The library folder, or <see langword="null"/> when it isn't in the library.</param>
/// <param name="Source">How it was mapped.</param>
/// <param name="StripPrefix">The <c>/</c>-separated subfolder of the package folder that is the library folder, or
/// empty.</param>
/// <param name="AddPrefix">The <c>/</c>-separated subfolder of the library folder that is the package folder, or
/// empty.</param>
public sealed record PackageFolderMapping(
    PackageFolder Folder,
    Id<IndexedFolder>? TargetFolderId,
    PackageFolderMappingSource Source,
    string StripPrefix = "",
    string AddPrefix = "")
{
    /// <summary>
    /// Maps a subfolder of the package folder to the library.
    /// </summary>
    /// <param name="subfolder">The <c>/</c>-separated subfolder, or empty for the folder itself.</param>
    /// <param name="includeSubfolders">Whether the filter includes subfolders. Without them, the package folder itself
    /// can't map to a library folder inside it: that would show other files.</param>
    /// <returns>The subfolder of the library folder (empty for the folder itself), or <see langword="null"/> when the
    /// folder isn't mapped or the subfolder is outside the library folder.</returns>
    public string? MapSubfolder(string subfolder, bool includeSubfolders = true)
    {
        ArgumentNullException.ThrowIfNull(subfolder);
        if (TargetFolderId is null)
        {
            return null;
        }

        var rest = PackageFolderMap.Canonical(subfolder);
        if (StripPrefix.Length > 0 && rest.Length == 0 && !includeSubfolders)
        {
            return null;
        }

        if (StripPrefix.Length > 0 && rest.Length > 0)
        {
            if (string.Equals(rest, StripPrefix, StringComparison.OrdinalIgnoreCase))
            {
                rest = string.Empty;
            }
            else if (rest.StartsWith(StripPrefix + "/", StringComparison.OrdinalIgnoreCase))
            {
                rest = rest[(StripPrefix.Length + 1)..];
            }
            else
            {
                return null;
            }
        }

        // The whole package folder maps to the whole library folder when the library folder is inside it.
        return AddPrefix.Length == 0 ? rest : rest.Length == 0 ? AddPrefix : AddPrefix + "/" + rest;
    }
}

/// <summary>
/// The library folders of a package's folders, for the report's "Its folder isn't in this library" and the saved
/// searches' folder filters (E07-S09 acceptance criterion 2). The merge never creates folders.
/// </summary>
public sealed class PackageFolderMap
{
    private readonly Dictionary<Guid, PackageFolderMapping> byId;

    /// <summary>
    /// Initializes a new instance of the <see cref="PackageFolderMap"/> class.
    /// </summary>
    /// <param name="folders">The mapping of each package folder.</param>
    public PackageFolderMap(IReadOnlyList<PackageFolderMapping> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        Folders = folders;
        byId = folders.ToDictionary(mapping => mapping.Folder.Id);
    }

    /// <summary>
    /// Gets the mapping of each package folder.
    /// </summary>
    public IReadOnlyList<PackageFolderMapping> Folders { get; }

    /// <summary>
    /// Finds a package folder's mapping.
    /// </summary>
    /// <param name="packageFolderId">The package folder's ID.</param>
    /// <returns>The mapping, or <see langword="null"/> for a folder the package doesn't have.</returns>
    public PackageFolderMapping? Find(Guid packageFolderId) => byId.GetValueOrDefault(packageFolderId);

    /// <summary>
    /// Maps a saved search's folder filter: each <c>{id}</c> or <c>{id}/subfolder</c> of the package becomes the
    /// library's, and those that aren't in the library are dropped (the report says so).
    /// </summary>
    /// <param name="value">The package's filter value.</param>
    /// <returns>The library's value (<see langword="null"/> when every folder was dropped) and how many were
    /// dropped.</returns>
    public FolderFilterMapping Map(FolderValue value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var mapped = new List<string>();
        var dropped = 0;
        foreach (var entry in value.Folders)
        {
            var slash = entry.IndexOf('/', StringComparison.Ordinal);
            var id = slash < 0 ? entry : entry[..slash];
            if (Guid.TryParse(id, out var guid)
                && Find(guid) is { TargetFolderId: { } target } mapping
                && mapping.MapSubfolder(slash < 0 ? string.Empty : entry[(slash + 1)..], value.IncludeSubfolders) is { } subfolder)
            {
                mapped.Add(subfolder.Length == 0 ? target.ToString() : target + "/" + subfolder);
            }
            else
            {
                dropped++;
            }
        }

        return new FolderFilterMapping(mapped.Count == 0 ? null : new FolderValue(mapped, value.IncludeSubfolders), dropped);
    }

    /// <summary>
    /// Writes a path with <c>/</c> separators and no empty segments.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns>The path, e.g. <c>2024/Trips</c>.</returns>
    internal static string Canonical(string path) =>
        string.Join('/', path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries));
}

/// <summary>
/// A saved search's folder filter mapped to the library.
/// </summary>
/// <param name="Value">The library's filter, or <see langword="null"/> when none of its folders is in the library.</param>
/// <param name="Dropped">How many of the package's folders and subfolders aren't in the library.</param>
public sealed record FolderFilterMapping(FolderValue? Value, int Dropped);
