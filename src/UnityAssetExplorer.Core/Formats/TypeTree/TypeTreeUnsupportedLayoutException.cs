namespace UnityAssetExplorer.Core.Formats.TypeTree;

/// <summary>An encoding requires information absent from the inline TypeTree.</summary>
public sealed class TypeTreeUnsupportedLayoutException : NotSupportedException
{
    public TypeTreeUnsupportedLayoutException(string nodeType, string fieldPath, long offset, string reason)
        : base($"Unsupported TypeTree type '{nodeType}' (field '{fieldPath}', offset 0x{offset:X}): {reason}")
    {
        NodeType = nodeType;
        FieldPath = fieldPath;
        Offset = offset;
    }

    public string NodeType { get; }
    public string FieldPath { get; }
    public long Offset { get; }
}
