// Field order: AnimeStudio/Classes/Animator.cs (MIT). See THIRD-PARTY-NOTICES.md.
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Animation.Animator;

/// <summary>Explicit field-presence facts; selecting a layout does not change the Unity version.</summary>
public static class AnimatorLayoutHints
{
    /// <summary>The 12-byte GI extension is definitely present for this type hash.</summary>
    public const string HasFbikAvatar = "animator.hasFBIKAvatar";

    /// <summary>
    /// The plugin may append the same 12-byte GI extension without exposing a type-hash fact.
    /// The reader accepts it only when the object is exactly 12 bytes longer than the stock
    /// layout, so stock Unity Animators continue to require the exact native layout.
    /// </summary>
    public const string OptionalFbikAvatarBySize = "animator.optionalFBIKAvatarBySize";

    /// <summary>An explicitly selected plugin appends an opaque tail after the last parsed field.</summary>
    public const string HasOpaqueTail = "animator.hasOpaqueTail";

    /// <summary>An Int32 motion-skeleton mode follows <c>m_UpdateMode</c> on the stock layout.</summary>
    public const string HasMotionSkeletonMode = "animator.hasMotionSkeletonMode";

    /// <summary>Three optional pointers (state override, LOD bone mask, morph avatar) follow the controller.</summary>
    public const string HasAuxiliaryPointers = "animator.hasAuxiliaryPointers";

    /// <summary>LOD activity fields are interleaved with the apply-root-motion and stabilization flags.</summary>
    public const string HasLodActivityFields = "animator.hasLodActivityFields";
}

/// <summary>
/// An <c>Animator</c> component. The controller pointer is the bridge to the clip list; the avatar
/// is kept for humanoid/TOS diagnostics but is not required for generic transform animation.
/// </summary>
public sealed class AnimatorView
{
    private AnimatorView(
        PPtr gameObject,
        PPtr avatar,
        PPtr controller,
        PPtr? fbikAvatar,
        bool hasTransformHierarchy,
        bool applyRootMotion,
        long serializedBytesConsumed,
        IRandomAccessSource? opaqueTail = null)
    {
        GameObject = gameObject;
        Avatar = avatar;
        Controller = controller;
        FbikAvatar = fbikAvatar;
        HasTransformHierarchy = hasTransformHierarchy;
        ApplyRootMotion = applyRootMotion;
        SerializedBytesConsumed = serializedBytesConsumed;
        OpaqueTail = opaqueTail;
    }

    public PPtr GameObject { get; }

    public PPtr Avatar { get; }

    public PPtr Controller { get; }

    /// <summary>The optional serialized FBIKAvatar placeholder; no avatar recovery is implied.</summary>
    public PPtr? FbikAvatar { get; }

    public bool HasTransformHierarchy { get; }

    public bool ApplyRootMotion { get; }

    public long SerializedBytesConsumed { get; }

    /// <summary>Declared plugin tail bytes after the last parsed Animator field; opaque by contract.</summary>
    public IRandomAccessSource? OpaqueTail { get; }

    /// <summary>Optional state-override pointer from the extended prefix.</summary>
    public PPtr? StateOverride { get; init; }
    /// <summary>Optional LOD bone-mask pointer from the extended prefix.</summary>
    public PPtr? LodBoneMask { get; init; }
    /// <summary>Optional morph-avatar pointer from the extended prefix.</summary>
    public PPtr? MorphAvatar { get; init; }
    /// <summary>The serialized LOD enable flag, only when <see cref="AnimatorLayoutHints.HasLodActivityFields"/> is selected.</summary>
    public bool EnableLod { get; init; }
    /// <summary>The serialized current LOD level, only when the LOD activity fields are present.</summary>
    public uint CurrentLodLevel { get; init; }
    /// <summary>The serialized ability level, only when the LOD activity fields are present.</summary>
    public int AbilityLevel { get; init; }
    /// <summary>An Int32 motion-skeleton mode immediately after <c>m_UpdateMode</c>, when present.</summary>
    public int MotionSkeletonMode { get; init; }

    /// <summary>Plugin-owned private fields; Core consumers never inspect this bag.</summary>
    public AssetExtensionBag Extensions { get; } = new();

