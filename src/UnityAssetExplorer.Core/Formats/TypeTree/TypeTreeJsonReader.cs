using System.Buffers;
using System.Text.Json;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Formats.TypeTree;

/// <summary>Raised when a layout does not consume the whole serialized payload.</summary>
public sealed class TypeTreeLayoutMismatchException : Exception
{
    public TypeTreeLayoutMismatchException(long consumed, long expected)
        : base($"TypeTree consumed {consumed} of {expected} bytes; the layout does not match the payload.")
    {
        Consumed = consumed;
        Expected = expected;
    }

    public long Consumed { get; }
    public long Expected { get; }
}

/// <summary>
/// Streams an object into JSON using a flat TypeTree. Traversal is iterative, arrays are checked
/// against their actual minimum element size, and opaque or managed-reference encodings are
/// refused rather than emitted as plausible empty objects. No data/depth quota is imposed.
/// </summary>
public sealed partial class TypeTreeJsonReader
{
    private const int TypeAlign = 0x4000;
    private readonly IReadOnlyList<TypeTreeNode> _nodes;
    private readonly int[] _subtreeEnd;
    private readonly long[] _minimumSizes;
    private readonly SourceCursor _cursor;
    private readonly Utf8JsonWriter _writer;
    private readonly CancellationToken _cancellationToken;
    private readonly List<string> _path = [];
    private readonly Stack<ReadWork> _work = [];
    // Ordinary Unity layouts repeat sibling names (Array/size/data, vector/data, ...). JSON forbids
    // duplicate member names, so a repeated name gets a stable ordinal suffix ("data" -> "data.1").
    // Each object body owns its own scope; the stack restores the enclosing scope on exit.
    private Dictionary<string, int> _siblingNames = new(StringComparer.Ordinal);
    private readonly Stack<Dictionary<string, int>> _siblingScopes = [];
    private readonly Action<string, long>? _trace;

    private TypeTreeJsonReader(TypeTree tree, IRandomAccessSource source, long offset, long length,
        ByteOrder order, Utf8JsonWriter writer, Action<string, long>? trace, CancellationToken cancellationToken)
    {
        _nodes = tree.Nodes;
        _cursor = new SourceCursor(source, offset, length, order,
            bufferSize: (int)Math.Min(length, 32 << 10), cancellationToken: cancellationToken);
        _writer = writer;
        _cancellationToken = cancellationToken;
        _trace = trace;
        _subtreeEnd = BuildSubtreeEnd(_nodes);
        _minimumSizes = BuildMinimumSizes();
    }

    /// <summary>Writes the full object and returns consumed bytes; the caller must check exact consumption.</summary>
    public static long Write(TypeTree tree, IRandomAccessSource source, long offset, long length,
        ByteOrder order, Utf8JsonWriter writer, Action<string, long>? trace = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(writer);
        cancellationToken.ThrowIfCancellationRequested();
        if (tree.Nodes.Count == 0) throw new InvalidDataException("TypeTree has no nodes.");
        var reader = new TypeTreeJsonReader(tree, source, offset, length, order, writer, trace, cancellationToken);
        try
        {
            return reader.ReadRoot();
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException or EndOfStreamException)
        {
            throw new InvalidDataException(
                $"{ex.Message} (field '{reader.FieldPath}', offset 0x{reader._cursor.Position:X})", ex);
        }
    }

    private string FieldPath => _path.Count == 0 ? "<root>" : string.Join('.', _path);

    private long ReadRoot()
    {
        _writer.WriteStartObject();
        EnterScope();
        _work.Push(new(WorkKind.EndObject));
        _work.Push(new(WorkKind.Sequence, 1, _nodes.Count));
        while (_work.TryPop(out var work))
        {
            _cancellationToken.ThrowIfCancellationRequested();
            switch (work.Kind)
            {
                case WorkKind.Sequence:
                    if (work.Index < work.End)
                    {
                        _work.Push(work with { Index = _subtreeEnd[work.Index] });
                        _work.Push(new(WorkKind.Node, work.Index));
                    }
                    break;
                case WorkKind.Repeat:
                    if (work.Count > 0)
                    {
                        _work.Push(work with { Count = work.Count - 1 });
                        _work.Push(new(WorkKind.Node, work.Index, IsElement: true));
                    }
                    break;
                case WorkKind.Node:
                    ReadNode(work.Index, work.IsElement);
                    break;
                case WorkKind.EndObject:
                    _writer.WriteEndObject();
                    RestoreSiblings();
                    break;
                case WorkKind.EndArray:
                    _writer.WriteEndArray();
                    break;
                case WorkKind.ExitNode:
                    if (work.Align) _cursor.Align(4);
                    _path.RemoveAt(_path.Count - 1);
                    break;
            }
        }
        return _cursor.Position;
    }

