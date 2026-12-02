using Microsoft.Data.Sqlite;

namespace UnityAssetExplorer.Map;

internal sealed class MapReader : IDisposable
{
    private readonly SqliteConnection _connection;

    public MapReader(string path)
    {
        _connection = MapDatabase.OpenReadOnly(path);
        Info = ReadInfo(_connection);
        Sources = ReadSources(_connection);
        Types = ReadTypes(_connection);
        HasFts = MapDatabase.HasFts(_connection);
        RootPath = Info.RootPath;
    }

    public MapInfo Info { get; }
    public IReadOnlyList<MapSourceRow> Sources { get; }
    public IReadOnlyList<MapTypeRow> Types { get; }
    public bool HasFts { get; }
    public string RootPath { get; set; }

    public MapQuery CreateQuery(MapObjectFilter filter)
        => new(_connection, HasFts, filter);

    public IReadOnlyList<MapReferenceRow> GetReferences(long objectId, bool reverse)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = reverse
            ? """
                SELECT r.relation, r.ordinal, o.id, o.name, o.type_name, o.container_path, o.path_id,
                       CASE WHEN r.target_object_id IS NULL THEN 0 ELSE 1 END
                FROM refs r JOIN objects o ON o.id = r.from_object_id
                WHERE r.target_object_id = @id
                ORDER BY o.name COLLATE NOCASE, o.id;
                """
            : """
                SELECT r.relation, r.ordinal,
                       COALESCE(o.id, 0), COALESCE(o.name, r.target_file_name, ''),
                       COALESCE(o.type_name, ''), o.container_path, r.target_path_id,
                       CASE WHEN r.target_object_id IS NULL THEN 0 ELSE 1 END
                FROM refs r LEFT JOIN objects o ON o.id = r.target_object_id
                WHERE r.from_object_id = @id
                ORDER BY r.ordinal, r.id;
                """;
        command.Parameters.AddWithValue("@id", objectId);
        using var reader = command.ExecuteReader();
        var result = new List<MapReferenceRow>();
        while (reader.Read())
        {
            result.Add(new(
                reader.GetString(0),
                reader.GetInt32(1),
                reader.GetInt64(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetInt64(6),
                reader.GetInt32(7) != 0));
        }
        return result;
    }

