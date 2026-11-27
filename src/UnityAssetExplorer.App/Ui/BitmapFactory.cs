using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace UnityAssetExplorer.App.Ui;

/// <summary>Converts Core's top-down RGBA32 pixels into a GDI+ bitmap for display.</summary>
internal static class BitmapFactory
{
    /// <summary>
    /// The source buffer is swapped from RGBA to BGRA in place; it must belong to the caller and
    /// must not be used again as RGBA after this call.
    /// </summary>
    public static Bitmap FromRgba(byte[] rgba, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(rgba);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        var byteCount = checked(width * height * 4);
        if (rgba.Length < byteCount)
        {
            throw new ArgumentException("RGBA buffer is smaller than width * height * 4.", nameof(rgba));
        }

        for (var i = 0; i < byteCount; i += 4)
        {
            (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);
        }

        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        var success = false;
        try
        {
            var bits = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly,
                PixelFormat.Format32bppArgb);
            try
            {
                var rowBytes = checked(width * 4);
                if (bits.Stride == rowBytes)
                {
                    Marshal.Copy(rgba, 0, bits.Scan0, byteCount);
                }
                else
                {
                    for (var y = 0; y < height; y++)
                    {
                        Marshal.Copy(rgba, y * rowBytes,
                            IntPtr.Add(bits.Scan0, y * bits.Stride), rowBytes);
                    }
                }
            }
            finally
            {
                bitmap.UnlockBits(bits);
            }

            success = true;
        }
        finally
        {
            if (!success)
            {
                bitmap.Dispose();
            }
        }

        return bitmap;
    }
}
