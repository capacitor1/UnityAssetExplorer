namespace UnityAssetExplorer.App.Ui;

/// <summary>
/// Shared UI fonts. Text previews prefer an installed Fira Code, then fall back to AnimeStudio's
/// Consolas, then to the generic monospace family. The shared instances live for the app lifetime.
/// </summary>
internal static class UiFonts
{
    private const float MonoPointSize = 9.75f;

    private static readonly Lazy<Font> MonoFont = new(CreateMonoFont);

    public static Font Mono => MonoFont.Value;

    private static Font CreateMonoFont()
    {
        return TryCreate("Fira Code") ?? TryCreate("Consolas") ??
            new Font(FontFamily.GenericMonospace, MonoPointSize, FontStyle.Regular, GraphicsUnit.Point);
    }

    private static Font? TryCreate(string familyName)
    {
        var font = new Font(familyName, MonoPointSize, FontStyle.Regular, GraphicsUnit.Point);
        if (string.Equals(font.FontFamily.Name, familyName, StringComparison.OrdinalIgnoreCase))
        {
            return font;
        }

        font.Dispose();
        return null;
    }
}
