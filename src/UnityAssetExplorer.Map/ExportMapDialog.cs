using UnityAssetExplorer.Core.Export;

namespace UnityAssetExplorer.Map;

internal sealed class ExportMapDialog : Form
{
    private readonly TextBox _output = new() { Dock = DockStyle.Fill };
    private readonly Button _browse = new() { Text = MapI18n.T("common.browse"), AutoSize = true };
    private readonly CheckBox _dependencies = new() { Text = MapI18n.T("map.export.includeDependencies"), AutoSize = true, Checked = true };
    private readonly ComboBox _mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly ComboBox _layout = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly NumericUpDown _parallelism = new()
    {
        Minimum = 1,
        Maximum = 1024,
        Value = Math.Clamp(Environment.ProcessorCount, 1, 1024),
        Dock = DockStyle.Left,
        Width = 100,
    };
    private readonly Button _export = new() { Text = MapI18n.T("common.export"), AutoSize = true };
    private readonly Button _cancel = new() { Text = MapI18n.T("common.cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };

    public ExportMapDialog(int selectedCount, string? initialDirectory, MapSettings settings)
    {
        Text = MapI18n.T("map.dialog.exportSelection");
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(620, 290);
        MinimumSize = new Size(540, 290);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

        _mode.Items.AddRange([
            MapI18n.T("export.mode.export"),
            MapI18n.T("export.mode.raw"),
            MapI18n.T("export.mode.dump"),
        ]);
        _mode.SelectedIndex = 0;
        _layout.Items.AddRange([
            MapI18n.T("export.layout.byType"),
            MapI18n.T("export.layout.byContainer"),
            MapI18n.T("export.layout.bySource"),
            MapI18n.T("export.layout.flat"),
        ]);
        _layout.SelectedIndex = 0;
        _parallelism.Value = Math.Clamp(settings.MaxDegreeOfParallelism, 1, 1024);
        if (!string.IsNullOrWhiteSpace(initialDirectory)) _output.Text = initialDirectory;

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
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var selectedLabel = new Label
        {
            Text = MapI18n.T("map.export.selectedObjects", selectedCount),
            AutoSize = true,
        };
        layout.Controls.Add(selectedLabel, 0, 0);
        layout.SetColumnSpan(selectedLabel, 3);
        layout.Controls.Add(new Label { Text = MapI18n.T("common.outputFolder"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        layout.Controls.Add(_output, 1, 1);
        layout.Controls.Add(_browse, 2, 1);
        layout.Controls.Add(new Label { Text = MapI18n.T("common.mode"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        layout.Controls.Add(_mode, 1, 2);
        layout.SetColumnSpan(_mode, 2);
        layout.Controls.Add(new Label { Text = MapI18n.T("common.grouping"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 3);
        layout.Controls.Add(_layout, 1, 3);
        layout.SetColumnSpan(_layout, 2);
        layout.Controls.Add(new Label { Text = MapI18n.T("common.parallelism"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 4);
        layout.Controls.Add(_parallelism, 1, 4);
        layout.SetColumnSpan(_parallelism, 2);
        layout.Controls.Add(_dependencies, 1, 5);
        layout.SetColumnSpan(_dependencies, 2);

        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            Dock = DockStyle.Fill,
            AutoSize = true,
        };
        buttons.Controls.Add(_export);
        buttons.Controls.Add(_cancel);
        layout.Controls.Add(buttons, 0, 6);
        layout.SetColumnSpan(buttons, 3);
        Controls.Add(layout);

        _browse.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog();
            if (Directory.Exists(_output.Text)) dialog.SelectedPath = _output.Text;
            if (dialog.ShowDialog(this) == DialogResult.OK) _output.Text = dialog.SelectedPath;
        };
        _export.Click += (_, _) =>
        {
            if (!Directory.Exists(_output.Text))
            {
                MessageBox.Show(this, MapI18n.T("map.error.selectOutputFolder"), MapI18n.T("map.dialog.exportMap"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var mode = _mode.SelectedIndex switch
            {
                1 => ExportMode.Raw,
                2 => ExportMode.Dump,
                _ => ExportMode.Export,
            };
            var layoutValue = _layout.SelectedIndex switch
            {
                1 => ExportLayout.ByContainerPath,
                2 => ExportLayout.BySourceFileName,
                3 => ExportLayout.Flat,
                _ => ExportLayout.ByTypeName,
            };
            Options = new MapExportOptions(Path.GetFullPath(_output.Text), _dependencies.Checked,
                mode, layoutValue, (int)_parallelism.Value);
            DialogResult = DialogResult.OK;
            Close();
        };
        _cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
    }

    public MapExportOptions? Options { get; private set; }
}
