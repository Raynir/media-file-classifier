using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;
using MediaFileClassifier.Infrastructure.DataAccess.Review;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MediaFileClassifier.Infrastructure.DataAccess.Database.Configurations;

/// <summary>
/// Maps <see cref="MediaItem"/>. Hashes are columns of their own, so duplicate detection (E12) and rescans
/// (E01-S06) can look them up by index.
/// </summary>
internal sealed class MediaItemConfiguration : IEntityTypeConfiguration<MediaItem>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<MediaItem> builder)
    {
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id);
        builder.Property(item => item.FolderId);
        builder.Property(item => item.Path);
        builder.Property(item => item.MediaType);
        builder.Property(item => item.SizeBytes);
        builder.Property(item => item.FileCreatedAt);
        builder.Property(item => item.FileModifiedAt);
        builder.Property(item => item.ImportedAt);
        builder.Property(item => item.Status);
        builder.Property(item => item.StatusReason);
        builder.Property(item => item.StatusChangedAt);
        builder.Property(item => item.ReviewStatus);
        builder.Property(item => item.ReviewStatusChangedAt);
        builder.Property(item => item.ReviewOutcome);

        // The item's lowest AI confidence, for the review queue order (E08-S05-T03). A shadow column: the domain doesn't
        // know it. It is kept by the metadata writer (LowestConfidence.RefreshAsync); NoConfidence (2) means no scored AI value,
        // which sorts after every score.
        builder.Property<double>(LowestConfidence.Property).HasColumnName("lowest_confidence").HasDefaultValue(LowestConfidence.NoConfidence);
        builder.Property(item => item.IsFavorite);
        builder.Property(item => item.FavoriteChangedAt);
        builder.ComplexProperty(item => item.Hashes, hashes =>
        {
            hashes.Property(value => value.Fingerprint);
            hashes.Property(value => value.ContentHash);
            hashes.Property(value => value.PerceptualHash);
        });
        builder.ComplexProperty(item => item.Error, error =>
        {
            error.Property(value => value.Stage);
            error.Property(value => value.ExceptionType);
            error.Property(value => value.IsPermanent);
        });

        // Removing a folder's items is an explicit step (E02), never a side effect.
        builder.HasOne<IndexedFolder>().WithMany().HasForeignKey(item => item.FolderId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(item => new { item.FolderId, item.Path }).IsUnique();

        // The review queue (E08-S01-T02): unreviewed indexed items in import order, read from either end.
        builder.HasIndex(item => new { item.ReviewStatus, item.Status, item.ImportedAt, item.Id }).HasDatabaseName("ix_media_item_review_queue");
        builder.HasIndex(nameof(MediaItem.ReviewStatus), nameof(MediaItem.Status), LowestConfidence.Property, nameof(MediaItem.ImportedAt), nameof(MediaItem.Id))
            .IsDescending(false, false, false, true, true)
            .HasDatabaseName("ix_media_item_review_confidence");
    }
}

/// <summary>
/// Maps <see cref="ItemPair"/>, keyed by the hidden item. Deleting either item deletes the pair. The queue and the triggers
/// that keep the pairs current are in the migration of library schema 33.
/// </summary>
internal sealed class ItemPairConfiguration : IEntityTypeConfiguration<ItemPair>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<ItemPair> builder)
    {
        builder.HasKey(pair => pair.ItemId);
        builder.Property(pair => pair.PairedAt);
        builder.HasOne<MediaItem>().WithOne().HasForeignKey<ItemPair>(pair => pair.ItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<MediaItem>().WithMany().HasForeignKey(pair => pair.MainItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(pair => pair.MainItemId);
    }
}

/// <summary>
/// Maps <see cref="TechnicalMetadata"/>, one per item.
/// </summary>
internal sealed class TechnicalMetadataConfiguration : IEntityTypeConfiguration<TechnicalMetadata>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<TechnicalMetadata> builder)
    {
        builder.HasKey(metadata => metadata.ItemId);
        builder.ComplexProperty(metadata => metadata.Location, location =>
        {
            location.Property(value => value.Latitude);
            location.Property(value => value.Longitude);
            location.Property(value => value.AltitudeMeters);
        });
        builder.Property(metadata => metadata.Warnings).HasConversion(new ExtractionWarningListConverter(), new ExtractionWarningListComparer());
        builder.HasOne<MediaItem>().WithOne().HasForeignKey<TechnicalMetadata>(metadata => metadata.ItemId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>
/// Maps <see cref="Keyframe"/>.
/// </summary>
internal sealed class KeyframeConfiguration : IEntityTypeConfiguration<Keyframe>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<Keyframe> builder)
    {
        builder.HasKey(keyframe => keyframe.Id);
        builder.Property(keyframe => keyframe.Id);
        builder.Property(keyframe => keyframe.ItemId);
        builder.Property(keyframe => keyframe.Index);
        builder.Property(keyframe => keyframe.Timestamp);
        builder.Property(keyframe => keyframe.FrameNumber);
        builder.Property(keyframe => keyframe.PerceptualHash);
        builder.HasOne<MediaItem>().WithMany().HasForeignKey(keyframe => keyframe.ItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(keyframe => new { keyframe.ItemId, keyframe.Index }).IsUnique();
    }
}
