using UnityAssetExplorer.Core.Formats.Container;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Formats.Detection;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Games.UnityCn.Containers;

/// <summary>
/// UnityFS container for the generic Unity (CN) plugin. It reuses the standard UnityFS reader and
/// adds the UnityCN record, flag variant and per-block decryption supplied by
/// <see cref="UnityCnKey"/>. The cipher itself stays in <see cref="UnityCnCipher"/>.
/// </summary>
public sealed class UnityCnBundleHandler : IContainerHandler
{
    private static readonly string[] Signatures =
        [UnityCnCipher.StandardSignature, UnityCnCipher.ManjuuSignature];

    private readonly byte[] _key;

    public UnityCnBundleHandler(byte[] key)
    {
        if (key.Length != 16)
        {
            throw new ArgumentException("A UnityCN key must be exactly 16 bytes.", nameof(key));
        }

        _key = key;
    }

    public string Name => "unity.cn.unityfs";

    public bool CanOpen(IRandomAccessSource source) => FileProbe.Detect(source) == FileKind.UnityFsBundle;

    public IAssetContainer Open(IRandomAccessSource source, ContainerReadContext context,
        CancellationToken cancellationToken = default)
    {
        var bundle = UnityFsBundle.Open(source, context.Cache, context.Diagnostics,
            new UnityCnKey(_key, Signatures), cancellationToken: cancellationToken);
        context.Trace(new(Name, source.Name, source.Length, bundle.Source.Length,
            Detail: $"UnityCN blocks={bundle.Blocks.Count}, nodes={bundle.Nodes.Count}"));
        return bundle;
    }
}
