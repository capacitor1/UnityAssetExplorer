using UnityAssetExplorer.App.Settings;
using UnityAssetExplorer.App.Ui;

namespace UnityAssetExplorer.App.Dialogs;

/// <summary>
/// UnityCN key chooser. Mirrors <see cref="ProfileDialog"/>: the active key is shown read-only at
/// the top, the list carries a tentative "+" row, and only OK promotes the selection. Key edits
/// (add/edit/remove) are staged locally and written to <c>storage/cnkeys.json</c> on OK.
/// </summary>
internal sealed class UnityCnKeyDialog : Form
{
    private const string CheckedMark = "+";

    private static readonly (int Column, SortField Field)[] SortCycleColumns =
    [
        (1, SortField.Name),
        (2, SortField.Key),
    ];

    private readonly UnityCnKeyStore _store;
    private readonly List<UnityCnKeyEntry> _entries;
    private readonly TextBox _current;
    private readonly ListView _keys;
    private readonly Button _edit;
    private readonly Button _remove;
    private readonly Guid _activeId;
    private SortField _sortField = SortField.Name;
    private bool _sortDescending;
    private Guid _tentativeId;
    private bool _syncingCheck;

    public UnityCnKeyDialog(Guid currentId)
    {
        Icon = AppIcon.Value;
        _store = UnityCnKeyStore.Load();
        _entries = [];
        foreach (var entry in _store.Entries)
        {
            _entries.Add(new UnityCnKeyEntry { Id = entry.Id, Name = entry.Name, Key = entry.Key });
        }

        _activeId = currentId;
        _tentativeId = _entries.Any(entry => entry.IdValue == currentId) ? currentId : Guid.Empty;

        Text = AppI18n.T("app.dialog.selectKey");
        FormBorderStyle = FormBorderStyle.Sizable;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(700, 480);
        MinimumSize = new Size(560, 380);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Padding = new Padding(14, 12, 14, 12),
        };
        root.ColumnStyles.Add(new(SizeType.Percent, 100));
        root.RowStyles.Add(new(SizeType.AutoSize));   // current label
        root.RowStyles.Add(new(SizeType.Absolute, 34)); // current box
        root.RowStyles.Add(new(SizeType.AutoSize));   // hint
        root.RowStyles.Add(new(SizeType.Percent, 100)); // list
        root.RowStyles.Add(new(SizeType.Absolute, 46)); // buttons

