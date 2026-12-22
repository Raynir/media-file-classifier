using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MediaFileClassifier.Infrastructure.DataAccess.Database.Configurations;

/// <summary>
/// Maps <see cref="PackageImport"/>: the header of the last metadata import's report (E07-S09, D935), at most one row.
/// </summary>
internal sealed class PackageImportConfiguration : IEntityTypeConfiguration<PackageImport>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<PackageImport> builder)
    {
        builder.HasKey(import => import.Id);
        builder.Property(import => import.Id).HasConversion<string>().ValueGeneratedNever();
        builder.Property(import => import.Summary).HasConversion<PackageImportSummaryConverter>();
    }
}

/// <summary>
/// Maps <see cref="PackageImportItem"/>. The library holds one report, so the package's ID is the key.
/// </summary>
internal sealed class PackageImportItemConfiguration : IEntityTypeConfiguration<PackageImportItem>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<PackageImportItem> builder)
    {
        builder.HasKey(item => item.PackageItemId);
        builder.Property(item => item.PackageItemId).HasConversion<string>().ValueGeneratedNever();
        builder.Ignore(item => item.FileName);
    }
}

/// <summary>
/// Maps <see cref="PackageImportMatch"/>, deleted with its package item. The library item isn't a foreign key, so the
/// report still lists a match whose item was removed.
/// </summary>
internal sealed class PackageImportMatchConfiguration : IEntityTypeConfiguration<PackageImportMatch>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<PackageImportMatch> builder)
    {
        builder.HasKey(match => new { match.PackageItemId, match.ItemId });
        builder.Property(match => match.PackageItemId).HasConversion<string>();
        builder.Property(match => match.Fields).HasConversion<DescriptiveFieldListConverter, DescriptiveFieldListComparer>();
        builder.HasOne<PackageImportItem>().WithMany().HasForeignKey(match => match.PackageItemId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>
/// Maps <see cref="PackageImportConflict"/>, deleted with its package item. The library item isn't a foreign key, as
/// for <see cref="PackageImportMatch"/>.
/// </summary>
internal sealed class PackageImportConflictConfiguration : IEntityTypeConfiguration<PackageImportConflict>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<PackageImportConflict> builder)
    {
        builder.HasKey(conflict => conflict.Id);
        builder.Property(conflict => conflict.Id).ValueGeneratedOnAdd();
        builder.Property(conflict => conflict.PackageItemId).HasConversion<string>();
        builder.HasOne<PackageImportItem>().WithMany().HasForeignKey(conflict => conflict.PackageItemId).OnDelete(DeleteBehavior.Cascade);
    }
}
