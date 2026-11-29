namespace UnityAssetExplorer.Core.Formats.Container.Bundle;

/// <summary>
/// How one UnityFS archive signals UnityCN. Newer Unity versions use
/// <see cref="BundleArchiveFlags.UnityCnEncryption"/> (0x400); builds up to 2022.3.1 overload
/// <see cref="BundleArchiveFlags.BlockInfoNeedPaddingAtStart"/> (0x200) as the encryption flag,
/// so that bit must not be applied as data padding for those builds.
/// </summary>
/// <param name="HasRecord">The header carries the 0x46-byte UnityCN record after the flags.</param>
/// <param name="LegacyEncryptionFlag">0x200 means encryption instead of blocks-info padding.</param>
/// <param name="TryRecord">
/// The revision/flag combination is ambiguous (notably a stripped 0.0.0 revision with 0x200):
/// attempt the record signature and fall back to treating 0x200 as padding when it is absent.
/// </param>
public readonly record struct UnityCnArchiveState(bool HasRecord, bool LegacyEncryptionFlag,
    bool TryRecord = false);
