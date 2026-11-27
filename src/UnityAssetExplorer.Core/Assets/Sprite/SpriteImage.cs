using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Diagnostics;

namespace UnityAssetExplorer.Core.Assets.Sprite;

/// <summary>An unpacked, masked image in top-down RGBA32.</summary>
public readonly record struct SpriteImage(byte[] Pixels, int Width, int Height);

/// <summary>Crop -> unpack rotation/flip -> Tight mask, all in top-down RGBA without native image libraries.</summary>
public static class SpriteImageCutter
{
    public static SpriteImage Cut(ReadOnlySpan<byte> texture, int textureWidth, int textureHeight,
        SpriteInfo info, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(info);
        cancellationToken.ThrowIfCancellationRequested();
        if (textureWidth <= 0 || textureHeight <= 0 || texture.Length < checked((long)textureWidth * textureHeight * 4))
            throw new InvalidDataException($"Sprite '{info.Name}' source texture dimensions/data are invalid.");
        if (!float.IsFinite(info.DownscaleMultiplier) || info.DownscaleMultiplier <= 0 ||
            !float.IsFinite(info.TextureRectX) || !float.IsFinite(info.TextureRectY) ||
            !float.IsFinite(info.TextureRectWidth) || !float.IsFinite(info.TextureRectHeight) ||
            info.TextureRectWidth <= 0 || info.TextureRectHeight <= 0)
            throw new InvalidDataException($"Sprite '{info.Name}' rect/downscale is negative, empty, or nonfinite.");
        if (info.Packed && info.PackingRotation is < SpritePackingRotation.None or > SpritePackingRotation.Rotate90)
            throw new InvalidDataException($"Sprite '{info.Name}' has unknown packing rotation {info.PackingRotation}.");

        var source = texture;
        var sourceWidth = textureWidth; var sourceHeight = textureHeight;
        if (info.DownscaleMultiplier != 1)
        {
            sourceWidth = ScaledDimension(textureWidth, info.DownscaleMultiplier);
            sourceHeight = ScaledDimension(textureHeight, info.DownscaleMultiplier);
            source = ResizeNearest(texture, textureWidth, textureHeight, sourceWidth, sourceHeight, cancellationToken);
        }
        var left = (int)Math.Clamp(Math.Floor(info.TextureRectX), 0, sourceWidth);
        var bottom = (int)Math.Clamp(Math.Floor(info.TextureRectY), 0, sourceHeight);
        var right = (int)Math.Clamp(Math.Ceiling((double)info.TextureRectX + info.TextureRectWidth), 0, sourceWidth);
        var top = (int)Math.Clamp(Math.Ceiling((double)info.TextureRectY + info.TextureRectHeight), 0, sourceHeight);
        if (right <= left || top <= bottom) throw new InvalidDataException($"Sprite '{info.Name}' rect is empty inside its texture.");
        var width = right - left; var height = top - bottom;
        var pixels = new byte[ArrayCapacity.Length((long)width * height * 4)];
        for (var row = 0; row < height; row++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            source.Slice(((sourceHeight - top + row) * sourceWidth + left) * 4, width * 4)
                .CopyTo(pixels.AsSpan(row * width * 4, width * 4));
        }
        var image = Unpack(pixels, width, height, info.Packed ? info.PackingRotation : SpritePackingRotation.None, cancellationToken);
        if (info.PackingMode == SpritePackingMode.Tight)
        {
            // The restored crop's bottom-left origin within the original unpacked rect. This
            // also keeps fractional/clipped packed rects aligned with local polygon coordinates.
            double ox = left - (double)info.TextureRectX, oy = bottom - (double)info.TextureRectY;
            var rx = info.TextureRectWidth - (right - (double)info.TextureRectX);
            var ry = info.TextureRectHeight - (top - (double)info.TextureRectY);
            if (info.Packed) (ox, oy) = info.PackingRotation switch
            {
                SpritePackingRotation.FlipHorizontal => (rx, oy),
                SpritePackingRotation.FlipVertical => (ox, ry),
                SpritePackingRotation.Rotate180 => (rx, ry),
                SpritePackingRotation.Rotate90 => (oy, rx),
                _ => (ox, oy),
            };
            SpriteTightMask.Apply(image, info, ox, oy, cancellationToken);
        }
        return image;
    }

    private static int ScaledDimension(int dimension, float multiplier)
    {
        var value = Math.Truncate(dimension / (double)multiplier);
        if (value < 1) throw new InvalidDataException("Sprite downscale produces an empty texture.");
        if (value > Array.MaxLength) throw new SystemCapacityException("Scaled Sprite texture dimension exceeds CLR array capacity.");
        return ArrayCapacity.Length((long)value);
    }

    private static SpriteImage Unpack(byte[] source, int width, int height, SpritePackingRotation rotation, CancellationToken ct)
    {
        if (rotation == SpritePackingRotation.None) return new(source, width, height);
        var outputWidth = rotation == SpritePackingRotation.Rotate90 ? height : width;
        var outputHeight = rotation == SpritePackingRotation.Rotate90 ? width : height;
        var output = new byte[source.Length];
        // Copy whole rows/columns of RGBA pixels instead of one 4-byte span per pixel; the
        // per-pixel form costs a span slice and copy for every one of millions of pixels.
        var rowBytes = width * 4;
        if (rotation is SpritePackingRotation.FlipHorizontal or SpritePackingRotation.Rotate180
            or SpritePackingRotation.FlipVertical)
        {
            for (var y = 0; y < height; y++)
            {
                ct.ThrowIfCancellationRequested();
                var destinationRow = rotation is SpritePackingRotation.FlipVertical or SpritePackingRotation.Rotate180
                    ? height - 1 - y : y;
                var sourceRow = source.AsSpan(y * rowBytes, rowBytes);
                var destination = output.AsSpan(destinationRow * rowBytes, rowBytes);
                if (rotation == SpritePackingRotation.FlipVertical)
                {
                    sourceRow.CopyTo(destination);
                    continue;
                }

                for (var x = 0; x < width; x++)
                    sourceRow.Slice(x * 4, 4).CopyTo(destination.Slice((width - 1 - x) * 4, 4));
            }

            return new(output, outputWidth, outputHeight);
        }

        // Rotate90 maps (x, y) to (height - 1 - y, x) in a width/height swapped image.
        if (rotation != SpritePackingRotation.Rotate90)
            throw new InvalidDataException("Unknown Sprite rotation.");
        for (var y = 0; y < height; y++)
        {
            ct.ThrowIfCancellationRequested();
            for (var x = 0; x < width; x++)
                source.AsSpan((y * width + x) * 4, 4)
                    .CopyTo(output.AsSpan(((x * outputWidth) + (height - 1 - y)) * 4, 4));
        }

        return new(output, outputWidth, outputHeight);
    }

    private static byte[] ResizeNearest(ReadOnlySpan<byte> source, int sourceWidth, int sourceHeight,
        int width, int height, CancellationToken ct)
    {
        var output = new byte[ArrayCapacity.Length((long)width * height * 4)];
        for (var y = 0; y < height; y++)
        {
            ct.ThrowIfCancellationRequested();
            var sy = (int)((long)y * sourceHeight / height);
            for (var x = 0; x < width; x++)
            {
                var sx = (int)((long)x * sourceWidth / width);
                source.Slice((sy * sourceWidth + sx) * 4, 4).CopyTo(output.AsSpan((y * width + x) * 4, 4));
            }
        }
        return output;
    }
}
