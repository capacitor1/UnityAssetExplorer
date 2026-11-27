namespace UnityAssetExplorer.Core.Formats.TypeTree;

/// <summary>
/// Session-scoped interning for serialized TypeTrees. A game typically repeats the same class
/// layouts across thousands of SerializedFiles; keeping one copy per file would otherwise multiply
/// both node objects and decoded strings by the file count. The stored trees are immutable after
/// reading and can be shared safely.
/// </summary>
public sealed class TypeTreeCache
{
    private readonly Dictionary<ulong, List<TypeTree>> _entries = [];
    private readonly Lock _gate = new();

    public TypeTree Intern(TypeTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        var hash = TypeTreeContent.Hash(tree);
        lock (_gate)
        {
            if (_entries.TryGetValue(hash, out var matches))
            {
                foreach (var existing in matches)
                {
                    if (TypeTreeContent.Equals(existing, tree)) return existing;
                }
            }
            else
            {
                _entries.Add(hash, matches = []);
            }
            matches.Add(tree);
            return tree;
        }
    }
}

internal static class TypeTreeContent
{
    private const ulong FnvOffset = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;

    internal static ulong Hash(TypeTree tree)
    {
        var hash = FnvOffset;
        hash = Mix(hash, (ulong)tree.Nodes.Count);
        foreach (var node in tree.Nodes)
        {
            hash = Mix(hash, node.Version);
            hash = Mix(hash, (ulong)node.Level);
            hash = Mix(hash, node.TypeFlags);
            hash = Mix(hash, node.TypeStrOffset);
            hash = Mix(hash, node.NameStrOffset);
            hash = Mix(hash, (ulong)(uint)node.ByteSize);
            hash = Mix(hash, (ulong)(uint)node.Index);
            hash = Mix(hash, (ulong)(uint)node.MetaFlag);
            hash = Mix(hash, node.RefTypeHash);
        }

        foreach (var value in tree.StringBuffer) hash = Mix(hash, value);
        if (tree.BlobHash is { } blobHash)
        {
            hash = Mix(hash, (ulong)blobHash.Length);
            foreach (var value in blobHash) hash = Mix(hash, value);
        }
        hash = Mix(hash, tree.BlobVersion ?? 0);
        hash = Mix(hash, tree.BlobSize ?? 0);
        return hash;
    }

    internal static bool Equals(TypeTree left, TypeTree right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left.BlobVersion != right.BlobVersion || left.BlobSize != right.BlobSize) return false;
        if (!left.StringBuffer.AsSpan().SequenceEqual(right.StringBuffer)) return false;
        if (left.BlobHash is null || right.BlobHash is null)
        {
            if (left.BlobHash is not null || right.BlobHash is not null) return false;
        }
        else if (!left.BlobHash.AsSpan().SequenceEqual(right.BlobHash))
        {
            return false;
        }

        if (left.Nodes.Count != right.Nodes.Count) return false;
        for (var i = 0; i < left.Nodes.Count; i++)
        {
            var a = left.Nodes[i];
            var b = right.Nodes[i];
            if (a.Version != b.Version || a.Level != b.Level || a.TypeFlags != b.TypeFlags ||
                a.TypeStrOffset != b.TypeStrOffset || a.NameStrOffset != b.NameStrOffset ||
                a.ByteSize != b.ByteSize || a.Index != b.Index || a.MetaFlag != b.MetaFlag ||
                a.RefTypeHash != b.RefTypeHash)
            {
                return false;
            }
        }
        return true;
    }

    private static ulong Mix(ulong hash, ulong value)
    {
        hash ^= value;
        return hash * FnvPrime;
    }
}
