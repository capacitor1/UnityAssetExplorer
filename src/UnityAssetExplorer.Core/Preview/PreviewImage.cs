using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Preview;

/// <summary>Top-down source-pixel rectangle and requested display resolution, not image-size quotas.</summary>
public readonly record struct PreviewImageRequest(double X, double Y, double Width, double Height,
    int OutputWidth, int OutputHeight)
{
    public void Validate(int width, int height)
    {
        if (!double.IsFinite(X) || !double.IsFinite(Y) || !double.IsFinite(Width) || !double.IsFinite(Height) ||
            X < 0 || Y < 0 || Width <= 0 || Height <= 0 || X + Width > width || Y + Height > height)
            throw new ArgumentOutOfRangeException(nameof(width), "Preview rectangle lies outside the image.");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(OutputWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(OutputHeight);
    }
}

public sealed record PreviewImagePixels(byte[] Rgba, int Width, int Height, int MipLevel = 0);

/// <summary>Preview reads only the region/resolution needed by the display; exports remain full-resolution.</summary>
public interface IPreviewImageSource
{
    int Width { get; }
    int Height { get; }
    PreviewImagePixels ReadPixels(PreviewImageRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// A volume whose mip-0 depth slices are shown one at a time. The host owns the slice cursor and
/// re-reads the same image source after moving it; the volume is never flattened into one bitmap.
/// </summary>
public interface IPreviewVolumeSource : IPreviewImageSource
{
    int Depth { get; }

    /// <summary>Zero-based depth slice returned by the next <see cref="IPreviewImageSource.ReadPixels"/> call.</summary>
    int Slice { get; set; }
}

/// <summary>A completed Sprite image with windowed display access; the source array is not copied.</summary>
internal sealed class ResidentPreviewImage(byte[] pixels, int width, int height) : IPreviewImageSource
{
    public int Width => width;
    public int Height => height;
    public PreviewImagePixels ReadPixels(PreviewImageRequest request, CancellationToken cancellationToken = default)
    {
        request.Validate(width, height);
        var outputWidth = request.OutputWidth;
        var outputHeight = request.OutputHeight;
        var result = GC.AllocateUninitializedArray<byte>(
            ArrayCapacity.Length(checked((long)outputWidth * outputHeight * 4)));

        // Whole-image/same-size reads are contiguous rows: copy them directly instead of per pixel.
        if (request.Width == outputWidth && request.Height == outputHeight &&
            request.X == Math.Floor(request.X) && request.Y == Math.Floor(request.Y))
        {
            var sourceX = (int)request.X;
            var sourceY = (int)request.Y;
            var rowBytes = checked(outputWidth * 4);
            for (var y = 0; y < outputHeight; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Buffer.BlockCopy(pixels, ((sourceY + y) * width + sourceX) * 4, result, y * rowBytes, rowBytes);
            }
            return new(result, outputWidth, outputHeight);
        }

        // Precompute the source column byte offsets once per request; rows only select their source line.
        var sourceColumns = new int[outputWidth];
        for (var x = 0; x < outputWidth; x++)
        {
            var sx = Math.Min(width - 1, (int)(request.X + (x + 0.5) * request.Width / outputWidth));
            sourceColumns[x] = sx * 4;
        }
        for (var y = 0; y < outputHeight; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sy = Math.Min(height - 1, (int)(request.Y + (y + 0.5) * request.Height / outputHeight));
            var sourceRow = (long)sy * width * 4;
            var targetRow = (long)y * outputWidth * 4;
            for (var x = 0; x < outputWidth; x++)
            {
                var sourceIndex = (int)(sourceRow + sourceColumns[x]);
                var targetIndex = (int)(targetRow + x * 4);
                pixels.AsSpan(sourceIndex, 4).CopyTo(result.AsSpan(targetIndex, 4));
            }
        }
        return new(result, outputWidth, outputHeight);
    }
}
