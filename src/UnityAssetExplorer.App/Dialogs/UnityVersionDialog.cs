using System.Globalization;
using UnityAssetExplorer.App.Ui;

namespace UnityAssetExplorer.App.Dialogs;

/// <summary>One Unity version observed in the current session, with the number of files using it.</summary>
internal readonly record struct LoadedUnityVersion(string Version, int Files);

/// <summary>
/// Session-only Unity version override. The loaded versions are read-only information; the value
/// applies to the next load and is deliberately not stored in settings. A game plugin with a fixed
/// version shows that value read-only instead.
/// </summary>
internal sealed class UnityVersionDialog : Form
{
    private readonly TextBox _version;
    private readonly Button _useFileVersion;

    public UnityVersionDialog(string? currentOverride, string? fixedVersion,
        IReadOnlyList<LoadedUnityVersion> loadedVersions)
    {
        IsFixed = fixedVersion is not null;

        Icon = AppIcon.Value;
        Text = "Custom Unity Version";
        FormBorderStyle = FormBorderStyle.Sizable;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(620, 470);
        MinimumSize = new Size(520, 380);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 6,
            Padding = new Padding(14, 12, 14, 12),
        };
        root.ColumnStyles.Add(new(SizeType.Percent, 100));
        root.RowStyles.Add(new(SizeType.AutoSize));     // loaded label
        root.RowStyles.Add(new(SizeType.Absolute, 150)); // loaded list
        root.RowStyles.Add(new(SizeType.AutoSize));     // version label
        root.RowStyles.Add(new(SizeType.Absolute, 34)); // version box
        root.RowStyles.Add(new(SizeType.Percent, 100)); // hint
        root.RowStyles.Add(new(SizeType.Absolute, 46)); // buttons

