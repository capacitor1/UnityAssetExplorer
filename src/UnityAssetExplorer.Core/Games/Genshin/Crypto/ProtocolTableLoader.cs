using System.Text.Json;
using UnityAssetExplorer.Core.Diagnostics;

namespace UnityAssetExplorer.Core.Games.Genshin.Crypto;

/// <summary>
/// Loads a plugin's embedded protocol table. A damaged install must fail with an actionable
/// message once, instead of surfacing a raw JsonException/FormatException at first asset access.
/// </summary>
internal static class ProtocolTableLoader
{
    internal static JsonDocument Open(Type owner, string resourceName)
    {
        using var stream = owner.Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"{resourceName} is missing from the embedded protocol data.");
        try
        {
            return JsonDocument.Parse(stream);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or IOException)
        {
            throw new InvalidOperationException($"Embedded protocol data '{resourceName}' is damaged.", ex);
        }
    }

    internal static byte[] ReadHex(JsonElement root, string name, int expected)
    {
        byte[] bytes;
        try
        {
            bytes = Convert.FromHexString(root.GetProperty(name).GetString()!);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or ArgumentNullException)
        {
            throw new InvalidOperationException($"Protocol table '{name}' is missing or not hexadecimal.", ex);
        }

        if (bytes.Length != expected)
            throw new InvalidOperationException(
                $"Protocol table '{name}' has length {bytes.Length}; the protocol requires {expected}.");
        return bytes;
    }

    internal static ulong ReadHexUInt64(JsonElement root, string name)
    {
        try
        {
            return ulong.Parse(root.GetProperty(name).GetString()!,
                System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or ArgumentNullException)
        {
            throw new InvalidOperationException($"Protocol seed '{name}' is missing or not hexadecimal.", ex);
        }
    }
}
