using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MediaFileClassifier.Infrastructure.DataAccess.Database.Configurations;

/// <summary>
/// Maps <see cref="TagRule"/>, keyed by the key of its source name.
/// </summary>
internal sealed class TagRuleConfiguration : IEntityTypeConfiguration<TagRule>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<TagRule> builder)
    {
        builder.Property<string>(TagKeyGenerator.Property).HasValueGenerator<TagKeyGenerator>();
        builder.HasKey(TagKeyGenerator.Property);
        builder.Ignore(rule => rule.IsBlock);
    }
}

/// <summary>
/// Maps <see cref="TagOperation"/>. The job and the entry in the edit history are plain columns, since both can go first.
/// </summary>
internal sealed class TagOperationConfiguration : IEntityTypeConfiguration<TagOperation>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<TagOperation> builder)
    {
        builder.HasKey(operation => operation.Id);
        builder.Property(operation => operation.Sources).HasConversion(new TagNamesConverter(), new TagNamesComparer());
        builder.Property(operation => operation.RuleChanges).HasConversion(new TagRuleChangesConverter(), new TagRuleChangesComparer());
        builder.Ignore(operation => operation.IsActive);
        builder.Ignore(operation => operation.CanContinue);
        builder.Ignore(operation => operation.CanUndo);
        builder.HasIndex(operation => operation.OperationId).IsUnique();
    }
}