        var currentLabel = new Label
        {
            Text = AppI18n.T("app.key.current"),
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 4),
        };

        _current = new TextBox
        {
            ReadOnly = true,
            Dock = DockStyle.Fill,
            BackColor = SystemColors.Control,
            Text = DisplayNameOf(_activeId),
            Margin = new Padding(0, 0, 0, 8),
        };

        var hint = new Label
        {
            Text = _store.Warning is null
                ? AppI18n.T("app.key.hint")
                : _store.Warning + "\r\n" + AppI18n.T("app.key.hint"),
            AutoSize = true,
            MaximumSize = new Size(640, 0),
            ForeColor = _store.Warning is null ? SystemColors.GrayText : Color.Firebrick,
            Margin = new Padding(0, 0, 0, 6),
        };

        _keys = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            HideSelection = false,
            MultiSelect = false,
            HeaderStyle = ColumnHeaderStyle.Clickable,
            UseCompatibleStateImageBehavior = false,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0),
        };
        _keys.Columns.Add(new ColumnHeader { Text = AppI18n.T("app.profile.checked"), Width = 64, TextAlign = HorizontalAlignment.Center });
        _keys.Columns.Add(new ColumnHeader { Text = AppI18n.T("common.name"), Width = 280 });
        _keys.Columns.Add(new ColumnHeader { Text = AppI18n.T("app.key.key"), Width = 300 });
        _keys.MouseDown += OnListMouseDown;
        _keys.MouseDoubleClick += OnListDoubleClick;
        _keys.SelectedIndexChanged += OnListSelectionChanged;
        _keys.ColumnClick += OnColumnClick;

        var buttons = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0),
            Padding = new Padding(0, 10, 0, 0),
        };
        buttons.ColumnStyles.Add(new(SizeType.Percent, 100));
        buttons.ColumnStyles.Add(new(SizeType.AutoSize));
        buttons.RowStyles.Add(new(SizeType.Percent, 100));

        var leftButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0),
        };
        var add = new Button { Text = AppI18n.T("app.key.add"), Size = new Size(96, 30), Margin = Padding.Empty };
        add.Click += OnAddKey;
        _edit = new Button { Text = AppI18n.T("common.edit"), Size = new Size(88, 30), Margin = new Padding(8, 0, 0, 0) };
        _edit.Click += OnEditKey;
        _remove = new Button { Text = AppI18n.T("common.remove"), Size = new Size(88, 30), Margin = new Padding(8, 0, 0, 0) };
        _remove.Click += OnRemoveKey;
        leftButtons.Controls.Add(add);
        leftButtons.Controls.Add(_edit);
        leftButtons.Controls.Add(_remove);

        var rightButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            AutoSize = true,
            Margin = new Padding(8, 0, 0, 0),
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
        rightButtons.Controls.Add(cancel);
        rightButtons.Controls.Add(ok);
        AcceptButton = ok;
        CancelButton = cancel;

        buttons.Controls.Add(leftButtons, 0, 0);
        buttons.Controls.Add(rightButtons, 1, 0);

        root.Controls.Add(currentLabel, 0, 0);
        root.Controls.Add(_current, 0, 1);
        root.Controls.Add(hint, 0, 2);
        root.Controls.Add(_keys, 0, 3);
        root.Controls.Add(buttons, 0, 4);
        Controls.Add(root);

        RebuildItems();
        UpdateButtons();
    }

    /// <summary>Key id selected by OK; <see cref="Guid.Empty"/> means no key. Only valid after OK.</summary>
    public Guid SelectedKeyId { get; private set; } = Guid.Empty;

    private void RebuildItems()
    {
        _syncingCheck = true;
        try
        {
            _keys.BeginUpdate();
            try
            {
                _keys.Items.Clear();
                foreach (var row in SortedRows())
                {
                    var item = new ListViewItem(row.Entry.IdValue == _tentativeId ? CheckedMark : string.Empty)
                    {
                        Tag = row,
                    };
                    item.SubItems.Add(DisplayName(row.Entry, row.Index));
                    item.SubItems.Add(row.Entry.Key);
                    _keys.Items.Add(item);
                }
            }
            finally
            {
                _keys.EndUpdate();
            }
        }
        finally
        {
            _syncingCheck = false;
        }

        var index = IndexOfTentative();
        if (index >= 0)
        {
            _syncingCheck = true;
            try
            {
                _keys.SelectedIndices.Clear();
                _keys.SelectedIndices.Add(index);
                _keys.EnsureVisible(index);
            }
            finally
            {
                _syncingCheck = false;
            }
        }
    }

    private List<KeyRow> SortedRows()
    {
        var rows = new List<KeyRow>(_entries.Count);
        for (var i = 0; i < _entries.Count; i++)
        {
            rows.Add(new KeyRow(_entries[i], i));
        }

        rows.Sort(_sortField == SortField.Name ? NameComparer : KeyComparer);
        if (_sortDescending)
        {
            rows.Reverse();
        }

        return rows;
    }

    private static readonly Comparison<KeyRow> NameComparer = (a, b) =>
        StringComparer.CurrentCultureIgnoreCase.Compare(DisplayName(a.Entry, a.Index), DisplayName(b.Entry, b.Index));

    private static readonly Comparison<KeyRow> KeyComparer = (a, b) =>
        StringComparer.OrdinalIgnoreCase.Compare(a.Entry.Key, b.Entry.Key);

    private void OnColumnClick(object? sender, ColumnClickEventArgs e)
    {
        foreach (var (column, field) in SortCycleColumns)
        {
            if (column != e.Column) continue;
            if (_sortField == field)
            {
                _sortDescending = !_sortDescending;
            }
            else
            {
                _sortField = field;
                _sortDescending = false;
            }

            RebuildItems();
            return;
        }
    }

    private void OnListMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var hit = _keys.HitTest(e.Location);
        if (hit.Item?.Tag is KeyRow row)
        {
            Activate(row.Entry.IdValue);
        }
    }

    private void OnListDoubleClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var hit = _keys.HitTest(e.Location);
        if (hit.Item?.Tag is KeyRow row)
        {
            Activate(row.Entry.IdValue);
            OnEditKey(sender, EventArgs.Empty);
        }
    }

    private void OnListSelectionChanged(object? sender, EventArgs e)
    {
        if (_syncingCheck || _keys.SelectedItems.Count != 1 ||
            _keys.SelectedItems[0].Tag is not KeyRow row)
        {
            return;
        }

        Activate(row.Entry.IdValue);
    }

    private void Activate(Guid id)
    {
        if (_syncingCheck || id == _tentativeId) return;
        _tentativeId = id;
        UpdateCheckMarks();
        UpdateButtons();
    }

    private void UpdateCheckMarks()
    {
        _syncingCheck = true;
        try
        {
            foreach (ListViewItem item in _keys.Items)
            {
                if (item.Tag is not KeyRow row) continue;
                var mark = row.Entry.IdValue == _tentativeId ? CheckedMark : string.Empty;
                var check = item.SubItems[0];
                if (!string.Equals(check.Text, mark, StringComparison.Ordinal))
                {
                    check.Text = mark;
                }
            }
        }
        finally
        {
            _syncingCheck = false;
        }
    }

    private void UpdateButtons()
    {
        var hasSelection = _tentativeId != Guid.Empty && IndexOfEntry(_tentativeId) >= 0;
        _edit.Enabled = hasSelection;
        _remove.Enabled = hasSelection;
    }

    private void OnAddKey(object? sender, EventArgs e)
    {
        using var dialog = new UnityCnKeyEditDialog(AppI18n.T("app.key.addTitle"), string.Empty, string.Empty);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var entry = new UnityCnKeyEntry
        {
            Id = Guid.NewGuid().ToString("D").ToLowerInvariant(),
            Name = dialog.KeyName,
            Key = dialog.KeyHex,
        };
        _entries.Add(entry);
        _tentativeId = entry.IdValue;
        RebuildItems();
        UpdateButtons();
    }

    private void OnEditKey(object? sender, EventArgs e)
    {
        var index = IndexOfEntry(_tentativeId);
        if (index < 0) return;
        var entry = _entries[index];
        using var dialog = new UnityCnKeyEditDialog(AppI18n.T("app.key.editTitle"), entry.Name, entry.Key);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        entry.Name = dialog.KeyName;
        entry.Key = dialog.KeyHex;
        RebuildItems();
    }

    private void OnRemoveKey(object? sender, EventArgs e)
    {
        var index = IndexOfEntry(_tentativeId);
        if (index < 0) return;
        var name = DisplayName(_entries[index], index);
        var answer = MessageBox.Show(this, AppI18n.T("app.key.removeConfirm", name),
            AppI18n.T("app.dialog.key"), MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer != DialogResult.Yes) return;

        _entries.RemoveAt(index);
        _tentativeId = _entries.Count == 0
            ? Guid.Empty
            : _entries[Math.Min(index, _entries.Count - 1)].IdValue;
        RebuildItems();
        UpdateButtons();
    }

    private void OnOk(object? sender, EventArgs e)
    {
        _store.Entries = _entries;
        if (_tentativeId != Guid.Empty && !_store.TryGetKey(_tentativeId, out _, out var error))
        {
            MessageBox.Show(this, error ?? AppI18n.T("app.error.keyUnusable"), AppI18n.T("app.dialog.key"),
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            _store.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, AppI18n.T("app.key.saveFailed", ex.Message), AppI18n.T("app.dialog.key"),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        SelectedKeyId = _tentativeId;
        DialogResult = DialogResult.OK;
        Close();
    }

    private int IndexOfEntry(Guid id)
    {
        if (id == Guid.Empty) return -1;
        for (var index = 0; index < _entries.Count; index++)
        {
            if (_entries[index].IdValue == id) return index;
        }

        return -1;
    }

    private int IndexOfTentative()
    {
        for (var i = 0; i < _keys.Items.Count; i++)
        {
            if (_keys.Items[i].Tag is KeyRow row && row.Entry.IdValue == _tentativeId)
            {
                return i;
            }
        }

        return -1;
    }

    private string DisplayNameOf(Guid id)
    {
        var index = IndexOfEntry(id);
        return index >= 0 ? DisplayName(_entries[index], index) : AppI18n.T("common.none");
    }

    private static string DisplayName(UnityCnKeyEntry entry, int index) =>
        string.IsNullOrWhiteSpace(entry.Name) ? AppI18n.T("app.key.unnamed", index + 1) : entry.Name;

    private enum SortField
    {
        Name,
        Key,
    }

    private sealed class KeyRow(UnityCnKeyEntry entry, int index)
    {
        public UnityCnKeyEntry Entry { get; } = entry;
        public int Index { get; } = index;
    }
}
