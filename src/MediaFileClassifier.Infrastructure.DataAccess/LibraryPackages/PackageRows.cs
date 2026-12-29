using System.Globalization;
using System.Text.Json;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Embeddings;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Domain.Transcripts;
using MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;
using Microsoft.Data.Sqlite;
using T = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.LibraryPackageFormat.Tables;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;

/// <summary>
/// The favorite and review state of a package item. A review status or outcome this app doesn't know makes
/// the status <see langword="null"/>.
/// </summary>
internal sealed record PackageItemState(
    bool IsFavorite,
    DateTimeOffset? FavoriteChangedAt,
    ReviewStatus? ReviewStatus,
    ReviewOutcome? ReviewOutcome,
    DateTimeOffset? ReviewStatusChangedAt);

internal sealed record PackageRun(
    Id<AnalysisRun> Id,
    string Analyzer,
    string ProviderId,
    Id<ModelRegistration> ModelId,
    string? ModelVersion,
    string? PromptVersion,
    DateTimeOffset StartedAt,
    DateTimeOffset CompletedAt,
    DateTimeOffset? RejectedAt);

internal sealed record PackageAiValue(DescriptiveField Field, FieldValue Value, Id<ModelRegistration> ModelId, double? Confidence, DateTimeOffset CreatedAt);

internal sealed record PackageUserValue(
    DescriptiveField Field,
    FieldValue Value,
    UserValueOrigin Origin,
    RunReference? AcceptedFrom,
    Id<AnalysisRun>? SuggestionRunId,
    DateTimeOffset UpdatedAt);

/// <summary>
/// A custom field of a package, with its choices in their order.
/// </summary>
internal sealed record PackageCustomField(
    Id<CustomField> Id,
    string Name,
    CustomFieldType Type,
    string? Unit,
    DateTimeOffset CreatedAt,
    List<PackageCustomChoice> Choices);

/// <summary>
/// A choice of a <see cref="PackageCustomField"/>.
/// </summary>
internal sealed record PackageCustomChoice(Id<CustomFieldChoice> Id, string Name);

/// <summary>
/// An item's value of a custom field, with the package's IDs. The text is read once the field's type is known.
/// </summary>
internal sealed record PackageCustomValue(Id<CustomField> FieldId, string? Text, Id<CustomFieldChoice>? ChoiceId, DateTimeOffset UpdatedAt);

internal sealed record PackageTranscript(Id<AnalysisRun> RunId, TranscriptKind Kind, string? Language, DateTimeOffset CreatedAt, List<TranscriptSegment> Segments);

internal sealed record PackageEmbedding(EmbeddingKind Kind, bool IsOfKeyframe, int? KeyframeIndex, ReadOnlyMemory<float> Vector, DateTimeOffset CreatedAt);

internal sealed record PackageCollection(Guid Id, string Name, Guid? ParentId, DateTimeOffset CreatedAt, Guid? CoverItemId, bool IncludeSubCollections);

internal sealed record PackageMembership(Guid CollectionId, Guid ItemId, DateTimeOffset AddedAt);

