using UnityAssetExplorer.Core.Assets.Material;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.GameObject;

internal static class GltfMaterialBuilder
{
    public static GltfMaterial Build(MaterialInfo info, AssetEntry entry, ModelExportResources resources)
    {
        float? Number(string name)
        {
            foreach (var item in info.Ints) if (item.Name == name) return item.Value;
            foreach (var item in info.Floats) if (item.Name == name) return item.Value;
            return null;
        }
        MaterialColor? Color(string name)
        { foreach (var item in info.Colors) if (item.Name == name) return item; return null; }
        var color = Color("_BaseColor") ?? Color("_Color") ?? new("", 1, 1, 1, 1);
        var emission = Color("_EmissionColor") ?? new("", 0, 0, 0, 1);
        var mode = Number("_Mode") ?? 0;
        var alpha = mode == 1 || (Number("_AlphaClip") ?? 0) > 0.5 ? "MASK" :
            mode >= 2 || Number("_Surface") == 1 ? "BLEND" : "OPAQUE";
        var textures = new List<GltfUnityTexture>(info.Textures.Count);
        for (var slot = 0; slot < info.Textures.Count; slot++)
        {
            resources.CancellationToken.ThrowIfCancellationRequested();
            var texture = info.Textures[slot];
            GltfImage? prepared = null;
            if (!texture.Texture.IsNull)
            {
                var target = resources.Catalog.Resolve(texture.Texture, entry.File);
                if (target is null || target.ClassId != (int)ClassId.Texture2D)
                    resources.Report(entry, $"Texture {texture.Texture} for Material slot {slot} ({texture.Name}) is unavailable.");
                else
                {
                    try { prepared = resources.Image(target); }
                    catch (Exception ex) when (ModelExportResources.IsDeferredFailure(ex))
                    { resources.Report(target, ex.Message, ex); }
                }
            }
            textures.Add(new(slot, texture.Name, prepared));
        }
        GltfImage? image = null;
        foreach (var name in new[] { "_BaseMap", "_MainTex", "_BaseColorMap", "_AlbedoMap", "_Diffuse", "_MainTexture" })
        {
            var slot = -1;
            for (var i = 0; i < info.Textures.Count; i++)
                if (info.Textures[i].Name == name && !info.Textures[i].Texture.IsNull) { slot = i; break; }
            if (slot < 0) continue;
            image = textures[slot].Image;
            break;
        }
        return new(info.Name, [Factor(color.R), Factor(color.G), Factor(color.B), Factor(color.A)],
            Factor(Number("_Metallic") ?? 0), Factor(1 - (Number("_Glossiness") ?? Number("_Smoothness") ?? 0.5f)),
            alpha, Factor(Number("_Cutoff") ?? 0.5f), (Number("_Cull") ?? Number("_CullMode")) is <= 0.5f,
            [Factor(emission.R), Factor(emission.G), Factor(emission.B)], image)
        { UnityTextures = textures.AsReadOnly() };
    }
    private static float Factor(float value)
    {
        if (!float.IsFinite(value)) throw new InvalidDataException("Material factor is not finite.");
        return Math.Clamp(value, 0, 1);
    }
}
