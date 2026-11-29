using Microsoft.Data.Sqlite;

namespace UnityAssetExplorer.Map;

internal sealed class MapQuery : IDisposable
{
    private const int ChunkSize = 256;
    private const int MaxCachedChunks = 32;
    private readonly SqliteConnection _connection;
    private readonly string _fromWhere;
    private readonly string _order;
    private readonly List<SqliteParameter> _parameters;
    private readonly Dictionary<long, MapObjectRow[]> _chunks = [];
    private readonly Queue<long> _chunkOrder = [];
    private bool _disposed;

    public MapQuery(SqliteConnection connection, bool hasFts, MapObjectFilter filter)
    {
        _connection = connection;
        (_fromWhere, _parameters) = BuildWhere(hasFts, filter);
        _order = BuildOrder(filter.SortColumn, filter.SortDescending);
        Count = CountRows();
    }

    public int Count { get; }

    public MapObjectRow GetRow(int index)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
        var chunkIndex = index / ChunkSize;
        if (!_chunks.TryGetValue(chunkIndex, out var chunk))
        {
            chunk = LoadChunk(chunkIndex);
            _chunks[chunkIndex] = chunk;
            _chunkOrder.Enqueue(chunkIndex);
            while (_chunkOrder.Count > MaxCachedChunks)
            {
                var oldest = _chunkOrder.Dequeue();
                if (oldest != chunkIndex) _chunks.Remove(oldest);
            }
        }
        return chunk[index % ChunkSize];
    }

    public void Dispose()
    {
        _disposed = true;
        _chunks.Clear();
        _chunkOrder.Clear();
    }

    private int CountRows()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) {_fromWhere};";
        AddParameters(command);
        return checked((int)(long)command.ExecuteScalar()!);
    }

    private MapObjectRow[] LoadChunk(long chunkIndex)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = $"""
            SELECT o.id, o.file_id, o.path_id, o.class_id, o.type_name, o.name, o.container_path,
                   o.data_offset, o.data_size, o.hash, o.exportable,
                   s.id, s.relative_path, u.offset, u.length, f.node_path, f.node_offset, f.node_size
            {_fromWhere}
            {_order}
            LIMIT @take OFFSET @skip;
            """;
        AddParameters(command);
        command.Parameters.AddWithValue("@take", ChunkSize);
        command.Parameters.AddWithValue("@skip", checked(chunkIndex * ChunkSize));
        using var reader = command.ExecuteReader();
        var rows = new List<MapObjectRow>(ChunkSize);
        while (reader.Read())
        {
            rows.Add(new(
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
        return [.. rows];
    }

    private static (string FromWhere, List<SqliteParameter> Parameters) BuildWhere(bool hasFts, MapObjectFilter filter)
    {
        var conditions = new List<string>();
        var parameters = new List<SqliteParameter>();
        if (!string.IsNullOrWhiteSpace(filter.Name))
        {
            var text = filter.Name.Trim();
            if (hasFts && text.Length >= 3 && !text.Contains('*') && !text.Contains('?'))
            {
                conditions.Add("o.id IN (SELECT rowid FROM objects_fts WHERE objects_fts MATCH @fts)");
                parameters.Add(new("@fts", "\"" + text.Replace("\"", "\"\"") + "\""));
            }
            else
            {
                conditions.Add("(o.name LIKE @like OR COALESCE(o.container_path, '') LIKE @like OR o.type_name LIKE @like)");
                parameters.Add(new("@like", "%" + text + "%"));
            }
        }
        if (filter.ClassId is { } classId)
        {
            conditions.Add("o.class_id = @classId");
            parameters.Add(new("@classId", classId));
        }
        if (filter.SourceId is { } sourceId)
        {
            conditions.Add("s.id = @sourceId");
            parameters.Add(new("@sourceId", sourceId));
        }
        if (!string.IsNullOrWhiteSpace(filter.ContainerPrefix))
        {
            conditions.Add("o.container_path LIKE @container");
            parameters.Add(new("@container", filter.ContainerPrefix + "%"));
        }
        if (filter.OrphansOnly)
        {
            conditions.Add("NOT EXISTS (SELECT 1 FROM refs r WHERE r.from_object_id = o.id OR r.target_object_id = o.id)");
        }
        if (filter.DuplicatesOnly)
        {
            conditions.Add("o.hash IN (SELECT duplicate.hash FROM objects duplicate GROUP BY duplicate.hash HAVING COUNT(*) > 1)");
        }

        var fromWhere = """
            FROM objects o
            JOIN files f ON f.id = o.file_id
            JOIN units u ON u.id = f.unit_id
            JOIN sources s ON s.id = u.source_id
            """;
        if (conditions.Count > 0) fromWhere += " WHERE " + string.Join(" AND ", conditions);
        return (fromWhere, parameters);
    }

    private static string BuildOrder(int column, bool descending)
    {
        var direction = descending ? "DESC" : "ASC";
        var key = column switch
        {
            1 => "o.class_id",
            2 => "COALESCE(o.container_path, '') COLLATE NOCASE",
            3 => "s.relative_path COLLATE NOCASE",
            4 => "o.path_id",
            5 => "o.data_size",
            _ => "o.name COLLATE NOCASE",
        };
        return $"ORDER BY {key} {direction}, o.id {direction}";
    }

    private void AddParameters(SqliteCommand command)
    {
        foreach (var parameter in _parameters)
            command.Parameters.Add(new SqliteParameter(parameter.ParameterName, parameter.Value ?? DBNull.Value));
    }
}