    public IReadOnlyList<MapContainerRow> GetContainers(string? prefix = null)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = prefix is null
            ? "SELECT id, path, object_count, total_size FROM containers ORDER BY path COLLATE NOCASE;"
            : "SELECT id, path, object_count, total_size FROM containers WHERE path LIKE @prefix ORDER BY path COLLATE NOCASE;";
        if (prefix is not null) command.Parameters.AddWithValue("@prefix", prefix + "%");
        using var reader = command.ExecuteReader();
        var result = new List<MapContainerRow>();
        while (reader.Read())
            result.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt64(3)));
        return result;
    }

    public string? ResolveSourcePath(MapSourceRow source)
    {
        var root = RootPath;
        if (string.IsNullOrWhiteSpace(root)) return null;
        var candidate = Path.Combine(root, source.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(candidate) ? candidate : null;
    }

    public IReadOnlyList<MapObjectRow> GetRowsByIds(IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0) return [];
        var result = new List<MapObjectRow>(ids.Count);
        foreach (var chunk in ids.Chunk(500))
        {
            using var command = _connection.CreateCommand();
            var names = new string[chunk.Length];
            for (var i = 0; i < chunk.Length; i++)
            {
                names[i] = "@id" + i;
                command.Parameters.AddWithValue(names[i], chunk[i]);
            }
            command.CommandText = $"""
                SELECT o.id, o.file_id, o.path_id, o.class_id, o.type_name, o.name, o.container_path,
                       o.data_offset, o.data_size, o.hash, o.exportable,
                       s.id, s.relative_path, u.offset, u.length, f.node_path, f.node_offset, f.node_size
                FROM objects o
                JOIN files f ON f.id = o.file_id
                JOIN units u ON u.id = f.unit_id
                JOIN sources s ON s.id = u.source_id
                WHERE o.id IN ({string.Join(", ", names)});
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                result.Add(new(
                    reader.GetInt64(0),
                    reader.GetInt64(1),
                    reader.GetInt64(2),
                    reader.GetInt32(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.GetInt64(7),
                    reader.GetInt64(8),
                    (byte[])reader[9],
                    reader.GetInt32(10) != 0,
                    reader.GetInt64(11),
                    reader.GetString(12),
                    reader.GetInt64(13),
                    reader.GetInt64(14),
                    reader.IsDBNull(15) ? null : reader.GetString(15),
                    reader.GetInt64(16),
                    reader.GetInt64(17)));
            }
        }
        return result;
    }

    public IReadOnlyCollection<long> GetDependencyClosure(IReadOnlyCollection<long> roots)
    {
        var closure = new HashSet<long>(roots);
        var frontier = new List<long>(roots);
        while (frontier.Count > 0)
        {
            var next = new List<long>();
            foreach (var chunk in frontier.Chunk(500))
            {
                using var command = _connection.CreateCommand();
                var names = new string[chunk.Length];
                for (var i = 0; i < chunk.Length; i++)
                {
                    names[i] = "@id" + i;
                    command.Parameters.AddWithValue(names[i], chunk[i]);
                }
                command.CommandText =
                    $"SELECT DISTINCT target_object_id FROM refs WHERE target_object_id IS NOT NULL " +
                    $"AND from_object_id IN ({string.Join(", ", names)});";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var id = reader.GetInt64(0);
                    if (closure.Add(id)) next.Add(id);
                }
            }
            frontier = next;
        }
        return closure;
    }

    public void Dispose()
    {
        _connection.Dispose();
        SqliteConnection.ClearAllPools();
    }

    internal static MapInfo ReadInfo(SqliteConnection connection, string schema = "main")
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT format_version, plugin_id, plugin_name, created_utc, complete, root_path,
                   source_count, unit_count, file_count, object_count, reference_count, error_count,
                   warning_count, total_source_bytes, total_object_bytes, hash_algorithm
            FROM {schema}.map_info WHERE id = 1;
            """;
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new InvalidDataException(MapI18n.T("map.error.noMetadata"));
        var format = reader.GetInt32(0);
        if (format != MapDatabase.FormatVersion)
            throw new InvalidDataException(MapI18n.T("map.error.formatUnsupported", format, MapDatabase.FormatVersion));
        return new(
            format,
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetInt32(4) != 0,
            reader.GetString(5),
            reader.GetInt32(6),
            reader.GetInt32(7),
            reader.GetInt32(8),
            reader.GetInt32(9),
            reader.GetInt32(10),
            reader.GetInt32(11),
            reader.GetInt32(12),
            reader.GetInt64(13),
            reader.GetInt64(14),
            reader.GetString(15));
    }

    internal static List<MapSourceRow> ReadSources(SqliteConnection connection, string schema = "main")
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT id, relative_path, size, mtime_utc, hash, status, error
            FROM {schema}.sources ORDER BY relative_path COLLATE NOCASE, id;
            """;
        using var reader = command.ExecuteReader();
        var result = new List<MapSourceRow>();
        while (reader.Read())
        {
            result.Add(new(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetInt64(2),
                reader.GetInt64(3),
                (byte[])reader[4],
                reader.GetInt32(5),
                reader.IsDBNull(6) ? null : reader.GetString(6)));
        }
        return result;
    }

    private static List<MapTypeRow> ReadTypes(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT class_id, type_name, object_count, total_size
            FROM types ORDER BY object_count DESC, type_name COLLATE NOCASE;
            """;
        using var reader = command.ExecuteReader();
        var result = new List<MapTypeRow>();
        while (reader.Read())
            result.Add(new(reader.GetInt32(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt64(3)));
        return result;
    }
}