        var loadedLabel = new Label
        {
            Text = loadedVersions.Count == 0
                ? "Loaded Unity versions (no files are loaded)"
                : "Loaded Unity versions",
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 6),
        };

        var loaded = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            UseCompatibleStateImageBehavior = false,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 0, 0, 10),
        };
        loaded.Columns.Add(new ColumnHeader { Text = "Unity version", Width = 360 });
        loaded.Columns.Add(new ColumnHeader { Text = "Files", Width = 100, TextAlign = HorizontalAlignment.Right });
        loaded.BeginUpdate();
        try
        {
            foreach (var item in loadedVersions)
            {
                var row = new ListViewItem(item.Version);
                row.SubItems.Add(item.Files.ToString(CultureInfo.InvariantCulture));
                loaded.Items.Add(row);
            }
        }
        finally
        {
            loaded.EndUpdate();
        }

        var versionLabel = new Label
        {
            Text = IsFixed ? "Version required by the selected game" : "Version for the next load",
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 4),
        };

        _version = new TextBox
        {
            Dock = DockStyle.Fill,
            Text = fixedVersion ?? currentOverride ?? string.Empty,
            ReadOnly = IsFixed,
            BackColor = IsFixed ? SystemColors.Control : SystemColors.Window,
            PlaceholderText = IsFixed ? string.Empty : "Automatic (use the version stored in each file)",
            Margin = new Padding(0, 0, 0, 8),
        };

        var hint = new Label
        {
            Text = IsFixed
                ? $"This game plugin requires Unity {fixedVersion}. The value is read-only and is applied to every load."
                : "Applied to every SerializedFile on the next load; the current session is not changed.\n" +
                  "Leave the box empty to use each file's own version. The value lasts only for this program session\n" +
                  "and is not written to settings.json.",
            AutoSize = true,
            MaximumSize = new Size(570, 0),
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 0, 0, 6),
        };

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
        _useFileVersion = new Button
        {
            Text = "Use file version",
            Size = new Size(116, 30),
            Margin = Padding.Empty,
            Enabled = !IsFixed,
        };
        _useFileVersion.Click += (_, _) => _version.Clear();
        leftButtons.Controls.Add(_useFileVersion);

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
            Text = "Cancel",
            Size = new Size(88, 30),
            Margin = Padding.Empty,
            DialogResult = DialogResult.Cancel,
        };
        var ok = new Button { Text = "OK", Size = new Size(88, 30), Margin = new Padding(8, 0, 0, 0) };
        ok.Click += OnOk;
        rightButtons.Controls.Add(cancel);
        rightButtons.Controls.Add(ok);
        AcceptButton = ok;
        CancelButton = cancel;

        buttons.Controls.Add(leftButtons, 0, 0);
        buttons.Controls.Add(rightButtons, 1, 0);

        root.Controls.Add(loadedLabel, 0, 0);
        root.Controls.Add(loaded, 0, 1);
        root.Controls.Add(versionLabel, 0, 2);
        root.Controls.Add(_version, 0, 3);
        root.Controls.Add(hint, 0, 4);
        root.Controls.Add(buttons, 0, 5);
        Controls.Add(root);
    }

    /// <summary>True when the selected game plugin forces an exact version; callers must not apply OK.</summary>
    public bool IsFixed { get; }

    /// <summary>Trimmed version accepted by OK, or null to use each file's own version.</summary>
    public string? SelectedVersion { get; private set; }

    private void OnOk(object? sender, EventArgs e)
    {
        if (IsFixed)
        {
            SelectedVersion = _version.Text.Trim();
            DialogResult = DialogResult.OK;
            Close();
            return;
        }

        var text = _version.Text.Trim();
        if (text.Length == 0)
        {
            SelectedVersion = null;
            DialogResult = DialogResult.OK;
            Close();
            return;
        }

        if (!TryNormalize(text, out var normalized, out var error))
        {
            MessageBox.Show(this, error, "Unity version", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _version.Focus();
            return;
        }

        SelectedVersion = normalized;
        DialogResult = DialogResult.OK;
        Close();
    }

    /// <summary>
    /// Accepts major.minor.patch with a preserved trailing suffix. The suffix is intentionally
    /// permissive (Unity China uses f1c1; obfuscated builds may add dots or metadata), while the
    /// first three components remain numeric so layout selection still has a stable version.
    /// </summary>
    private static bool TryNormalize(string text, out string normalized, out string? error)
    {
        normalized = text;
        error = null;
        var first = text.IndexOf('.');
        var second = first < 0 ? -1 : text.IndexOf('.', first + 1);
        if (first <= 0 || second <= first + 1 || second == text.Length - 1)
        {
            error = "Enter a Unity version such as 2022.3.62f3.";
            return false;
        }

        if (!TryParseNumber(text.AsSpan(0, first)) ||
            !TryParseNumber(text.AsSpan(first + 1, second - first - 1)))
        {
            error = "Unity major and minor parts must be numeric integers.";
            return false;
        }

        var patchStart = second + 1;
        var digitEnd = patchStart;
        while (digitEnd < text.Length && char.IsAsciiDigit(text[digitEnd])) digitEnd++;
        if (digitEnd == patchStart || !TryParseNumber(text.AsSpan(patchStart, digitEnd - patchStart)))
        {
            error = "The Unity patch part must be a numeric integer.";
            return false;
        }

        if (digitEnd < text.Length)
        {
            // Unity China builds commonly use a second suffix (for example 2022.3.22f1c1),
            // and some obfuscated builds add another dot or metadata. The major/minor/patch
            // above are numeric; the trailing text is preserved verbatim for the loader.
            for (var index = digitEnd; index < text.Length; index++)
            {
                var character = text[index];
                if (!char.IsAsciiLetterOrDigit(character) && character is not ('.' or '-' or '_' or '+'))
                {
                    error = "Use major.minor.patch followed only by letters, digits, '.', '-', '_' or '+'.";
                    return false;
                }
            }
        }

        return true;
    }

    private static bool TryParseNumber(ReadOnlySpan<char> value)
        => value.Length > 0 && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _);
}
