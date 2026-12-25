namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

/// <summary>
/// Tests that import, resolve or undo a metadata package or restore a library. The app does one of these at a time, by a
/// lock of the process, so two such tests at once would be told that the other one is busy.
/// </summary>
[CollectionDefinition(Name)]
public sealed class PackageResolveLockCollection
{
    public const string Name = "Package resolve lock";
}
