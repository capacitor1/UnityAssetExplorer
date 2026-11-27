using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Assets.Sprite;

/// <summary>Managed, non-antialiased triangle-union rasterizer; covered pixels retain original RGBA.</summary>
internal static class SpriteTightMask
{
    internal static void Apply(SpriteImage image, SpriteInfo info, double originX, double originY, CancellationToken ct)
    {
        var geometry = info.Geometry;
        if (geometry is null || geometry.Triangles.Length == 0)
            throw new InvalidDataException($"Tight Sprite '{info.Name}' has no triangle geometry; refusing a rectangular substitute.");
        if (geometry.Triangles.Length % 3 != 0 || !float.IsFinite(info.PixelsToUnits) || info.PixelsToUnits <= 0 ||
            !float.IsFinite(info.RectWidth) || !float.IsFinite(info.RectHeight) ||
            !float.IsFinite(info.Pivot.X) || !float.IsFinite(info.Pivot.Y) ||
            !float.IsFinite(info.TextureRectOffset.X) || !float.IsFinite(info.TextureRectOffset.Y))
            throw new InvalidDataException($"Tight Sprite '{info.Name}' has invalid geometry/coordinate metadata.");
        var mask = new byte[ArrayCapacity.Length((long)image.Width * image.Height)];
        var offsetX = (double)info.RectWidth * info.Pivot.X - info.TextureRectOffset.X - originX;
        var offsetY = (double)info.RectHeight * info.Pivot.Y - info.TextureRectOffset.Y - originY;
        var points = new Point[geometry.Positions.Length];
        for (var i = 0; i < points.Length; i++)
        {
            if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
            var position = geometry.Positions[i];
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y))
                throw new InvalidDataException($"Tight Sprite '{info.Name}' has a nonfinite vertex.");
            points[i] = new(position.X * (double)info.PixelsToUnits + offsetX,
                image.Height - (position.Y * (double)info.PixelsToUnits + offsetY));
        }
        for (var i = 0; i < geometry.Triangles.Length; i += 3)
        {
            ct.ThrowIfCancellationRequested();
            var a = geometry.Triangles[i]; var b = geometry.Triangles[i + 1]; var c = geometry.Triangles[i + 2];
            if (a >= points.Length || b >= points.Length || c >= points.Length)
                throw new InvalidDataException($"Tight Sprite '{info.Name}' has an out-of-range triangle index.");
            FillTriangle(mask, image.Width, image.Height, points[a], points[b], points[c], ct);
        }
        for (var i = 0; i < mask.Length; i++)
        {
            if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
            if (mask[i] == 0) image.Pixels.AsSpan(i * 4, 4).Clear();
        }
    }

    private static void FillTriangle(byte[] mask, int width, int height, Point a, Point b, Point c, CancellationToken ct)
    {
        if ((b.X - a.X) * (c.Y - a.Y) == (c.X - a.X) * (b.Y - a.Y)) return;
        var first = (int)Math.Clamp(Math.Ceiling(Math.Min(a.Y, Math.Min(b.Y, c.Y)) - 0.5), 0, height);
        var end = (int)Math.Clamp(Math.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y)) - 0.5), 0, height);
        for (var row = first; row < end; row++)
        {
            ct.ThrowIfCancellationRequested();
            var y = row + 0.5;
            double left = double.PositiveInfinity, right = double.NegativeInfinity;
            Intersect(a, b, y, ref left, ref right);
            Intersect(b, c, y, ref left, ref right);
            Intersect(c, a, y, ref left, ref right);
            if (!(left < right)) continue;
            var x0 = (int)Math.Clamp(Math.Ceiling(left - 0.5), 0, width);
            var x1 = (int)Math.Clamp(Math.Ceiling(right - 0.5), 0, width);
            if (x1 > x0) mask.AsSpan(row * width + x0, x1 - x0).Fill(1);
        }
    }

    private static void Intersect(Point a, Point b, double y, ref double left, ref double right)
    {
        if (a.Y == b.Y || y < Math.Min(a.Y, b.Y) || y >= Math.Max(a.Y, b.Y)) return;
        var x = a.X + (y - a.Y) * (b.X - a.X) / (b.Y - a.Y);
        left = Math.Min(left, x); right = Math.Max(right, x);
    }

    private readonly record struct Point(double X, double Y);
}
