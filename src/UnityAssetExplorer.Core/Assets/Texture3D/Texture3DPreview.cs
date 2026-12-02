using System.Globalization;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Preview;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Texture3D;

/// <summary>
/// Volume preview. Only mip 0 of the selected depth slice is displayed; the host moves
/// <see cref="IPreviewVolumeSource.Slice"/> to switch depth instead of building one wide filmstrip.
/// </summary>
public sealed class Texture3DPreview : IAssetPreviewProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.Texture3D;

    public AssetPreview Create(AssetPreviewContext context, AssetEntry entry)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        var texture = Texture3DView.Read(entry);
        // Validate the volume here so an unrepresentable slice becomes a preview failure instead
        // of an exception on the UI thread when the viewer asks for its size.
        var source = new Texture3DSliceSource(texture);
        if (source.Width <= 0 || source.Height <= 0 || source.Depth <= 0)
        {
            throw new EmptyAssetException(
                $"Texture3D '{texture.Info.Name}' has no pixels ({source.Width}x{source.Height}x{source.Depth}).");
        }

        return AssetPreview.Image(source, BuildInfo(texture));
    }

    /// <summary>Asset metadata shown in the preview overlay; not UI chrome, so Core keeps it English.</summary>
    public static string BuildInfo(Texture3DView texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        var info = texture.Info;
        var text = string.Create(CultureInfo.InvariantCulture,
            $"Width: {info.Width}\nHeight: {info.Height}\nDepth: {info.Depth}\nFormat: {info.FormatName}\nFilter Mode: ");
        text += info.FilterMode switch
        {
            0 => "Point",
            1 => "Bilinear",
            2 => "Trilinear",
            _ => info.FilterMode.ToString(CultureInfo.InvariantCulture),
        };
        text += string.Create(CultureInfo.InvariantCulture,
            $"\nAnisotropic level: {info.AnisotropicLevel}\nMip map bias: {info.MipMapBias:R}\nWrap U/V/W: ");
        text += $"{WrapName(info.WrapU)} / {WrapName(info.WrapV)} / {WrapName(info.WrapW)}";
        text += string.Create(CultureInfo.InvariantCulture,
            $"\nMip Count: {texture.EffectiveMipCount}\nPreview: one depth slice of mip 0");
        return text;
    }

    private static string WrapName(int mode) => mode switch
    {
        0 => "Repeat",
        1 => "Clamp",
        2 => "Mirror",
        3 => "Mirror Once",
        _ => mode.ToString(CultureInfo.InvariantCulture),
    };
}
