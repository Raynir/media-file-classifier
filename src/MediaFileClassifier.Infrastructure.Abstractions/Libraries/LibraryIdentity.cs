using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;

namespace MediaFileClassifier.Infrastructure.Abstractions.Libraries;

/// <summary>
/// Which library a folder holds. A copy of a library has the same ID.
/// </summary>
/// <param name="Id">The library's ID.</param>
/// <param name="Name">The library's name.</param>
public sealed record LibraryIdentity(Id<Library> Id, string Name);
