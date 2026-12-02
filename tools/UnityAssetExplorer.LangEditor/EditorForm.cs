using System.Globalization;
using UnityAssetExplorer.I18n;

namespace UnityAssetExplorer.LangEditor;

internal sealed class EditorForm : Form
{
    private readonly TextBox _path = new() { Dock = DockStyle.Fill, ReadOnly = true };
    private readonly TextBox _guid = new() { Dock = DockStyle.Fill };
    private readonly TextBox _name = new() { Dock = DockStyle.Fill };
    private readonly TextBox _version = new() { Dock = DockStyle.Fill };
    private readonly TextBox _key = new() { Dock = DockStyle.Fill };
    private readonly TextBox _value = new()
    {
        Dock = DockStyle.Fill,
        Multiline = true,
        ScrollBars = ScrollBars.Vertical,
        AcceptsReturn = true,
    };
    private readonly ListView _list = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        MultiSelect = false,
        HideSelection = false,
        UseCompatibleStateImageBehavior = false,
    };
    private readonly SortedDictionary<string, string> _entries = new(StringComparer.Ordinal);
    private string? _filePath;

    public EditorForm()
    {
        Text = "UnityAssetExplorer Language File Editor";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1000, 680);
        MinimumSize = new Size(760, 500);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

        _list.Columns.Add(new ColumnHeader { Text = "Key", Width = 300 });
        _list.Columns.Add(new ColumnHeader { Text = "Value", Width = 620 });
        _list.SelectedIndexChanged += (_, _) => SelectCurrent();

        var metadata = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 4,
            RowCount = 4,
            Padding = new Padding(8),
        };
        metadata.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        metadata.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        metadata.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        metadata.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        for (var row = 0; row < 4; row++) metadata.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        metadata.Controls.Add(new Label { Text = "File", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        metadata.Controls.Add(_path, 1, 0);
        metadata.SetColumnSpan(_path, 3);
        metadata.Controls.Add(new Label { Text = "GUID", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        metadata.Controls.Add(_guid, 1, 1);
        metadata.Controls.Add(new Label { Text = "Name", AutoSize = true, Anchor = AnchorStyles.Left }, 2, 1);
        metadata.Controls.Add(_name, 3, 1);
        metadata.Controls.Add(new Label { Text = "Version", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        metadata.Controls.Add(_version, 1, 2);
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(8, 0, 8, 6),
        };
        var newButton = new Button { Text = "New", AutoSize = true };
        var open = new Button { Text = "Open...", AutoSize = true };
        var saveAs = new Button { Text = "Save As...", AutoSize = true };
        var save = new Button { Text = "Save", AutoSize = true };
        newButton.Click += (_, _) => NewFile();
        open.Click += (_, _) => OpenFile();
        saveAs.Click += (_, _) => SaveFileAs();
        save.Click += (_, _) => SaveCurrent();
        buttons.Controls.AddRange([newButton, open, saveAs, save]);

        var editor = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 160,
            ColumnCount = 2,
            RowCount = 3,
            Padding = new Padding(8),
        };
        editor.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        editor.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        editor.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        editor.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        editor.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        editor.Controls.Add(new Label { Text = "Key", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        editor.Controls.Add(_key, 1, 0);
        editor.Controls.Add(new Label { Text = "Value", AutoSize = true, Anchor = AnchorStyles.Top }, 0, 1);
        editor.Controls.Add(_value, 1, 1);
        var entryButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
        };
        var add = new Button { Text = "Add / Update", AutoSize = true };
        var remove = new Button { Text = "Remove", AutoSize = true };
        add.Click += (_, _) => AddOrUpdate();
        remove.Click += (_, _) => RemoveCurrent();
        entryButtons.Controls.AddRange([add, remove]);
        editor.Controls.Add(entryButtons, 1, 2);

        var statusStrip = new StatusStrip();
        _statusLabel = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        statusStrip.Items.Add(_statusLabel);

        // WinForms docks controls in reverse child-index order. Add the Fill list first so it is
        // docked last and receives only the space left by the fixed top/bottom panels; adding it
        // last makes it consume the whole client area and the panels overlap its ends.
        Controls.Add(_list);
        Controls.Add(buttons);
        Controls.Add(metadata);
        Controls.Add(editor);
        Controls.Add(statusStrip);
        NewFile();
    }

    private readonly ToolStripStatusLabel _statusLabel;

    private void NewFile()
    {
        _filePath = null;
        _path.Text = "(new file)";
        _guid.Text = Guid.NewGuid().ToString("D");
        _name.Text = "New language";
        _version.Text = (typeof(EditorForm).Assembly.GetName().Version ?? new Version(0, 3, 0)).ToString();
        _entries.Clear();
        RefreshList();
        SetStatus("New language file.");
    }

    private void OpenFile()
    {
        using var dialog = new OpenFileDialog
        {
            Filter = "Language files (*.ulang)|*.ulang|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        LoadFile(dialog.FileName);
    }

    private void LoadFile(string path)
    {
        try
        {
            var file = LanguageFile.Load(path);
            _filePath = Path.GetFullPath(path);
            _path.Text = _filePath;
            _guid.Text = file.Info.Id.ToString("D");
            _name.Text = file.Info.DisplayName;
            _version.Text = file.Info.RecommendedVersion.ToString();
            _entries.Clear();
            foreach (var key in file.Keys) _entries[key] = file.GetValue(key);
            RefreshList();
            SetStatus($"{_entries.Count} entries.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException)
        {
            MessageBox.Show(this, ex.Message, "Open language file", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void SaveFileAs()
    {
        using var dialog = new SaveFileDialog
        {
            Filter = "Language files (*.ulang)|*.ulang|All files (*.*)|*.*",
            DefaultExt = "ulang",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = _filePath is null ? "language.ulang" : Path.GetFileName(_filePath),
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        SaveFile(dialog.FileName);
    }

    private void SaveCurrent()
    {
        if (_filePath is null)
        {
            SaveFileAs();
            return;
        }
        SaveFile(_filePath);
    }

    private void SaveFile(string path)
    {
        try
        {
            if (!Guid.TryParse(_guid.Text, out var id)) throw new FormatException("Invalid GUID.");
            if (!Version.TryParse(_version.Text, out var version)) throw new FormatException("Invalid version.");
            if (string.IsNullOrWhiteSpace(_name.Text)) throw new InvalidDataException("Display name cannot be empty.");
            LanguageFileWriter.Save(path, id, _name.Text.Trim(), version, _entries);
            _filePath = Path.GetFullPath(path);
            _path.Text = _filePath;
            SetStatus($"Saved {_entries.Count} entries to {_filePath}.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or FormatException or NotSupportedException)
        {
            MessageBox.Show(this, ex.Message, "Save language file", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void AddOrUpdate()
    {
        try
        {
            var key = _key.Text.Trim();
            LanguageFileWriter.ValidateKey(key);
            _entries[key] = _value.Text;
            RefreshList();
            SelectKey(key);
            SetStatus("Entry added or updated. Save to write the file.");
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
        {
            MessageBox.Show(this, ex.Message, "Language entry", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void RemoveCurrent()
    {
        var key = _key.Text.Trim();
        if (key.Length == 0 || !_entries.Remove(key)) return;
        RefreshList();
        _key.Clear();
        _value.Clear();
        SetStatus("Entry removed. Save to write the file.");
    }

    private void RefreshList()
    {
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            foreach (var pair in _entries)
                _list.Items.Add(new ListViewItem([pair.Key, pair.Value.Replace('\n', ' ').Replace('\r', ' ')]));
        }
        finally
        {
            _list.EndUpdate();
        }
    }

    private void SelectCurrent()
    {
        if (_list.SelectedItems.Count != 1) return;
        var key = _list.SelectedItems[0].Text;
        if (!_entries.TryGetValue(key, out var value)) return;
        _key.Text = key;
        _value.Text = value;
    }

    private void SelectKey(string key)
    {
        for (var i = 0; i < _list.Items.Count; i++)
        {
            if (!string.Equals(_list.Items[i].Text, key, StringComparison.Ordinal)) continue;
            _list.Items[i].Selected = true;
            _list.Items[i].EnsureVisible();
            return;
        }
    }

    private void SetStatus(string text) => _statusLabel.Text = text;
}
