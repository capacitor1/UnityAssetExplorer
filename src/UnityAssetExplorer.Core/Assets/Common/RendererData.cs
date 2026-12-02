// Renderer field order: AnimeStudio/Classes/Renderer.cs (MIT). See THIRD-PARTY-NOTICES.md.
using System.Numerics;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Assets.Common;

/// <summary>Named physical fields, selected by a plugin's serialized-type layout facts.</summary>
public static class RendererLayoutHints
{
    public const string HasAdditionalControlFields = "renderer.hasAdditionalControlFields";
    public const string HasAllowPerMaterialProp = "renderer.hasAllowPerMaterialProp";
    public const string HasTerrainTessInfo = "renderer.hasTerrainTessInfo";
    public const string HasVertexLightInForward = "renderer.hasVertexLightInForward";
    public const string HasCombineSubMeshInGeoPass = "renderer.hasCombineSubMeshInGeoPass";
    public const string HasMeshShowQuality = "renderer.hasMeshShowQuality";
    public const string HasDistanceRatios = "renderer.hasDistanceRatios";
    public const string HasMaterialLayers = "renderer.hasMaterialLayers";
    public const string HasUseHighestMip = "renderer.hasUseHighestMip";
    public const string HasExtraCharacterRenderFields = "renderer.hasExtraCharacterRenderFields";
    public const string HasRenderFoliageOccluder = "renderer.hasRenderFoliageOccluder";
    public const string HasPlatformSpecificCastShadows = "renderer.hasPlatformSpecificCastShadows";
    public const string HasShadowProxyMesh = "renderer.hasShadowProxyMesh";
    public const string HasPerRendererLightingFields = "renderer.hasPerRendererLightingFields";

    /// <summary>No probe-anchor/light-probe-override pointers are serialized after the static batch root.</summary>
    public const string HasNoProbeAnchorFields = "renderer.hasNoProbeAnchorFields";

    /// <summary>A UInt32 render flag follows the sorting fields, before an optional streaming-mipmap bias.</summary>
    public const string HasSortingRenderFlag = "renderer.hasSortingRenderFlag";

    /// <summary>A float streaming-mipmap bias follows the sorting render flag.</summary>
    public const string HasStreamingMipmapBias = "renderer.hasStreamingMipmapBias";

    /// <summary>A use-override-AABB byte follows the stock ray-trace-procedural byte.</summary>
    public const string HasUseOverrideAabbForCulling = "renderer.hasUseOverrideAabbForCulling";

    /// <summary>A shadow-caster light-types byte follows <c>m_CastShadows</c>.</summary>
    public const string HasShadowCasterLightTypes = "renderer.hasShadowCasterLightTypes";

    /// <summary>A light-channel-mask UInt32 follows the rendering-layer mask.</summary>
    public const string HasLightChannelMask = "renderer.hasLightChannelMask";

    /// <summary>BRG-renderer and character flags follow the sorting fields.</summary>
    public const string HasBrgRendererAndCharacterFlags = "renderer.hasBrgRendererAndCharacterFlags";

    /// <summary>Exactly one view-distance float follows the lightmap tiling fields.</summary>
    public const string HasSingleViewDistanceRatio = "renderer.hasSingleViewDistanceRatio";

    /// <summary>A ray-trace-procedural byte is serialized before the stock 2020 gate.</summary>
    public const string HasRayTraceProcedural = "renderer.hasRayTraceProcedural";

    /// <summary>Three culling-rate bytes and their alignment follow the sorting fields.</summary>
    public const string HasHizCullingFields = "renderer.hasHizCullingFields";

    /// <summary>A float culling distance follows the culling-rate bytes.</summary>
    public const string HasCullingDistance = "renderer.hasCullingDistance";

    /// <summary>
    /// Legacy BH3 renderer control block: an allow-half-resolution byte after the stock fields,
    /// followed by an optional GPU-query byte when the object's header probe succeeds, an optional
    /// rendering-layer mask, and a highest-mip flag after sorting.
    /// </summary>
    public const string HasBh3ControlFields = "renderer.hasBh3ControlFields";
}

