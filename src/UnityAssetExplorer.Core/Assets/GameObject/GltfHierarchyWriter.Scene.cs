using System.Globalization;
using System.Text.Json;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Assets.GameObject;

public static partial class GltfHierarchyWriter
{
    private static void WriteMeshes(Utf8JsonWriter w, GltfScene scene, GltfBinaryLayout layout, CancellationToken ct)
    {
        if (scene.Meshes.Count == 0) return;
        w.WriteStartArray("meshes");
        foreach (var mesh in scene.Meshes)
        {
            ct.ThrowIfCancellationRequested(); var data = layout.Meshes[mesh];
            w.WriteStartObject(); JsonStreamWriter.WriteString(w, "name", mesh.Name, ct);
            w.WriteStartArray("primitives");
            for (var i = 0; i < mesh.Primitives.Count; i++)
            {
                w.WriteStartObject(); WriteAttributes(w, "attributes", data.Attributes);
                w.WriteNumber("indices", data.Indices[i]); w.WriteNumber("material", mesh.Primitives[i].MaterialIndex);
                w.WriteNumber("mode", mesh.Primitives[i].Mode);
                if (data.Targets.Length > 0)
                {
                    w.WriteStartArray("targets");
                    foreach (var target in data.Targets)
                    { w.WriteStartObject(); foreach (var (name, index) in target) w.WriteNumber(name, index); w.WriteEndObject(); }
                    w.WriteEndArray();
                }
                w.WriteEndObject(); w.Flush();
            }
            w.WriteEndArray();
            if (mesh.Geometry is { Targets.Count: > 0 } geometry)
            {
                w.WriteStartObject("extras"); w.WriteStartArray("targetNames");
                foreach (var channel in geometry.MorphChannels)
                    foreach (var full in channel.FullWeights)
                        JsonStreamWriter.WriteString(w, null, channel.Name + "_" + full.ToString("R", CultureInfo.InvariantCulture), ct);
                w.WriteEndArray(); w.WriteEndObject();
            }
            w.WriteEndObject(); w.Flush();
        }
        w.WriteEndArray();
    }
    private static void WriteAttributes(Utf8JsonWriter w, string label, Dictionary<string, int> values)
    { w.WriteStartObject(label); foreach (var (name, index) in values) w.WriteNumber(name, index); w.WriteEndObject(); }

    private static void WriteMaterials(Utf8JsonWriter w, GltfScene scene, GltfBinaryLayout layout, CancellationToken ct)
    {
        if (scene.Materials.Count == 0) return;
        w.WriteStartArray("materials");
        foreach (var material in scene.Materials)
        {
            ct.ThrowIfCancellationRequested(); w.WriteStartObject();
            JsonStreamWriter.WriteString(w, "name", material.Name, ct);
            w.WriteStartObject("pbrMetallicRoughness"); Vector(w, "baseColorFactor", material.BaseColorFactor);
            w.WriteNumber("metallicFactor", material.MetallicFactor); w.WriteNumber("roughnessFactor", material.RoughnessFactor);
            if (material.BaseColorTexture is { } image)
            { w.WriteStartObject("baseColorTexture"); w.WriteNumber("index", layout.ImageIndices[image]); w.WriteEndObject(); }
            w.WriteEndObject(); w.WriteString("alphaMode", material.AlphaMode);
            if (material.AlphaMode == "MASK") w.WriteNumber("alphaCutoff", material.AlphaCutoff);
            if (material.DoubleSided) w.WriteBoolean("doubleSided", true);
            if (material.EmissiveFactor.Any(static v => v != 0)) Vector(w, "emissiveFactor", material.EmissiveFactor);
            if (material.UnityData is { } unity)
            {
                w.WriteStartObject("extras"); w.WriteStartObject("unityMaterial");
                JsonStreamWriter.WriteString(w, "file", unity.Entry.File.ContainerPath ?? Path.GetFileName(unity.Entry.File.DisplayPath), ct);
                w.WriteString("pathId", unity.Entry.PathId.ToString(CultureInfo.InvariantCulture));
                w.WriteNumber("jsonBufferView", layout.BlobViews[unity.Json]);
                w.WriteString("jsonMimeType", "application/json");
                w.WriteNumber("serializedBufferView", layout.BlobViews[unity.Original]);
                w.WriteStartArray("textures");
                foreach (var texture in unity.Textures)
                {
                    ct.ThrowIfCancellationRequested(); w.WriteStartObject();
                    w.WriteNumber("slot", texture.Slot); JsonStreamWriter.WriteString(w, "property", texture.Property, ct);
                    if (texture.Image is { } prepared) w.WriteNumber("texture", layout.ImageIndices[prepared]);
                    w.WriteEndObject(); w.Flush();
                }
                w.WriteEndArray(); w.WriteEndObject(); w.WriteEndObject();
            }
            w.WriteEndObject(); w.Flush();
        }
        w.WriteEndArray();
    }

