using UnityAssetExplorer.Core.Assets.AudioClip;
using UnityAssetExplorer.Core.Assets.Animation.Animator;
using UnityAssetExplorer.Core.Assets.Animation.AnimationClip;
using UnityAssetExplorer.Core.Assets.Font;
using UnityAssetExplorer.Core.Assets.GameObject;
using UnityAssetExplorer.Core.Assets.Material;
using UnityAssetExplorer.Core.Assets.Mesh;
using UnityAssetExplorer.Core.Assets.MonoBehaviour;
using UnityAssetExplorer.Core.Assets.MonoScript;
using UnityAssetExplorer.Core.Assets.Shader;
using UnityAssetExplorer.Core.Assets.Sprite;
using UnityAssetExplorer.Core.Assets.TextAsset;
using UnityAssetExplorer.Core.Assets.Texture2D;
using UnityAssetExplorer.Core.Assets.Texture3D;
using UnityAssetExplorer.Core.Assets.VideoClip;

namespace UnityAssetExplorer.Core.Export;

/// <summary>
/// The default exporter set. Adding a new asset type means adding its exporter here; nothing else
/// in the pipeline changes.
/// </summary>
public static class BuiltInExporters
{
    public static AssetExporterRegistry CreateRegistry(IShaderProgramDisassembler? shaderDisassembler = null)
    {
        var registry = new AssetExporterRegistry();
        registry.Register(new TextAssetExporter());
        registry.Register(new Texture2DExporter());
        registry.Register(new Texture3DExporter());
        registry.Register(new SpriteExporter());
        registry.Register(new AudioClipExporter());
        registry.Register(new FontExporter());
        registry.Register(new VideoClipExporter());
        registry.Register(new GameObjectExporter());
        registry.Register(new AnimatorExporter());
        registry.Register(new AnimationClipExporter());
        registry.Register(new MeshExporter());
        registry.Register(new MaterialExporter());
        registry.Register(new ShaderExporter(shaderDisassembler));
        registry.Register(new MonoBehaviourExporter());
        registry.Register(new MonoScriptExporter());
        return registry;
    }
}
