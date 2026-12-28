using System.Text;
using MediaFileClassifier.Domain.Activity;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Embeddings;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Domain.Transcripts;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.DataAccess.CustomFields;
using MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.Database;

/// <summary>
/// EF Core model of one library database (D071). The domain entities are mapped directly; tables and columns use
/// snake_case names; IDs are text, times are integer milliseconds. See <c>docs/library-storage.md</c>.
/// </summary>
/// <param name="options">Context options.</param>
internal sealed class LibraryDbContext(DbContextOptions<LibraryDbContext> options) : DbContext(options)
{
    /// <summary>
    /// Name of the table that records the applied migrations, which is the schema version table.
    /// </summary>
    public const string SchemaVersionTable = "schema_version";

    public DbSet<Library> Libraries => Set<Library>();

    public DbSet<IndexedFolder> Folders => Set<IndexedFolder>();

    public DbSet<MediaItem> MediaItems => Set<MediaItem>();

    public DbSet<TechnicalMetadata> TechnicalMetadata => Set<TechnicalMetadata>();

    public DbSet<Keyframe> Keyframes => Set<Keyframe>();

    public DbSet<TechnicalFieldValue> TechnicalFieldValues => Set<TechnicalFieldValue>();

    public DbSet<UserFieldValue> UserFieldValues => Set<UserFieldValue>();

    public DbSet<AnalysisRun> AnalysisRuns => Set<AnalysisRun>();

    public DbSet<AiFieldValue> AiFieldValues => Set<AiFieldValue>();

    public DbSet<AnalyzerState> AnalyzerStates => Set<AnalyzerState>();

    public DbSet<TagAssignment> TagAssignments => Set<TagAssignment>();

    public DbSet<TagRejection> TagRejections => Set<TagRejection>();

    /// <summary>
    /// Gets the tag suggestions.
    /// </summary>
    public DbSet<TagSuggestion> TagSuggestions => Set<TagSuggestion>();

    /// <summary>
    /// Gets the operations of the edit history (E07-S07).
    /// </summary>
    public DbSet<MetadataLogOperation> MetadataLogOperations => Set<MetadataLogOperation>();

    /// <summary>
    /// Gets the changes of the edit history, written by <see cref="History.MetadataChangeLog"/> only.
    /// </summary>
    public DbSet<MetadataLogChange> MetadataLogChanges => Set<MetadataLogChange>();

    /// <summary>
    /// Gets the custom fields (E07-S06), also deleted ones.
    /// </summary>
    public DbSet<CustomField> CustomFields => Set<CustomField>();

    /// <summary>
    /// Gets the choices of custom fields, also deleted ones.
    /// </summary>
    public DbSet<CustomFieldChoice> CustomFieldChoices => Set<CustomFieldChoice>();

    /// <summary>
    /// Gets the items' values of custom fields.
    /// </summary>
    public DbSet<CustomValue> CustomValueRows => Set<CustomValue>();

    /// <summary>
    /// Gets the library's tag rules (E07-S05), at most one per name.
    /// </summary>
    public DbSet<TagRule> TagRules => Set<TagRule>();

    /// <summary>
    /// Gets the renames, merges and deletes of tags in the whole library (E07-S05).
    /// </summary>
    public DbSet<TagOperation> TagOperations => Set<TagOperation>();

    public DbSet<ModelRegistration> Models => Set<ModelRegistration>();

    public DbSet<Embedding> Embeddings => Set<Embedding>();

    public DbSet<Collection> Collections => Set<Collection>();

    public DbSet<CollectionMembership> CollectionMemberships => Set<CollectionMembership>();

    public DbSet<SavedSearch> SavedSearches => Set<SavedSearch>();

    public DbSet<ProcessingJob> ProcessingJobs => Set<ProcessingJob>();

    public DbSet<WorkItem> WorkItems => Set<WorkItem>();

    /// <summary>
    /// Gets the activity log (E15-S04).
    /// </summary>
    public DbSet<ActivityEvent> ActivityEvents => Set<ActivityEvent>();

    /// <summary>
    /// Gets the pairs of items that are one shot (E03-S08-T06).
    /// </summary>
    public DbSet<ItemPair> ItemPairs => Set<ItemPair>();

    /// <summary>
    /// Gets the duplicate groups (E12-S01).
    /// </summary>
    public DbSet<DuplicateGroup> DuplicateGroups => Set<DuplicateGroup>();

    /// <summary>
    /// Gets the members of the duplicate groups.
    /// </summary>
    public DbSet<DuplicateGroupMember> DuplicateGroupMembers => Set<DuplicateGroupMember>();

    /// <summary>
    /// Gets the duplicate resolution log (E12-S04).
    /// </summary>
    public DbSet<DuplicateResolution> DuplicateResolutions => Set<DuplicateResolution>();

    /// <summary>
    /// Gets the members of the duplicate resolution log's entries.
    /// </summary>
    public DbSet<DuplicateResolutionMember> DuplicateResolutionMembers => Set<DuplicateResolutionMember>();

    /// <summary>
    /// Gets the recent searches (E09-S08).
    /// </summary>
    public DbSet<SearchHistoryEntry> SearchHistory => Set<SearchHistoryEntry>();

    /// <summary>
    /// Gets the video transcripts (E06-S09).
    /// </summary>
    public DbSet<Transcript> Transcripts => Set<Transcript>();

