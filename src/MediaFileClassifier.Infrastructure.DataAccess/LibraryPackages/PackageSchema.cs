namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;

/// <summary>
/// The tables of package format 1.1 (<c>docs/library-package-format.md</c>); 1.0 has no custom fields. Foreign
/// keys are declared, so <c>PRAGMA foreign_key_check</c> validates a package. A new table or nullable column is a MINOR
/// bump; a removed, renamed or re-meant column is a MAJOR bump (D075).
/// </summary>
internal static class PackageSchema
{
    /// <summary>
    /// The DDL of format 1.1.
    /// </summary>
    public const string Create = """
        CREATE TABLE manifest (
            key TEXT NOT NULL PRIMARY KEY,
            value TEXT NOT NULL);

        CREATE TABLE library (
            id BLOB NOT NULL PRIMARY KEY,
            name TEXT NOT NULL,
            active_search_model_id BLOB REFERENCES model_registrations (id));

        CREATE TABLE folders (
            id BLOB NOT NULL PRIMARY KEY,
            label TEXT NOT NULL,
            include_subfolders INTEGER NOT NULL,
            include_patterns TEXT NOT NULL,
            exclude_patterns TEXT NOT NULL,
            include_hidden INTEGER NOT NULL,
            include_cloud_placeholders INTEGER NOT NULL,
            selected_files_only INTEGER NOT NULL,
            added_at TEXT NOT NULL);

        CREATE TABLE items (
            id BLOB NOT NULL PRIMARY KEY,
            folder_id BLOB NOT NULL REFERENCES folders (id),
            path TEXT NOT NULL,
            media_type TEXT NOT NULL,
            size_bytes INTEGER NOT NULL,
            file_created_at TEXT NOT NULL,
            file_modified_at TEXT NOT NULL,
            imported_at TEXT NOT NULL,
            fingerprint BLOB,
            content_hash BLOB,
            perceptual_hash BLOB,
            review_status TEXT NOT NULL,
            review_status_changed_at TEXT,
            review_outcome TEXT,
            is_favorite INTEGER NOT NULL,
            favorite_changed_at TEXT,
            source_status TEXT NOT NULL);

        CREATE TABLE technical_metadata (
            item_id BLOB NOT NULL PRIMARY KEY REFERENCES items (id),
            width INTEGER,
            height INTEGER,
            orientation TEXT NOT NULL,
            duration_ms INTEGER,
            frame_count INTEGER,
            loop_count INTEGER,
            frame_rate REAL,
            container_format TEXT,
            mime_type TEXT,
            video_codec TEXT,
            audio_codec TEXT,
            has_audio INTEGER,
            color_space TEXT,
            bit_rate INTEGER,
            date_taken TEXT,
            date_taken_offset_minutes INTEGER,
            date_taken_source TEXT,
            camera_make TEXT,
            camera_model TEXT,
            lens_model TEXT,
            latitude REAL,
            longitude REAL,
            altitude_meters REAL,
            raw_metadata_json TEXT,
            warnings TEXT NOT NULL,
            extracted_at TEXT NOT NULL);

        CREATE TABLE technical_field_values (
            item_id BLOB NOT NULL REFERENCES items (id),
            field TEXT NOT NULL,
            value TEXT NOT NULL,
            is_list INTEGER NOT NULL,
            other_form TEXT,
            read_at TEXT NOT NULL,
            PRIMARY KEY (item_id, field));

        CREATE TABLE keyframes (
            id BLOB NOT NULL PRIMARY KEY,
            item_id BLOB NOT NULL REFERENCES items (id),
            keyframe_index INTEGER NOT NULL,
            timestamp_ms INTEGER NOT NULL,
            frame_number INTEGER,
            perceptual_hash BLOB,
            UNIQUE (item_id, keyframe_index));

        CREATE TABLE model_registrations (
            id BLOB NOT NULL PRIMARY KEY,
            provider_id TEXT NOT NULL,
            model_name TEXT NOT NULL,
            version TEXT,
            file_hash TEXT,
            embedding_dimension INTEGER,
            registered_at TEXT NOT NULL);

        CREATE TABLE analysis_runs (
            id BLOB NOT NULL PRIMARY KEY,
            item_id BLOB NOT NULL REFERENCES items (id),
            analyzer TEXT NOT NULL,
            provider_id TEXT NOT NULL,
            model_id BLOB NOT NULL REFERENCES model_registrations (id),
            model_version TEXT,
            prompt_version TEXT,
            started_at TEXT NOT NULL,
            completed_at TEXT NOT NULL,
            rejected_at TEXT);

        CREATE TABLE ai_field_values (
            run_id BLOB NOT NULL REFERENCES analysis_runs (id),
            item_id BLOB NOT NULL REFERENCES items (id),
            field TEXT NOT NULL,
            value TEXT NOT NULL,
            is_list INTEGER NOT NULL,
            other_form TEXT,
            model_id BLOB NOT NULL REFERENCES model_registrations (id),
            confidence REAL,
            created_at TEXT NOT NULL,
            PRIMARY KEY (run_id, field));

        CREATE TABLE user_field_values (
            item_id BLOB NOT NULL REFERENCES items (id),
            field TEXT NOT NULL,
            value TEXT NOT NULL,
            is_list INTEGER NOT NULL,
            other_form TEXT,
            origin TEXT NOT NULL,
            accepted_from TEXT,
            suggestion_run_id BLOB REFERENCES analysis_runs (id),
            updated_at TEXT NOT NULL,
            PRIMARY KEY (item_id, field));

        CREATE TABLE tag_assignments (
            item_id BLOB NOT NULL REFERENCES items (id),
            tag TEXT NOT NULL,
            source TEXT NOT NULL,
            run_id BLOB REFERENCES analysis_runs (id),
            model_id BLOB REFERENCES model_registrations (id),
            confidence REAL,
            origin TEXT,
            accepted_from TEXT,
            other_form TEXT,
            other_form_derived INTEGER NOT NULL,
            created_at TEXT NOT NULL);

        CREATE TABLE tag_rejections (
            item_id BLOB NOT NULL REFERENCES items (id),
            tag TEXT NOT NULL,
            rejected_from TEXT,
            rejected_at TEXT NOT NULL,
            PRIMARY KEY (item_id, tag));

        CREATE TABLE transcripts (
            item_id BLOB NOT NULL PRIMARY KEY REFERENCES items (id),
            run_id BLOB NOT NULL REFERENCES analysis_runs (id),
            kind TEXT NOT NULL,
            language TEXT,
            created_at TEXT NOT NULL);

        CREATE TABLE transcript_segments (
            item_id BLOB NOT NULL REFERENCES transcripts (item_id),
            segment_index INTEGER NOT NULL,
            start_ms INTEGER NOT NULL,
            end_ms INTEGER NOT NULL,
            text TEXT NOT NULL,
            PRIMARY KEY (item_id, segment_index));

        CREATE TABLE collections (
            id BLOB NOT NULL PRIMARY KEY,
            name TEXT NOT NULL,
            parent_id BLOB REFERENCES collections (id),
            created_at TEXT NOT NULL,
            cover_item_id BLOB REFERENCES items (id),
            include_sub_collections INTEGER NOT NULL);

        CREATE TABLE collection_memberships (
            collection_id BLOB NOT NULL REFERENCES collections (id),
            item_id BLOB NOT NULL REFERENCES items (id),
            added_at TEXT NOT NULL,
            position INTEGER NOT NULL,
            PRIMARY KEY (collection_id, item_id));

        CREATE TABLE saved_searches (
            id BLOB NOT NULL PRIMARY KEY,
            name TEXT NOT NULL,
            kind TEXT NOT NULL,
            query_text TEXT NOT NULL,
            filters_json TEXT,
            sort TEXT NOT NULL,
            sort_descending INTEGER NOT NULL,
            sort_field_id BLOB,
            similar_item_ids TEXT NOT NULL,
            similar_name TEXT,
            image_name TEXT,
            image_embedding BLOB,
            image_model_id BLOB REFERENCES model_registrations (id),
            image_copy BLOB,
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL);

        CREATE TABLE embeddings (
            id BLOB NOT NULL PRIMARY KEY,
            item_id BLOB NOT NULL REFERENCES items (id),
            model_id BLOB NOT NULL REFERENCES model_registrations (id),
            kind TEXT NOT NULL,
            keyframe_id BLOB REFERENCES keyframes (id),
            dimension INTEGER NOT NULL,
            vector BLOB NOT NULL,
            created_at TEXT NOT NULL);

        CREATE TABLE custom_fields (
            id BLOB NOT NULL PRIMARY KEY,
            name TEXT NOT NULL,
            type TEXT NOT NULL,
            unit TEXT,
            position INTEGER NOT NULL,
            created_at TEXT NOT NULL);

        CREATE TABLE custom_field_choices (
            id BLOB NOT NULL PRIMARY KEY,
            field_id BLOB NOT NULL REFERENCES custom_fields (id),
            name TEXT NOT NULL,
            position INTEGER NOT NULL);

        CREATE TABLE custom_field_values (
            item_id BLOB NOT NULL REFERENCES items (id),
            field_id BLOB NOT NULL REFERENCES custom_fields (id),
            value TEXT,
            choice_id BLOB REFERENCES custom_field_choices (id),
            updated_at TEXT NOT NULL,
            PRIMARY KEY (item_id, field_id));
        """;
}
