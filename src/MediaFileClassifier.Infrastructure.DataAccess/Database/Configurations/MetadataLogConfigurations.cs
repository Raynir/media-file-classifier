using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MediaFileClassifier.Infrastructure.DataAccess.Database.Configurations;

/// <summary>
/// Maps <see cref="MetadataLogOperation"/>. The job and the undone operation are plain columns, since both can go first.
/// </summary>
internal sealed class MetadataLogOperationConfiguration : IEntityTypeConfiguration<MetadataLogOperation>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<MetadataLogOperation> builder)
    {
        builder.HasKey(operation => operation.Id);
        builder.Property(operation => operation.Detail).HasConversion(new OperationDetailConverter());
        builder.HasIndex(operation => operation.OperationId).IsUnique();
        builder.HasQueryFilter(operation => !operation.IsPruned);
        builder.HasIndex(operation => operation.StartedAt);
        builder.HasIndex(operation => operation.Undoes).HasFilter("\"undoes\" IS NOT NULL");
    }
}

/// <summary>
/// Maps <see cref="MetadataLogChange"/>: deleted with its operation and with its item. The integer key of the operation
/// keeps the many rows small.
/// </summary>
internal sealed class MetadataLogChangeConfiguration : IEntityTypeConfiguration<MetadataLogChange>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<MetadataLogChange> builder)
    {
        builder.HasKey(change => change.Id);
        builder.Property(change => change.Key).HasConversion(key => key.Value, text => MetadataKey.Parse(text));
        builder.Property(change => change.TagLayers).HasConversion(new TagLayersConverter());
        builder.Ignore(change => change.Before);
        builder.HasOne<MetadataLogOperation>().WithMany().HasForeignKey(change => change.OperationRowId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<MediaItem>().WithMany().HasForeignKey(change => change.ItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(change => new { change.OperationRowId, change.ItemId });
    }
}
