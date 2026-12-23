using System.Reflection;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.Infrastructure.Tests.Jobs;

/// <summary>
/// Forwards everything to a real library, and lets a test hold the scheduler's calls that start work and read the queue.
/// </summary>
internal class HookedJobsLibrary : DispatchProxy
{
    private IOpenLibrary inner = null!;
    private IJobRepository jobs = null!;

    /// <summary>
    /// Wraps a library.
    /// </summary>
    /// <param name="inner">The real library.</param>
    /// <param name="onStart">Gets the real <see cref="IJobRepository.StartAsync"/> call and answers for it.</param>
    /// <param name="beforeRead">Awaited before the queue of a pool is read, leaving out the given running work.</param>
    public static IOpenLibrary Create(
        IOpenLibrary inner,
        Func<Func<Task<WorkItem?>>, Task<WorkItem?>> onStart,
        Func<ResourcePool, IReadOnlyCollection<Id<WorkItem>>, Task>? beforeRead = null)
    {
        var repository = Create<IJobRepository, HookedJobs>();
        ((HookedJobs)repository).Set(inner.Jobs, onStart, beforeRead ?? ((_, _) => Task.CompletedTask));
        var library = Create<IOpenLibrary, HookedJobsLibrary>();
        ((HookedJobsLibrary)library).inner = inner;
        ((HookedJobsLibrary)library).jobs = repository;
        return library;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        targetMethod!.Name == "get_" + nameof(IOpenLibrary.Jobs) ? jobs : targetMethod.Invoke(inner, args);

    private class HookedJobs : DispatchProxy
    {
        private IJobRepository inner = null!;
        private Func<Func<Task<WorkItem?>>, Task<WorkItem?>> onStart = null!;
        private Func<ResourcePool, IReadOnlyCollection<Id<WorkItem>>, Task> beforeRead = null!;

        public void Set(
            IJobRepository repository,
            Func<Func<Task<WorkItem?>>, Task<WorkItem?>> start,
            Func<ResourcePool, IReadOnlyCollection<Id<WorkItem>>, Task> read) =>
            (inner, onStart, beforeRead) = (repository, start, read);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod!.Name switch
        {
            nameof(IJobRepository.StartAsync) => onStart(() => (Task<WorkItem?>)targetMethod.Invoke(inner, args)!),
            nameof(IJobRepository.GetQueuedAsync) when args![0] is ResourcePool pool => ReadAsync(
                beforeRead(pool, (IReadOnlyCollection<Id<WorkItem>>)args[2]!),
                () => (Task<IReadOnlyList<WorkItem>>)targetMethod.Invoke(inner, args)!),
            _ => targetMethod.Invoke(inner, args),
        };

        private static async Task<IReadOnlyList<WorkItem>> ReadAsync(Task before, Func<Task<IReadOnlyList<WorkItem>>> read)
        {
            await before;
            return await read();
        }
    }
}
