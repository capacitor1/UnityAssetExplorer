using System.Buffers;
using System.Text;

namespace UnityAssetExplorer.Core.Assets.Texture2D;

/// <summary>
/// Minimal Radiance RGBE writer for preserved HDR textures. It writes the standard
/// <c>32-bit_rle_rgbe</c> scanline format; values outside the RGBE range are clamped.
/// </summary>
public static class HdrWriter
{
    public static void Write(string path, ReadOnlySpan<float> rgba, int width, int height)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (rgba.Length < checked((long)width * height * 4))
        {
            throw new ArgumentException("HDR RGBA buffer is too small.", nameof(rgba));
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write(Encoding.ASCII.GetBytes(
            $"#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y {height} +X {width}\n"));

        var r = ArrayPool<byte>.Shared.Rent(width);
        var g = ArrayPool<byte>.Shared.Rent(width);
        var b = ArrayPool<byte>.Shared.Rent(width);
        var e = ArrayPool<byte>.Shared.Rent(width);
        try
        {
            var useRle = width is >= 8 and <= 32767;
            for (var y = 0; y < height; y++)
            {
                var row = y * width * 4;
                for (var x = 0; x < width; x++)
                {
                    var index = row + x * 4;
                    Encode(rgba[index], rgba[index + 1], rgba[index + 2],
                        out r[x], out g[x], out b[x], out e[x]);
                }

                if (!useRle)
                {
                    for (var x = 0; x < width; x++)
                    {
                        writer.Write(r[x]); writer.Write(g[x]); writer.Write(b[x]); writer.Write(e[x]);
                    }

                    continue;
                }

                writer.Write((byte)2); writer.Write((byte)2);
                writer.Write((byte)(width >> 8)); writer.Write((byte)(width & 0xFF));
                WriteChannel(writer, r.AsSpan(0, width));
                WriteChannel(writer, g.AsSpan(0, width));
                WriteChannel(writer, b.AsSpan(0, width));
                WriteChannel(writer, e.AsSpan(0, width));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(r);
            ArrayPool<byte>.Shared.Return(g);
            ArrayPool<byte>.Shared.Return(b);
            ArrayPool<byte>.Shared.Return(e);
        }
    }

    private static void Encode(float red, float green, float blue,
        out byte r, out byte g, out byte b, out byte e)
    {
        if (!float.IsFinite(red) || !float.IsFinite(green) || !float.IsFinite(blue))
        {
            red = green = blue = 0;
        }

        red = MathF.Max(0, red); green = MathF.Max(0, green); blue = MathF.Max(0, blue);
        var maximum = MathF.Max(red, MathF.Max(green, blue));
        if (maximum <= 1e-32f)
        {
            r = g = b = e = 0;
            return;
        }

        var exponent = (int)MathF.Floor(MathF.Log2(maximum)) + 1;
        exponent = Math.Clamp(exponent, -127, 127);
        var scale = MathF.Pow(2f, -exponent) * 256f;
        r = (byte)Math.Clamp(red * scale, 0f, 255f);
        g = (byte)Math.Clamp(green * scale, 0f, 255f);
        b = (byte)Math.Clamp(blue * scale, 0f, 255f);
        e = (byte)(exponent + 128);
    }

    private static void WriteChannel(BinaryWriter writer, ReadOnlySpan<byte> data)
    {
        var index = 0;
        while (index < data.Length)
        {
            var run = 1;
            while (index + run < data.Length && data[index + run] == data[index] && run < 127)
            {
                run++;
            }

            if (run >= 4)
            {
                writer.Write((byte)(128 + run));
                writer.Write(data[index]);
                index += run;
                continue;
            }

            var start = index;
            index += run;
            while (index < data.Length)
            {
                var next = 1;
                while (index + next < data.Length && data[index + next] == data[index] && next < 127)
                {
                    next++;
                }

                if (next >= 4 || index - start + next > 128)
                {
                    break;
                }

                index += next;
            }

            var count = index - start;
            writer.Write((byte)count);
            writer.Write(data.Slice(start, count));
        }
    }
}