    public static AnimatorView Read(AssetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return AssetReadDispatcher.Read(entry, () => ReadStandard(entry, cancellationToken), cancellationToken);
    }

    /// <summary>Standard layout only; plugins call this with their own explicit layout facts.</summary>
    public static AnimatorView ReadStandard(AssetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return ReadStandard(entry, entry.Hints, cancellationToken);
    }

    /// <summary>Reads the Animator body with caller-supplied layout facts.</summary>
    public static AnimatorView ReadStandard(AssetEntry entry, AssetHints hints,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.ClassId != (int)ClassId.Animator)
        {
            throw new InvalidDataException($"Object {entry.PathId} is not an Animator.");
        }

        var order = entry.File.Index.Header.Endianess != 0 ? ByteOrder.BigEndian : ByteOrder.LittleEndian;
        return ReadObject(
            entry.Open(),
            UnityVersion.Parse(entry.File.UnityVersion),
            entry.File.Index.Header.Version,
            order,
            entry.File.TargetPlatform,
            hints,
            cancellationToken);
    }

    internal static AnimatorView ReadObject(
        IRandomAccessSource source,
        UnityVersion version,
        uint fileVersion,
        ByteOrder order,
        int targetPlatform = 19,
        AssetHints? hints = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        var auxiliaryPointers = hints?.GetBool(AnimatorLayoutHints.HasAuxiliaryPointers) == true;
        var lodActivity = hints?.GetBool(AnimatorLayoutHints.HasLodActivityFields) == true;
        var motionSkeletonMode = hints?.GetBool(AnimatorLayoutHints.HasMotionSkeletonMode) == true;
        if (hints?.GetBool(AnimatorLayoutHints.HasOpaqueTail) == true)
        {
            var extended = ReadLayout(source, version, fileVersion, order, targetPlatform, false,
                cancellationToken, out var consumed, allowOpaqueTail: true,
                auxiliaryPointers: auxiliaryPointers, lodActivity: lodActivity,
                motionSkeletonMode: motionSkeletonMode);
            EnsureConsumed(consumed, source.Length);
            return extended;
        }

        var hasFbik = hints?.GetBool(AnimatorLayoutHints.HasFbikAvatar) == true;
        if (hasFbik)
        {
            var required = ReadLayout(source, version, fileVersion, order, targetPlatform, true,
                cancellationToken, out var consumed, motionSkeletonMode: motionSkeletonMode);
            EnsureConsumed(consumed, source.Length);
            return required;
        }

        if (hints?.GetBool(AnimatorLayoutHints.OptionalFbikAvatarBySize) == true)
        {
            // Prefer the stock Unity layout. The GI extension is accepted only when the stock
            // layout leaves exactly the 12-byte extension; this keeps other engines/versions strict.
            try
            {
                var stock = ReadLayout(source, version, fileVersion, order, targetPlatform, false,
                    cancellationToken, out var stockConsumed, motionSkeletonMode: motionSkeletonMode);
                if (stockConsumed == source.Length) return stock;
            }
            catch (InvalidDataException)
            {
                // Fall through to the extended layout; its own failure carries the exact range.
            }

            var extended = ReadLayout(source, version, fileVersion, order, targetPlatform, true,
                cancellationToken, out var extendedConsumed, motionSkeletonMode: motionSkeletonMode);
            EnsureConsumed(extendedConsumed, source.Length);
            return extended;
        }

        var plain = ReadLayout(source, version, fileVersion, order, targetPlatform, false,
            cancellationToken, out var plainConsumed, auxiliaryPointers: auxiliaryPointers,
            lodActivity: lodActivity, motionSkeletonMode: motionSkeletonMode);
        EnsureConsumed(plainConsumed, source.Length);
        return plain;
    }

    private static AnimatorView ReadLayout(
        IRandomAccessSource source,
        UnityVersion version,
        uint fileVersion,
        ByteOrder order,
        int targetPlatform,
        bool withFbik,
        CancellationToken cancellationToken,
        out long consumed,
        bool allowOpaqueTail = false,
        bool auxiliaryPointers = false,
        bool lodActivity = false,
        bool motionSkeletonMode = false)
    {
        var cursor = new SourceCursor(source, 0, source.Length, order,
            bufferSize: (int)Math.Min(source.Length, 4096), cancellationToken: cancellationToken);
        SerializedObjectHeader.SkipEditorExtension(cursor, fileVersion, targetPlatform);

        var gameObject = PPtr.Read(ref cursor, fileVersion);
        cursor.Skip(1); // m_Enabled (Behaviour)
        cursor.Align(4);
        var avatar = PPtr.Read(ref cursor, fileVersion);
        var controller = PPtr.Read(ref cursor, fileVersion);
        // This is a middle field, immediately after the controller, not an object footer.
        PPtr? fbikAvatar = withFbik ? PPtr.Read(ref cursor, fileVersion) : null;
        PPtr? stateOverride = null, lodBoneMask = null, morphAvatar = null;
        if (auxiliaryPointers)
        {
            stateOverride = PPtr.Read(ref cursor, fileVersion);
            lodBoneMask = PPtr.Read(ref cursor, fileVersion);
            morphAvatar = PPtr.Read(ref cursor, fileVersion);
        }

        cursor.Skip(4); // m_CullingMode
        if (version.AtLeast(4, 5))
        {
            cursor.Skip(4); // m_UpdateMode
        }
        var motionMode = 0;
        if (motionSkeletonMode)
        {
            motionMode = cursor.ReadInt32(); // m_MotionSkeletonMode
        }

        var applyRootMotion = cursor.ReadBoolean();
        if (version.Major == 4 && version.Minor >= 5)
        {
            cursor.Align(4);
        }

        var enableLod = false;
        uint currentLodLevel = 0;
        var abilityLevel = 0;
        if (version.Major >= 5)
        {
            if (lodActivity)
            {
                enableLod = cursor.ReadBoolean(); // m_EnableLOD
            }

            cursor.Skip(1); // m_LinearVelocityBlending
            if (version.AtLeast(2021, 2))
            {
                cursor.Skip(1); // m_StabilizeFeet
            }

            if (version.AtLeast(2023, 1) && !lodActivity)
            {
                cursor.Skip(1); // m_AnimatePhysics
            }

            if (lodActivity)
            {
                currentLodLevel = cursor.ReadUInt32(); // m_CurrentLODLevel
                abilityLevel = cursor.ReadInt32(); // m_abilityLevel
            }
            else
            {
                cursor.Align(4);
            }
        }

        if (!version.AtLeast(4, 5))
        {
            cursor.Skip(1); // m_AnimatePhysics
        }

        var hasTransformHierarchy = true;
        if (version.AtLeast(4, 3))
        {
            hasTransformHierarchy = cursor.ReadBoolean();
        }

        if (version.AtLeast(4, 5))
        {
            cursor.Skip(1); // m_AllowConstantClipSamplingOptimization
        }

        if (version.Major >= 5 && version.Major < 2018)
        {
            cursor.Align(4);
        }

        if (version.Major >= 2018)
        {
            cursor.Skip(1); // m_KeepAnimatorControllerStateOnDisable
            cursor.Align(4);
        }

        consumed = cursor.Position;
        IRandomAccessSource? tail = null;
        if (allowOpaqueTail && source.Length > consumed)
        {
            tail = source.Slice(consumed, source.Length - consumed, source.Name + "[animator-tail]");
            consumed = source.Length;
        }

        return new AnimatorView(gameObject, avatar, controller, fbikAvatar, hasTransformHierarchy,
            applyRootMotion, consumed, tail)
        {
            StateOverride = stateOverride,
            LodBoneMask = lodBoneMask,
            MorphAvatar = morphAvatar,
            EnableLod = enableLod,
            CurrentLodLevel = currentLodLevel,
            AbilityLevel = abilityLevel,
            MotionSkeletonMode = motionMode,
        };
    }

    private static void EnsureConsumed(long consumed, long length)
    {
        if (consumed != length)
        {
            throw new InvalidDataException(
                $"Animator layout consumed {consumed} of {length} bytes; " +
                "the object does not match the known Animator layout.");
        }
    }
}
