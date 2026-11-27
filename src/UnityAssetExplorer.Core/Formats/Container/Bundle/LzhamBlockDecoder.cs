namespace UnityAssetExplorer.Core.Formats.Container.Bundle;

/// <summary>
/// Placeholder for LZHAM blocks.
/// </summary>
/// <remarks>
/// LZHAM has no maintained managed decoder. AnimeStudio only lists the enum value and never
/// implements it, so there is nothing to borrow; the only available NuGet packages wrap a
/// Windows-native DLL, which would violate the "native only in UnityAssetExplorer.Native,
/// self-contained and verified" rule (D-028). No local sample uses LZHAM either, so a port
/// could not be validated.
/// The dispatch is wired so a future managed port (or an audited native module) can drop in
/// without touching the bundle reader. Until then, fail loudly with a stable diagnostic (D-033).
/// Note that value 4 is also used by some games for a private LZ4 variant; the final mapping
/// must come from a plugin resolver (docs/13 §2.3).
/// </remarks>
public static class LzhamBlockDecoder
{
    public const string UnsupportedMessage =
        "LZHAM block compression is not implemented: no managed codec is available and no sample exists to verify one.";

    public static int Decompress(ReadOnlySpan<byte> source, Span<byte> destination)
        => throw new NotSupportedException(UnsupportedMessage);
}
