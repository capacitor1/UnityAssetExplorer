using System.Globalization;
using UnityAssetExplorer.Core.Games;

namespace UnityAssetExplorer.Map;

internal sealed class BuildMapDialog : Form
{
    private readonly ComboBox _plugin = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly ComboBox _unityCnKey = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly TextBox _root = new() { Dock = DockStyle.Fill };
    private readonly TextBox _output = new() { Dock = DockStyle.Fill };
    private readonly Button _browseRoot = new() { Text = MapI18n.T("common.browse"), AutoSize = true };
    private readonly Button _browseOutput = new() { Text = MapI18n.T("common.browse"), AutoSize = true };
    private readonly Button _build = new() { Text = MapI18n.T("common.build"), AutoSize = true, DialogResult = DialogResult.None };
    private readonly Button _cancel = new() { Text = MapI18n.T("common.cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
    private readonly MapUnityCnKeyStore _keyStore = MapUnityCnKeyStore.Load();

    public BuildMapDialog(string? initialRoot = null, string? initialOutput = null, string? initialPlugin = null,
        Guid? initialUnityCnKey = null)
    {
        Text = MapI18n.T("map.dialog.buildMap");
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(760, 300);
        MinimumSize = new Size(660, 300);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

        foreach (var descriptor in GamePluginRegistry.Descriptors)
            _plugin.Items.Add(new PluginItem(descriptor));
        _plugin.SelectedIndex = 0;
        foreach (var entry in _keyStore.Entries)
            _unityCnKey.Items.Add(new KeyItem(entry.IdValue, entry.Name, KeyBytes(entry)));
        if (initialUnityCnKey is { } selectedKey)
        {
            for (var i = 0; i < _unityCnKey.Items.Count; i++)
            {
                if (_unityCnKey.Items[i] is KeyItem key && key.Id == selectedKey)
                {
                    _unityCnKey.SelectedIndex = i;
                    break;
                }
            }
        }
        if (_unityCnKey.SelectedIndex < 0 && _unityCnKey.Items.Count > 0) _unityCnKey.SelectedIndex = 0;

        if (!string.IsNullOrWhiteSpace(initialPlugin))
        {
            for (var i = 0; i < _plugin.Items.Count; i++)
            {
                if (_plugin.Items[i] is PluginItem item &&
                    string.Equals(item.Descriptor.Id, initialPlugin, StringComparison.Ordinal))
                {
                    _plugin.SelectedIndex = i;
                    break;
                }
            }
        }
        _plugin.SelectedIndexChanged += (_, _) => UpdateKeyState();

        if (!string.IsNullOrWhiteSpace(initialRoot))
        {
            _root.Text = initialRoot;
            DefaultOutput();
        }
        if (!string.IsNullOrWhiteSpace(initialOutput)) _output.Text = initialOutput;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12),
            ColumnCount = 3,
            RowCount = 6,
            AutoSize = true,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (var row = 0; row < 5; row++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        layout.Controls.Add(new Label { Text = MapI18n.T("map.dialog.gamePlugin"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        layout.Controls.Add(_plugin, 1, 0);
        layout.SetColumnSpan(_plugin, 2);
        layout.Controls.Add(new Label { Text = MapI18n.T("map.dialog.unityCnKey"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        layout.Controls.Add(_unityCnKey, 1, 1);
        layout.SetColumnSpan(_unityCnKey, 2);
        layout.Controls.Add(new Label { Text = MapI18n.T("map.dialog.sourceRoot"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        layout.Controls.Add(_root, 1, 2);
        layout.Controls.Add(_browseRoot, 2, 2);
        layout.Controls.Add(new Label { Text = MapI18n.T("map.dialog.mapFile"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 3);
        layout.Controls.Add(_output, 1, 3);
        layout.Controls.Add(_browseOutput, 2, 3);

        var hint = new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ForeColor = SystemColors.GrayText,
            Text = MapI18n.T("map.dialog.buildHint"),
        };
        layout.Controls.Add(hint, 0, 4);
        layout.SetColumnSpan(hint, 3);

        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            Dock = DockStyle.Fill,
            AutoSize = true,
        };
        buttons.Controls.Add(_build);
        buttons.Controls.Add(_cancel);
        layout.Controls.Add(buttons, 0, 5);
        layout.SetColumnSpan(buttons, 3);
        Controls.Add(layout);
        UpdateKeyState();

        _browseRoot.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog();
            if (Directory.Exists(_root.Text)) dialog.SelectedPath = _root.Text;
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                _root.Text = dialog.SelectedPath;
                DefaultOutput();
            }
        };
        _browseOutput.Click += (_, _) =>
        {
            using var dialog = new SaveFileDialog
            {
                Title = MapI18n.T("map.dialog.saveMap"),
                Filter = MapI18n.T("map.filter.map"),
                DefaultExt = "uaemap",
                AddExtension = true,
                OverwritePrompt = true,
            };
            if (dialog.ShowDialog(this) == DialogResult.OK) _output.Text = dialog.FileName;
        };
        _build.Click += (_, _) =>
        {
            if (_plugin.SelectedItem is not PluginItem item)
            {
                MessageBox.Show(this, MapI18n.T("map.error.selectPlugin"), MapI18n.T("map.dialog.buildMap"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!Directory.Exists(_root.Text))
            {
                MessageBox.Show(this, MapI18n.T("map.error.selectSourceRoot"), MapI18n.T("map.dialog.buildMap"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (string.IsNullOrWhiteSpace(_output.Text))
            {
                MessageBox.Show(this, MapI18n.T("map.error.selectOutput"), MapI18n.T("map.dialog.buildMap"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            byte[]? unityCnKey = null;
            if (item.Descriptor.RequiresUnityCnKey)
            {
                if (_unityCnKey.SelectedItem is not KeyItem key)
                {
                    MessageBox.Show(this, MapI18n.T("map.error.selectKey"), MapI18n.T("map.dialog.buildMap"),
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                unityCnKey = key.Key;
            }
            Request = new MapBuildOptions(item.Descriptor.Id, item.Descriptor.DisplayName,
                Path.GetFullPath(_root.Text), Path.GetFullPath(_output.Text), unityCnKey);
            DialogResult = DialogResult.OK;
            Close();
        };
        _cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        _build.Anchor = AnchorStyles.Right;
        _cancel.Anchor = AnchorStyles.Right;
    }

    public MapBuildOptions? Request { get; private set; }

    private void UpdateKeyState()
    {
        var required = _plugin.SelectedItem is PluginItem item && item.Descriptor.RequiresUnityCnKey;
        _unityCnKey.Enabled = required;
    }

    private static byte[] KeyBytes(MapUnityCnKeyEntry entry)
    {
        try { return Convert.FromHexString(entry.Key.Trim()); }
        catch (FormatException) { return []; }
    }

    private void DefaultOutput()
    {
        if (string.IsNullOrWhiteSpace(_output.Text) && Directory.Exists(_root.Text))
        {
            var name = new DirectoryInfo(_root.Text).Name;
            if (string.IsNullOrWhiteSpace(name)) name = "game";
            var parent = Path.GetDirectoryName(Path.GetFullPath(_root.Text));
            if (string.IsNullOrEmpty(parent)) parent = Path.GetFullPath(_root.Text);
            _output.Text = Path.Combine(parent,
                name + "-" + DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture) + ".uaemap");
        }
    }

    private sealed record PluginItem(GamePluginDescriptor Descriptor)
    {
        public override string ToString() => $"{Descriptor.DisplayName}  [{Descriptor.Id}]";
    }

    private sealed record KeyItem(Guid Id, string Name, byte[] Key)
    {
        public override string ToString() => string.IsNullOrWhiteSpace(Name) ? Id.ToString("D") : Name;
    }
}
