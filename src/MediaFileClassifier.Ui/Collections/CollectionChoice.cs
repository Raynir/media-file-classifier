using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.Ui.Collections;

/// <summary>
/// How many of some items a collection holds.
/// </summary>
public enum MembershipState
{
    /// <summary>None of the items is in the collection.</summary>
    None,

    /// <summary>Some of the items are in it.</summary>
    Some,

    /// <summary>Every item is in it.</summary>
    All,
}

/// <summary>
/// A collection offered by "Add to collection" with how many of the selected items it holds (E11-S02-T03).
/// </summary>
/// <param name="Collection">The collection.</param>
/// <param name="MemberCount">How many of the items are in it.</param>
/// <param name="ItemTotal">How many items there are.</param>
public sealed record CollectionChoice(CollectionSummary Collection, int MemberCount, int ItemTotal)
{
    /// <summary>
    /// Gets whether all, some or none of the items are in the collection.
    /// </summary>
    public MembershipState State => MemberCount <= 0 ? MembershipState.None : MemberCount >= ItemTotal ? MembershipState.All : MembershipState.Some;
}