    /// <summary>
    /// Gets the transcripts' timed segments.
    /// </summary>
    public DbSet<TranscriptSegment> TranscriptSegments => Set<TranscriptSegment>();

    /// <summary>
    /// Gets the last metadata import (E07-S09); at most one row.
    /// </summary>
    public DbSet<PackageImport> PackageImports => Set<PackageImport>();

    /// <summary>
    /// Gets the package items of the last metadata import's report.
    /// </summary>
    public DbSet<PackageImportItem> PackageImportItems => Set<PackageImportItem>();

    /// <summary>
    /// Gets the library items the report's package items matched.
    /// </summary>
    public DbSet<PackageImportMatch> PackageImportMatches => Set<PackageImportMatch>();

    /// <summary>
    /// Gets the conflicts of the last metadata import.
    /// </summary>
    public DbSet<PackageImportConflict> PackageImportConflicts => Set<PackageImportConflict>();

    /// <summary>
    /// Converts a PascalCase name to snake_case, e.g. <c>AcceptedFrom_RunId</c> to <c>accepted_from_run_id</c>.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>The snake_case name.</returns>
    public static string ToSnakeCase(string name)
    {
        var result = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c) && i > 0 && char.IsLetterOrDigit(name[i - 1])
                && (!char.IsUpper(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]))))
            {
                result.Append('_');
            }

            result.Append(char.ToLowerInvariant(c));
        }

        return result.ToString();
    }

    /// <inheritdoc />
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<Id<Library>>().HaveConversion<IdConverter<Library>>();
        configurationBuilder.Properties<Id<IndexedFolder>>().HaveConversion<IdConverter<IndexedFolder>>();
        configurationBuilder.Properties<Id<MediaItem>>().HaveConversion<IdConverter<MediaItem>>();
        configurationBuilder.Properties<Id<Keyframe>>().HaveConversion<IdConverter<Keyframe>>();
        configurationBuilder.Properties<Id<AnalysisRun>>().HaveConversion<IdConverter<AnalysisRun>>();
        configurationBuilder.Properties<Id<ModelRegistration>>().HaveConversion<IdConverter<ModelRegistration>>();
        configurationBuilder.Properties<Id<Embedding>>().HaveConversion<IdConverter<Embedding>>();
        configurationBuilder.Properties<Id<Collection>>().HaveConversion<IdConverter<Collection>>();
        configurationBuilder.Properties<Id<SavedSearch>>().HaveConversion<IdConverter<SavedSearch>>();
        configurationBuilder.Properties<Id<ProcessingJob>>().HaveConversion<IdConverter<ProcessingJob>>();
        configurationBuilder.Properties<Id<WorkItem>>().HaveConversion<IdConverter<WorkItem>>();
        configurationBuilder.Properties<Id<ActivityEvent>>().HaveConversion<IdConverter<ActivityEvent>>();
        configurationBuilder.Properties<Id<DuplicateGroup>>().HaveConversion<IdConverter<DuplicateGroup>>();
        configurationBuilder.Properties<Id<DuplicateResolution>>().HaveConversion<IdConverter<DuplicateResolution>>();
        configurationBuilder.Properties<Id<MetadataOperation>>().HaveConversion<IdConverter<MetadataOperation>>();
        configurationBuilder.Properties<Id<CustomField>>().HaveConversion<IdConverter<CustomField>>();
        configurationBuilder.Properties<Id<CustomFieldChoice>>().HaveConversion<IdConverter<CustomFieldChoice>>();
        configurationBuilder.Properties<Id<SearchHistoryEntry>>().HaveConversion<IdConverter<SearchHistoryEntry>>();

        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UnixMillisecondsConverter>();
        configurationBuilder.Properties<DateTime>().HaveConversion<WallClockMillisecondsConverter>();
        configurationBuilder.Properties<TimeSpan>().HaveConversion<TimeSpanMillisecondsConverter>();
        configurationBuilder.Properties<UInt128>().HaveConversion<UInt128HexConverter>();
        configurationBuilder.Properties<ulong>().HaveConversion<UInt64BitsConverter>();

        configurationBuilder.Properties<RelativePath>().HaveConversion<RelativePathConverter>();
        configurationBuilder.Properties<TagName>().HaveConversion<TagNameConverter>();
        configurationBuilder.Properties<FieldValue>().HaveConversion<FieldValueConverter>();
        configurationBuilder.Properties<FolderRules>().HaveConversion<FolderRulesConverter>();
        configurationBuilder.Properties<LibrarySettings>().HaveConversion<LibrarySettingsConverter>();
    }

    /// <summary>
    /// Upper-cases a text in every alphabet, with the connection's <c>fold_case</c> function; only for queries.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The folded text.</returns>
    public static string FoldCase(string text) => text.ToUpperInvariant();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDbFunction(typeof(LibraryDbContext).GetMethod(nameof(FoldCase), [typeof(string)])!)
            .HasName(LibraryConnectionFactory.FoldCase);

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(LibraryDbContext).Assembly);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            entityType.SetTableName(ToSnakeCase(entityType.ClrType.Name));
            foreach (var property in entityType.GetProperties())
            {
                property.SetColumnName(ToSnakeCase(property.Name));
            }

            foreach (var complexProperty in entityType.GetComplexProperties())
            {
                foreach (var property in complexProperty.ComplexType.GetProperties())
                {
                    property.SetColumnName(ToSnakeCase(complexProperty.Name + property.Name));
                }
            }
        }
    }
}
