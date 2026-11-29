namespace UnityAssetExplorer.App.Ui;

/// <summary>
/// The application icon extracted from the embedded <c>Unity.ico</c>. One shared instance lives
/// for the process lifetime and is assigned to every window so dialogs do not fall back to the
/// WinForms default icon.
/// </summary>
internal static class AppIcon
{
    private static readonly Lazy<Icon> Shared = new(Create);

    public static Icon Value => Shared.Value;

    private static Icon Create()
    {
        using var stream = typeof(AppIcon).Assembly
            .GetManifestResourceStream("UnityAssetExplorer.Unity.ico");
        if (stream is not null)
        {
            return new Icon(stream);
        }

        return (Icon)SystemIcons.Application.Clone();
    }
}