    private static void WriteSkins(Utf8JsonWriter w, GltfScene scene, GltfBinaryLayout layout,
        Dictionary<HierarchyNode, int> nodes, CancellationToken ct)
    {
        if (scene.Skins.Count == 0) return;
        w.WriteStartArray("skins");
        foreach (var skin in scene.Skins)
        {
            ct.ThrowIfCancellationRequested();
            if (skin.Joints.Count != skin.InverseBindMatrices.Count)
                throw new InvalidDataException("Skin joints and inverse bind matrices have different counts.");
            w.WriteStartObject(); JsonStreamWriter.WriteString(w, "name", skin.Name, ct);
            w.WriteNumber("inverseBindMatrices", layout.DataAccessors[skin.InverseBindMatrices]);
            if (skin.Skeleton is { } root) w.WriteNumber("skeleton", nodes[root]);
            w.WriteStartArray("joints"); foreach (var joint in skin.Joints) w.WriteNumberValue(nodes[joint]);
            w.WriteEndArray(); w.WriteEndObject(); w.Flush();
        }
        w.WriteEndArray();
    }

    private static void WriteAnimations(Utf8JsonWriter w, GltfScene scene, GltfBinaryLayout layout,
        Dictionary<HierarchyNode, int> nodes, CancellationToken ct)
    {
        if (scene.Animations.Count == 0) return;
        w.WriteStartArray("animations");
        foreach (var animation in scene.Animations)
        {
            ct.ThrowIfCancellationRequested();
            if (animation.Channels.Count == 0) throw new InvalidDataException("Cannot write an empty glTF animation.");
            w.WriteStartObject(); JsonStreamWriter.WriteString(w, "name", animation.Name, ct);
            w.WriteStartArray("samplers");
            foreach (var channel in animation.Channels)
            {
                w.WriteStartObject(); w.WriteNumber("input", layout.DataAccessors[channel.Times]);
                w.WriteNumber("output", layout.DataAccessors[channel.Values]);
                w.WriteString("interpolation", channel.Interpolation); w.WriteEndObject(); w.Flush();
            }
            w.WriteEndArray(); w.WriteStartArray("channels");
            for (var i = 0; i < animation.Channels.Count; i++)
            {
                var channel = animation.Channels[i];
                w.WriteStartObject(); w.WriteNumber("sampler", i); w.WriteStartObject("target");
                w.WriteNumber("node", nodes[channel.Node]); w.WriteString("path", channel.Path);
                w.WriteEndObject(); w.WriteEndObject(); w.Flush();
            }
            w.WriteEndArray(); w.WriteEndObject(); w.Flush();
        }
        w.WriteEndArray();
    }