/// <summary>Additional control bytes in declaration order; byte-valued flags are not normalized.</summary>
public sealed record RendererAdditionalControlFields(
    byte ReceiveDecals, byte EnableShadowCulling, byte EnableGpuQuery, byte AllowHalfResolution,
    byte? AllowPerMaterialProp, byte IsRainOccluder, byte IsDynamicAoOccluder,
    byte IsHighQualityDynamicAoOccluder, byte IsCloudObject, byte IsInteriorVolume, byte IsDynamic,
    byte UseTessellation, byte? IsTerrainTessInfo, byte? UseVertexLightInForward,
    byte? CombineSubMeshInGeoPass);

/// <summary>Common serialized Renderer state shared by static and skinned renderers.</summary>
public sealed record RendererData(
    PPtr GameObject, bool Enabled, IReadOnlyList<PPtr> Materials,
    ushort FirstSubMesh, ushort SubMeshCount, PPtr StaticBatchRoot, IReadOnlyList<uint> SubsetIndices)
{
    public RendererAdditionalControlFields? AdditionalControlFields { get; init; }
    /// <summary>Borrowed control bytes including their explicit alignment, not a footer.</summary>
    public IRandomAccessSource? ControlHeader { get; init; }
    public byte? MeshShowQuality { get; init; }
    public ushort LightmapIndex { get; init; }
    public ushort? LightmapIndexDynamic { get; init; }
    public Vector4 LightmapTilingOffset { get; init; }
    public Vector4 LightmapTilingOffsetDynamic { get; init; }
    public float? ViewDistanceRatio { get; init; }
    public float? ShaderLodDistanceRatio { get; init; }
    public int? MaterialLayers { get; init; }
    public PPtr ProbeAnchor { get; init; }
    public PPtr LightProbeVolumeOverride { get; init; }
    public bool? UseHighestMip { get; init; }
    /// <summary>Plugin-declared sorting render flag; retained when the layout declares it.</summary>
    public uint? SortingRenderFlag { get; init; }
    /// <summary>Plugin-declared streaming mipmap bias; retained when the layout declares it.</summary>
    public float? StreamingMipmapBias { get; init; }
    public bool? RayTraceProcedural { get; init; }
    /// <summary>Hi-Z culling / high shading rate / ray-tracing mask bytes, retained when declared.</summary>
    public (bool NeedHizCulling, bool HighShadingRate, bool RayTracingLayerMask)? HizCullingFields { get; init; }
    public float? CullingDistance { get; init; }
}

