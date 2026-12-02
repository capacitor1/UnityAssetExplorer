using UnityAssetExplorer.App.Ui;

namespace UnityAssetExplorer.App.Dialogs;

/// <summary>Small editor for one UnityCN key. Validates the name and 16-byte hex key before closing.</summary>
internal sealed class UnityCnKeyEditDialog : Form
{
    private readonly TextBox _name;
    private readonly TextBox _key;

    public UnityCnKeyEditDialog(string title, string name, string key)
    {
        Icon = AppIcon.Value;
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(520, 190);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 4,
            Padding = new Padding(14, 12, 14, 12),
        };
        root.ColumnStyles.Add(new(SizeType.Absolute, 76));
        root.ColumnStyles.Add(new(SizeType.Percent, 100));
        root.RowStyles.Add(new(SizeType.Absolute, 34));
        root.RowStyles.Add(new(SizeType.Absolute, 34));
        root.RowStyles.Add(new(SizeType.Percent, 100));
        root.RowStyles.Add(new(SizeType.Absolute, 46));

        var nameLabel = new Label { Text = AppI18n.T("common.name"), AutoSize = true, Anchor = AnchorStyles.Left };
        _name = new TextBox { Dock = DockStyle.Fill, Text = name, Margin = new Padding(0, 4, 0, 4) };

        var keyLabel = new Label { Text = AppI18n.T("app.key.key"), AutoSize = true, Anchor = AnchorStyles.Left };
        _key = new TextBox { Dock = DockStyle.Fill, Text = key, Margin = new Padding(0, 4, 0, 4) };

        var hint = new Label
        {
            Text = AppI18n.T("app.key.editHint"),
            AutoSize = false,
            Dock = DockStyle.Fill,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 6, 0, 6),
        };

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = new Padding(0),
            Padding = new Padding(0, 10, 0, 0),
        };
        var cancel = new Button
        {
            Text = AppI18n.T("common.cancel"),
            Size = new Size(88, 30),
            Margin = Padding.Empty,
            DialogResult = DialogResult.Cancel,
        };
        var ok = new Button { Text = AppI18n.T("common.ok"), Size = new Size(88, 30), Margin = new Padding(8, 0, 0, 0) };
        ok.Click += OnOk;
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        AcceptButton = ok;
        CancelButton = cancel;

        root.Controls.Add(nameLabel, 0, 0);
        root.Controls.Add(_name, 1, 0);
        root.Controls.Add(keyLabel, 0, 1);
        root.Controls.Add(_key, 1, 1);
        root.Controls.Add(hint, 0, 2);
        root.SetColumnSpan(hint, 2);
        root.Controls.Add(buttons, 0, 3);
        root.SetColumnSpan(buttons, 2);
        Controls.Add(root);
    }

    /// <summary>Trimmed name; only valid after OK.</summary>
    public string KeyName => _name.Text.Trim();

    /// <summary>Trimmed hexadecimal key; only valid after OK.</summary>
    public string KeyHex => _key.Text.Trim();

    private void OnOk(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_name.Text))
        {
            MessageBox.Show(this, AppI18n.T("app.key.enterName"), AppI18n.T("app.dialog.key"),
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _name.Focus();
            return;
        }

        try
        {
            var bytes = Convert.FromHexString(_key.Text.Trim());
            if (bytes.Length != 16)
            {
                MessageBox.Show(this, AppI18n.T("app.key.badLength", bytes.Length),
                    AppI18n.T("app.dialog.key"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _key.Focus();
                return;
            }
        }
        catch (FormatException)
        {
            MessageBox.Show(this, AppI18n.T("app.key.badHex"), AppI18n.T("app.dialog.key"),
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _key.Focus();
            return;
        }

        DialogResult = DialogResult.OK;
        Close();
    }
}
