using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MediaFileClassifier.Infrastructure.DataAccess.Database.Configurations;

/// <summary>
/// Maps <see cref="SearchHistoryEntry"/> (E09-S08, schema 29). The similar items are a JSON array and plain values, not
/// foreign keys: an entry outlives its items and then shows as no longer available (D778). The match key is unique, so
/// the same search is one row; the list is read newest first.
/// </summary>
internal sealed class SearchHistoryConfiguration : IEntityTypeConfiguration<SearchHistoryEntry>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<SearchHistoryEntry> builder)
    {
        builder.HasKey(entry => entry.Id);
        builder.Property(entry => entry.Mode);
        builder.Property(entry => entry.Text);
        builder.Property(entry => entry.FiltersJson);
        builder.Property(entry => entry.SimilarItemIds).HasConversion(new ItemIdListConverter(), new ItemIdListComparer());
        builder.Property(entry => entry.SourceName);
        builder.Property(entry => entry.ImageFile);
        builder.Property(entry => entry.MatchKey);
        builder.Property(entry => entry.ExecutedAt);
        builder.HasIndex(entry => entry.MatchKey).IsUnique();
        builder.HasIndex(entry => entry.ExecutedAt);
    }
}
