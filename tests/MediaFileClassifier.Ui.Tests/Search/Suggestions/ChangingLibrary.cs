using System.Reflection;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.Ui.Tests.Search.Suggestions;

/// <summary>
/// An open library whose item, metadata, collection and folder repositories only keep their <c>Changed</c> listeners,
/// so a test can raise them; every other member throws.
/// </summary>
internal class ChangingLibrary : DispatchProxy
{
    private readonly Dictionary<string, object> repositories = [];

    public static IOpenLibrary Create() => DispatchProxy.Create<IOpenLibrary, ChangingLibrary>();

    /// <summary>
    /// Raises <c>Changed</c> of a repository of the library.
    /// </summary>
    /// <param name="library">A library made by <see cref="Create"/>.</param>
    /// <param name="repository">The property's name, such as <c>Metadata</c>.</param>
    public static void Raise(IOpenLibrary library, string repository) =>
        ((ChangingRepository)(object)typeof(IOpenLibrary).GetProperty(repository)!.GetValue(library)!).Raise();

    /// <summary>
    /// Gets the number of listeners of all the repositories, to check that they were removed.
    /// </summary>
    /// <param name="library">A library made by <see cref="Create"/>.</param>
    /// <returns>The number of listeners.</returns>
    public static int Listeners(IOpenLibrary library) =>
        new[] { library.Items, library.Metadata, library.Collections, (object)library.Folders }.Sum(repository => ((ChangingRepository)repository).Count);

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        var name = targetMethod!.Name;
        if (!name.StartsWith("get_", StringComparison.Ordinal))
        {
            throw new NotSupportedException(name);
        }

        name = name[4..];
        if (!repositories.TryGetValue(name, out var repository))
        {
            repository = name switch
            {
                nameof(IOpenLibrary.Items) => DispatchProxy.Create<IMediaItemRepository, ChangingRepository>(),
                nameof(IOpenLibrary.Metadata) => DispatchProxy.Create<IItemMetadataRepository, ChangingRepository>(),
                nameof(IOpenLibrary.Collections) => DispatchProxy.Create<ICollectionRepository, ChangingRepository>(),
                nameof(IOpenLibrary.Folders) => DispatchProxy.Create<IFolderRepository, ChangingRepository>(),
                _ => throw new NotSupportedException(name),
            };
            repositories[name] = repository;
        }

        return repository;
    }
}

/// <summary>
/// A repository that only keeps its <c>Changed</c> listeners.
/// </summary>
internal class ChangingRepository : DispatchProxy
{
    private readonly List<EventHandler> listeners = [];

    public int Count => listeners.Count;

    public void Raise()
    {
        foreach (var listener in listeners.ToList())
        {
            listener(this, EventArgs.Empty);
        }
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        switch (targetMethod!.Name)
        {
            case "add_Changed":
                listeners.Add((EventHandler)args![0]!);
                return null;
            case "remove_Changed":
                listeners.Remove((EventHandler)args![0]!);
                return null;
            default:
                throw new NotSupportedException(targetMethod.Name);
        }
    }
}
