using Microsoft.Data.Sqlite;

namespace UnityAssetExplorer.Map;

internal static class MapDatabase
{
    public const int FormatVersion = 1;
    public const string SchemaVersionKey = "schema_version";

    public static SqliteConnection OpenReadOnly(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(path),
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 30,
        }.ToString());
        connection.Open();
        return connection;
    }

    public static SqliteConnection Create(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(path),
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 60,
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=DELETE; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;";
        command.ExecuteNonQuery();
        CreateSchema(connection);
        return connection;
    }

    public static void CreateSchema(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE map_info (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                format_version INTEGER NOT NULL,
                plugin_id TEXT NOT NULL,
                plugin_name TEXT NOT NULL,
                created_utc TEXT NOT NULL,
                complete INTEGER NOT NULL,
                root_path TEXT NOT NULL,
                source_count INTEGER NOT NULL,
                unit_count INTEGER NOT NULL,
                file_count INTEGER NOT NULL,
                object_count INTEGER NOT NULL,
                reference_count INTEGER NOT NULL,
                error_count INTEGER NOT NULL,
                warning_count INTEGER NOT NULL,
                total_source_bytes INTEGER NOT NULL,
                total_object_bytes INTEGER NOT NULL,
                hash_algorithm TEXT NOT NULL
            );

            CREATE TABLE sources (
                id INTEGER PRIMARY KEY,
                relative_path TEXT NOT NULL,
                size INTEGER NOT NULL,
                mtime_utc INTEGER NOT NULL,
                hash BLOB NOT NULL,
                status INTEGER NOT NULL,
                error TEXT
            );
            CREATE UNIQUE INDEX ix_sources_relative_path ON sources(relative_path);

            CREATE TABLE units (
                id INTEGER PRIMARY KEY,
                source_id INTEGER NOT NULL REFERENCES sources(id),
                offset INTEGER NOT NULL,
                length INTEGER NOT NULL,
                kind TEXT NOT NULL
            );
            CREATE UNIQUE INDEX ix_units_source_range ON units(source_id, offset, length);

            CREATE TABLE files (
                id INTEGER PRIMARY KEY,
                unit_id INTEGER NOT NULL REFERENCES units(id),
                node_path TEXT NOT NULL,
                node_offset INTEGER NOT NULL,
                node_size INTEGER NOT NULL,
                unity_version TEXT,
                platform INTEGER NOT NULL,
                has_type_tree INTEGER NOT NULL
            );

            CREATE TABLE types (
                class_id INTEGER PRIMARY KEY,
                type_name TEXT NOT NULL,
                object_count INTEGER NOT NULL,
                total_size INTEGER NOT NULL
            );

            CREATE TABLE objects (
                id INTEGER PRIMARY KEY,
                file_id INTEGER NOT NULL REFERENCES files(id),
                path_id INTEGER NOT NULL,
                class_id INTEGER NOT NULL,
                type_name TEXT NOT NULL,
                name TEXT NOT NULL,
                container_path TEXT,
                data_offset INTEGER NOT NULL,
                data_size INTEGER NOT NULL,
                hash BLOB NOT NULL,
                exportable INTEGER NOT NULL
            );
            CREATE UNIQUE INDEX ix_objects_file_path_id ON objects(file_id, path_id);

            CREATE TABLE containers (
                id INTEGER PRIMARY KEY,
                path TEXT NOT NULL,
                object_count INTEGER NOT NULL,
                total_size INTEGER NOT NULL
            );
            CREATE UNIQUE INDEX ix_containers_path ON containers(path COLLATE NOCASE);

            CREATE TABLE container_members (
                container_id INTEGER NOT NULL REFERENCES containers(id),
                object_id INTEGER NOT NULL REFERENCES objects(id),
                ordinal INTEGER NOT NULL,
                PRIMARY KEY (container_id, object_id)
            );

            CREATE TABLE file_externals (
                file_id INTEGER NOT NULL REFERENCES files(id),
                ordinal INTEGER NOT NULL,
                name TEXT NOT NULL,
                resolved_file_id INTEGER,
                PRIMARY KEY (file_id, ordinal)
            );

            CREATE TABLE refs (
                id INTEGER PRIMARY KEY,
                from_object_id INTEGER NOT NULL REFERENCES objects(id),
                relation TEXT NOT NULL,
                ordinal INTEGER NOT NULL,
                external_ordinal INTEGER NOT NULL,
                target_path_id INTEGER NOT NULL,
                target_object_id INTEGER,
                target_file_name TEXT,
                target_class_id INTEGER
            );

            CREATE TABLE errors (
                id INTEGER PRIMARY KEY,
                source_id INTEGER,
                unit_id INTEGER,
                file_id INTEGER,
                object_id INTEGER,
                stage TEXT NOT NULL,
                severity INTEGER NOT NULL,
                message TEXT NOT NULL,
                exception_type TEXT,
                offset INTEGER
            );
            CREATE INDEX ix_errors_source ON errors(source_id);
            """;
        command.ExecuteNonQuery();
        TryCreateFts(connection);
    }

    public static bool TryCreateFts(SqliteConnection connection)
    {        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE VIRTUAL TABLE objects_fts USING fts5(
                    name,
                    container_path,
                    type_name,
                    content='objects',
                    content_rowid='id',
                    tokenize='trigram'
                );
                """;
            command.ExecuteNonQuery();
            return true;
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    public static bool HasFts(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'objects_fts' LIMIT 1;";
        return command.ExecuteScalar() is not null;
    }

    public static void CreateResolutionIndexes(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE INDEX IF NOT EXISTS ix_files_node_path ON files(node_path);
            CREATE INDEX IF NOT EXISTS ix_file_externals_resolved ON file_externals(resolved_file_id);
            CREATE INDEX IF NOT EXISTS ix_refs_from ON refs(from_object_id);
            CREATE INDEX IF NOT EXISTS ix_refs_target ON refs(target_object_id);
            CREATE INDEX IF NOT EXISTS ix_refs_target_raw ON refs(target_file_name, target_path_id);
            """;
        command.ExecuteNonQuery();
    }

    public static void CreateQueryIndexes(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE INDEX IF NOT EXISTS ix_files_unit ON files(unit_id);
            CREATE INDEX IF NOT EXISTS ix_objects_name ON objects(name COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS ix_objects_class_id ON objects(class_id);
            CREATE INDEX IF NOT EXISTS ix_objects_container ON objects(container_path COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS ix_container_members_object ON container_members(object_id);
            """;
        command.ExecuteNonQuery();
    }

    public static void BuildFts(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        if (!HasFts(connection, transaction)) return;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO objects_fts(rowid, name, container_path, type_name)
            SELECT id, name, COALESCE(container_path, ''), type_name FROM objects;
            """;
        command.ExecuteNonQuery();
    }
}
