using UnityAssetExplorer.App.Ui;

namespace UnityAssetExplorer.App.Dialogs;

internal sealed class AboutDialog : Form
{
    private readonly Font _titleFont;

    public AboutDialog()
    {
        Icon = AppIcon.Value;
        Text = AppI18n.T("app.about.title");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(460, 230);

        _titleFont = new Font(SystemFonts.DefaultFont.FontFamily, 16f, FontStyle.Bold);
        var title = new Label
        {
            Text = "UnityAssetExplorer",
            AutoSize = true,
            Font = _titleFont,
            Location = new Point(18, 18),
        };

        var version = new Label
        {
            Text = AppI18n.T("app.about.version", Application.ProductVersion, Environment.Version),
            AutoSize = true,
            Location = new Point(20, 56),
        };

        var description = new Label
        {
            Text = AppI18n.T("app.about.description"),
            AutoSize = false,
            Size = new Size(418, 64),
            Location = new Point(20, 88),
        };

        var close = new Button
        {
            Text = AppI18n.T("common.close"),
            Location = new Point(350, 184),
            Size = new Size(88, 30),
            DialogResult = DialogResult.OK,
        };

        AcceptButton = close;
        CancelButton = close;
        Controls.AddRange([title, version, description, close]);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _titleFont.Dispose();
        }

        base.Dispose(disposing);
    }
}
