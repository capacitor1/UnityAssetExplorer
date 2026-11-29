using UnityAssetExplorer.Core.Formats.Container;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Games.UnityFsFakeHeader.Containers;

/// <summary>
/// One bundle opened at a nonzero input offset. It reports the whole consumed span (skipped prefix
/// plus the bundle) so the session keeps the prefix out of the concatenated-container remainder
/// logic instead of trying to open it as a second unit.
/// </summary>
internal sealed class FakeHeaderBundleContainer : IAssetContainer
{
    private readonly UnityFsBundle _bundle;
    private readonly long _inputLength;

    public FakeHeaderBundleContainer(UnityFsBundle bundle, long inputLength)
    {
        _bundle = bundle;
        _inputLength = inputLength;
    }

    public long InputLength => _inputLength;

    public IReadOnlyList<BundleNode> Nodes => _bundle.Nodes;

    public IRandomAccessSource OpenNode(int index) => _bundle.OpenNode(index);

    public void Dispose() => _bundle.Dispose();
}
