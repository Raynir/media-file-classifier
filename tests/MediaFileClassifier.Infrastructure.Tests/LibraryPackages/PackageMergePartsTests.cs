using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ResolveImport;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

/// <summary>
/// Tests for <see cref="PackageMergeParts"/>.
/// </summary>
public sealed class PackageMergePartsTests
{
    private static readonly Guid[] Package = [.. Enumerable.Range(0, 6).Select(_ => Guid.CreateVersion7())];
    private static readonly Id<MediaItem>[] Library = [.. Enumerable.Range(0, 6).Select(_ => Id<MediaItem>.New())];

    [Fact]
    public void Split_NoPairs_HasNoParts() => Assert.Empty(PackageMergeParts.Split([], 2));

    [Fact]
    public void Split_IndependentPairs_FillsPartsInOrder()
    {
        PackageMergePair[] pairs = [.. Enumerable.Range(0, 5).Select(index => Pair(index, index))];

        Assert.Equal([pairs[..2], pairs[2..4], pairs[4..]], PackageMergeParts.Split(pairs, 2));
    }

    [Fact]
    public void Split_PackageItemWithSeveralFiles_StaysInOnePart()
    {
        PackageMergePair[] pairs = [Pair(0, 0), Pair(1, 1), Pair(1, 2), Pair(1, 3), Pair(2, 4)];

        Assert.Equal([pairs[..1], pairs[1..4], pairs[4..]], PackageMergeParts.Split(pairs, 2));
    }

    [Fact]
    public void Split_PairThatOnlyFillsUp_StaysBehindTheOthersOfItsPicture()
    {
        // The last pair fills up the picture of the first, and its package item has a file of its own.
        PackageMergePair[] pairs = [Pair(0, 0), Pair(1, 1), Pair(2, 2), Pair(3, 3), Pair(3, 0) with { IsOfHiddenFile = true, FillsOnly = true }];

        var parts = PackageMergeParts.Split(pairs, 3).ToList();

        Assert.Equal([[pairs[0], pairs[3], pairs[4]], [pairs[1], pairs[2]]], parts);
    }

    [Fact]
    public void Split_SeveralPackageItemsFillingUpOnePicture_AreInOnePart()
    {
        PackageMergePair[] pairs = [Pair(0, 0), Pair(1, 1), Pair(2, 0) with { FillsOnly = true }, Pair(3, 0) with { FillsOnly = true }, Pair(3, 1) with { FillsOnly = true }];

        Assert.Equal([[.. pairs]], PackageMergeParts.Split(pairs, 1));
    }

    [Fact]
    public void Split_SeveralPackageItemsOfOneLibraryItem_AreInOnePart()
    {
        PackageMergePair[] pairs = [Pair(0, 0), Pair(1, 1), Pair(2, 0)];

        Assert.Equal([[pairs[0], pairs[2]], [pairs[1]]], PackageMergeParts.Split(pairs, 1));
    }

    private static PackageMergePair Pair(int package, int library) => new(Package[package], Library[library]);
}