internal sealed record PackageSavedSearch(
    Guid Id,
    string Name,
    SavedSearchKind Kind,
    string? Text,
    string? FiltersJson,
    SortMode Sort,
    bool SortDescending,
    Id<CustomField>? SortFieldId,
    IReadOnlyList<Guid> SimilarItemIds,
    string? SimilarName,
    string? ImageName,
    byte[]? ImageEmbedding,
    Id<ModelRegistration>? ImageModelId,
    byte[]? ImageCopy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>
/// Reads one package item's rows as domain values. SQLite reads synchronously; the merge runs on the writer.
/// </summary>
/// <param name="connection">The package, opened read-only.</param>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "SQL from constants; values are parameters.")]
internal sealed class PackageRows(SqliteConnection connection)
{
    private bool? hasCustomFields;

    private bool HasCustomFields => hasCustomFields ??= FindCustomFields();

    /// <summary>
    /// Lists each item's rows of the tables that aren't keyed by item, once: the format has no index on them, so
    /// reading them item by item would scan the whole table for each. Temporary tables, so the package isn't changed.
    /// </summary>
    public void Prepare()
    {
        using var command = Command(
            $"""
            CREATE TEMP TABLE run_rows AS SELECT item_id, rowid AS row FROM main.{T.AnalysisRuns};
            CREATE INDEX temp.ix_run_rows ON run_rows (item_id);
            CREATE TEMP TABLE tag_rows AS SELECT item_id, rowid AS row FROM main.{T.TagAssignments};
            CREATE INDEX temp.ix_tag_rows ON tag_rows (item_id);
            CREATE TEMP TABLE keyframe_rows AS SELECT item_id, rowid AS row FROM main.{T.Keyframes};
            CREATE INDEX temp.ix_keyframe_rows ON keyframe_rows (item_id);
            CREATE TEMP TABLE embedding_rows AS SELECT item_id, model_id, rowid AS row FROM main.{T.Embeddings};
            CREATE INDEX temp.ix_embedding_rows ON embedding_rows (item_id);
            """);
        command.ExecuteNonQuery();
    }

    public IEnumerable<ModelRegistration> ReadModels()
    {
        using var command = Command($"SELECT id, provider_id, model_name, version, file_hash, embedding_dimension, registered_at FROM {T.ModelRegistrations}");
        using var reader = command.ExecuteReader();
        var models = new List<ModelRegistration>();
        while (reader.Read())
        {
            models.Add(new ModelRegistration(
                new Id<ModelRegistration>(PackageEncoding.ReadGuid((byte[])reader[0])),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetInt32(5),
                PackageEncoding.ReadTime(reader.GetString(6))));
        }

        return models;
    }

    public PackageItemState? ReadItem(Guid itemId)
    {
        using var command = Command(
            $"SELECT is_favorite, favorite_changed_at, review_status, review_outcome, review_status_changed_at FROM {T.Items} WHERE id = $id",
            itemId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var status = PackageEncoding.ReadName<ReviewStatus>(reader.GetString(2));
        ReviewOutcome? outcome = null;
        if (status == ReviewStatus.Reviewed)
        {
            // Reviewed before outcomes were stored counts as accepted; an unknown outcome is a newer format's.
            outcome = reader.IsDBNull(3) ? ReviewOutcome.Accepted : PackageEncoding.ReadName<ReviewOutcome>(reader.GetString(3));
            status = outcome is null ? null : status;
        }

        return new PackageItemState(
            reader.GetInt64(0) != 0,
            Time(reader, 1),
            status,
            outcome,
            Time(reader, 4));
    }

    public List<PackageRun> ReadRuns(Guid itemId)
    {
        using var command = Command(
            $"SELECT id, analyzer, provider_id, model_id, model_version, prompt_version, started_at, completed_at, rejected_at FROM {T.AnalysisRuns} WHERE rowid IN (SELECT row FROM temp.run_rows WHERE item_id = $id) ORDER BY completed_at",
            itemId);
        using var reader = command.ExecuteReader();
        var runs = new List<PackageRun>();
        while (reader.Read())
        {
            runs.Add(new PackageRun(
                new Id<AnalysisRun>(PackageEncoding.ReadGuid((byte[])reader[0])),
                reader.GetString(1),
                reader.GetString(2),
                new Id<ModelRegistration>(PackageEncoding.ReadGuid((byte[])reader[3])),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                PackageEncoding.ReadTime(reader.GetString(6)),
                PackageEncoding.ReadTime(reader.GetString(7)),
                Time(reader, 8)));
        }

        return runs;
    }

    public List<PackageAiValue> ReadAiValues(Id<AnalysisRun> runId, ref int skipped)
    {
        using var command = Command(
            $"SELECT field, value, is_list, other_form, model_id, confidence, created_at FROM {T.AiFieldValues} WHERE run_id = $id",
            runId.Value);
        using var reader = command.ExecuteReader();
        var values = new List<PackageAiValue>();
        while (reader.Read())
        {
            if (PackageEncoding.ReadName<DescriptiveField>(reader.GetString(0)) is not { } field)
            {
                skipped++;
                continue;
            }

            values.Add(new PackageAiValue(
                field,
                Value(reader, 1),
                new Id<ModelRegistration>(PackageEncoding.ReadGuid((byte[])reader[4])),
                reader.IsDBNull(5) ? null : reader.GetDouble(5),
                PackageEncoding.ReadTime(reader.GetString(6))));
        }

        return values;
    }

    public List<PackageUserValue> ReadUserValues(Guid itemId, ref int skipped)
    {
        using var command = Command(
            $"SELECT field, value, is_list, other_form, origin, accepted_from, suggestion_run_id, updated_at FROM {T.UserFieldValues} WHERE item_id = $id",
            itemId);
        using var reader = command.ExecuteReader();
        var values = new List<PackageUserValue>();
        while (reader.Read())
        {
            var field = PackageEncoding.ReadName<DescriptiveField>(reader.GetString(0));
            var origin = PackageEncoding.ReadName<UserValueOrigin>(reader.GetString(4));
            if (field is null || origin is null)
            {
                skipped++;
                continue;
            }

            var accepted = reader.IsDBNull(5) ? null : ReadRun(reader.GetString(5));
            values.Add(new PackageUserValue(
                field.Value,
                Value(reader, 1),
                accepted is null ? UserValueOrigin.Edited : origin.Value,
                origin == UserValueOrigin.Accepted ? accepted : null,
                reader.IsDBNull(6) ? null : new Id<AnalysisRun>(PackageEncoding.ReadGuid((byte[])reader[6])),
                PackageEncoding.ReadTime(reader.GetString(7))));
        }

        return values;
    }

    /// <summary>
    /// Reads the custom fields, in their order; none from a package of format 1.0.
    /// </summary>
    /// <param name="skipped">Counts the fields of a newer format's type.</param>
    /// <returns>The fields.</returns>
    public List<PackageCustomField> ReadCustomFields(ref int skipped)
    {
        var fields = new List<PackageCustomField>();
        if (!HasCustomFields)
        {
            return fields;
        }

        var choices = new Dictionary<Id<CustomField>, List<PackageCustomChoice>>();
        using (var command = Command($"SELECT id, field_id, name FROM {T.CustomFieldChoices} ORDER BY position, id"))
        {
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var field = new Id<CustomField>(PackageEncoding.ReadGuid((byte[])reader[1]));
                if (!choices.TryGetValue(field, out var list))
                {
                    choices[field] = list = [];
                }

                list.Add(new PackageCustomChoice(new Id<CustomFieldChoice>(PackageEncoding.ReadGuid((byte[])reader[0])), reader.GetString(2).Trim()));
            }
        }

        using (var command = Command($"SELECT id, name, type, unit, created_at FROM {T.CustomFields} ORDER BY position, id"))
        {
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var name = reader.GetString(1).Trim();
                if (PackageEncoding.ReadName<CustomFieldType>(reader.GetString(2)) is not { } type || name.Length == 0)
                {
                    // A newer format's type.
                    skipped++;
                    continue;
                }

                var id = new Id<CustomField>(PackageEncoding.ReadGuid((byte[])reader[0]));
                fields.Add(new PackageCustomField(
                    id,
                    name,
                    type,
                    reader.IsDBNull(3) || string.IsNullOrWhiteSpace(reader.GetString(3)) ? null : reader.GetString(3).Trim(),
                    PackageEncoding.ReadTime(reader.GetString(4)),
                    type == CustomFieldType.Choice ? choices.GetValueOrDefault(id, []) : []));
            }
        }

        return fields;
    }

    /// <summary>
    /// Reads an item's custom field values.
    /// </summary>
    /// <param name="itemId">The package item.</param>
    /// <returns>The values.</returns>
    public List<PackageCustomValue> ReadCustomValues(Guid itemId)
    {
        var values = new List<PackageCustomValue>();
        if (!HasCustomFields)
        {
            return values;
        }

        using var command = Command($"SELECT field_id, value, choice_id, updated_at FROM {T.CustomFieldValues} WHERE item_id = $id", itemId);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            values.Add(new PackageCustomValue(
                new Id<CustomField>(PackageEncoding.ReadGuid((byte[])reader[0])),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : new Id<CustomFieldChoice>(PackageEncoding.ReadGuid((byte[])reader[2])),
                PackageEncoding.ReadTime(reader.GetString(3))));
        }

        return values;
    }

    public List<TagAssignment> ReadTags(Guid itemId, Id<MediaItem> target, ref int skipped)
    {
        using var command = Command(
            $"SELECT tag, source, run_id, model_id, confidence, origin, accepted_from, other_form, other_form_derived, created_at FROM {T.TagAssignments} WHERE rowid IN (SELECT row FROM temp.tag_rows WHERE item_id = $id) ORDER BY rowid",
            itemId);
        using var reader = command.ExecuteReader();
        var tags = new List<TagAssignment>();
        while (reader.Read())
        {
            if (PackageEncoding.ReadName<MetadataSource>(reader.GetString(1)) is not { } source)
            {
                skipped++;
                continue;
            }

            var origin = reader.IsDBNull(5) ? null : PackageEncoding.ReadName<UserValueOrigin>(reader.GetString(5));
            var accepted = reader.IsDBNull(6) ? null : ReadRun(reader.GetString(6));
            if (source == MetadataSource.User)
            {
                origin = accepted is null ? UserValueOrigin.Edited : origin ?? UserValueOrigin.Accepted;
            }

            tags.Add(new TagAssignment(
                target,
                TagName.From(reader.GetString(0)),
                source,
                reader.IsDBNull(2) ? null : new Id<AnalysisRun>(PackageEncoding.ReadGuid((byte[])reader[2])),
                reader.IsDBNull(3) ? null : new Id<ModelRegistration>(PackageEncoding.ReadGuid((byte[])reader[3])),
                reader.IsDBNull(4) ? null : reader.GetDouble(4),
                source == MetadataSource.User ? origin : null,
                source == MetadataSource.User && origin == UserValueOrigin.Accepted ? accepted : null,
                PackageEncoding.ReadTime(reader.GetString(9)),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                !reader.IsDBNull(8) && reader.GetInt64(8) != 0));
        }

        return tags;
    }

    public List<TagRejection> ReadRejections(Guid itemId, Id<MediaItem> target)
    {
        using var command = Command($"SELECT tag, rejected_from, rejected_at FROM {T.TagRejections} WHERE item_id = $id", itemId);
        using var reader = command.ExecuteReader();
        var rejections = new List<TagRejection>();
        while (reader.Read())
        {
            rejections.Add(new TagRejection(
                target,
                TagName.From(reader.GetString(0)),
                reader.IsDBNull(1) ? null : ReadRun(reader.GetString(1)),
                PackageEncoding.ReadTime(reader.GetString(2))));
        }

        return rejections;
    }

    public List<TechnicalFieldValue> ReadTechnicalValues(Guid itemId, Id<MediaItem> target, ref int skipped)
    {
        using var command = Command($"SELECT field, value, is_list, other_form, read_at FROM {T.TechnicalFieldValues} WHERE item_id = $id", itemId);
        using var reader = command.ExecuteReader();
        var values = new List<TechnicalFieldValue>();
        while (reader.Read())
        {
            if (PackageEncoding.ReadName<DescriptiveField>(reader.GetString(0)) is not { } field)
            {
                skipped++;
                continue;
            }

            values.Add(new TechnicalFieldValue(target, field, Value(reader, 1), PackageEncoding.ReadTime(reader.GetString(4))));
        }

        return values;
    }

    public TechnicalMetadata? ReadTechnicalMetadata(Guid itemId, Id<MediaItem> target)
    {
        using var command = Command($"SELECT * FROM {T.TechnicalMetadata} WHERE item_id = $id", itemId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        string? Text(string column) => reader.IsDBNull(reader.GetOrdinal(column)) ? null : reader.GetString(reader.GetOrdinal(column));
        long? Number(string column) => reader.IsDBNull(reader.GetOrdinal(column)) ? null : reader.GetInt64(reader.GetOrdinal(column));
        double? Real(string column) => reader.IsDBNull(reader.GetOrdinal(column)) ? null : reader.GetDouble(reader.GetOrdinal(column));

        return new TechnicalMetadata
        {
            ItemId = target,
            Width = (int?)Number("width"),
            Height = (int?)Number("height"),
            Orientation = PackageEncoding.ReadName<ImageOrientation>(Text("orientation")) ?? ImageOrientation.Normal,
            Duration = Number("duration_ms") is { } duration ? TimeSpan.FromMilliseconds(duration) : null,
            FrameCount = (int?)Number("frame_count"),
            LoopCount = (int?)Number("loop_count"),
            FrameRate = Real("frame_rate"),
            ContainerFormat = Text("container_format"),
            MimeType = Text("mime_type"),
            VideoCodec = Text("video_codec"),
            AudioCodec = Text("audio_codec"),
            HasAudio = Number("has_audio") is { } audio ? audio != 0 : null,
            ColorSpace = Text("color_space"),
            BitRate = Number("bit_rate"),
            DateTaken = Text("date_taken") is { } taken ? PackageEncoding.ReadWallClock(taken) : null,
            DateTakenOffset = Number("date_taken_offset_minutes") is { } offset ? TimeSpan.FromMinutes(offset) : null,
            DateTakenSource = PackageEncoding.ReadName<DateTakenSource>(Text("date_taken_source")),
            CameraMake = Text("camera_make"),
            CameraModel = Text("camera_model"),
            LensModel = Text("lens_model"),
            Location = Real("latitude") is { } latitude && Real("longitude") is { } longitude
                ? new GeoLocation(latitude, longitude, Real("altitude_meters"))
                : null,
            RawMetadataJson = Text("raw_metadata_json"),
            Warnings = ReadWarnings(Text("warnings")),
            ExtractedAt = PackageEncoding.ReadTime(Text("extracted_at")!),
        };
    }

    /// <summary>
    /// Reads an item's keyframes, with their package IDs.
    /// </summary>
    public List<Keyframe> ReadKeyframes(Guid itemId, Id<MediaItem> target)
    {
        using var command = Command(
            $"SELECT id, keyframe_index, timestamp_ms, frame_number, perceptual_hash FROM {T.Keyframes} WHERE rowid IN (SELECT row FROM temp.keyframe_rows WHERE item_id = $id) ORDER BY keyframe_index",
            itemId);
        using var reader = command.ExecuteReader();
        var keyframes = new List<Keyframe>();
        while (reader.Read())
        {
            keyframes.Add(new Keyframe(
                new Id<Keyframe>(PackageEncoding.ReadGuid((byte[])reader[0])),
                target,
                reader.GetInt32(1),
                TimeSpan.FromMilliseconds(reader.GetInt64(2)),
                reader.IsDBNull(3) ? null : reader.GetInt32(3),
                PackageEncoding.ReadHash64(reader.IsDBNull(4) ? null : (byte[])reader[4])));
        }

        return keyframes;
    }

    /// <summary>
    /// Reads an item's transcript; its segments are of the library item.
    /// </summary>
    public PackageTranscript? ReadTranscript(Guid itemId, Id<MediaItem> target, ref int skipped)
    {
        PackageTranscript transcript;
        using (var command = Command($"SELECT run_id, kind, language, created_at FROM {T.Transcripts} WHERE item_id = $id", itemId))
        {
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            if (PackageEncoding.ReadName<TranscriptKind>(reader.GetString(1)) is not { } kind)
            {
                skipped++;
                return null;
            }

            transcript = new PackageTranscript(
                new Id<AnalysisRun>(PackageEncoding.ReadGuid((byte[])reader[0])),
                kind,
                reader.IsDBNull(2) ? null : reader.GetString(2),
                PackageEncoding.ReadTime(reader.GetString(3)),
                []);
        }

        using var segments = Command($"SELECT segment_index, start_ms, end_ms, text FROM {T.TranscriptSegments} WHERE item_id = $id ORDER BY segment_index", itemId);
        using var rows = segments.ExecuteReader();
        while (rows.Read())
        {
            transcript.Segments.Add(new TranscriptSegment(
                target,
                rows.GetInt32(0),
                TimeSpan.FromMilliseconds(rows.GetInt64(1)),
                TimeSpan.FromMilliseconds(rows.GetInt64(2)),
                rows.GetString(3)));
        }

        return transcript;
    }

    /// <summary>
    /// Reads the models the package has embeddings of.
    /// </summary>
    public List<Id<ModelRegistration>> ReadEmbeddingModels()
    {
        using var command = Command("SELECT DISTINCT model_id FROM temp.embedding_rows");
        using var reader = command.ExecuteReader();
        var models = new List<Id<ModelRegistration>>();
        while (reader.Read())
        {
            models.Add(new Id<ModelRegistration>(PackageEncoding.ReadGuid((byte[])reader[0])));
        }

        return models;
    }

    /// <summary>
    /// Reads an item's embeddings of one model.
    /// </summary>
    public List<PackageEmbedding> ReadEmbeddings(Guid itemId, Id<ModelRegistration> modelId, ref int skipped)
    {
        using var command = Command(
            $"""
            SELECT e.kind, e.keyframe_id IS NOT NULL, k.keyframe_index, e.vector, e.created_at
            FROM {T.Embeddings} e LEFT JOIN {T.Keyframes} k ON k.id = e.keyframe_id
            WHERE e.rowid IN (SELECT row FROM temp.embedding_rows WHERE item_id = $id AND model_id = $model)
            """,
            itemId);
        command.Parameters.AddWithValue("$model", PackageEncoding.Id(modelId));
        using var reader = command.ExecuteReader();
        var embeddings = new List<PackageEmbedding>();
        while (reader.Read())
        {
            if (PackageEncoding.ReadName<EmbeddingKind>(reader.GetString(0)) is not { } kind)
            {
                skipped++;
                continue;
            }

            embeddings.Add(new PackageEmbedding(
                kind,
                reader.GetInt64(1) != 0,
                reader.IsDBNull(2) ? null : reader.GetInt32(2),
                HalfVectorConverter.FromBytes((byte[])reader[3]),
                PackageEncoding.ReadTime(reader.GetString(4))));
        }

        return embeddings;
    }

    public List<PackageCollection> ReadCollections()
    {
        using var command = Command($"SELECT id, name, parent_id, created_at, cover_item_id, include_sub_collections FROM {T.Collections} ORDER BY id");
        using var reader = command.ExecuteReader();
        var collections = new List<PackageCollection>();
        while (reader.Read())
        {
            collections.Add(new PackageCollection(
                PackageEncoding.ReadGuid((byte[])reader[0]),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : PackageEncoding.ReadGuid((byte[])reader[2]),
                PackageEncoding.ReadTime(reader.GetString(3)),
                reader.IsDBNull(4) ? null : PackageEncoding.ReadGuid((byte[])reader[4]),
                reader.GetInt64(5) != 0));
        }

        return collections;
    }

    /// <summary>
    /// Reads the memberships of the given items, by collection and manual order.
    /// </summary>
    public List<PackageMembership> ReadMemberships(Func<Guid, bool> isWanted)
    {
        using var command = Command($"SELECT collection_id, item_id, added_at FROM {T.CollectionMemberships} ORDER BY collection_id, position, item_id");
        using var reader = command.ExecuteReader();
        var memberships = new List<PackageMembership>();
        while (reader.Read())
        {
            var itemId = PackageEncoding.ReadGuid((byte[])reader[1]);
            if (isWanted(itemId))
            {
                memberships.Add(new PackageMembership(PackageEncoding.ReadGuid((byte[])reader[0]), itemId, PackageEncoding.ReadTime(reader.GetString(2))));
            }
        }

        return memberships;
    }

    public List<PackageSavedSearch> ReadSavedSearches(ref int skipped)
    {
        // Packages of format 1.0 have no sort_field_id.
        using var columns = Command($"SELECT count(*) FROM pragma_table_info('{T.SavedSearches}') WHERE name = 'sort_field_id'");
        var sortField = Convert.ToInt32(columns.ExecuteScalar(), CultureInfo.InvariantCulture) > 0 ? "sort_field_id" : "NULL";
        using var command = Command(
            $"""
            SELECT id, name, kind, query_text, filters_json, sort, sort_descending, similar_item_ids, similar_name,
                image_name, image_embedding, image_model_id, image_copy, created_at, updated_at,
                {sortField}
            FROM {T.SavedSearches} ORDER BY id
            """);
        using var reader = command.ExecuteReader();
        var searches = new List<PackageSavedSearch>();
        while (reader.Read())
        {
            if (PackageEncoding.ReadName<SavedSearchKind>(reader.GetString(2)) is not { } kind
                || PackageEncoding.ReadName<SortMode>(reader.GetString(5)) is not { } sort)
            {
                skipped++;
                continue;
            }

            searches.Add(new PackageSavedSearch(
                PackageEncoding.ReadGuid((byte[])reader[0]),
                reader.GetString(1),
                kind,
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                sort,
                reader.GetInt64(6) != 0,
                reader.IsDBNull(15) ? null : new Id<CustomField>(PackageEncoding.ReadGuid((byte[])reader[15])),
                reader.IsDBNull(7)
                    ? []
                    : [.. (JsonSerializer.Deserialize(reader.GetString(7), DataAccessJsonContext.Default.StringArray) ?? []).Select(Guid.Parse)],
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.IsDBNull(10) ? null : (byte[])reader[10],
                reader.IsDBNull(11) ? null : new Id<ModelRegistration>(PackageEncoding.ReadGuid((byte[])reader[11])),
                reader.IsDBNull(12) ? null : (byte[])reader[12],
                PackageEncoding.ReadTime(reader.GetString(13)),
                PackageEncoding.ReadTime(reader.GetString(14))));
        }

        return searches;
    }

    private static List<ExtractionWarning> ReadWarnings(string? json)
    {
        if (json is null)
        {
            return [];
        }

        using var document = JsonDocument.Parse(json);
        return
        [
            .. document.RootElement.EnumerateArray().Select(warning => new ExtractionWarning(
                warning.GetProperty("code").GetString() ?? string.Empty,
                warning.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String ? detail.GetString() : null)),
        ];
    }

    private static DateTimeOffset? Time(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : PackageEncoding.ReadTime(reader.GetString(ordinal));

    // value, is_list, other_form at ordinal, +1, +2.
    private static FieldValue Value(SqliteDataReader reader, int ordinal)
    {
        var text = reader.GetString(ordinal);
        var value = reader.GetInt64(ordinal + 1) != 0
            ? FieldValue.FromList(JsonSerializer.Deserialize(text, DataAccessJsonContext.Default.StringArray) ?? [])
            : FieldValue.FromText(text);
        return reader.IsDBNull(ordinal + 2) ? value : value.WithOtherForm(reader.GetString(ordinal + 2));
    }

    private static RunReference? ReadRun(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        return new RunReference(
            new Id<AnalysisRun>(root.GetProperty("run_id").GetGuid()),
            root.GetProperty("analyzer").GetString() ?? string.Empty,
            new Id<ModelRegistration>(root.GetProperty("model_id").GetGuid()),
            root.GetProperty("prompt_version").ValueKind == JsonValueKind.Null ? null : root.GetProperty("prompt_version").GetString(),
            PackageEncoding.ReadTime(root.GetProperty("run_at").GetString() ?? string.Empty));
    }

    private bool FindCustomFields()
    {
        using var command = Command($"SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('{string.Join("', '", LibraryPackageValidator.CustomFieldTables)}')");
        return (long)command.ExecuteScalar()! == LibraryPackageValidator.CustomFieldTables.Count;
    }

    private SqliteCommand Command(string sql, Guid? id = null)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        if (id is { } value)
        {
            command.Parameters.AddWithValue("$id", PackageEncoding.Guid(value));
        }

        return command;
    }
}