internal static class RendererReader
{
    public static RendererData Read(SourceCursor cursor, UnityVersion version, uint fileVersion, int targetPlatform,
        AssetHints? hints = null, long trailingBytes = 0)
    {
        SerializedObjectHeader.SkipEditorExtension(cursor, fileVersion, targetPlatform);
        var gameObject = PPtr.Read(ref cursor, fileVersion);
        var controlStart = cursor.Position;
        var bh3Control = hints?.GetBool(RendererLayoutHints.HasBh3ControlFields) == true;
        var bh3NewHeader = bh3Control && Bh3HasNewHeader(cursor);
        var enabled = cursor.ReadBoolean();
        RendererAdditionalControlFields? additionalControls = null;
        IRandomAccessSource? controlHeader = null;
        byte? meshShowQuality = null;
        ushort lightmapIndex;
        ushort? lightmapIndexDynamic = null;
        if (version.Major < 5)
        {
            cursor.Skip(2); // shadows
            lightmapIndex = cursor.ReadByte();
        }
        else
        {
            if (version.AtLeast(5, 4))
            {
                cursor.Skip(1); // m_CastShadows
                if (hints?.GetBool(RendererLayoutHints.HasShadowCasterLightTypes) == true)
                    cursor.Skip(1); // m_ShadowCasterLightTypes
                cursor.Skip(1); // m_ReceiveShadows
                if (version.AtLeast(2017, 2)) cursor.Skip(1);
                if (bh3Control)
                {
                    cursor.Skip(1); // m_AllowHalfResolution
                    if (bh3NewHeader) cursor.Skip(1); // m_EnableGpuQuery
                }
                if (hints?.GetBool(RendererLayoutHints.HasAdditionalControlFields) == true)
                    additionalControls = ReadAdditionalControlFields(cursor, hints);
                if (version.AtLeast(2021, 1)) cursor.Skip(1);
                if (hints?.GetBool(RendererLayoutHints.HasExtraCharacterRenderFields) == true)
                    cursor.Skip(3); // realtime shadow caster / submesh render mode / character index
                cursor.Skip(3); // motion/light/reflection probes
                if (version.AtLeast(2019, 3)) cursor.Skip(1);
                var rayTraceProcedural = version.AtLeast(2020, 1);
                if (rayTraceProcedural ||
                    hints?.GetBool(RendererLayoutHints.HasRayTraceProcedural) == true) cursor.Skip(1);
                if (hints?.GetBool(RendererLayoutHints.HasUseOverrideAabbForCulling) == true) cursor.Skip(1);
                if (hints?.GetBool(RendererLayoutHints.HasRenderFoliageOccluder) == true) cursor.Skip(1);
                if (hints?.GetBool(RendererLayoutHints.HasMeshShowQuality) == true)
                    meshShowQuality = cursor.ReadByte();
                if (version.AtLeast(2023, 2)) cursor.Skip(2);
                if (version.AtLeast(2023, 3)) cursor.Skip(1);
                cursor.Align(4);
                if (version.AtLeast(6000, 2)) { cursor.Skip(2); cursor.Align(4); cursor.Skip(4); }
            }
            else { cursor.Align(4); cursor.Skip(2); cursor.Align(4); }
            if (additionalControls is not null)
            {
                var controlEnd = cursor.Position;
                cursor.Position = controlStart;
                controlHeader = cursor.ReadSlice(controlEnd - controlStart);
            }
            if (hints?.GetBool(RendererLayoutHints.HasPlatformSpecificCastShadows) == true) cursor.Skip(4);
            if (version.Major >= 2018 || (bh3Control && bh3NewHeader)) cursor.Skip(4);
            if (hints?.GetBool(RendererLayoutHints.HasLightChannelMask) == true) cursor.Skip(4);
            if (version.AtLeast(2018, 3)) cursor.Skip(4);
            lightmapIndex = cursor.ReadUInt16();
            lightmapIndexDynamic = cursor.ReadUInt16();
        }
        var tiling = version.Major >= 3 ? ReadVector4(cursor) : default;
        var dynamicTiling = version.Major >= 5 ? ReadVector4(cursor) : default;
        float? viewDistance = null, shaderLodDistance = null;
        if (hints?.GetBool(RendererLayoutHints.HasDistanceRatios) == true)
        {
            viewDistance = cursor.ReadSingle();
            shaderLodDistance = cursor.ReadSingle();
        }
        else if (hints?.GetBool(RendererLayoutHints.HasSingleViewDistanceRatio) == true)
        {
            viewDistance = cursor.ReadSingle();
        }
        var pptrSize = fileVersion >= 14 ? 12 : 8;
        var hasMaterialLayers = hints?.GetBool(RendererLayoutHints.HasMaterialLayers) == true;
        var hasHighestMip = hints?.GetBool(RendererLayoutHints.HasUseHighestMip) == true;
        var hasNoProbeAnchor = hints?.GetBool(RendererLayoutHints.HasNoProbeAnchorFields) == true;
        var hasSortingRenderFlag = hints?.GetBool(RendererLayoutHints.HasSortingRenderFlag) == true;
        var hasStreamingMipmapBias = hints?.GetBool(RendererLayoutHints.HasStreamingMipmapBias) == true;
        var hasHizCulling = hints?.GetBool(RendererLayoutHints.HasHizCullingFields) == true;
        var hasCullingDistance = hints?.GetBool(RendererLayoutHints.HasCullingDistance) == true;
        var hasPerRendererLighting = hints?.GetBool(RendererLayoutHints.HasPerRendererLightingFields) == true;
        var probeBytes = hasNoProbeAnchor ? 0 :
            version.AtLeast(5, 4) ? pptrSize * 2L : version.AtLeast(3, 5)
            ? 4 + (version.Major >= 5 ? 4 : 0) + pptrSize : 0;
        var sortingBytes = version.AtLeast(4, 3) ? 8L +
            (version.AtLeast(6000, 3) ? 4 : 0) + (hasHighestMip ? 4 : 0) +
            (hasSortingRenderFlag ? 4 : 0) + (hasStreamingMipmapBias ? 4 : 0) : 0;
        // Hi-Z/lighting extensions follow the sorting fields and must be part of the reserve that
        // follows the material array, otherwise the count check under-reserves and later reads run
        // past the object window.
        var extensionBytes = version.AtLeast(4, 3) && hasHizCulling
            ? 4 + (hasCullingDistance ? 4 : 0)   // three bytes + alignment, then optional distance
            : 0;
        if (version.AtLeast(4, 3) && hasPerRendererLighting)
            extensionBytes += 2 + 2 + 12 + pptrSize + 4 + 4;
        // trailingBytes is the caller's own unknown tail and is reserved once, not folded into the
        // known fields as well.
        var afterBatchBytes = (hasMaterialLayers ? 4 : 0) + probeBytes + sortingBytes + extensionBytes +
            trailingBytes;
        var batchBytes = version.Major < 3 ? 16 : 4 + pptrSize;
        var count = cursor.ReadCount(pptrSize, trailingBytes: batchBytes + afterBatchBytes);
        var materials = new PPtr[ArrayCapacity.Length(count)];
        for (var i = 0; i < count; i++) materials[i] = PPtr.Read(ref cursor, fileVersion);
        ushort first = 0, subMeshCount = 0;
        uint[] subsets = [];
        PPtr batchRoot = default;
        if (version.Major < 3) tiling = ReadVector4(cursor);
        else
        {
            if (version.AtLeast(5, 5)) { first = cursor.ReadUInt16(); subMeshCount = cursor.ReadUInt16(); }
            else
            {
                var subsetCount = cursor.ReadCount(4, trailingBytes: pptrSize + afterBatchBytes);
                subsets = new uint[ArrayCapacity.Length(subsetCount)];
                for (var i = 0; i < subsets.Length; i++) subsets[i] = cursor.ReadUInt32();
            }
            batchRoot = PPtr.Read(ref cursor, fileVersion);
        }
        int? materialLayers = hasMaterialLayers ? cursor.ReadInt32() : null;
        PPtr probeAnchor = default, probeOverride = default;
        if (!hasNoProbeAnchor && version.AtLeast(5, 4))
        {
            probeAnchor = PPtr.Read(ref cursor, fileVersion);
            probeOverride = PPtr.Read(ref cursor, fileVersion);
        }
        else if (!hasNoProbeAnchor && version.AtLeast(3, 5))
        {
            cursor.Skip(1); cursor.Align(4);
            if (version.Major >= 5) cursor.Skip(4);
            probeAnchor = PPtr.Read(ref cursor, fileVersion);
        }

        if (hints?.GetBool(RendererLayoutHints.HasShadowProxyMesh) == true)
            PPtr.Read(ref cursor, fileVersion); // m_ShadowProxyMesh

        bool? highestMip = null;
        uint? sortingRenderFlag = null;
        float? streamingMipmapBias = null;
        (bool NeedHizCulling, bool HighShadingRate, bool RayTracingLayerMask)? hizFields = null;
        float? cullingDistance = null;
        if (version.AtLeast(4, 3))
        {
            cursor.Skip(version.Major == 4 && version.Minor == 3 ? 2 : 4);
            cursor.Skip(4); cursor.Align(4);
            if (version.AtLeast(6000, 3)) cursor.Skip(4);
            if (hasHighestMip) { highestMip = cursor.ReadBoolean(); cursor.Align(4); }
            if (hasSortingRenderFlag) sortingRenderFlag = cursor.ReadUInt32();
            if (hasStreamingMipmapBias) streamingMipmapBias = cursor.ReadSingle();
            if (hints?.GetBool(RendererLayoutHints.HasHizCullingFields) == true)
            {
                hizFields = (cursor.ReadBoolean(), cursor.ReadBoolean(), cursor.ReadBoolean());
                cursor.Align(4);
                if (hints.GetBool(RendererLayoutHints.HasCullingDistance))
                    cullingDistance = cursor.ReadSingle();
            }
            if (hints?.GetBool(RendererLayoutHints.HasPerRendererLightingFields) == true)
            {
                cursor.Skip(2); // enable character outline / per-renderer lighting
                cursor.Align(4);
                cursor.Skip(12); // per-renderer lighting offset
                PPtr.Read(ref cursor, fileVersion); // per-renderer lighting anchor
                cursor.Skip(4); // light mode mask
                cursor.Skip(4); // renderer sorting fudge
                cursor.Align(4);
            }
        }
        if (hints?.GetBool(RendererLayoutHints.HasBrgRendererAndCharacterFlags) == true)
            cursor.Skip(2); // m_IsBRGRenderer / m_IsCharacter
        return new(gameObject, enabled, materials, first, subMeshCount, batchRoot, subsets)
        {
            AdditionalControlFields = additionalControls, ControlHeader = controlHeader,
            MeshShowQuality = meshShowQuality, LightmapIndex = lightmapIndex,
            LightmapIndexDynamic = lightmapIndexDynamic, LightmapTilingOffset = tiling,
            LightmapTilingOffsetDynamic = dynamicTiling, ViewDistanceRatio = viewDistance,
            ShaderLodDistanceRatio = shaderLodDistance, MaterialLayers = materialLayers,
            ProbeAnchor = probeAnchor, LightProbeVolumeOverride = probeOverride, UseHighestMip = highestMip,
            SortingRenderFlag = sortingRenderFlag, StreamingMipmapBias = streamingMipmapBias,
            HizCullingFields = hizFields, CullingDistance = cullingDistance,
        };
    }

