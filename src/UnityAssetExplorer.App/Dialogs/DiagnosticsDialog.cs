using System.Globalization;
using System.Text;
using System.Text.Json;
using UnityAssetExplorer.App.Ui;
using UnityAssetExplorer.Core.Diagnostics;

namespace UnityAssetExplorer.App.Dialogs;

/// <summary>
/// Flat diagnostic log: sequence, local timestamp, severity, thread and the complete
/// exception/message body. The detail pane shows the selected item in full and is copyable.
/// The dialog is only a view over an already-captured snapshot: sorting, copy and JSON export are
/// read-only operations and never touch the live session bag.
/// </summary>
internal sealed class DiagnosticsDialog : Form
{
    private readonly Font _detailFont = new("Consolas", 9f);
    private readonly Diagnostic[] _diagnostics;
    private readonly TraceEvent[] _trace;
    private readonly int[] _order;

    /// <param name="diagnostics">Session and host diagnostics, already snapshotted by the caller.</param>
    /// <param name="trace">Optional pipeline timeline exported and merged alongside the diagnostics.</param>
    public DiagnosticsDialog(IReadOnlyList<Diagnostic> diagnostics, IReadOnlyCollection<TraceEvent>? trace = null)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        _diagnostics = [.. diagnostics];
        _trace = trace is null ? [] : [.. trace];
        Icon = AppIcon.Value;
        Text = AppI18n.T("app.dialog.diagnostics");
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(1120, 600);
        MinimumSize = new Size(680, 360);

        var list = new ListView
        {
            Dock = DockStyle.Fill,
            VirtualMode = true,
            View = View.Details,
            FullRowSelect = true,
            HideSelection = false,
            MultiSelect = false,
            BackColor = SystemColors.Window,
        };
        list.Columns.AddRange([
            new ColumnHeader { Text = AppI18n.T("app.diagnostics.time"), Width = 165 },
            new ColumnHeader { Text = AppI18n.T("app.diagnostics.severity"), Width = 80 },
            new ColumnHeader { Text = AppI18n.T("app.diagnostics.thread"), Width = 70 },
            new ColumnHeader { Text = AppI18n.T("app.diagnostics.message"), Width = 1200 },
        ]);

