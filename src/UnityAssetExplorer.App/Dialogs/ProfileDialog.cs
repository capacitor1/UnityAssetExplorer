using UnityAssetExplorer.App.Ui;
using UnityAssetExplorer.Core.Games;

namespace UnityAssetExplorer.App.Dialogs;

/// <summary>
/// Explicit profile selection; the descriptor list is supplied by Core and contains no native
/// loading. The game currently in effect is shown in a read-only box at the top and only changes
/// when OK is pressed. The list carries a tentative selection (a "+" in the Checked column) that
/// the user can move without affecting the read-only box, so "what is active" and "what is about
/// to become active" never get confused.
/// </summary>
internal sealed class ProfileDialog : Form
{
    private const string StandardId = "unity.standard";
    private const string CheckedMark = "+";

    private static readonly (int Column, SortField Field)[] SortCycleColumns =
    [
        (1, SortField.Name),
        (2, SortField.Id),
    ];

    private readonly TextBox _current;
    private readonly ListView _profiles;
    private readonly List<ProfileRow> _rows = [];
    private readonly string _currentProfileId;
    private SortField _sortField = SortField.Name;
    private bool _sortDescending;
    private string _tentativeId;
    private bool _syncingCheck;

    public ProfileDialog(string currentProfileId)
    {
        _currentProfileId = currentProfileId;
        _tentativeId = ResolveTentativeId(currentProfileId);

        Icon = AppIcon.Value;
        Text = AppI18n.T("app.dialog.selectGame");
        FormBorderStyle = FormBorderStyle.Sizable;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(620, 480);
        MinimumSize = new Size(520, 380);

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
            Text = AppI18n.T("app.profile.currentGame"),
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 4),
        };

        _current = new TextBox
        {
            ReadOnly = true,
            Dock = DockStyle.Fill,
            BackColor = SystemColors.Control,
            Text = DisplayNameOf(_currentProfileId),
            Margin = new Padding(0, 0, 0, 8),
        };

        var hint = new Label
        {
            Text = AppI18n.T("app.profile.hint"),
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 0, 0, 6),
        };

        _profiles = new ListView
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
        _profiles.Columns.Add(new ColumnHeader { Text = AppI18n.T("app.profile.checked"), Width = 64, TextAlign = HorizontalAlignment.Center });
        _profiles.Columns.Add(new ColumnHeader { Text = AppI18n.T("common.name"), Width = 260 });
        _profiles.Columns.Add(new ColumnHeader { Text = AppI18n.T("common.id"), Width = 240 });
        _profiles.MouseDown += OnListMouseDown;
        _profiles.SelectedIndexChanged += OnListSelectionChanged;
        _profiles.ColumnClick += OnColumnClick;

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = new Padding(0),
            Padding = new Padding(0, 10, 0, 0),
        };
        var cancel = new Button { Text = AppI18n.T("common.cancel"), Size = new Size(88, 30), Margin = Padding.Empty, DialogResult = DialogResult.Cancel };
        var ok = new Button { Text = AppI18n.T("common.ok"), Size = new Size(88, 30), Margin = new Padding(8, 0, 0, 0) };
        ok.Click += OnOk;
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        AcceptButton = ok;
        CancelButton = cancel;

        root.Controls.Add(currentLabel, 0, 0);
        root.Controls.Add(_current, 0, 1);
        root.Controls.Add(hint, 0, 2);
        root.Controls.Add(_profiles, 0, 3);
        root.Controls.Add(buttons, 0, 4);
        Controls.Add(root);

        PopulateRows();
    }

    /// <summary>Id confirmed by OK; null while the dialog has not been accepted.</summary>
    public string? SelectedProfileId { get; private set; }

    private void PopulateRows()
    {
        _rows.Clear();
        foreach (var descriptor in GamePluginRegistry.Descriptors)
        {
            _rows.Add(new ProfileRow(descriptor));
        }

        ApplyTentative();
        RebuildItems();
    }

    /// <summary>Re-marks which row is tentative; the single source of truth is <see cref="_tentativeId"/>.</summary>
    private void ApplyTentative()
    {
        foreach (var row in _rows)
        {
            row.IsTentative = string.Equals(row.Descriptor.Id, _tentativeId, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void RebuildItems()
    {
        var ordered = Sort(_rows);
        _syncingCheck = true;
        try
        {
            _profiles.BeginUpdate();
            try
            {
                _profiles.Items.Clear();
                foreach (var row in ordered)
                {
                    var item = new ListViewItem(row.IsTentative ? CheckedMark : string.Empty)
                    {
                        Tag = row,
                    };
                    item.SubItems.Add(row.Descriptor.DisplayName);
                    item.SubItems.Add(row.Descriptor.Id);
                    _profiles.Items.Add(item);
                }
            }
            finally
            {
                _profiles.EndUpdate();
            }
        }
        finally
        {
            _syncingCheck = false;
        }

        // Keep the tentative row selected and visible after a re-sort without re-entering the handler.
        var index = IndexOfTentative();
        if (index >= 0)
        {
            _syncingCheck = true;
            try
            {
                _profiles.SelectedIndices.Clear();
                _profiles.SelectedIndices.Add(index);
                _profiles.EnsureVisible(index);
            }
            finally
            {
                _syncingCheck = false;
            }
        }
    }

    /// <summary>Unity Standard always leads; the rest follow the active column direction.</summary>
    private List<ProfileRow> Sort(List<ProfileRow> rows)
    {
        var comparer = _sortField == SortField.Name ? NameComparer : IdComparer;
        var ordered = new List<ProfileRow>(rows.Count);
        var standard = rows.Find(row => IsStandard(row.Descriptor));
        if (standard is not null)
        {
            ordered.Add(standard);
        }

        var rest = rows.Where(row => !IsStandard(row.Descriptor)).ToList();
        rest.Sort(comparer);
        if (_sortDescending)
        {
            rest.Reverse();
        }

        ordered.AddRange(rest);
        return ordered;
    }

    private static readonly Comparison<ProfileRow> NameComparer = (a, b) =>
        CompareText(a.Descriptor.DisplayName, b.Descriptor.DisplayName);

    private static readonly Comparison<ProfileRow> IdComparer = (a, b) =>
        CompareText(a.Descriptor.Id, b.Descriptor.Id);

    private static int CompareText(string a, string b) =>
        StringComparer.CurrentCultureIgnoreCase.Compare(a, b);

    private void OnColumnClick(object? sender, ColumnClickEventArgs e)
    {
        foreach (var (column, field) in SortCycleColumns)
        {
            if (column != e.Column)
            {
                continue;
            }

            if (_sortField == field)
            {
                _sortDescending = !_sortDescending;
            }
            else
            {
                _sortField = field;
                _sortDescending = false;
            }

            // The Checked column is deliberately not sortable; it only marks the tentative row.
            RebuildItems();
            return;
        }
    }

    private void OnListMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        // Resolve the row from the click position rather than the selection state: clicking the
        // Checked cell or an already-selected row must still provisionally select that row.
        var hit = _profiles.HitTest(e.Location);
        if (hit.Item?.Tag is ProfileRow row)
        {
            Activate(row);
        }
    }

    private void OnListSelectionChanged(object? sender, EventArgs e)
    {
        // Keyboard navigation (arrows) changes the selection; that row becomes tentative.
        if (_profiles.SelectedItems.Count != 1 || _profiles.SelectedItems[0].Tag is not ProfileRow row) return;
        Activate(row);
    }

    private void Activate(ProfileRow row)
    {
        if (_syncingCheck) return;
        if (string.Equals(row.Descriptor.Id, _tentativeId, StringComparison.OrdinalIgnoreCase)) return;

        _tentativeId = row.Descriptor.Id;
        ApplyTentative();
        UpdateCheckMarks();
    }

    /// <summary>Moves the "+" without rebuilding rows or touching the read-only current box.</summary>
    private void UpdateCheckMarks()
    {
        _syncingCheck = true;
        try
        {
            foreach (ListViewItem item in _profiles.Items)
            {
                if (item.Tag is not ProfileRow row) continue;
                var mark = row.IsTentative ? CheckedMark : string.Empty;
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

    private void OnOk(object? sender, EventArgs e)
    {
        // Only OK promotes the tentative selection; Cancel leaves the active profile untouched.
        SelectedProfileId = _tentativeId;
        DialogResult = DialogResult.OK;
        Close();
    }

    private int IndexOfTentative()
    {
        for (var i = 0; i < _profiles.Items.Count; i++)
        {
            if (_profiles.Items[i].Tag is ProfileRow row && row.IsTentative)
            {
                return i;
            }
        }

        return -1;
    }

    private static string ResolveTentativeId(string currentProfileId)
    {
        foreach (var descriptor in GamePluginRegistry.Descriptors)
        {
            if (string.Equals(descriptor.Id, currentProfileId, StringComparison.OrdinalIgnoreCase))
            {
                return descriptor.Id;
            }
        }

        return GamePluginRegistry.Descriptors.Count > 0 ? GamePluginRegistry.Descriptors[0].Id : string.Empty;
    }

    private static string DisplayNameOf(string id)
    {
        foreach (var descriptor in GamePluginRegistry.Descriptors)
        {
            if (string.Equals(descriptor.Id, id, StringComparison.OrdinalIgnoreCase))
            {
                return descriptor.DisplayName;
            }
        }

        return id;
    }

    private static bool IsStandard(GamePluginDescriptor descriptor) =>
        string.Equals(descriptor.Id, StandardId, StringComparison.OrdinalIgnoreCase);

    private enum SortField
    {
        Name,
        Id,
    }

    private sealed class ProfileRow(GamePluginDescriptor descriptor)
    {
        public GamePluginDescriptor Descriptor { get; } = descriptor;

        /// <summary>Tentative ("+") selection; assigned by the dialog when the row is clicked.</summary>
        public bool IsTentative { get; set; }
    }
}
