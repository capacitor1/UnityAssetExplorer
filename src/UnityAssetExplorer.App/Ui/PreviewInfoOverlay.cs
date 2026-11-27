using System.Drawing;

namespace UnityAssetExplorer.App.Ui;

/// <summary>
/// AnimeStudio-style asset information drawn directly over the preview surface. The text has no
/// background panel; a soft shadow offset behind the text keeps it readable on light or dark
/// backgrounds without hiding the pixels underneath.
/// </summary>
internal static class PreviewInfoOverlay
{
    private const TextFormatFlags Flags = TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak |
        TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl;

    /// <summary>White text with a dark shadow, for arbitrary image content.</summary>
    public static void Draw(Graphics graphics, string? text, int width, int height)
        => Draw(graphics, text, width, height, Color.White, Color.FromArgb(150, 0, 0, 0));

    /// <summary>Caller-chosen foreground with a contrasting shadow, for known-light surfaces (waveforms).</summary>
    public static void Draw(Graphics graphics, string? text, int width, int height, Color textColor, Color shadowColor)
    {
        if (string.IsNullOrWhiteSpace(text) || width <= 8 || height <= 8) return;
        var font = SystemFonts.MessageBoxFont;
        var available = new Size(Math.Max(1, width - 16), Math.Max(1, height - 16));
        var measured = TextRenderer.MeasureText(graphics, text, font, available, Flags);
        var bounds = new Rectangle(4, 4, Math.Min(width - 8, Math.Max(1, measured.Width + 10)),
            Math.Min(height - 8, Math.Max(1, measured.Height + 6)));
        var textBounds = new Rectangle(bounds.X + 5, bounds.Y + 3, bounds.Width - 10, bounds.Height - 6);
        using var shadow = new SolidBrush(shadowColor);
        TextRenderer.DrawText(graphics, text, font,
            new Rectangle(textBounds.X + 1, textBounds.Y + 1, textBounds.Width, textBounds.Height),
            shadow.Color, Flags);
        TextRenderer.DrawText(graphics, text, font, textBounds, textColor, Flags);
    }
}
