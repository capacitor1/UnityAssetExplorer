namespace UnityAssetExplorer.Map;

internal sealed class UnityCnKeyPickerDialog : Form
{
    private readonly ListView _list = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        MultiSelect = false,
        HideSelection = false,
        UseCompatibleStateImageBehavior = false,
    };
    private readonly Button _ok = new() { Text = MapI18n.T("common.ok"), AutoSize = true };
    private readonly Button _cancel = new() { Text = MapI18n.T("common.cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };

    public UnityCnKeyPickerDialog(Guid currentId)
    {
        Text = MapI18n.T("map.dialog.selectKey");
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(620, 400);
        MinimumSize = new Size(480, 300);
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = false;
        ShowInTaskbar = false;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

        var store = MapUnityCnKeyStore.Load();
        _list.Columns.Add(new ColumnHeader { Text = MapI18n.T("common.name"), Width = 260 });
        _list.Columns.Add(new ColumnHeader { Text = MapI18n.T("map.dialog.key"), Width = 300 });
        foreach (var entry in store.Entries)
        {
            var item = new ListViewItem(entry.Name) { Tag = entry.IdValue };
            item.SubItems.Add(entry.Key);
            _list.Items.Add(item);
            if (entry.IdValue == currentId) item.Selected = true;
        }

        var hint = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ForeColor = store.Warning is null ? SystemColors.GrayText : Color.Firebrick,
            Text = store.Warning ?? MapI18n.T("map.dialog.selectKeyHint"),
            Padding = new Padding(6, 6, 6, 0),
        };
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Padding = new Padding(6),
        };
        buttons.Controls.Add(_ok);
        buttons.Controls.Add(_cancel);
        Controls.Add(_list);
        Controls.Add(hint);
        Controls.Add(buttons);

        _ok.Enabled = _list.Items.Count > 0;
        _ok.Click += (_, _) =>
        {
            if (_list.SelectedItems.Count == 0) return;
            SelectedKeyId = (Guid)_list.SelectedItems[0].Tag!;
            DialogResult = DialogResult.OK;
            Close();
        };
        _cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
    }

    public Guid SelectedKeyId { get; private set; }
}