    private static void WriteClipAttachments(Utf8JsonWriter w, GltfScene scene, GltfBinaryLayout layout,
        Dictionary<HierarchyNode, int> nodes, CancellationToken ct)
    {
        if (scene.AnimationClips.Count == 0) return;
        w.WriteStartObject("extras"); w.WriteStartArray("unityAnimationClips");
        foreach (var clip in scene.AnimationClips)
        {
            ct.ThrowIfCancellationRequested(); w.WriteStartObject();
            JsonStreamWriter.WriteString(w, "name", clip.Name, ct);
            JsonStreamWriter.WriteString(w, "file", clip.Entry.File.ContainerPath ?? Path.GetFileName(clip.Entry.File.DisplayPath), ct);
            w.WriteString("pathId", clip.Entry.PathId.ToString(CultureInfo.InvariantCulture));
            w.WriteNumber("animBufferView", layout.BlobViews[clip.Yaml]);
            w.WriteString("animMimeType", "text/vnd.unity.anim");
            w.WriteNumber("serializedBufferView", layout.BlobViews[clip.Original]);
            w.WriteStartArray("bindings");
            foreach (var binding in clip.Bindings)
            {
                w.WriteStartObject(); if (binding.Node is { } node) w.WriteNumber("node", nodes[node]);
                JsonStreamWriter.WriteString(w, "path", binding.Path, ct);
                JsonStreamWriter.WriteString(w, "property", binding.Property, ct);
                w.WriteNumber("classId", binding.ClassId); w.WriteNumber("pathHash", binding.PathHash);
                w.WriteNumber("attributeHash", binding.Attribute); w.WriteNumber("customType", binding.CustomType);
                w.WriteBoolean("gltfPlayable", binding.Playable); w.WriteEndObject(); w.Flush();
            }
            w.WriteEndArray(); w.WriteEndObject(); w.Flush();
        }
        w.WriteEndArray(); w.WriteEndObject();
    }

    private static void WriteBinaryMetadata(Utf8JsonWriter w, GltfBinaryLayout layout, CancellationToken ct)
    {
        if (layout.Views.Count > 0)
        {
            if (layout.Accessors.Count > 0)
            {
                w.WriteStartArray("accessors");
                foreach (var accessor in layout.Accessors)
                {
                    ct.ThrowIfCancellationRequested(); w.WriteStartObject(); w.WriteNumber("bufferView", accessor.View);
                    w.WriteNumber("componentType", accessor.Component); w.WriteNumber("count", accessor.Count); w.WriteString("type", accessor.Type);
                    if (accessor.Min is { } min) { w.WriteStartArray("min"); foreach (var v in min) w.WriteNumberValue(v == 0 ? 0 : v); w.WriteEndArray(); }
                    if (accessor.Max is { } max) { w.WriteStartArray("max"); foreach (var v in max) w.WriteNumberValue(v == 0 ? 0 : v); w.WriteEndArray(); }
                    w.WriteEndObject(); w.Flush();
                }
                w.WriteEndArray();
            }
            w.WriteStartArray("bufferViews");
            foreach (var view in layout.Views)
            {
                ct.ThrowIfCancellationRequested(); w.WriteStartObject(); w.WriteNumber("buffer", 0);
                if (view.Offset != 0) w.WriteNumber("byteOffset", view.Offset);
                w.WriteNumber("byteLength", view.Length);
                if (view.Target is { } target) w.WriteNumber("target", target);
                w.WriteEndObject(); w.Flush();
            }
            w.WriteEndArray(); w.WriteStartArray("buffers"); w.WriteStartObject();
            w.WriteNumber("byteLength", layout.ByteLength); w.WriteEndObject(); w.WriteEndArray();
        }
        if (layout.Images.Count == 0) return;
        w.WriteStartArray("samplers"); w.WriteStartObject(); w.WriteNumber("magFilter", 9729);
        w.WriteNumber("minFilter", 9987); w.WriteNumber("wrapS", 10497); w.WriteNumber("wrapT", 10497);
        w.WriteEndObject(); w.WriteEndArray(); w.WriteStartArray("textures");
        for (var i = 0; i < layout.Images.Count; i++)
        { w.WriteStartObject(); w.WriteNumber("sampler", 0); w.WriteNumber("source", i); w.WriteEndObject(); }
        w.WriteEndArray(); w.WriteStartArray("images");
        foreach (var image in layout.Images)
        {
            ct.ThrowIfCancellationRequested(); w.WriteStartObject(); JsonStreamWriter.WriteString(w, "name", image.Name, ct);
            if (layout.ImageViews.TryGetValue(image, out var view)) w.WriteNumber("bufferView", view);
            else if (layout.ImageUris.TryGetValue(image, out var uri)) JsonStreamWriter.WriteString(w, "uri", uri, ct);
            else throw new InvalidDataException("glTF image has neither embedded bytes nor an external URI.");
            w.WriteString("mimeType", "image/png"); w.WriteEndObject(); w.Flush();
        }
        w.WriteEndArray();
    }
}
