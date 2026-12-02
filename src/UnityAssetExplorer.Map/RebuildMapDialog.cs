using System.Globalization;
using UnityAssetExplorer.Core.Games;

namespace UnityAssetExplorer.Map;

/// <summary>
/// Collects the inputs for an incremental rebuild. Sources whose relative path, byte size and UTC
/// modification time still match the base map are copied without opening them again.
/// </summary>
internal sealed class RebuildMapDialog : Form
{
    private readonly MapInfo _baseInfo;
    private readonly string _baseMapPath;
    private readonly ComboBox _unityCnKey = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly TextBox _root = new() { Dock = DockStyle.Fill };
    private readonly TextBox _output = new() { Dock = DockStyle.Fill };
    private readonly Button _browseRoot = new() { Text = MapI18n.T("common.browse"), AutoSize = true };
    private readonly Button _browseOutput = new() { Text = MapI18n.T("common.browse"), AutoSize = true };
    private readonly Button _build = new() { Text = MapI18n.T("map.action.rebuild"), AutoSize = true };
    private readonly Button _cancel = new() { Text = MapI18n.T("common.cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
    private readonly MapUnityCnKeyStore _keyStore = MapUnityCnKeyStore.Load();

    public RebuildMapDialog(MapInfo baseInfo, string baseMapPath, string? initialRoot,
        string? initialOutput, Guid? initialUnityCnKey)
    {
        _baseInfo = baseInfo;
        _baseMapPath = Path.GetFullPath(baseMapPath);
        Text = MapI18n.T("map.dialog.rebuildMap");
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(800, 360);
        MinimumSize = new Size(680, 360);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

        _root.Text = !string.IsNullOrWhiteSpace(initialRoot)
            ? initialRoot
            : baseInfo.RootPath;
        _output.Text = !string.IsNullOrWhiteSpace(initialOutput)
            ? initialOutput
            : DefaultOutput();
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

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12),
            ColumnCount = 3,
            RowCount = 7,
            AutoSize = true,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (var row = 0; row < 7; row++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var baseValue = new TextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            Text = _baseMapPath,
            TabStop = false,
        };
        layout.Controls.Add(new Label { Text = MapI18n.T("map.dialog.baseMap"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        layout.Controls.Add(baseValue, 1, 0);
        layout.SetColumnSpan(baseValue, 2);
        var pluginLabel = new Label
        {
            Text = MapI18n.T("map.dialog.baseMapInfo", baseInfo.PluginName, baseInfo.PluginId,
                baseInfo.CreatedUtc, baseInfo.Complete ? MapI18n.T("common.complete") : MapI18n.T("common.incomplete")),
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Anchor = AnchorStyles.Left,
        };
        layout.Controls.Add(pluginLabel, 1, 1);
        layout.SetColumnSpan(pluginLabel, 2);

        layout.Controls.Add(new Label { Text = MapI18n.T("map.dialog.sourceRoot"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        layout.Controls.Add(_root, 1, 2);
        layout.Controls.Add(_browseRoot, 2, 2);
        layout.Controls.Add(new Label { Text = MapI18n.T("map.dialog.outputMap"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 3);
        layout.Controls.Add(_output, 1, 3);
        layout.Controls.Add(_browseOutput, 2, 3);
        layout.Controls.Add(new Label { Text = MapI18n.T("map.dialog.unityCnKey"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 4);
        layout.Controls.Add(_unityCnKey, 1, 4);
        layout.SetColumnSpan(_unityCnKey, 2);

        var hint = new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ForeColor = SystemColors.GrayText,
            Text = MapI18n.T("map.dialog.rebuildHint"),
        };
        layout.Controls.Add(hint, 0, 5);
        layout.SetColumnSpan(hint, 3);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
        };
        buttons.Controls.Add(_build);
        buttons.Controls.Add(_cancel);
        layout.Controls.Add(buttons, 0, 6);
        layout.SetColumnSpan(buttons, 3);
        Controls.Add(layout);
        UpdateKeyState();

        _browseRoot.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog();
            if (Directory.Exists(_root.Text)) dialog.SelectedPath = _root.Text;
            if (dialog.ShowDialog(this) == DialogResult.OK) _root.Text = dialog.SelectedPath;
        };
        _browseOutput.Click += (_, _) =>
        {
            using var dialog = new SaveFileDialog
            {
                Title = MapI18n.T("map.dialog.saveRebuiltMap"),
                Filter = MapI18n.T("map.filter.map"),
                DefaultExt = "uaemap",
                AddExtension = true,
                OverwritePrompt = true,
            };
            if (dialog.ShowDialog(this) == DialogResult.OK) _output.Text = dialog.FileName;
        };
        _build.Click += (_, _) => BuildRequested();
        _cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
    }

    public MapBuildOptions? Request { get; private set; }

    private void UpdateKeyState()
        => _unityCnKey.Enabled = GamePluginRegistry.RequiresUnityCnKey(_baseInfo.PluginId);

    private void BuildRequested()
    {
        if (!GamePluginRegistry.IsImplemented(_baseInfo.PluginId))
        {
            MessageBox.Show(this,
                MapI18n.T("map.error.pluginNotRebuildable", _baseInfo.PluginId),
                MapI18n.T("map.dialog.rebuildMap"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (!Directory.Exists(_root.Text))
        {
            MessageBox.Show(this, MapI18n.T("map.error.selectSourceRoot"), MapI18n.T("map.dialog.rebuildMap"),
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (string.IsNullOrWhiteSpace(_output.Text))
        {
            MessageBox.Show(this, MapI18n.T("map.error.selectOutput"), MapI18n.T("map.dialog.rebuildMap"),
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var output = Path.GetFullPath(_output.Text);
        if (string.Equals(output, _baseMapPath, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, MapI18n.T("map.error.outputSameAsBase"),
                MapI18n.T("map.dialog.rebuildMap"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        byte[]? unityCnKey = null;
        if (GamePluginRegistry.RequiresUnityCnKey(_baseInfo.PluginId))
        {
            if (_unityCnKey.SelectedItem is not KeyItem key)
            {
                MessageBox.Show(this, MapI18n.T("map.error.selectKey"), MapI18n.T("map.dialog.rebuildMap"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            unityCnKey = key.Key;
        }

        Request = new MapBuildOptions(_baseInfo.PluginId, _baseInfo.PluginName,
            Path.GetFullPath(_root.Text), output, unityCnKey, _baseMapPath);
        DialogResult = DialogResult.OK;
        Close();
    }

    private string DefaultOutput()
    {
        var directory = Path.GetDirectoryName(_baseMapPath);
        if (string.IsNullOrEmpty(directory)) directory = AppContext.BaseDirectory;
        var name = Path.GetFileNameWithoutExtension(_baseMapPath);
        if (string.IsNullOrWhiteSpace(name)) name = "map";
        return Path.Combine(directory,
            name + "-rebuild-" + DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture) + ".uaemap");
    }

    private static byte[] KeyBytes(MapUnityCnKeyEntry entry)
    {
        try { return Convert.FromHexString(entry.Key.Trim()); }
        catch (FormatException) { return []; }
    }

    private sealed record KeyItem(Guid Id, string Name, byte[] Key)
    {
        public override string ToString() => string.IsNullOrWhiteSpace(Name) ? Id.ToString("D") : Name;
    }
}
