using UnityAssetExplorer.Core.Assets.GameObject;
using UnityAssetExplorer.Native.Runtime;

namespace UnityAssetExplorer.App.Ui;

/// <summary>
/// Virtualized scene tree. Only visible rows materialize as native list items; roots and expanded
/// children remain lightweight descriptors. This keeps large hierarchies responsive instead of
/// inserting hundreds of thousands of TreeNodes on the UI thread.
/// </summary>
/// <remarks>
/// Rows are owner drawn so indent guides are pixel based instead of tab characters: one expand box
/// per depth, a short elbow from the box to the label, and vertical trunks that continue down while
/// an ancestor still has a later sibling in view. The native Explorer theme and selection are kept,
/// so the result stays close to <see cref="TreeView"/>. The only Win32 message is
/// <c>LVM_SETITEMSPACING</c>, needed to make the virtual row height match the drawing.
/// </remarks>
internal sealed class VirtualTreeView : ListView
{
    private static readonly Color GuideLight = Color.FromArgb(200, 200, 200);
    private static readonly Color GuideDark = Color.FromArgb(140, 140, 140);

    private readonly List<Row> _rows = [];
    private readonly HashSet<HierarchyNode> _expanded = new(ReferenceEqualityComparer.Instance);
    private readonly Pen _guidePen = new(GuideLight);
    private readonly Pen _guidePenFocused = new(GuideDark);
    private readonly Point[] _markerPoints = new Point[3];
    private int _suppressSelection;
    private long _lastPointerToggle;
    private int _rowHeight = -1;

    public VirtualTreeView()
    {
        View = View.Details;
        HeaderStyle = ColumnHeaderStyle.None;
        VirtualMode = true;
        FullRowSelect = true;
        HideSelection = false;
        MultiSelect = false;
        OwnerDraw = true;
        UseCompatibleStateImageBehavior = false;
        BorderStyle = BorderStyle.FixedSingle;
        BackColor = SystemColors.Window;
        Columns.Add(new ColumnHeader { Text = AppI18n.T("app.tab.hierarchy"), Width = 600 });
        RetrieveVirtualItem += OnRetrieveVirtualItem;
        ItemSelectionChanged += (_, _) => RaiseSelectionChanged();
        DrawItem += OnDrawItem;
        DrawSubItem += OnDrawSubItem;
        MouseClick += OnMouseClick;
        MouseDoubleClick += OnMouseDoubleClick;
        KeyDown += OnKeyDown;
        Resize += (_, _) => Columns[0].Width = Math.Max(80, ClientSize.Width - 4);
        ApplyRowHeight();
    }

    public event EventHandler? SelectionChanged;

    public HierarchyNode? SelectedNode { get; private set; }

    public void SetRoots(IReadOnlyList<HierarchyNode> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);
        _suppressSelection++;
        try
        {
            _rows.Clear();
            _expanded.Clear();
            SelectedNode = null;
            SelectedIndices.Clear();
            BeginUpdate();
            try
            {
                for (var i = 0; i < roots.Count; i++)
                {
                    var root = roots[i];
                    _rows.Add(CreateRow(root, 0, false, root.Children.Count > 0, Trunk.Empty,
                        i == roots.Count - 1));
                }

                VirtualListSize = _rows.Count;
            }
            finally
            {
                EndUpdate();
            }
        }
        finally
        {
            _suppressSelection--;
        }

