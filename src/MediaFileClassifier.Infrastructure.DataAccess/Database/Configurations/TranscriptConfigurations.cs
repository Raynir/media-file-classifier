using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Transcripts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MediaFileClassifier.Infrastructure.DataAccess.Database.Configurations;

/// <summary>
/// Maps <see cref="Transcript"/>: one row per transcribed video, deleted with the item. The run isn't a foreign key,
/// since an item's runs are rewritten on every metadata change and pruned.
/// </summary>
internal sealed class TranscriptConfiguration : IEntityTypeConfiguration<Transcript>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<Transcript> builder)
    {
        builder.HasKey(transcript => transcript.ItemId);
        builder.Property(transcript => transcript.ItemId);
        builder.Property(transcript => transcript.RunId);
        builder.Property(transcript => transcript.Kind);
        builder.Property(transcript => transcript.Language);
        builder.Property(transcript => transcript.CreatedAt);
        builder.HasOne<MediaItem>().WithMany().HasForeignKey(transcript => transcript.ItemId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>
/// Maps <see cref="TranscriptSegment"/>, deleted with its transcript. The integer <see cref="IdColumn"/> is the rowid
/// of the segment's row in the <c>transcript_segment_text</c> keyword index (E06-S09-T04): an alias of the rowid, so
/// a VACUUM keeps it. A trigger deletes the index row with the segment.
/// </summary>
internal sealed class TranscriptSegmentConfiguration : IEntityTypeConfiguration<TranscriptSegment>
{
    /// <summary>
    /// The name of the shadow key property, and so of the <c>id</c> column.
    /// </summary>
    public const string IdColumn = "Id";

    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<TranscriptSegment> builder)
    {
        builder.Property<long>(IdColumn).ValueGeneratedOnAdd();
        builder.HasKey(IdColumn);
        builder.Property(segment => segment.ItemId);
        builder.Property(segment => segment.SegmentIndex);
        builder.Property(segment => segment.Start);
        builder.Property(segment => segment.End);
        builder.Property(segment => segment.Text);
        builder.HasOne<Transcript>().WithMany().HasForeignKey(segment => segment.ItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(segment => new { segment.ItemId, segment.SegmentIndex }).IsUnique();
    }
}
