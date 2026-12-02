using System.Collections;
using Microsoft.Data.Sqlite;

namespace UnityAssetExplorer.Map;

/// <summary>
/// Paged, virtual-list view over <c>diff_objects</c>. Only the visible 256-row chunk is materialized
/// per page, so a diff covering millions of objects does not allocate a matching row array.
/// </summary>
internal sealed class MapDiffObjectQuery : IReadOnlyList<MapDiffObjectRow>, IDisposable
{
    private const int ChunkSize = 256;
    private const int MaxCachedChunks = 32;
    private readonly SqliteConnection _connection;
    private readonly string _fromWhere;
    private readonly string _order;
    private readonly List<SqliteParameter> _parameters;
    private readonly Dictionary<long, MapDiffObjectRow[]> _chunks = [];
    private readonly Queue<long> _chunkOrder = [];
    private bool _disposed;

    public MapDiffObjectQuery(SqliteConnection connection, MapDiffStatus? status, string? search)
    {
        _connection = connection;
        (_fromWhere, _parameters) = BuildWhere(status, search);
        _order = "ORDER BY name COLLATE NOCASE, source_path COLLATE NOCASE, node_path COLLATE NOCASE, path_id";
        Count = CountRows();
    }

    public int Count { get; }

    public MapDiffObjectRow this[int index] => GetRow(index);

    public MapDiffObjectRow GetRow(int index)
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

    public IEnumerator<MapDiffObjectRow> GetEnumerator()
    {
        for (var i = 0; i < Count; i++) yield return GetRow(i);
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public void Dispose()
    {
        _disposed = true;
        _chunks.Clear();
        _chunkOrder.Clear();
    }

    private int CountRows()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM diff_objects {_fromWhere};";
        AddParameters(command);
        return checked((int)(long)command.ExecuteScalar()!);
    }

    private MapDiffObjectRow[] LoadChunk(long chunkIndex)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = $"""
            SELECT status, name, type_name, container_path, source_path, node_path, path_id,
                   old_class_id, new_class_id, old_name, new_name, old_type_name, new_type_name,
                   old_container_path, new_container_path, old_size, new_size, old_hash, new_hash
            FROM diff_objects
            {_fromWhere}
            {_order}
            LIMIT @take OFFSET @skip;
            """;
        AddParameters(command);
        command.Parameters.AddWithValue("@take", ChunkSize);
        command.Parameters.AddWithValue("@skip", checked(chunkIndex * ChunkSize));
        using var reader = command.ExecuteReader();
        var rows = new List<MapDiffObjectRow>(ChunkSize);
        while (reader.Read())
        {
            rows.Add(new(
                (MapDiffStatus)reader.GetInt32(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetInt64(6),
                reader.IsDBNull(7) ? null : reader.GetInt32(7),
                reader.IsDBNull(8) ? null : reader.GetInt32(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetString(11),
                reader.IsDBNull(12) ? null : reader.GetString(12),
                reader.IsDBNull(13) ? null : reader.GetString(13),
                reader.IsDBNull(14) ? null : reader.GetString(14),
                reader.IsDBNull(15) ? null : reader.GetInt64(15),
                reader.IsDBNull(16) ? null : reader.GetInt64(16),
                reader.IsDBNull(17) ? null : (byte[])reader[17],
                reader.IsDBNull(18) ? null : (byte[])reader[18]));
        }
        return [.. rows];
    }

    private static (string FromWhere, List<SqliteParameter> Parameters) BuildWhere(
        MapDiffStatus? status, string? search)
    {
        var conditions = new List<string>();
        var parameters = new List<SqliteParameter>();
        if (status is { } value)
        {
            conditions.Add("status = @status");
            parameters.Add(new("@status", (int)value));
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            conditions.Add("""
                (name LIKE @like OR old_name LIKE @like OR new_name LIKE @like
                 OR container_path LIKE @like OR old_container_path LIKE @like OR new_container_path LIKE @like
                 OR type_name LIKE @like OR old_type_name LIKE @like OR new_type_name LIKE @like
                 OR source_path LIKE @like OR node_path LIKE @like)
                """);
            parameters.Add(new("@like", "%" + search.Trim() + "%"));
        }
        var fromWhere = conditions.Count == 0 ? string.Empty : "WHERE " + string.Join(" AND ", conditions);
        return (fromWhere, parameters);
    }

    private void AddParameters(SqliteCommand command)
    {
        foreach (var parameter in _parameters)
            command.Parameters.Add(new SqliteParameter(parameter.ParameterName, parameter.Value ?? DBNull.Value));
    }
}