        Invalidate();
    }

    public void ClearHierarchy()
    {
        _suppressSelection++;
        try
        {
            _rows.Clear();
            _expanded.Clear();
            SelectedNode = null;
            SelectedIndices.Clear();
            VirtualListSize = 0;
        }
        finally
        {
            _suppressSelection--;
        }
    }

    /// <summary>Expands every ancestor, selects the final node and scrolls it into view.</summary>
    public bool SelectPath(IReadOnlyList<HierarchyNode> path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Count == 0)
        {
            return false;
        }

        var index = -1;
        for (var i = 0; i < path.Count - 1; i++)
        {
            // The path is an ancestor chain, so each child row is at or after its parent's row.
            // Forward scanning keeps a deep path linear instead of rescanning the whole list.
            index = IndexOf(path[i], index + 1);
            if (index < 0)
            {
                return false;
            }

            ExpandAt(index);
        }

        var target = IndexOf(path[^1], index + 1);
        if (target < 0)
        {
            return false;
        }

        _suppressSelection++;
        try
        {
            SelectedIndices.Clear();
            SelectedIndices.Add(target);
        }
        finally
        {
            _suppressSelection--;
        }

        SelectedNode = path[^1];
        EnsureVisible(target);
        Focus();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private int Scale(int value) => Math.Max(1, (int)Math.Round(value * (DeviceDpi > 0 ? DeviceDpi : 96) / 96d));

    /// <summary>One depth step contains the expand box plus its elbow.</summary>
    private int IndentWidth => Math.Max(10, Scale(14));

    private int ExpandBoxSize => Math.Max(6, Scale(9));

    private int LabelGap => Math.Max(2, Scale(3));

    private const TextFormatFlags LabelFlags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
        TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.Left |
        TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping;

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        ApplyRowHeight();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyRowHeight();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        _rowHeight = -1;
        ApplyRowHeight();
        Invalidate();
    }

    private void ApplyRowHeight()
    {
        if (!IsHandleCreated)
        {
            return;
        }

        // A virtual list asks win32 for each row height, so native spacing must follow the
        // owner-drawn text height. The requested spacing is in physical pixels.
        var font = Font;
        var height = TextRenderer.MeasureText("Xg", font, Size.Empty, TextFormatFlags.NoPadding).Height +
            Scale(4);
        if (height == _rowHeight)
        {
            return;
        }

        _ = RuntimeInterop.SetListViewRowSpacing(Handle, height);
        _rowHeight = height;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _guidePen.Dispose();
            _guidePenFocused.Dispose();
        }

        base.Dispose(disposing);
    }

    private void OnRetrieveVirtualItem(object? sender, RetrieveVirtualItemEventArgs e)
    {
        // Display text comes from DrawItem; the item only anchors the row for win32.
        e.Item = new ListViewItem(string.Empty);
    }

    private void OnDrawItem(object? sender, DrawListViewItemEventArgs e)
    {
        if ((uint)e.ItemIndex >= (uint)_rows.Count || e.Item is null)
        {
            return;
        }

        var row = _rows[e.ItemIndex];
        var selected = e.Item.Selected;
        var rowBounds = new Rectangle(ClientRectangle.Left, e.Bounds.Top,
            Math.Max(0, ClientSize.Width - 1), Math.Max(1, e.Bounds.Height));

        e.Graphics.FillRectangle(SystemBrushes.Window, rowBounds);
        if (selected)
        {
            e.Graphics.FillRectangle(SystemBrushes.Highlight, rowBounds);
        }

        var pen = selected && !Focused ? _guidePen : _guidePenFocused;
        DrawGuides(e.Graphics, row, rowBounds, pen);
        DrawExpandBox(e.Graphics, row, rowBounds);

        var textLeft = rowBounds.Left + IndentWidth * (row.Depth + 1) + LabelGap;
        TextRenderer.DrawText(e.Graphics, row.Node.Name, Font,
            new Rectangle(textLeft, rowBounds.Top, Math.Max(0, rowBounds.Right - textLeft), rowBounds.Height),
            selected ? SystemColors.HighlightText : SystemColors.WindowText, LabelFlags);    }

    private void OnDrawSubItem(object? sender, DrawListViewSubItemEventArgs e)
    {
        // DrawItem already paints the single column; skip the default text pass on top of it.
        if (e.ColumnIndex != 0)
        {
            e.DrawDefault = true;
        }
    }

    private void DrawGuides(Graphics graphics, in Row row, Rectangle bounds, Pen pen)
    {
        if (row.Depth == 0)
        {
            return;
        }

        var indent = IndentWidth;
        var center = bounds.Top + bounds.Height / 2;

        // Trunks of ancestors that still have a later sibling in view. The chain head is the parent
        // column, so it is collected into the drawing order once per row (O(depth), no allocation).
        var levels = row.Depth - 1;
        if (levels > 0)
        {
            // The chain head is the nearest ancestor column; level 0 is the outermost ancestor.
            var node = row.Trunks;
            for (var level = levels - 1; level >= 0 && node is not null; level--)
            {
                if (node.Continues)
                {
                    var x = bounds.Left + indent * level + indent / 2;
                    graphics.DrawLine(pen, x, bounds.Top, x, bounds.Bottom);
                }

                node = node.Parent;
            }
        }

        // Elbow of this row: the last child bends up into the box, others continue straight down.
        var elbowX = bounds.Left + indent * (row.Depth - 1) + indent / 2;
        graphics.DrawLine(pen, elbowX, bounds.Top, elbowX, row.IsLast ? center : bounds.Bottom);

        // Horizontal stub from the trunk to the node marker, like the native tree connector.
        var stubRight = bounds.Left + indent * row.Depth;
        graphics.DrawLine(pen, elbowX, center, stubRight, center);
    }

    private void DrawExpandBox(Graphics graphics, in Row row, Rectangle bounds)
    {
        if (!row.HasChildren)
        {
            return;
        }

        // Themed TreeView on Vista+ uses a small triangle, not the classic +/-, so the marker is
        // drawn with a solid triangle to match the current shell look.
        var indent = IndentWidth;
        var size = ExpandBoxSize;
        var box = new Rectangle(bounds.Left + indent * row.Depth + (indent - size) / 2,
            bounds.Top + (bounds.Height - size) / 2, size, size);
        var mid = box.Top + size / 2;
        var left = box.Left + size / 4;
        var right = box.Right - size / 4;

        if (row.Expanded)
        {
            // ▼ : apex at the bottom, base on top.
            _markerPoints[0] = new Point(left, box.Top + size / 4);
            _markerPoints[1] = new Point(right, box.Top + size / 4);
            _markerPoints[2] = new Point(box.Left + size / 2, box.Bottom - size / 4);
            graphics.FillPolygon(SystemBrushes.ControlText, _markerPoints);
        }
        else
        {
            // ► : apex at the right, base on the left.
            _markerPoints[0] = new Point(box.Left + size / 4, box.Top + size / 4);
            _markerPoints[1] = new Point(box.Left + size / 4, box.Bottom - size / 4);
            _markerPoints[2] = new Point(box.Right - size / 4, mid);
            graphics.FillPolygon(SystemBrushes.ControlText, _markerPoints);
        }
    }

    private Rectangle GetExpandBoxBounds(in Row row, int top, int height)
    {
        var indent = IndentWidth;
        var size = ExpandBoxSize;
        return new Rectangle(ClientRectangle.Left + indent * row.Depth + (indent - size) / 2,
            top + (height - size) / 2, size, size);
    }

    private void OnMouseClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        var index = HitTest(e.Location).Item?.Index ?? -1;
        if ((uint)index >= (uint)_rows.Count)
        {
            return;
        }

        var row = _rows[index];
        if (!row.HasChildren)
        {
            return;
        }

        var bounds = GetItemRect(index);
        if (bounds.Width <= 0)
        {
            return;
        }

        // Only the expand box toggles; the label keeps the native select/double-click behaviour.
        if (GetExpandBoxBounds(row, bounds.Top, bounds.Height).Contains(e.Location))
        {
            ToggleFromPointer(index);
        }
    }

    private void OnMouseDoubleClick(object? sender, MouseEventArgs e)
    {
        var index = HitTest(e.Location).Item?.Index ?? -1;
        ToggleFromPointer(index);
    }

    private void ToggleFromPointer(int index)
    {
        // A double-click also raises two MouseClick events. Ignore the second pointer toggle;
        // keyboard toggles deliberately bypass this debounce.
        var now = Environment.TickCount64;
        if (now - _lastPointerToggle < 250)
        {
            return;
        }

        _lastPointerToggle = now;
        Toggle(index);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        var index = SelectedIndices.Count == 0 ? -1 : SelectedIndices[0];
        if (index < 0 || (uint)index >= (uint)_rows.Count)
        {
            return;
        }

        var row = _rows[index];
        switch (e.KeyCode)
        {
            case Keys.Right when row.HasChildren:
                if (!row.Expanded) ExpandAt(index);
                else if ((uint)(index + 1) < (uint)_rows.Count && _rows[index + 1].Depth > row.Depth)
                    Select(index + 1);
                e.Handled = true;
                break;
            case Keys.Left:
                if (row.Expanded)
                {
                    CollapseAt(index);
                }
                else
                {
                    Select(ParentIndex(index));
                }

                e.Handled = true;
                break;
            case Keys.Enter:
            case Keys.Space:
                Toggle(index);
                e.Handled = true;
                e.SuppressKeyPress = true;
                break;
        }
    }

    private void Toggle(int index)
    {
        if ((uint)index >= (uint)_rows.Count || !_rows[index].HasChildren)
        {
            return;
        }

        if (_rows[index].Expanded) CollapseAt(index);
        else ExpandAt(index);
    }

    private void ExpandAt(int index)
    {
        if ((uint)index >= (uint)_rows.Count)
        {
            return;
        }

        var row = _rows[index];
        if (row.Expanded || !row.HasChildren)
        {
            return;
        }

        _expanded.Add(row.Node);
        var children = new List<Row>(row.Node.Children.Count);
        for (var i = 0; i < row.Node.Children.Count; i++)
        {
            AppendVisible(row.Node.Children[i], row.Depth + 1, row.Trunks,
                i == row.Node.Children.Count - 1, children);
        }

        BeginUpdate();
        try
        {
            _rows[index] = row with { Expanded = true };
            _rows.InsertRange(index + 1, children);
            VirtualListSize = _rows.Count;
        }
        finally
        {
            EndUpdate();
        }
    }

    private void CollapseAt(int index)
    {
        if ((uint)index >= (uint)_rows.Count)
        {
            return;
        }

        var row = _rows[index];
        if (!row.Expanded)
        {
            return;
        }

        _expanded.Remove(row.Node);
        var end = index + 1;
        while ((uint)end < (uint)_rows.Count && _rows[end].Depth > row.Depth)
        {
            end++;
        }

        var selected = SelectedIndices.Count == 0 ? -1 : SelectedIndices[0];
        BeginUpdate();
        try
        {
            _rows.RemoveRange(index + 1, end - index - 1);
            _rows[index] = row with { Expanded = false };
            VirtualListSize = _rows.Count;
            if (selected > index)
            {
                Select(index);
            }
        }
        finally
        {
            EndUpdate();
        }
    }

    private void AppendVisible(HierarchyNode root, int depth, Trunk ancestors, bool isLast, List<Row> target)
    {
        // Iterative preorder: a deep hierarchy must not consume the UI thread's call stack.
        // The trunk chain holds one node per ancestor column so connectors stay visible without
        // materializing nodes or building prefix strings; it is exact at any depth.
        var pending = new Stack<(HierarchyNode Node, int Depth, Trunk Ancestors, bool IsLast)>();
        pending.Push((root, depth, ancestors, isLast));
        while (pending.TryPop(out var item))
        {
            var expanded = _expanded.Contains(item.Node);
            target.Add(CreateRow(item.Node, item.Depth, expanded, item.Node.Children.Count > 0, item.Ancestors,
                item.IsLast));
            if (!expanded)
            {
                continue;
            }

            // The parent's own column continues only when it has a later sibling in view.
            var childTrunks = item.Depth == 0
                ? item.Ancestors
                : item.Ancestors.Push(parentContinues: !item.IsLast);
            var children = item.Node.Children;
            for (var i = children.Count - 1; i >= 0; i--)
            {
                pending.Push((children[i], item.Depth + 1, childTrunks, i == children.Count - 1));
            }
        }
    }

    private int IndexOf(HierarchyNode node, int start)
    {
        for (var i = Math.Max(0, start); i < _rows.Count; i++)
        {
            if (ReferenceEquals(_rows[i].Node, node))
            {
                return i;
            }
        }

        return -1;
    }

    private int ParentIndex(int index)
    {
        if ((uint)index >= (uint)_rows.Count)
        {
            return -1;
        }

        var depth = _rows[index].Depth;
        for (var i = index - 1; i >= 0; i--)
        {
            if (_rows[i].Depth < depth)
            {
                return i;
            }
        }

        return -1;
    }

    private void Select(int index)
    {
        if ((uint)index >= (uint)_rows.Count)
        {
            return;
        }

        SelectedIndices.Clear();
        SelectedIndices.Add(index);
        EnsureVisible(index);
    }

    private void RaiseSelectionChanged()
    {
        if (_suppressSelection != 0)
        {
            return;
        }

        var index = SelectedIndices.Count == 0 ? -1 : SelectedIndices[0];
        SelectedNode = (uint)index < (uint)_rows.Count ? _rows[index].Node : null;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private static Row CreateRow(HierarchyNode node, int depth, bool expanded, bool hasChildren,
        Trunk trunks, bool isLast) =>
        new(node, depth, expanded, hasChildren, trunks, isLast);

    private readonly record struct Row(HierarchyNode Node, int Depth, bool Expanded, bool HasChildren,
        Trunk Trunks, bool IsLast);

    /// <summary>
    /// Immutable chain of ancestor columns, one node per level, newest at the head. Each node records
    /// whether its column keeps drawing below the owning row because that ancestor has a later
    /// sibling. Siblings share the head, so no two rows alias different columns.
    /// </summary>
    private sealed class Trunk(Trunk? parent, bool continues)
    {
        public static readonly Trunk Empty = new(null, false);

        public Trunk? Parent { get; } = parent;

        /// <summary>True when the trunk at this level continues below the owning row.</summary>
        public bool Continues { get; } = continues;

        public Trunk Push(bool parentContinues) => new(this, parentContinues);
    }
}
