namespace UnityAssetExplorer.Core.Diagnostics;

/// <summary>A requested value cannot be represented by a real CLR/system data structure.</summary>
public sealed class SystemCapacityException : IOException
{
    public SystemCapacityException(string message) : base(message) { }

    public SystemCapacityException(string message, Exception innerException) : base(message, innerException) { }
}
