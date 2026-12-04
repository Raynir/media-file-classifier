using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Domain.Collections;

/// <summary>
/// An item in a collection. An item can be in many collections, and appears in each one at most once. A membership
/// outlives its item going missing or being removed from the library; only forgetting the item deletes it.
/// </summary>
/// <param name="CollectionId">The collection.</param>
/// <param name="ItemId">The item.</param>
/// <param name="AddedAt">When the item was added.</param>
/// <param name="Position">The item's place in the collection's manual order (E11-S03), smallest first. New items are
/// added at the end; positions needn't be contiguous.</param>
public sealed record CollectionMembership(Id<Collection> CollectionId, Id<MediaItem> ItemId, DateTimeOffset AddedAt, long Position = 0);
