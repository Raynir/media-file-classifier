using System.Security.Cryptography;
using System.Text;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.UseCases.LibraryPackages;

/// <summary>
/// One fingerprint per collection: its name, place, setting and members in their order. Comparing two readings tells
/// which collections changed.
/// </summary>
internal static class CollectionFingerprints
{
    public static async Task<IReadOnlyDictionary<string, string>> ReadAsync(ICollectionRepository collections, CancellationToken cancellationToken)
    {
        var fingerprints = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var summary in await collections.GetAllAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await collections.GetAsync(summary.Id, cancellationToken).ConfigureAwait(false) is not { } collection)
            {
                continue;
            }

            var text = new StringBuilder()
                .Append(collection.Name).Append('\n')
                .Append(collection.ParentId?.Value).Append('\n')
                .Append(collection.IncludeSubCollections).Append('\n')
                .Append(collection.CoverItemId?.Value).Append('\n')
                .Append(collection.CoverFile).Append('\n');
            var memberships = await collections.GetMembershipsAsync(summary.Id, includeSubCollections: false, cancellationToken).ConfigureAwait(false);
            foreach (var membership in memberships.OrderBy(membership => membership.Position).ThenBy(membership => membership.ItemId.Value))
            {
                text.Append(membership.ItemId.Value).Append('\n');
            }

            fingerprints[summary.Id.Value.ToString()] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
        }

        return fingerprints;
    }

    // Created, deleted and changed ones.
    public static int CountChanged(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> now) =>
        before.Keys.Union(now.Keys, StringComparer.Ordinal)
            .Count(id => before.GetValueOrDefault(id) != now.GetValueOrDefault(id));
}
