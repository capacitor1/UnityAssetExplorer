using Microsoft.Data.Sqlite;

namespace UnityAssetExplorer.Map;

/// <summary>
/// Computes a structural diff between two <c>.uaemap</c> snapshots. The second map is attached to a
/// read-only connection and all intermediate tables live in the connection's TEMP database, so the
/// source maps are never modified and the working set stays on disk for large maps.
/// </summary>
internal sealed class MapDiffReader : IDisposable
{
    private const string NewSchema = "m1";
    private readonly SqliteConnection _connection;
    private bool _disposed;

    public MapDiffReader(string oldPath, string newPath, IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        OldPath = Path.GetFullPath(oldPath);
        NewPath = Path.GetFullPath(newPath);
        _connection = MapDatabase.OpenReadOnly(OldPath);
        try
        {
            using (var attach = _connection.CreateCommand())
            {
                attach.CommandText = $"ATTACH DATABASE @path AS {NewSchema};";
                attach.Parameters.AddWithValue("@path", NewPath);
                attach.ExecuteNonQuery();
            }

            OldInfo = MapReader.ReadInfo(_connection, "main");
            NewInfo = MapReader.ReadInfo(_connection, NewSchema);

            progress?.Report(MapI18n.T("map.diff.comparingObjects"));
            BuildObjectDiff(cancellationToken);
            progress?.Report(MapI18n.T("map.diff.comparingSources"));
            BuildSourceDiff(cancellationToken);
            progress?.Report(MapI18n.T("map.diff.comparingTypes"));
            BuildTypeDiff(cancellationToken);
            BuildContainerDiff(cancellationToken);

            Counts = ReadCounts();
            Sources = ReadSourceRows(cancellationToken);
            Types = ReadTypeRows(cancellationToken);
            Containers = ReadContainerRows(cancellationToken);
            progress?.Report(MapI18n.T("map.diff.complete"));
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    public string OldPath { get; }
    public string NewPath { get; }
    public MapInfo OldInfo { get; }
    public MapInfo NewInfo { get; }
    public MapDiffCounts Counts { get; }
    public IReadOnlyList<MapDiffSourceRow> Sources { get; }
    public IReadOnlyList<MapDiffTypeRow> Types { get; }
    public IReadOnlyList<MapDiffContainerRow> Containers { get; }

    public MapDiffObjectQuery CreateObjectQuery(MapDiffStatus? status, string? search)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new(_connection, status, search);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _connection.Dispose();
        SqliteConnection.ClearAllPools();
    }

    private void BuildObjectDiff(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Execute("""
            CREATE TEMP TABLE diff_old_objects (
                source_path TEXT NOT NULL,
                node_path TEXT NOT NULL,
                path_id INTEGER NOT NULL,
                object_id INTEGER NOT NULL,
                class_id INTEGER NOT NULL,
                type_name TEXT NOT NULL,
                name TEXT NOT NULL,
                container_path TEXT NOT NULL,
                data_size INTEGER NOT NULL,
                hash BLOB NOT NULL,
                PRIMARY KEY (source_path, node_path, path_id)
            ) WITHOUT ROWID;

            INSERT INTO diff_old_objects
            SELECT s.relative_path, f.node_path, o.path_id, o.id, o.class_id, o.type_name,
                   o.name, COALESCE(o.container_path, ''), o.data_size, o.hash
            FROM main.objects o
            JOIN main.files f ON f.id = o.file_id
            JOIN main.units u ON u.id = f.unit_id
            JOIN main.sources s ON s.id = u.source_id;
            """);

        cancellationToken.ThrowIfCancellationRequested();
        Execute($"""
            CREATE TEMP TABLE diff_new_objects (
                source_path TEXT NOT NULL,
                node_path TEXT NOT NULL,
                path_id INTEGER NOT NULL,
                object_id INTEGER NOT NULL,
                class_id INTEGER NOT NULL,
                type_name TEXT NOT NULL,
                name TEXT NOT NULL,
                container_path TEXT NOT NULL,
                data_size INTEGER NOT NULL,
                hash BLOB NOT NULL,
                PRIMARY KEY (source_path, node_path, path_id)
            ) WITHOUT ROWID;

            INSERT INTO diff_new_objects
            SELECT s.relative_path, f.node_path, o.path_id, o.id, o.class_id, o.type_name,
                   o.name, COALESCE(o.container_path, ''), o.data_size, o.hash
            FROM {NewSchema}.objects o
            JOIN {NewSchema}.files f ON f.id = o.file_id
            JOIN {NewSchema}.units u ON u.id = f.unit_id
            JOIN {NewSchema}.sources s ON s.id = u.source_id;
            """);

        cancellationToken.ThrowIfCancellationRequested();
        Execute("""
            CREATE TEMP TABLE diff_objects (
                status INTEGER NOT NULL,
                source_path TEXT NOT NULL,
                node_path TEXT NOT NULL,
                path_id INTEGER NOT NULL,
                name TEXT NOT NULL,
                type_name TEXT NOT NULL,
                container_path TEXT NOT NULL,
                old_id INTEGER,
                new_id INTEGER,
                old_class_id INTEGER,
                new_class_id INTEGER,
                old_name TEXT,
                new_name TEXT,
                old_type_name TEXT,
                new_type_name TEXT,
                old_container_path TEXT,
                new_container_path TEXT,
                old_size INTEGER,
                new_size INTEGER,
                old_hash BLOB,
                new_hash BLOB
            );

            INSERT INTO diff_objects
            SELECT 1, n.source_path, n.node_path, n.path_id, n.name, n.type_name, n.container_path,
                   NULL, n.object_id, NULL, n.class_id, NULL, n.name, NULL, n.type_name,
                   NULL, n.container_path, NULL, n.data_size, NULL, n.hash
            FROM diff_new_objects n
            LEFT JOIN diff_old_objects o
                ON o.source_path = n.source_path AND o.node_path = n.node_path AND o.path_id = n.path_id
            WHERE o.object_id IS NULL;

            INSERT INTO diff_objects
            SELECT 2, o.source_path, o.node_path, o.path_id, o.name, o.type_name, o.container_path,
                   o.object_id, NULL, o.class_id, NULL, o.name, NULL, o.type_name, NULL,
                   o.container_path, NULL, o.data_size, NULL, o.hash, NULL
            FROM diff_old_objects o
            LEFT JOIN diff_new_objects n
                ON n.source_path = o.source_path AND n.node_path = o.node_path AND n.path_id = o.path_id
            WHERE n.object_id IS NULL;

            INSERT INTO diff_objects
            SELECT 3, n.source_path, n.node_path, n.path_id, n.name, n.type_name, n.container_path,
                   o.object_id, n.object_id, o.class_id, n.class_id, o.name, n.name,
                   o.type_name, n.type_name, o.container_path, n.container_path,
                   o.data_size, n.data_size, o.hash, n.hash
            FROM diff_new_objects n
            JOIN diff_old_objects o
                ON o.source_path = n.source_path AND o.node_path = n.node_path AND o.path_id = n.path_id
            WHERE o.hash <> n.hash
               OR o.class_id <> n.class_id
               OR o.type_name <> n.type_name
               OR o.name <> n.name
               OR o.container_path <> n.container_path
               OR o.data_size <> n.data_size;

            DROP TABLE diff_old_objects;
            DROP TABLE diff_new_objects;

            CREATE INDEX diff_objects_status ON diff_objects(status);
            CREATE INDEX diff_objects_name ON diff_objects(name COLLATE NOCASE);
            CREATE INDEX diff_objects_status_name ON diff_objects(status, name COLLATE NOCASE);
            """);
    }

    private void BuildSourceDiff(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Execute($"""
            CREATE TEMP TABLE diff_sources (
                status INTEGER NOT NULL,
                relative_path TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,
                old_size INTEGER,
                new_size INTEGER,
                old_hash BLOB,
                new_hash BLOB,
                old_status INTEGER,
                new_status INTEGER
            ) WITHOUT ROWID;

            INSERT INTO diff_sources
            SELECT 1, n.relative_path, NULL, n.size, NULL, n.hash, NULL, n.status
            FROM {NewSchema}.sources n
            LEFT JOIN main.sources o ON o.relative_path = n.relative_path COLLATE NOCASE
            WHERE o.id IS NULL;

            INSERT INTO diff_sources
            SELECT 2, o.relative_path, o.size, NULL, o.hash, NULL, o.status, NULL
            FROM main.sources o
            LEFT JOIN {NewSchema}.sources n ON n.relative_path = o.relative_path COLLATE NOCASE
            WHERE n.id IS NULL;

            INSERT INTO diff_sources
            SELECT 3, n.relative_path, o.size, n.size, o.hash, n.hash, o.status, n.status
            FROM {NewSchema}.sources n
            JOIN main.sources o ON o.relative_path = n.relative_path COLLATE NOCASE
            WHERE o.size <> n.size OR o.hash <> n.hash OR o.status <> n.status;
            """);
    }

    private void BuildTypeDiff(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Execute($"""
            CREATE TEMP TABLE diff_old_types (
                class_id INTEGER PRIMARY KEY,
                type_name TEXT NOT NULL,
                object_count INTEGER NOT NULL,
                total_size INTEGER NOT NULL
            ) WITHOUT ROWID;
            CREATE TEMP TABLE diff_new_types (
                class_id INTEGER PRIMARY KEY,
                type_name TEXT NOT NULL,
                object_count INTEGER NOT NULL,
                total_size INTEGER NOT NULL
            ) WITHOUT ROWID;

            INSERT INTO diff_old_types
            SELECT class_id, MAX(type_name), COUNT(*), COALESCE(SUM(data_size), 0)
            FROM main.objects GROUP BY class_id;
            INSERT INTO diff_new_types
            SELECT class_id, MAX(type_name), COUNT(*), COALESCE(SUM(data_size), 0)
            FROM {NewSchema}.objects GROUP BY class_id;

            CREATE TEMP TABLE diff_types (
                status INTEGER NOT NULL,
                class_id INTEGER PRIMARY KEY,
                type_name TEXT NOT NULL,
                old_count INTEGER NOT NULL,
                new_count INTEGER NOT NULL,
                old_size INTEGER NOT NULL,
                new_size INTEGER NOT NULL
            ) WITHOUT ROWID;

            INSERT INTO diff_types
            SELECT 1, n.class_id, n.type_name, 0, n.object_count, 0, n.total_size
            FROM diff_new_types n LEFT JOIN diff_old_types o ON o.class_id = n.class_id
            WHERE o.class_id IS NULL;

            INSERT INTO diff_types
            SELECT 2, o.class_id, o.type_name, o.object_count, 0, o.total_size, 0
            FROM diff_old_types o LEFT JOIN diff_new_types n ON n.class_id = o.class_id
            WHERE n.class_id IS NULL;

            INSERT INTO diff_types
            SELECT 3, n.class_id, n.type_name, o.object_count, n.object_count, o.total_size, n.total_size
            FROM diff_new_types n JOIN diff_old_types o ON o.class_id = n.class_id
            WHERE o.object_count <> n.object_count OR o.total_size <> n.total_size
               OR o.type_name <> n.type_name;

            DROP TABLE diff_old_types;
            DROP TABLE diff_new_types;
            """);
    }

    private void BuildContainerDiff(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Execute($"""
            CREATE TEMP TABLE diff_containers (
                status INTEGER NOT NULL,
                path TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,
                old_count INTEGER,
                new_count INTEGER,
                old_size INTEGER,
                new_size INTEGER
            ) WITHOUT ROWID;

            INSERT INTO diff_containers
            SELECT 1, n.path, NULL, n.object_count, NULL, n.total_size
            FROM {NewSchema}.containers n
            LEFT JOIN main.containers o ON o.path = n.path COLLATE NOCASE
            WHERE o.id IS NULL;

            INSERT INTO diff_containers
            SELECT 2, o.path, o.object_count, NULL, o.total_size, NULL
            FROM main.containers o
            LEFT JOIN {NewSchema}.containers n ON n.path = o.path COLLATE NOCASE
            WHERE n.id IS NULL;

            INSERT INTO diff_containers
            SELECT 3, n.path, o.object_count, n.object_count, o.total_size, n.total_size
            FROM {NewSchema}.containers n
            JOIN main.containers o ON o.path = n.path COLLATE NOCASE
            WHERE o.object_count <> n.object_count OR o.total_size <> n.total_size;
            """);
    }

    private MapDiffCounts ReadCounts()
    {
        var objects = ReadStatusCounts("diff_objects");
        var sources = ReadStatusCounts("diff_sources");
        return new(objects.Added, objects.Removed, objects.Changed,
            sources.Added, sources.Removed, sources.Changed);
    }

    private (int Added, int Removed, int Changed) ReadStatusCounts(string table)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = $"""
            SELECT COALESCE(SUM(CASE WHEN status = 1 THEN 1 ELSE 0 END), 0),
                   COALESCE(SUM(CASE WHEN status = 2 THEN 1 ELSE 0 END), 0),
                   COALESCE(SUM(CASE WHEN status = 3 THEN 1 ELSE 0 END), 0)
            FROM {table};
            """;
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return (0, 0, 0);
        return (reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2));
    }

    private List<MapDiffSourceRow> ReadSourceRows(CancellationToken cancellationToken)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT status, relative_path, old_size, new_size, old_hash, new_hash, old_status, new_status
            FROM diff_sources
            ORDER BY status, relative_path COLLATE NOCASE;
            """;
        using var reader = command.ExecuteReader();
        var rows = new List<MapDiffSourceRow>();
        while (reader.Read())
        {
            if ((rows.Count & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            rows.Add(new(
                (MapDiffStatus)reader.GetInt32(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetInt64(2),
                reader.IsDBNull(3) ? null : reader.GetInt64(3),
                reader.IsDBNull(4) ? null : (byte[])reader[4],
                reader.IsDBNull(5) ? null : (byte[])reader[5],
                reader.IsDBNull(6) ? null : reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetInt32(7)));
        }
        return rows;
    }

    private List<MapDiffTypeRow> ReadTypeRows(CancellationToken cancellationToken)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT status, class_id, type_name, old_count, new_count, old_size, new_size
            FROM diff_types
            ORDER BY status, type_name COLLATE NOCASE, class_id;
            """;
        using var reader = command.ExecuteReader();
        var rows = new List<MapDiffTypeRow>();
        while (reader.Read())
        {
            if ((rows.Count & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            rows.Add(new(
                (MapDiffStatus)reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetString(2),
                reader.GetInt32(3),
                reader.GetInt32(4),
                reader.GetInt64(5),
                reader.GetInt64(6)));
        }
        return rows;
    }

    private List<MapDiffContainerRow> ReadContainerRows(CancellationToken cancellationToken)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT status, path, old_count, new_count, old_size, new_size
            FROM diff_containers
            ORDER BY status, path COLLATE NOCASE;
            """;
        using var reader = command.ExecuteReader();
        var rows = new List<MapDiffContainerRow>();
        while (reader.Read())
        {
            if ((rows.Count & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            rows.Add(new(
                (MapDiffStatus)reader.GetInt32(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? 0 : reader.GetInt32(2),
                reader.IsDBNull(3) ? 0 : reader.GetInt32(3),
                reader.IsDBNull(4) ? 0 : reader.GetInt64(4),
                reader.IsDBNull(5) ? 0 : reader.GetInt64(5)));
        }
        return rows;
    }

    private void Execute(string sql)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
