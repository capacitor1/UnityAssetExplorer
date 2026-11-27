using System.Globalization;

namespace UnityAssetExplorer.Core.Assets.Mesh;

public sealed partial class MeshView
{
    /// <summary>Independent OBJ export retains AnimeStudio's X mirror and triangle winding.</summary>
    public long ExportObj(string path, bool convertHandedness = true, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateSubMeshes(cancellationToken);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (directory is not null) Directory.CreateDirectory(directory);
        using var writer = new StreamWriter(path, false, new System.Text.UTF8Encoding(false), 1 << 16);
        // The raw engine version may contain vendor newlines. It is metadata, not OBJ syntax.
        writer.WriteLine($"o {Sanitize(Name)}");
        Span<char> line = stackalloc char[256];
        for (var i = 0; i < VertexCount; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var x = ConvertCoordinate(Vertices[i * 3], convertHandedness);
            var y = ConvertCoordinate(Vertices[i * 3 + 1], false); var z = ConvertCoordinate(Vertices[i * 3 + 2], false);
            writer.Write(Format3(line, "v", x, y, z));
        }
        if (Uv0 is not null)
            for (var i = 0; i < VertexCount; i++)
            {
                if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                var length = 0;
                for (var d = 0; d < Uv0Dimension; d++)
                {
                    if (d == 0) { "vt ".AsSpan().CopyTo(line); length = 3; }
                    else { line[length++] = ' '; }
                    if (!Uv0[i * Uv0Dimension + d].TryFormat(line[length..], out var written,
                        "R", CultureInfo.InvariantCulture))
                        throw new InvalidDataException("Mesh UV did not fit the OBJ line buffer.");
                    length += written;
                }
                line[length++] = '\n';
                writer.Write(line[..length]);
            }
        if (Normals is not null)
            for (var i = 0; i < VertexCount; i++)
            {
                if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                var x = ConvertCoordinate(Normals[i * 3], convertHandedness);
                var y = ConvertCoordinate(Normals[i * 3 + 1], false); var z = ConvertCoordinate(Normals[i * 3 + 2], false);
                writer.Write(Format3(line, "vn", x, y, z));
            }
        var subMeshIndex = 0;
        foreach (var subMesh in SubMeshes)
        { cancellationToken.ThrowIfCancellationRequested(); writer.WriteLine($"g {Sanitize(Name)}_{subMeshIndex++}"); WriteSubMeshFaces(writer, subMesh, convertHandedness, cancellationToken); }
        writer.Flush(); return writer.BaseStream.Length;
    }
    private static float ConvertCoordinate(float value, bool negate)
    { var result = float.IsNaN(value) ? 0f : value; if (!negate) return result; result = -result; return result == 0 ? 0 : result; }
    private void WriteSubMeshFaces(TextWriter writer, MeshSubMesh subMesh, bool convertHandedness, CancellationToken ct)
    {
        var firstIndex = subMesh.FirstByte / (Use16BitIndices ? 2 : 4);
        var available = subMesh.IndexCount; // Validated against the actual buffer; never silently truncate.
        if (subMesh.Topology == 0)
            for (var i = 0; i + 2 < available; i += 3)
            {
                if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
                WriteTriangle(writer, Indices[firstIndex + i], Indices[firstIndex + i + 1], Indices[firstIndex + i + 2], subMesh.BaseVertex, convertHandedness);
            }
        else if (subMesh.Topology == 1)
            for (var i = 0; i + 2 < available; i++)
            {
                if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
                var a = Indices[firstIndex + i]; var b = Indices[firstIndex + i + 1]; var c = Indices[firstIndex + i + 2];
                if (a == b || a == c || b == c) continue;
                var (u, v) = (i & 1) == 1 ? (b, a) : (a, b); WriteTriangle(writer, u, v, c, subMesh.BaseVertex, convertHandedness);
            }
        else if (subMesh.Topology == 2)
            for (var q = 0; q + 3 < available; q += 4)
            {
                if ((q & 1023) == 0) ct.ThrowIfCancellationRequested();
                var a = Indices[firstIndex + q]; var b = Indices[firstIndex + q + 1];
                var c = Indices[firstIndex + q + 2]; var d = Indices[firstIndex + q + 3];
                WriteTriangle(writer, a, b, c, subMesh.BaseVertex, convertHandedness);
                WriteTriangle(writer, a, c, d, subMesh.BaseVertex, convertHandedness);
            }
    }
    private void WriteTriangle(TextWriter writer, uint a, uint b, uint c, int baseVertex, bool convertHandedness)
    {
        a = checked(a + (uint)baseVertex); b = checked(b + (uint)baseVertex); c = checked(c + (uint)baseVertex);
        if (convertHandedness) (a, c) = (c, a);
        // Faces dominate index-heavy meshes; format into a stack line instead of allocating a string
        // (and three more) per triangle.
        Span<char> line = stackalloc char[160];
        var length = 0;
        line[length++] = 'f';
        length = WriteFaceIndex(line, length, a);
        length = WriteFaceIndex(line, length, b);
        length = WriteFaceIndex(line, length, c);
        line[length++] = '\n';
        writer.Write(line[..length]);
    }

    private int WriteFaceIndex(Span<char> line, int length, uint index)
    {
        line[length++] = ' ';
        var oneBased = index + 1;
        if (!((uint)oneBased).TryFormat(line[length..], out var written, default, CultureInfo.InvariantCulture))
            throw new InvalidDataException("Mesh face index did not fit the OBJ line buffer.");
        length += written;
        if (Uv0 is not null)
        {
            line[length++] = '/';
            if (!oneBased.TryFormat(line[length..], out written, default, CultureInfo.InvariantCulture))
                throw new InvalidDataException("Mesh face index did not fit the OBJ line buffer.");
            length += written;
        }
        if (Normals is not null)
        {
            line[length++] = '/';
            if (!oneBased.TryFormat(line[length..], out written, default, CultureInfo.InvariantCulture))
                throw new InvalidDataException("Mesh face index did not fit the OBJ line buffer.");
            length += written;
        }
        return length;
    }

    private static ReadOnlySpan<char> Format3(Span<char> line, ReadOnlySpan<char> prefix, float x, float y, float z)
    {
        prefix.CopyTo(line);
        var length = prefix.Length;
        foreach (var value in (ReadOnlySpan<float>)[x, y, z])
        {
            line[length++] = ' ';
            if (!value.TryFormat(line[length..], out var written, "R", CultureInfo.InvariantCulture))
                throw new InvalidDataException("Mesh coordinate did not fit the OBJ line buffer.");
            length += written;
        }
        line[length++] = '\n';
        return line[..length];
    }
    private static string Sanitize(string name)
    { var safe = string.IsNullOrWhiteSpace(name) ? "mesh" : name; return string.Concat(safe.Select(c => char.IsWhiteSpace(c) ? '_' : c)); }
}
