namespace MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;

/// <summary>
/// The fixed facts of the library package format (E01-S09, D074, D075): one SQLite file with a manifest, its own
/// encodings and its own <c>MAJOR.MINOR</c> version. The writer (E07-S08) and the reader (E07-S09) share them.
/// Details: <c>docs/library-package-format.md</c>.
/// </summary>
public static class LibraryPackageFormat
{
    /// <summary>
    /// The package's file extension, with the dot.
    /// </summary>
    public const string Extension = ".mfcpkg";

    /// <summary>
    /// <c>PRAGMA application_id</c> of every package: <c>MFCP</c> in ASCII.
    /// </summary>
    public const int ApplicationId = 0x4D464350;

    /// <summary>
    /// The <c>app_name</c> written to the manifest.
    /// </summary>
    public const string AppName = "MediaFileClassifier";

    /// <summary>
    /// Gets the format version this app writes and reads natively.
    /// </summary>
    public static PackageFormatVersion CurrentVersion { get; } = new(1, 1);

    /// <summary>
    /// Table names of format 1.x.
    /// </summary>
    public static class Tables
    {
        /// <summary>Key-value manifest.</summary>
        public const string Manifest = "manifest";

        /// <summary>The one library row.</summary>
        public const string Library = "library";

        /// <summary>Indexed folder definitions with a label.</summary>
        public const string Folders = "folders";

        /// <summary>Media items.</summary>
        public const string Items = "items";

        /// <summary>Technical metadata, one row per item.</summary>
        public const string TechnicalMetadata = "technical_metadata";

        /// <summary>Technical descriptive values.</summary>
        public const string TechnicalFieldValues = "technical_field_values";

        /// <summary>Video and animation keyframes.</summary>
        public const string Keyframes = "keyframes";

        /// <summary>Model registrations referred to by runs, values, tags or embeddings.</summary>
        public const string ModelRegistrations = "model_registrations";

        /// <summary>Each analyzer's active completed run.</summary>
        public const string AnalysisRuns = "analysis_runs";

        /// <summary>AI values of the included runs.</summary>
        public const string AiFieldValues = "ai_field_values";

        /// <summary>User values with provenance.</summary>
        public const string UserFieldValues = "user_field_values";

        /// <summary>Technical, user and AI tags.</summary>
        public const string TagAssignments = "tag_assignments";

        /// <summary>Tag tombstones.</summary>
        public const string TagRejections = "tag_rejections";

        /// <summary>Video transcripts of the included runs.</summary>
        public const string Transcripts = "transcripts";

        /// <summary>Transcript segments.</summary>
        public const string TranscriptSegments = "transcript_segments";

        /// <summary>Collections.</summary>
        public const string Collections = "collections";

        /// <summary>Collection memberships of the included items.</summary>
        public const string CollectionMemberships = "collection_memberships";

        /// <summary>Saved searches.</summary>
        public const string SavedSearches = "saved_searches";

        /// <summary>Embeddings of the chosen models.</summary>
        public const string Embeddings = "embeddings";

        /// <summary>Custom fields; since 1.1.</summary>
        public const string CustomFields = "custom_fields";

        /// <summary>The choices of the Choice fields; since 1.1.</summary>
        public const string CustomFieldChoices = "custom_field_choices";

        /// <summary>The items' values of custom fields; since 1.1.</summary>
        public const string CustomFieldValues = "custom_field_values";
    }

    /// <summary>
    /// Manifest keys of format 1.x. Readers ignore keys they don't know.
    /// </summary>
    public static class ManifestKeys
    {
        /// <summary>The package format, <c>MAJOR.MINOR</c>.</summary>
        public const string FormatVersion = "format_version";

        /// <summary>UUID of this package.</summary>
        public const string PackageId = "package_id";

        /// <summary>Export time, ISO 8601 with offset.</summary>
        public const string CreatedAt = "created_at";

        /// <summary>The writer's name.</summary>
        public const string AppName = "app_name";

        /// <summary>The writer's app version.</summary>
        public const string AppVersion = "app_version";

        /// <summary>The writer's platform: <c>windows</c> or <c>android</c>.</summary>
        public const string AppPlatform = "app_platform";

        /// <summary>The source library's schema version, for diagnostics only.</summary>
        public const string SourceSchemaVersion = "source_schema_version";

        /// <summary>The source library's ID.</summary>
        public const string SourceLibraryId = "source_library_id";

        /// <summary>What was exported: <c>library</c>, <c>folders</c> or <c>selection</c>.</summary>
        public const string Scope = "scope";

        /// <summary>JSON array of the model IDs whose embeddings are included.</summary>
        public const string EmbeddingModels = "embedding_models";

        /// <summary>Number of rows in <see cref="Tables.Items"/>.</summary>
        public const string ItemCount = "item_count";

        /// <summary>
        /// Gets the keys every package must have.
        /// </summary>
        public static IReadOnlyList<string> Required { get; } =
        [
            FormatVersion,
            PackageId,
            CreatedAt,
            AppName,
            AppVersion,
            AppPlatform,
            SourceSchemaVersion,
            SourceLibraryId,
            Scope,
            EmbeddingModels,
            ItemCount,
        ];
    }
}
