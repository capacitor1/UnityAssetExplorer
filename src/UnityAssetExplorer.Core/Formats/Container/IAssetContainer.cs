using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Core.Formats.Container;

/// <summary>A materialized container owns its source; child nodes are non-owning slices.</summary>
public interface IAssetContainer : IDisposable
{
    /// <summary>Bytes consumed from the input; remaining bytes may be another concatenated container.</summary>
    long InputLength { get; }
    IReadOnlyList<BundleNode> Nodes { get; }
    IRandomAccessSource OpenNode(int index);
}

/// <summary>One explicitly ordered container capability, selected by the host's plugin.</summary>
public interface IContainerHandler
{
    string Name { get; }
    bool CanOpen(IRandomAccessSource source);
    IAssetContainer Open(IRandomAccessSource source, ContainerReadContext context,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// A container handler whose concatenated units can be measured without decoding payloads. The
/// session uses this to split one root file into independent units and expand them with bounded
/// parallelism, while merging files/diagnostics in unit order. This is an optional capability;
/// handlers that cannot split a source need no implementation.
/// </summary>
public interface IConcatenatedContainerHandler : IContainerHandler
{
    /// <summary>
    /// Reads only the unit header/tables and returns the bytes consumed by the unit at offset 0.
    /// Returns false when the source is not a valid unit; the caller keeps the remaining bytes as
    /// one unsplit unit so the normal error isolation still reports the problem.
    /// </summary>
    bool TryGetUnitLength(IRandomAccessSource source, out long length);
}

/// <summary>Generic resources supplied to a container handler; no game identity is present.</summary>
public sealed record ContainerReadContext(TempCache Cache, DiagnosticBag Diagnostics, Action<TraceEvent> Trace);
