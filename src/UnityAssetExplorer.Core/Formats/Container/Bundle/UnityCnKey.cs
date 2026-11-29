namespace UnityAssetExplorer.Core.Formats.Container.Bundle;

/// <summary>
/// Key material for one UnityCN archive. The generic cipher lives in <see cref="UnityCnCipher"/>;
/// the key and the accepted signature strings are supplied by the selected game plugin.
/// </summary>
/// <param name="Key">Raw 16-byte AES key from the game.</param>
/// <param name="Signatures">Decoded signature strings the title accepts.</param>
public sealed record UnityCnKey(ReadOnlyMemory<byte> Key, IReadOnlyList<string> Signatures);
