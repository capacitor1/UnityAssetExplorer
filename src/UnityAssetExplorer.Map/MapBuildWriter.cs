using Microsoft.Data.Sqlite;

namespace UnityAssetExplorer.Map;

internal sealed class MapBuildWriter : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly SqliteCommand _insertSource;
    private readonly SqliteCommand _insertUnit;
    private readonly SqliteCommand _insertFile;
    private readonly SqliteCommand _insertObject;
    private readonly SqliteCommand _insertContainer;
    private readonly SqliteCommand _insertContainerMember;
    private readonly SqliteCommand _insertExternal;
    private readonly SqliteCommand _insertRef;
    private readonly SqliteCommand _insertError;
    private readonly Dictionary<(long SourceId, long Offset, long Length), long> _units = [];
    private readonly Dictionary<string, long> _containers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, (string Name, long Count, long Size)> _types = [];
    private long _sourceCount;
    private long _unitCount;
    private long _fileCount;
    private long _objectCount;
    private long _referenceCount;
    private long _errorCount;
    private long _warningCount;
    private long _totalSourceBytes;
    private long _totalObjectBytes;
    private long _nextContainerOrdinal;
    private const int BatchSize = 8192;
    private SqliteTransaction? _transaction;
    private int _batchOperations;

    public MapBuildWriter(string path, string pluginId, string pluginName, string rootPath)
    {
        _connection = MapDatabase.Create(path);
        using var command = _connection.CreateCommand();
        command.CommandText = """
            INSERT INTO map_info (
                id, format_version, plugin_id, plugin_name, created_utc, complete, root_path,
                source_count, unit_count, file_count, object_count, reference_count, error_count,
                warning_count, total_source_bytes, total_object_bytes, hash_algorithm
            ) VALUES (1, @format, @plugin, @pluginName, @created, 0, @root,
                0, 0, 0, 0, 0, 0, 0, 0, 0, 'SHA-256');
            """;
        command.Parameters.AddWithValue("@format", MapDatabase.FormatVersion);
        command.Parameters.AddWithValue("@plugin", pluginId);
        command.Parameters.AddWithValue("@pluginName", pluginName);
        command.Parameters.AddWithValue("@created", DateTime.UtcNow.ToString("O"));
        command.Parameters.AddWithValue("@root", rootPath);
        command.ExecuteNonQuery();

        _insertSource = Prepare("""
            INSERT INTO sources (relative_path, size, mtime_utc, hash, status, error)
            VALUES (@path, @size, @mtime, @hash, @status, @error) RETURNING id;
            """, "@path", "@size", "@mtime", "@hash", "@status", "@error");
        _insertUnit = Prepare("""
            INSERT INTO units (source_id, offset, length, kind)
            VALUES (@source, @offset, @length, @kind) RETURNING id;
            """, "@source", "@offset", "@length", "@kind");
        _insertFile = Prepare("""
            INSERT INTO files (unit_id, node_path, node_offset, node_size, unity_version, platform, has_type_tree)
            VALUES (@unit, @nodePath, @nodeOffset, @nodeSize, @unity, @platform, @typeTree) RETURNING id;
            """, "@unit", "@nodePath", "@nodeOffset", "@nodeSize", "@unity", "@platform", "@typeTree");
        _insertObject = Prepare("""
            INSERT INTO objects (file_id, path_id, class_id, type_name, name, container_path,
                data_offset, data_size, hash, exportable)
            VALUES (@file, @pathId, @classId, @typeName, @name, @container,
                @dataOffset, @dataSize, @hash, @exportable) RETURNING id;
            """, "@file", "@pathId", "@classId", "@typeName", "@name", "@container",
            "@dataOffset", "@dataSize", "@hash", "@exportable");
        _insertContainer = Prepare("""
            INSERT INTO containers (path, object_count, total_size)
            VALUES (@path, 0, 0) RETURNING id;
            """, "@path");
        _insertContainerMember = Prepare("""
            INSERT OR IGNORE INTO container_members (container_id, object_id, ordinal)
            VALUES (@container, @object, @ordinal);
            """, "@container", "@object", "@ordinal");
        _insertExternal = Prepare("""
            INSERT OR REPLACE INTO file_externals (file_id, ordinal, name, resolved_file_id)
            VALUES (@file, @ordinal, @name, NULL);
            """, "@file", "@ordinal", "@name");
        _insertRef = Prepare("""
            INSERT INTO refs (from_object_id, relation, ordinal, external_ordinal,
                target_path_id, target_object_id, target_file_name, target_class_id)
            VALUES (@from, @relation, @ordinal, @external, @targetPath, NULL, NULL, NULL);
            """, "@from", "@relation", "@ordinal", "@external", "@targetPath");
        _insertError = Prepare("""
            INSERT INTO errors (source_id, unit_id, file_id, object_id, stage, severity, message, exception_type, offset)
            VALUES (@source, @unit, @file, @object, @stage, @severity, @message, @exception, @offset);
            """, "@source", "@unit", "@file", "@object", "@stage", "@severity", "@message", "@exception", "@offset");
    }

    public long SourceCount => _sourceCount;
    public long ObjectCount => _objectCount;

    public long InsertSource(string relativePath, long size, long mtimeUtc, byte[] hash, int status, string? error)
    {
        _insertSource.Parameters["@path"].Value = relativePath;
        _insertSource.Parameters["@size"].Value = size;
        _insertSource.Parameters["@mtime"].Value = mtimeUtc;
        _insertSource.Parameters["@hash"].Value = hash;
        _insertSource.Parameters["@status"].Value = status;
        _insertSource.Parameters["@error"].Value = (object?)error ?? DBNull.Value;
        var id = ExecuteInsert(_insertSource);
        _sourceCount++;
        _totalSourceBytes = checked(_totalSourceBytes + size);
        return id;
    }

    public long GetOrCreateUnit(long sourceId, long offset, long length, string kind)
    {
        if (_units.TryGetValue((sourceId, offset, length), out var id)) return id;
        _insertUnit.Parameters["@source"].Value = sourceId;
        _insertUnit.Parameters["@offset"].Value = offset;
        _insertUnit.Parameters["@length"].Value = length;
        _insertUnit.Parameters["@kind"].Value = kind;
        id = ExecuteInsert(_insertUnit);
        _units.Add((sourceId, offset, length), id);
        _unitCount++;
        return id;
    }

    public long InsertFile(long unitId, string nodePath, long nodeOffset, long nodeSize,
        string? unityVersion, int platform, bool hasTypeTree)
    {
        _insertFile.Parameters["@unit"].Value = unitId;
        _insertFile.Parameters["@nodePath"].Value = nodePath;
        _insertFile.Parameters["@nodeOffset"].Value = nodeOffset;
        _insertFile.Parameters["@nodeSize"].Value = nodeSize;
        _insertFile.Parameters["@unity"].Value = (object?)unityVersion ?? DBNull.Value;
        _insertFile.Parameters["@platform"].Value = platform;
        _insertFile.Parameters["@typeTree"].Value = hasTypeTree ? 1 : 0;
        var id = ExecuteInsert(_insertFile);
        _fileCount++;
        return id;
    }

    public long InsertObject(long fileId, long pathId, int classId, string typeName, string name,
        string? containerPath, long dataOffset, long dataSize, byte[] hash)
    {
        _insertObject.Parameters["@file"].Value = fileId;
        _insertObject.Parameters["@pathId"].Value = pathId;
        _insertObject.Parameters["@classId"].Value = classId;
        _insertObject.Parameters["@typeName"].Value = typeName;
        _insertObject.Parameters["@name"].Value = name;
        _insertObject.Parameters["@container"].Value = (object?)containerPath ?? DBNull.Value;
        _insertObject.Parameters["@dataOffset"].Value = dataOffset;
        _insertObject.Parameters["@dataSize"].Value = dataSize;
        _insertObject.Parameters["@hash"].Value = hash;
        _insertObject.Parameters["@exportable"].Value = 1;
        var id = ExecuteInsert(_insertObject);
        _objectCount++;
        _totalObjectBytes = checked(_totalObjectBytes + dataSize);
        var type = _types.GetValueOrDefault(classId);
        _types[classId] = (type.Name ?? typeName, checked(type.Count + 1), checked(type.Size + dataSize));
        if (!string.IsNullOrWhiteSpace(containerPath))
        {
            var containerId = GetOrCreateContainer(containerPath!);
            _insertContainerMember.Parameters["@container"].Value = containerId;
            _insertContainerMember.Parameters["@object"].Value = id;
            _insertContainerMember.Parameters["@ordinal"].Value = _nextContainerOrdinal++;
            ExecuteWrite(_insertContainerMember);
        }
        return id;
    }

    public void InsertExternal(long fileId, int ordinal, string name)
    {
        _insertExternal.Parameters["@file"].Value = fileId;
        _insertExternal.Parameters["@ordinal"].Value = ordinal;
        _insertExternal.Parameters["@name"].Value = name;
        ExecuteWrite(_insertExternal);
    }

    public void InsertReference(long fromObjectId, string relation, int ordinal, int externalOrdinal, long targetPathId)
    {
        _insertRef.Parameters["@from"].Value = fromObjectId;
        _insertRef.Parameters["@relation"].Value = relation;
        _insertRef.Parameters["@ordinal"].Value = ordinal;
        _insertRef.Parameters["@external"].Value = externalOrdinal;
        _insertRef.Parameters["@targetPath"].Value = targetPathId;
        ExecuteWrite(_insertRef);
        _referenceCount++;
    }

    public void InsertError(long? sourceId, long? unitId, long? fileId, long? objectId,
        string stage, int severity, string message, string? exceptionType = null, long? offset = null)
    {
        _insertError.Parameters["@source"].Value = (object?)sourceId ?? DBNull.Value;
        _insertError.Parameters["@unit"].Value = (object?)unitId ?? DBNull.Value;
        _insertError.Parameters["@file"].Value = (object?)fileId ?? DBNull.Value;
        _insertError.Parameters["@object"].Value = (object?)objectId ?? DBNull.Value;
        _insertError.Parameters["@stage"].Value = stage;
        _insertError.Parameters["@severity"].Value = severity;
        _insertError.Parameters["@message"].Value = message;
        _insertError.Parameters["@exception"].Value = (object?)exceptionType ?? DBNull.Value;
        _insertError.Parameters["@offset"].Value = (object?)offset ?? DBNull.Value;
        ExecuteWrite(_insertError);
        if (severity >= 2) _errorCount++;
        else _warningCount++;
    }

    public void UpdateSourceStatus(long sourceId, int status, string? error)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "UPDATE sources SET status = @status, error = @error WHERE id = @id;";
        command.Parameters.AddWithValue("@status", status);
        command.Parameters.AddWithValue("@error", (object?)error ?? DBNull.Value);
        command.Parameters.AddWithValue("@id", sourceId);
        ExecuteWrite(command);
    }

    public void ResolveExternals()
    {
        CommitBatch();
        MapDatabase.CreateResolutionIndexes(_connection);
        var pending = new List<(long FileId, int Ordinal, string Name)>();
        using (var command = _connection.CreateCommand())
        {
            command.CommandText = "SELECT file_id, ordinal, name FROM file_externals WHERE resolved_file_id IS NULL;";
            using var reader = command.ExecuteReader();
            while (reader.Read()) pending.Add((reader.GetInt64(0), reader.GetInt32(1), reader.GetString(2)));
        }
        if (pending.Count == 0) return;

        _transaction = _connection.BeginTransaction();
        _batchOperations = 0;
        using var resolve = _connection.CreateCommand();
        resolve.Transaction = _transaction;
        resolve.CommandText = """
            SELECT id FROM files
            WHERE node_path = @name COLLATE NOCASE
            LIMIT 2;
            """;
        resolve.Parameters.Add(new SqliteParameter("@name", SqliteType.Text));
        using var fallback = _connection.CreateCommand();
        fallback.Transaction = _transaction;
        fallback.CommandText = """
            SELECT id FROM files
            WHERE node_path LIKE @suffix COLLATE NOCASE
            LIMIT 2;
            """;
        fallback.Parameters.Add(new SqliteParameter("@suffix", SqliteType.Text));
        using var update = _connection.CreateCommand();
        update.Transaction = _transaction;
        update.CommandText = "UPDATE file_externals SET resolved_file_id = @resolved WHERE file_id = @file AND ordinal = @ordinal;";
        update.Parameters.Add(new SqliteParameter("@resolved", SqliteType.Integer));
        update.Parameters.Add(new SqliteParameter("@file", SqliteType.Integer));
        update.Parameters.Add(new SqliteParameter("@ordinal", SqliteType.Integer));

        foreach (var item in pending)
        {
            resolve.Parameters["@name"].Value = item.Name;
            var matches = ReadIds(resolve);
            if (matches.Count != 1)
            {
                fallback.Parameters["@suffix"].Value = "%" + item.Name;
                matches = ReadIds(fallback);
            }
            if (matches.Count != 1) continue;

            update.Parameters["@resolved"].Value = matches[0];
            update.Parameters["@file"].Value = item.FileId;
            update.Parameters["@ordinal"].Value = item.Ordinal;
            update.ExecuteNonQuery();
            _batchOperations++;
        }
        CommitBatch();
    }

    public void ResolveReferences()
    {
        CommitBatch();
        _transaction = _connection.BeginTransaction();
        _batchOperations = 0;
        using var command = _connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = """
            UPDATE refs SET target_file_name = (
                SELECT e.name
                FROM objects owner
                JOIN file_externals e ON e.file_id = owner.file_id AND e.ordinal = refs.external_ordinal
                WHERE owner.id = refs.from_object_id
            )
            WHERE refs.external_ordinal > 0;

            UPDATE refs SET target_object_id = (
                SELECT target.id
                FROM objects owner
                JOIN objects target ON target.file_id = owner.file_id AND target.path_id = refs.target_path_id
                WHERE owner.id = refs.from_object_id
            )
            WHERE refs.target_object_id IS NULL AND refs.external_ordinal = 0;

            UPDATE refs SET target_object_id = (
                SELECT target.id
                FROM objects owner
                JOIN file_externals e ON e.file_id = owner.file_id AND e.ordinal = refs.external_ordinal
                JOIN objects target ON target.file_id = e.resolved_file_id AND target.path_id = refs.target_path_id
                WHERE owner.id = refs.from_object_id
            )
            WHERE refs.target_object_id IS NULL AND refs.external_ordinal > 0 AND refs.target_file_name IS NOT NULL;

            UPDATE refs SET target_class_id = (
                SELECT target.class_id FROM objects target WHERE target.id = refs.target_object_id
            )
            WHERE refs.target_object_id IS NOT NULL;
            """;
        command.ExecuteNonQuery();

        using var unresolved = _connection.CreateCommand();
        unresolved.Transaction = _transaction;
        unresolved.CommandText = """
            UPDATE refs SET target_file_name = (
                SELECT e.name
                FROM objects owner
                JOIN file_externals e ON e.file_id = owner.file_id AND e.ordinal = refs.external_ordinal
                WHERE owner.id = refs.from_object_id
            )
            WHERE refs.external_ordinal > 0 AND refs.target_object_id IS NULL;
            """;
        unresolved.ExecuteNonQuery();
        CommitBatch();
    }

    private static List<long> ReadIds(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        var ids = new List<long>(2);
        while (reader.Read()) ids.Add(reader.GetInt64(0));
        return ids;
    }

    public void FinalizeMap(bool complete)
    {
        CommitBatch();
        _transaction = _connection.BeginTransaction();
        _batchOperations = 0;
        MapDatabase.CreateQueryIndexes(_connection, _transaction);
        using (var typeCommand = _connection.CreateCommand())
        {
            typeCommand.Transaction = _transaction;
            typeCommand.CommandText = """
                INSERT INTO types (class_id, type_name, object_count, total_size)
                VALUES (@class, @name, @count, @size);
                """;
            var classParameter = typeCommand.Parameters.Add("@class", SqliteType.Integer);
            var nameParameter = typeCommand.Parameters.Add("@name", SqliteType.Text);
            var countParameter = typeCommand.Parameters.Add("@count", SqliteType.Integer);
            var sizeParameter = typeCommand.Parameters.Add("@size", SqliteType.Integer);
            foreach (var pair in _types)
            {
                classParameter.Value = pair.Key;
                nameParameter.Value = pair.Value.Name;
                countParameter.Value = pair.Value.Count;
                sizeParameter.Value = pair.Value.Size;
                typeCommand.ExecuteNonQuery();
            }
        }

        using (var containerCommand = _connection.CreateCommand())
        {
            containerCommand.Transaction = _transaction;
            containerCommand.CommandText = """
                UPDATE containers SET
                    object_count = (SELECT COUNT(*) FROM container_members m WHERE m.container_id = containers.id),
                    total_size = (SELECT COALESCE(SUM(o.data_size), 0)
                        FROM container_members m JOIN objects o ON o.id = m.object_id
                        WHERE m.container_id = containers.id);
                """;
            containerCommand.ExecuteNonQuery();
        }

        MapDatabase.BuildFts(_connection, _transaction);

        using (var update = _connection.CreateCommand())
        {
            update.Transaction = _transaction;
            update.CommandText = """
                UPDATE map_info SET
                    complete = @complete,
                    source_count = @sources,
                    unit_count = @units,
                    file_count = @files,
                    object_count = @objects,
                    reference_count = @refs,
                    error_count = @errors,
                    warning_count = @warnings,
                    total_source_bytes = @sourceBytes,
                    total_object_bytes = @objectBytes
                WHERE id = 1;
                """;
            update.Parameters.AddWithValue("@complete", complete ? 1 : 0);
            update.Parameters.AddWithValue("@sources", _sourceCount);
            update.Parameters.AddWithValue("@units", _unitCount);
            update.Parameters.AddWithValue("@files", _fileCount);
            update.Parameters.AddWithValue("@objects", _objectCount);
            update.Parameters.AddWithValue("@refs", _referenceCount);
            update.Parameters.AddWithValue("@errors", _errorCount);
            update.Parameters.AddWithValue("@warnings", _warningCount);
            update.Parameters.AddWithValue("@sourceBytes", _totalSourceBytes);
            update.Parameters.AddWithValue("@objectBytes", _totalObjectBytes);
            update.ExecuteNonQuery();
        }
        CommitBatch();

        using var optimize = _connection.CreateCommand();
        optimize.CommandText = "PRAGMA optimize;";
        optimize.ExecuteNonQuery();
    }

    public void Dispose()
    {
        try
        {
            if (_transaction is not null)
            {
                _transaction.Rollback();
                _transaction.Dispose();
                _transaction = null;
            }
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            // A failed rollback still releases the connection below.
        }

        try
        {
            using var checkpoint = _connection.CreateCommand();
            checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            checkpoint.ExecuteNonQuery();
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            // A failed checkpoint is surfaced by the next open; closing still releases the file.
        }
        _insertSource.Dispose();
        _insertUnit.Dispose();
        _insertFile.Dispose();
        _insertObject.Dispose();
        _insertContainer.Dispose();
        _insertContainerMember.Dispose();
        _insertExternal.Dispose();
        _insertRef.Dispose();
        _insertError.Dispose();
        _connection.Dispose();
    }

    private long ExecuteInsert(SqliteCommand command)
    {
        EnsureBatch();
        command.Transaction = _transaction;
        return (long)command.ExecuteScalar()!;
    }

    private void ExecuteWrite(SqliteCommand command)
    {
        EnsureBatch();
        command.Transaction = _transaction;
        command.ExecuteNonQuery();
    }

    private void EnsureBatch()
    {
        if (_transaction is null)
        {
            _transaction = _connection.BeginTransaction();
            _batchOperations = 0;
        }
        if (_batchOperations >= BatchSize)
        {
            _transaction.Commit();
            _transaction.Dispose();
            _transaction = _connection.BeginTransaction();
            _batchOperations = 0;
        }
        _batchOperations++;
    }

    private void CommitBatch()
    {
        if (_transaction is null) return;
        _transaction.Commit();
        _transaction.Dispose();
        _transaction = null;
        _batchOperations = 0;
    }

    private long GetOrCreateContainer(string path)
    {
        if (_containers.TryGetValue(path, out var id)) return id;
        _insertContainer.Parameters["@path"].Value = path;
        id = ExecuteInsert(_insertContainer);
        _containers.Add(path, id);
        return id;
    }

    private SqliteCommand Prepare(string sql, params string[] names)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        foreach (var name in names) command.Parameters.Add(new SqliteParameter(name, null));
        return command;
    }
}
