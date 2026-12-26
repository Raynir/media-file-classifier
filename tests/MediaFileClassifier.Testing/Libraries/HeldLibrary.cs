using System.Reflection;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Testing.Timing;

namespace MediaFileClassifier.Testing.Libraries;

/// <summary>
/// An open library that stops an undo half way, so a test can close or switch it meanwhile.
/// </summary>
public static class HeldLibrary
{
    /// <summary>
    /// Wraps a library so that, once armed, the first of these holds until the gate is set: the first batch of a bulk
    /// write of metadata or of restored review states, or a single item's metadata write (a duplicate merge revert).
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="reached">Completed when the write is held.</param>
    /// <param name="gate">Lets the write go on.</param>
    /// <param name="armed">Whether writes are held from now on.</param>
    /// <returns>The wrapped library.</returns>
    public static IOpenLibrary Wrap(IOpenLibrary library, TaskCompletionSource reached, ManualResetEventSlim gate, Func<bool> armed)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(reached);
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(armed);

        var held = 0;
        void Stop()
        {
            if (armed() && Interlocked.Exchange(ref held, 1) == 0)
            {
                reached.TrySetResult();
                gate.Wait(TestWait.DefaultTimeout);
            }
        }

        object?[] Hold(MethodInfo method, object?[] args)
        {
            if (method.Name == nameof(IItemMetadataRepository.UpdateAsync))
            {
                Stop();
            }
            else if (method.Name is nameof(IItemMetadataRepository.UpdateManyAsync) or nameof(IMediaItemRepository.RestoreReviewAsync)
                && Array.Find(args, arg => arg is Action<IReadOnlyList<Id<MediaItem>>>) is Action<IReadOnlyList<Id<MediaItem>>> written)
            {
                args[Array.IndexOf(args, written)] = new Action<IReadOnlyList<Id<MediaItem>>>(batch =>
                {
                    written(batch);
                    Stop();
                });
            }

            return args;
        }

        var wrapped = Intercept<IOpenLibrary>.Wrap(library, (_, args) => args);
        var proxy = (Intercept<IOpenLibrary>)(object)wrapped;
        proxy.Replace("get_Metadata", Intercept<IItemMetadataRepository>.Wrap(library.Metadata, Hold));
        proxy.Replace("get_Items", Intercept<IMediaItemRepository>.Wrap(library.Items, Hold));
        return wrapped;
    }

    /// <summary>
    /// A proxy that sees each call before its target does. Public because <see cref="DispatchProxy"/> needs it.
    /// </summary>
    /// <typeparam name="T">The interface.</typeparam>
    public class Intercept<T> : DispatchProxy
        where T : class
    {
        private readonly Dictionary<string, object> replaced = [];
        private T target = null!;
        private Func<MethodInfo, object?[], object?[]> before = null!;

        /// <summary>
        /// Wraps a target.
        /// </summary>
        /// <param name="target">The target.</param>
        /// <param name="before">Sees a call and returns its arguments.</param>
        /// <returns>The proxy.</returns>
        public static T Wrap(T target, Func<MethodInfo, object?[], object?[]> before)
        {
            var proxy = Create<T, Intercept<T>>();
            var intercept = (Intercept<T>)(object)proxy;
            (intercept.target, intercept.before) = (target, before);
            return proxy;
        }

        /// <summary>
        /// Makes a member return a value instead.
        /// </summary>
        /// <param name="member">The method's name.</param>
        /// <param name="value">The value.</param>
        public void Replace(string member, object value) => replaced[member] = value;

        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (replaced.TryGetValue(targetMethod.Name, out var value))
            {
                return value;
            }

            try
            {
                return targetMethod.Invoke(target, before(targetMethod, args ?? []));
            }
            catch (TargetInvocationException exception) when (exception.InnerException is not null)
            {
                throw exception.InnerException;
            }
        }
    }
}
