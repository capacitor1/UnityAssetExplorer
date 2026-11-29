using UnityAssetExplorer.Core.Assets.Animation.AnimationClip;
using UnityAssetExplorer.Core.Assets.Animation.Animator;
using UnityAssetExplorer.Core.Assets.Animation.AnimatorController;
using UnityAssetExplorer.Core.Assets.AssetBundle;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.GameObject;
using UnityAssetExplorer.Core.Assets.Material;
using UnityAssetExplorer.Core.Assets.MeshFilter;
using UnityAssetExplorer.Core.Assets.MeshRenderer;
using UnityAssetExplorer.Core.Assets.MonoBehaviour;
using UnityAssetExplorer.Core.Assets.SkinnedMeshRenderer;
using UnityAssetExplorer.Core.Assets.Sprite;
using UnityAssetExplorer.Core.Assets.SpriteAtlas;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Map;

internal readonly record struct MapPptrReference(string Relation, PPtr Target);

/// <summary>
/// Lightweight, type-directed reference extraction for the map graph. Only public readers are used;
/// unknown types produce no edges instead of scanning arbitrary bytes for pointer-shaped data.
/// </summary>
internal static class MapReferenceCollector
{
    public static void Collect(AssetEntry entry, List<MapPptrReference> output, CancellationToken cancellationToken)
    {
        switch ((ClassId)entry.ClassId)
        {
            case ClassId.GameObject:
            {
                var view = GameObjectView.Read(entry, cancellationToken);
                AddMany(output, "component", view.Components);
                break;
            }
            case ClassId.Transform:
            case ClassId.RectTransform:
            {
                var view = TransformView.Read(entry, cancellationToken);
                Add(output, "gameObject", view.GameObject);
                Add(output, "father", view.Father);
                AddMany(output, "child", view.Children);
                break;
            }
            case ClassId.MeshFilter:
            {
                var view = MeshFilterView.Read(entry, cancellationToken);
                Add(output, "gameObject", view.GameObject);
                Add(output, "mesh", view.Mesh);
                break;
            }
            case ClassId.MeshRenderer:
            {
                var view = MeshRendererView.Read(entry, cancellationToken);
                Add(output, "gameObject", view.GameObject);
                AddMany(output, "material", view.Materials);
                Add(output, "additionalVertexStreams", view.AdditionalVertexStreams);
                Add(output, "enlightenVertexStream", view.EnlightenVertexStream);
                break;
            }
            case ClassId.SkinnedMeshRenderer:
            {
                var view = SkinnedMeshRendererView.Read(entry, cancellationToken);
                Add(output, "gameObject", view.GameObject);
                AddMany(output, "material", view.Materials);
                Add(output, "mesh", view.Mesh);
                AddMany(output, "bone", view.Bones);
                Add(output, "rootBone", view.RootBone);
                break;
            }
            case ClassId.Material:
            {
                var view = MaterialView.Read(entry, cancellationToken);
                Add(output, "shader", view.Info.Shader);
                foreach (var texture in view.Info.Textures)
                    Add(output, "texture/" + texture.Name, texture.Texture);
                break;
            }
            case ClassId.Animator:
            {
                var view = AnimatorView.Read(entry, cancellationToken);
                Add(output, "gameObject", view.GameObject);
                Add(output, "avatar", view.Avatar);
                Add(output, "controller", view.Controller);
                break;
            }
            case ClassId.AnimatorController:
            {
                var view = AnimatorControllerView.Read(entry, cancellationToken);
                AddMany(output, "clip", view.AnimationClips);
                AddMany(output, "stateMachineBehaviour", view.StateMachineBehaviours);
                break;
            }
            case ClassId.AnimationClip:
            {
                var view = AnimationClipView.Read(entry, cancellationToken);
                foreach (var curve in view.PPtrCurves)
                    foreach (var key in curve.Keys)
                        Add(output, "pptrCurve", key.Value);
                AddMany(output, "pptrCurveMapping", view.PPtrCurveMapping);
                foreach (var binding in view.Bindings)
                    Add(output, "bindingScript", binding.Script);
                foreach (var binding in view.InlineEncodedTail?.Bindings ?? [])
                    Add(output, "inlineBindingScript", binding.Script);
                foreach (var animationEvent in view.Events)
                    Add(output, "eventObject", animationEvent.ObjectReference);
                break;
            }
            case ClassId.Sprite:
            {
                var info = SpriteView.Read(entry, cancellationToken).Info;
                Add(output, "texture", info.Texture);
                Add(output, "alphaTexture", info.AlphaTexture);
                Add(output, "spriteAtlas", info.SpriteAtlas);
                break;
            }
            case ClassId.SpriteAtlas:
            {
                var view = SpriteAtlasView.Read(entry, cancellationToken);
                AddMany(output, "packedSprite", view.PackedSprites);
                foreach (var renderData in view.RenderData.Values)
                {
                    Add(output, "atlasTexture", renderData.Texture);
                    Add(output, "atlasAlphaTexture", renderData.AlphaTexture);
                }
                break;
            }
            case ClassId.MonoBehaviour:
            {
                var view = MonoBehaviourView.Read(entry, cancellationToken);
                Add(output, "gameObject", view.GameObject);
                Add(output, "script", view.Script);
                break;
            }
            case ClassId.AssetBundle:
            {
                var view = AssetBundleView.Read(entry);
                foreach (var container in view.Container)
                    Add(output, "container/" + container.Path, container.Asset);
                break;
            }
            case ClassId.MonoScript:
                break;
            default:
                break;
        }
    }

    private static void Add(List<MapPptrReference> output, string relation, PPtr target)
    {
        if (!target.IsNull && target.PathId != 0)
            output.Add(new(relation, target));
    }

    private static void AddMany(List<MapPptrReference> output, string relation, IEnumerable<PPtr> targets)
    {
        foreach (var target in targets) Add(output, relation, target);
    }
}