    private void ReadNode(int index, bool isElement)
    {
        var node = _nodes[index];
        var end = _subtreeEnd[index];
        _path.Add(node.Name);
        _trace?.Invoke(FieldPath, _cursor.Position);
        var name = isElement ? null : UniqueName(node.Name);
        var align = (node.MetaFlag & TypeAlign) != 0;
        // An empty, fully described registry is ordinary metadata and can be kept as JSON.
        // Nonempty registries reach ReferencedObject, whose dynamic type/data is not inline.
        if (node.Type is "managedReference" or "ReferencedObject")
            throw new TypeTreeUnsupportedLayoutException(node.Type, FieldPath, _cursor.Position,
                "Managed-reference registry/type resolution is not implemented.");

        var isArray = index + 1 < end && _nodes[index + 1].Type == "Array";
        if (isArray) align |= (_nodes[index + 1].MetaFlag & TypeAlign) != 0;
        _work.Push(new(WorkKind.ExitNode, Align: align));
        if (TryWritePrimitive(node, name)) return;
        if (node.Type == "string")
        {
            WriteString(name, _cursor.ReadAlignedString());
            return;
        }
        if (node.Type == "TypelessData")
        {
            WriteBase64Stream(name, _cursor.ReadCount());
            return;
        }
        if (isArray)
        {
            var element = index + 3;
            if (element >= end || _nodes[index + 2].Name != "size" || _nodes[element].Name != "data" ||
                _subtreeEnd[element] != end)
                throw new InvalidDataException($"Array '{node.Name}' has an invalid size/element subtree.");
            var count = _cursor.ReadCount(_minimumSizes[element]);
            if (_nodes[element].Type is "UInt8" or "SInt8" ||
                (_nodes[element].Type == "char" && _nodes[element].ByteSize == 1))
            {
                WriteBase64Stream(name, count);
                return;
            }
            WriteStartArray(name);
            _work.Push(new(WorkKind.EndArray));
            _work.Push(new(WorkKind.Repeat, element, Count: count));
            return;
        }
        if (end == index + 1 && node.ByteSize != 0)
            throw new TypeTreeUnsupportedLayoutException(node.Type, FieldPath, _cursor.Position,
                "Opaque leaf has no field layout; its serialized bytes cannot be interpreted.");

        WriteStartObject(name);
        EnterScope();
        _work.Push(new(WorkKind.EndObject));
        _work.Push(new(WorkKind.Sequence, index + 1, end));
    }

    private long[] BuildMinimumSizes()
    {
        var sizes = new long[_nodes.Count];
        for (var i = _nodes.Count - 1; i >= 0; i--)
        {
            var node = _nodes[i];
            var fixedSize = PrimitiveSize(node);
            if (fixedSize != 0) sizes[i] = fixedSize;
            else if (node.Type is "string" or "TypelessData" ||
                (i + 1 < _subtreeEnd[i] && _nodes[i + 1].Type == "Array")) sizes[i] = 4;
            else
                for (var child = i + 1; child < _subtreeEnd[i]; child = _subtreeEnd[child])
                    sizes[i] = checked(sizes[i] + sizes[child]);
        }
        return sizes;
    }

    private static int[] BuildSubtreeEnd(IReadOnlyList<TypeTreeNode> nodes)
    {
        var ends = new int[nodes.Count];
        var stack = new Stack<int>();
        for (var i = 0; i < nodes.Count; i++)
        {
            var level = nodes[i].Level;
            if (level < 0 || (i == 0 && level != 0) || (i > 0 && (level == 0 || level > nodes[i - 1].Level + 1)))
                throw new InvalidDataException($"TypeTree node {i} has invalid level {level}.");
            while (stack.Count > 0 && nodes[stack.Peek()].Level >= level) ends[stack.Pop()] = i;
            stack.Push(i);
        }
        while (stack.TryPop(out var index)) ends[index] = nodes.Count;
        return ends;
    }

    private void WriteBase64Stream(string? name, long count)
    {
        if (name is not null) _writer.WritePropertyName(name);
        const int ChunkBytes = 12 * 1024; // divisible by 3; only the final segment pads
        var bytes = ArrayPool<byte>.Shared.Rent(ChunkBytes);
        var chars = ArrayPool<char>.Shared.Rent(((ChunkBytes + 2) / 3) * 4);
        try
        {
            do
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var take = (int)Math.Min(ChunkBytes, count);
                _cursor.ReadExactly(bytes.AsSpan(0, take));
                count -= take;
                if (!Convert.TryToBase64Chars(bytes.AsSpan(0, take), chars, out var written))
                    throw new InvalidDataException("Base64 encoding failed.");
                _writer.WriteStringValueSegment(chars.AsSpan(0, written), count == 0);
                if (count != 0) _writer.Flush();
            } while (count > 0);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
            ArrayPool<char>.Shared.Return(chars);
        }
    }

    /// <summary>Restores the sibling-name scope of the enclosing object body.</summary>
    private void RestoreSiblings()
    {
        if (_siblingScopes.TryPop(out var previous)) _siblingNames = previous;
    }

    private void EnterScope()
    {
        _siblingScopes.Push(_siblingNames);
        _siblingNames = new Dictionary<string, int>(StringComparer.Ordinal);
    }

    /// <summary>
    /// Makes a property name unique within the current object body. The first occurrence keeps its
    /// name; later duplicates gain the smallest free ordinal suffix (<c>data</c>, <c>data.1</c>, ...).
    /// </summary>
    private string UniqueName(string name)
    {
        if (_siblingNames.TryGetValue(name, out var count))
        {
            var candidate = name;
            do
            {
                count++;
                candidate = string.Concat(name, ".", count.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            while (_siblingNames.ContainsKey(candidate));

            _siblingNames[name] = count;
            _siblingNames.Add(candidate, 0);
            return candidate;
        }

        _siblingNames.Add(name, 0);
        return name;
    }

    private void WriteStartObject(string? name)
    {
        if (name is null) _writer.WriteStartObject();
        else _writer.WriteStartObject(name);
    }

    private void WriteStartArray(string? name)
    {
        if (name is null) _writer.WriteStartArray();
        else _writer.WriteStartArray(name);
    }

    private void WriteString(string? name, string value)
    {
        if (name is null) _writer.WriteStringValue(value);
        else _writer.WriteString(name, value);
    }

    private enum WorkKind { Node, Sequence, Repeat, EndObject, EndArray, ExitNode }
    private readonly record struct ReadWork(WorkKind Kind, int Index = 0, int End = 0,
        int Count = 0, bool IsElement = false, bool Align = false);
}
