using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Matching;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.Infrastructure.Matching;

/// <summary>
/// Creates <see cref="FileMatcher"/>s.
/// </summary>
public sealed class FileMatcherFactory : IFileMatcherFactory
{
    /// <inheritdoc />
    public Task<IFileMatcher> CreateAsync(IMediaItemRepository items, CancellationToken cancellationToken = default) =>
        CreateAsync(items, FileMatcherOptions.Default, cancellationToken);

    /// <inheritdoc />
    public async Task<IFileMatcher> CreateAsync(IMediaItemRepository items, FileMatcherOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(options);

        var identities = await items.GetIdentitiesAsync(cancellationToken).ConfigureAwait(false);
        if (options.SkipExcluded)
        {
            var excluded = await items.GetByStatusAsync(MediaItemStatus.Excluded, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (excluded.Count > 0)
            {
                var skipped = excluded.Select(item => item.Id).ToHashSet();
                identities = [.. identities.Where(identity => !skipped.Contains(identity.Id))];
            }
        }

        return new FileMatcher(items, identities, options.SkipExcluded);
    }
}
