using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.DataAccess.CustomFields;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MediaFileClassifier.Infrastructure.DataAccess.Database.Configurations;

/// <summary>
/// Maps the custom fields (E07-S06). A deleted one keeps its row, but not its name.
/// </summary>
internal sealed class CustomFieldConfiguration : IEntityTypeConfiguration<CustomField>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<CustomField> builder)
    {
        builder.HasKey(field => field.Id);
        builder.HasIndex(field => field.NameKey).IsUnique().HasFilter("\"deleted_at\" IS NULL");
    }
}

/// <summary>
/// Maps the choices of choice fields.
/// </summary>
internal sealed class CustomFieldChoiceConfiguration : IEntityTypeConfiguration<CustomFieldChoice>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<CustomFieldChoice> builder)
    {
        builder.HasKey(choice => choice.Id);
        builder.HasOne<CustomField>().WithMany().HasForeignKey(choice => choice.FieldId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(choice => new { choice.FieldId, choice.NameKey }).IsUnique().HasFilter("\"deleted_at\" IS NULL");
    }
}

/// <summary>
/// Maps the values. The index on the number leads with the field, so it also finds and counts the values of a field of
/// any type; choices have an index of their own.
/// </summary>
internal sealed class CustomValueConfiguration : IEntityTypeConfiguration<CustomValue>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<CustomValue> builder)
    {
        builder.HasKey(value => new { value.ItemId, value.FieldId });
        builder.HasOne<MediaItem>().WithMany().HasForeignKey(value => value.ItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<CustomField>().WithMany().HasForeignKey(value => value.FieldId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<CustomFieldChoice>().WithMany().HasForeignKey(value => value.ChoiceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(value => new { value.FieldId, value.Number, value.ItemId });
        builder.HasIndex(value => new { value.ChoiceId, value.ItemId }).HasFilter("\"choice_id\" IS NOT NULL");
    }
}