        var detail = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            WordWrap = false,
            ScrollBars = ScrollBars.Both,
            BackColor = SystemColors.Window,
            BorderStyle = BorderStyle.FixedSingle,
            Font = _detailFont,
        };

        // The visible row maps to the original diagnostic index through _order, so the JSON export
        // and the detail pane always agree on which finding is selected.
        _order = [.. Enumerable.Range(0, _diagnostics.Length)];
        SetVirtualSize(list, _order.Length);

        list.RetrieveVirtualItem += (_, args) =>
        {
            if ((uint)args.ItemIndex >= (uint)_order.Length)
            {
                args.Item = new ListViewItem();
                return;
            }

            var diagnostic = _diagnostics[_order[args.ItemIndex]];
            var item = new ListViewItem([
                diagnostic.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
                diagnostic.Severity.ToString(),
                diagnostic.ThreadId.ToString(CultureInfo.InvariantCulture),
                FirstLine(diagnostic.Message),
            ]);
            // The full body (message + exception + repeat count) is the tooltip; the column stays
            // one line so the grid remains scannable. No text is dropped from the dialog.
            item.ToolTipText = Body(diagnostic);
            args.Item = item;
        };
        list.ShowItemToolTips = true;

        var copy = new Button { Text = AppI18n.T("app.diagnostics.copy"), Dock = DockStyle.Right, Width = 90 };
        copy.Click += (_, _) =>
        {
            if (detail.TextLength == 0) return;
            try { Clipboard.SetText(detail.Text); }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                // Clipboard can be temporarily locked by another process; the text stays selectable.
            }
        };

        var export = new Button { Text = AppI18n.T("app.diagnostics.exportJson"), Dock = DockStyle.Right, Width = 110 };
        export.Click += (_, _) => ExportJson(diagnostics.Count);

        var detailHeader = new Panel { Dock = DockStyle.Top, Height = 30 };
        detailHeader.Controls.Add(new Label
        {
            Text = AppI18n.T("app.diagnostics.selected"),
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(4, 0, 0, 0),
        });
        detailHeader.Controls.Add(copy);
        detailHeader.Controls.Add(export);

        list.SelectedIndexChanged += (_, _) =>
        {
            detail.Text = SelectedBody(list.SelectedIndices);
            detail.SelectionStart = 0;
            detail.SelectionLength = 0;
        };

        // Selecting a row must never guess an index past the snapshot: both the virtual size and
        // the selected index are validated against _order, so a shrink during a refresh cannot throw.
        list.Resize += (_, _) => SetVirtualSize(list, _order.Length);

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            SplitterWidth = 6,
            Panel1MinSize = 120,
            Panel2MinSize = 100,
        };
        split.Panel1.Controls.Add(list);
        split.Panel2.Controls.Add(detail);
        split.Panel2.Controls.Add(detailHeader);

        var close = new Button { Text = AppI18n.T("common.close"), DialogResult = DialogResult.OK, Dock = DockStyle.Right, Width = 90 };
        var buttons = new Panel { Dock = DockStyle.Bottom, Height = 38, Padding = new Padding(4) };
        buttons.Controls.Add(close);
        AcceptButton = close;
        CancelButton = close;
        Controls.Add(split);
        Controls.Add(buttons);
        Shown += (_, _) =>
        {
            split.SplitterDistance = Math.Clamp(split.Height * 2 / 3,
                split.Panel1MinSize, Math.Max(split.Panel1MinSize,
                    split.Height - split.Panel2MinSize - split.SplitterWidth));
            SetVirtualSize(list, _order.Length);
        };

        // Keep the list alive for the closures above and dispose it with the form.
        _list = list;
    }

    private readonly ListView _list;

    /// <summary>
    /// Takes the list explicitly: the constructor calls this before the <see cref="_list"/> field is
    /// assigned, so reading the field here would be a null dereference.
    /// </summary>
    private static void SetVirtualSize(ListView list, int count)
    {
        // VirtualListSize must stay consistent with RetrieveVirtualItem's bounds check; a count of 0
        // is valid and keeps the empty dialog from raising a virtual-list exception.
        list.VirtualListSize = Math.Max(0, count);
    }

    private string SelectedBody(ListView.SelectedIndexCollection selected) =>
        selected.Count == 0 || (uint)selected[0] >= (uint)_order.Length
            ? string.Empty
            : Body(_diagnostics[_order[selected[0]]]);

    /// <summary>
    /// Never hides the message behind the exception: the body always starts with the message and
    /// appends the full exception when one exists, matching <see cref="Diagnostic.DetailText"/>.
    /// </summary>
    private static string Body(Diagnostic diagnostic)
    {
        var builder = new StringBuilder(diagnostic.DetailText);
        if (!string.IsNullOrEmpty(diagnostic.File) || diagnostic.Offset >= 0)
        {
            builder.Append(Environment.NewLine)
                .Append(AppI18n.T("app.diagnostics.at"))
                .Append(' ')
                .Append(diagnostic.File ?? AppI18n.T("common.unknown"));
            if (diagnostic.Offset >= 0) builder.Append(" @0x").Append(diagnostic.Offset.ToString("X", CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }

    private static string FirstLine(string message)
    {
        var newline = message.AsSpan().IndexOfAny('\r', '\n');
        return newline < 0 ? message : message[..newline];
    }

    /// <summary>
    /// Exports the whole snapshot (not just visible rows) through the Core reporter. File and
    /// serialization failures are reported in place, never unhandled.
    /// </summary>
    private void ExportJson(int diagnosticCount)
    {
        using var dialog = new SaveFileDialog
        {
            Filter = AppI18n.T("app.diagnostics.jsonFilter"),
            DefaultExt = "json",
            FileName = $"diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.json",
            RestoreDirectory = true,
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            DiagnosticReport.WriteJsonFile(dialog.FileName, _diagnostics, _trace);
            MessageBox.Show(this, AppI18n.T("app.diagnostics.exportDone",
                    dialog.FileName, diagnosticCount, _trace.Length),
                AppI18n.T("app.diagnostics.exportComplete"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or
            ArgumentException or JsonException)
        {
            MessageBox.Show(this, AppI18n.T("app.diagnostics.exportFailed", ex.Message),
                AppI18n.T("app.diagnostics.exportFailedTitle"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _detailFont.Dispose();
        }

        base.Dispose(disposing);
    }
}