    private static bool Bh3HasNewHeader(SourceCursor cursor)
    {
        // AnimeStudio's CheckHeader(0x12): true when the first -1 short lands exactly at the
        // 18-byte probe boundary, which distinguishes the newer BH3 control header.
        var start = cursor.Position;
        var limit = checked(start + 0x12);
        short value = 0;
        while (value != -1 && cursor.Position <= limit && cursor.Length - cursor.Position >= 2)
        {
            value = cursor.ReadInt16();
        }

        var result = cursor.Position - start == 0x12;
        cursor.Position = start;
        return result;
    }

    private static RendererAdditionalControlFields ReadAdditionalControlFields(SourceCursor cursor, AssetHints hints)
    {        var decals = cursor.ReadByte();
        var shadowCulling = cursor.ReadByte();
        var gpuQuery = cursor.ReadByte();
        var halfResolution = cursor.ReadByte();
        byte? perMaterial = hints.GetBool(RendererLayoutHints.HasAllowPerMaterialProp) ? cursor.ReadByte() : null;
        var rain = cursor.ReadByte();
        var dynamicAo = cursor.ReadByte();
        var highQualityAo = cursor.ReadByte();
        var cloud = cursor.ReadByte();
        var interior = cursor.ReadByte();
        var dynamic = cursor.ReadByte();
        var tessellation = cursor.ReadByte();
        byte? terrainTess = hints.GetBool(RendererLayoutHints.HasTerrainTessInfo) ? cursor.ReadByte() : null;
        byte? vertexLight = hints.GetBool(RendererLayoutHints.HasVertexLightInForward) ? cursor.ReadByte() : null;
        byte? combine = hints.GetBool(RendererLayoutHints.HasCombineSubMeshInGeoPass) ? cursor.ReadByte() : null;
        return new(decals, shadowCulling, gpuQuery, halfResolution, perMaterial, rain, dynamicAo,
            highQualityAo, cloud, interior, dynamic, tessellation, terrainTess, vertexLight, combine);
    }

    private static Vector4 ReadVector4(SourceCursor cursor)
        => new(cursor.ReadSingle(), cursor.ReadSingle(), cursor.ReadSingle(), cursor.ReadSingle());
}
