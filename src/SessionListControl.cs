using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed class SessionListControl : Control
{
    private const int HeaderHeight = 34;
    private const int RowHeight = 38;
    private const int CheckboxHitWidth = 34;

    private readonly List<AccountWindow> rows = new List<AccountWindow>();
    private readonly HashSet<AccountWindow> checkedSet = new HashSet<AccountWindow>();
    private readonly VScrollBar vScroll = new VScrollBar();
    private readonly ToolTip toolTip = new ToolTip();
    private int selectedIndex = -1;
    private int scrollOffset;
    private int hoveredIndex = -1;
    private string lastTipText;

    internal event EventHandler SelectionOrCheckChanged;
    internal event EventHandler ItemActivated;

    internal SessionListControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint
            | ControlStyles.UserPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw
            | ControlStyles.Selectable, true);
        UpdateStyles();
        BackColor = WorkspaceTheme.Canvas;
        ForeColor = WorkspaceTheme.Ink;
        AccessibleName = "账号会话";

        vScroll.Dock = DockStyle.Right;
        vScroll.Visible = false;
        vScroll.SmallChange = RowHeight;
        vScroll.Scroll += delegate(object sender, ScrollEventArgs e) {
            scrollOffset = e.NewValue;
            Invalidate();
        };
        Controls.Add(vScroll);
    }

    internal int Count { get { return rows.Count; } }

    internal int CheckedCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < rows.Count; i++)
                if (checkedSet.Contains(rows[i])) count++;
            return count;
        }
    }

    internal AccountWindow SelectedWindow
    {
        get { return (selectedIndex >= 0 && selectedIndex < rows.Count) ? rows[selectedIndex] : null; }
    }

    internal List<AccountWindow> GetCheckedWindows()
    {
        var result = new List<AccountWindow>();
        for (int i = 0; i < rows.Count; i++)
            if (checkedSet.Contains(rows[i])) result.Add(rows[i]);
        return result;
    }

    internal void AddAccount(AccountWindow window, bool isChecked, bool select)
    {
        if (window == null) return;
        rows.Add(window);
        if (isChecked) checkedSet.Add(window);
        if (select) selectedIndex = rows.Count - 1;
        UpdateScrollBar();
        if (select) EnsureVisible(selectedIndex);
        NotifySelectionChanged();
        Invalidate();
    }

    internal void RemoveAccount(AccountWindow window)
    {
        if (window == null) return;
        int idx = rows.IndexOf(window);
        if (idx < 0) return;
        rows.RemoveAt(idx);
        checkedSet.Remove(window);
        if (selectedIndex == idx)
            selectedIndex = rows.Count == 0 ? -1 : Math.Min(idx, rows.Count - 1);
        else if (selectedIndex > idx)
            selectedIndex--;
        hoveredIndex = -1;
        UpdateScrollBar();
        NotifySelectionChanged();
        Invalidate();
    }

    internal void SelectAccount(AccountWindow window)
    {
        int idx = rows.IndexOf(window);
        if (idx < 0) return;
        selectedIndex = idx;
        EnsureVisible(idx);
        NotifySelectionChanged();
        Invalidate();
    }

    internal void NotifyItemChanged(AccountWindow window)
    {
        if (IsDisposed || Disposing) return;
        Invalidate();
    }

    internal void ToggleSelectAll()
    {
        if (rows.Count == 0) return;
        bool allChecked = CheckedCount == rows.Count;
        SetAllChecked(!allChecked);
    }

    internal void SetAllChecked(bool isChecked)
    {
        checkedSet.Clear();
        if (isChecked)
        {
            for (int i = 0; i < rows.Count; i++)
                checkedSet.Add(rows[i]);
        }
        NotifySelectionChanged();
        Invalidate();
    }

    internal void InvertChecked()
    {
        if (rows.Count == 0) return;
        for (int i = 0; i < rows.Count; i++)
        {
            if (!checkedSet.Add(rows[i]))
                checkedSet.Remove(rows[i]);
        }
        NotifySelectionChanged();
        Invalidate();
    }

    private void ToggleRowChecked(int idx)
    {
        if (idx < 0 || idx >= rows.Count) return;
        var w = rows[idx];
        if (!checkedSet.Add(w))
            checkedSet.Remove(w);
        NotifySelectionChanged();
        Invalidate();
    }

    private void NotifySelectionChanged()
    {
        if (SelectionOrCheckChanged != null)
            SelectionOrCheckChanged(this, EventArgs.Empty);
    }

    private int ContentWidth
    {
        get { return Math.Max(0, ClientSize.Width - (vScroll.Visible ? vScroll.Width : 0)); }
    }

    private int BodyHeight
    {
        get { return Math.Max(0, ClientSize.Height - HeaderHeight); }
    }

    private int UserColumnWidth
    {
        get { return Math.Max(130, ContentWidth / 3); }
    }

    private void UpdateScrollBar()
    {
        int totalHeight = rows.Count * RowHeight;
        int viewHeight = BodyHeight;
        if (totalHeight > viewHeight && viewHeight > 0)
        {
            vScroll.Visible = true;
            vScroll.Minimum = 0;
            vScroll.Maximum = totalHeight - 1;
            vScroll.LargeChange = viewHeight;
            int maxOffset = Math.Max(0, totalHeight - viewHeight);
            if (scrollOffset > maxOffset) scrollOffset = maxOffset;
            vScroll.Value = Math.Max(0, scrollOffset);
        }
        else
        {
            vScroll.Visible = false;
            scrollOffset = 0;
        }
    }

    private void EnsureVisible(int idx)
    {
        if (idx < 0 || idx >= rows.Count) return;
        int viewHeight = BodyHeight;
        if (viewHeight <= 0) return;
        int top = idx * RowHeight;
        int bottom = top + RowHeight;
        if (top < scrollOffset) scrollOffset = top;
        else if (bottom > scrollOffset + viewHeight) scrollOffset = bottom - viewHeight;
        UpdateScrollBar();
    }

    private int RowIndexAt(int y)
    {
        if (y < HeaderHeight) return -1;
        int idx = (y - HeaderHeight + scrollOffset) / RowHeight;
        return (idx >= 0 && idx < rows.Count) ? idx : -1;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateScrollBar();
        Invalidate();
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override bool IsInputKey(Keys keyData)
    {
        Keys key = keyData & Keys.KeyCode;
        if (key == Keys.Up || key == Keys.Down || key == Keys.Space || key == Keys.Enter)
            return true;
        return base.IsInputKey(keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (rows.Count == 0) return;

        if (e.KeyCode == Keys.Up)
        {
            selectedIndex = selectedIndex <= 0 ? 0 : selectedIndex - 1;
            EnsureVisible(selectedIndex);
            NotifySelectionChanged();
            Invalidate();
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Down)
        {
            selectedIndex = selectedIndex < 0 ? 0 : Math.Min(rows.Count - 1, selectedIndex + 1);
            EnsureVisible(selectedIndex);
            NotifySelectionChanged();
            Invalidate();
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Space && selectedIndex >= 0)
        {
            ToggleRowChecked(selectedIndex);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
        else if (e.KeyCode == Keys.Enter && selectedIndex >= 0)
        {
            if (ItemActivated != null) ItemActivated(this, EventArgs.Empty);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
        else if (e.Control && e.KeyCode == Keys.A)
        {
            SetAllChecked(true);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left) return;

        if (e.Y < HeaderHeight)
        {
            if (e.X < UserColumnWidth) ToggleSelectAll();
            return;
        }

        int idx = RowIndexAt(e.Y);
        if (idx < 0) return;
        selectedIndex = idx;
        if (e.X <= CheckboxHitWidth)
            ToggleRowChecked(idx);
        else
        {
            NotifySelectionChanged();
            Invalidate();
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button != MouseButtons.Left || e.Y < HeaderHeight || e.X <= CheckboxHitWidth) return;
        int idx = RowIndexAt(e.Y);
        if (idx < 0) return;
        selectedIndex = idx;
        NotifySelectionChanged();
        Invalidate();
        if (ItemActivated != null) ItemActivated(this, EventArgs.Empty);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!vScroll.Visible) return;
        int maxOffset = Math.Max(0, rows.Count * RowHeight - BodyHeight);
        int delta = (e.Delta > 0 ? -RowHeight : RowHeight);
        int next = Math.Max(0, Math.Min(maxOffset, scrollOffset + delta));
        if (next != scrollOffset)
        {
            scrollOffset = next;
            vScroll.Value = next;
            Invalidate();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int idx = RowIndexAt(e.Y);
        if (idx == hoveredIndex) return;
        hoveredIndex = idx;
        string tip = (idx >= 0 && idx < rows.Count) ? rows[idx].SessionStatus : "";
        if (tip != lastTipText)
        {
            lastTipText = tip;
            toolTip.SetToolTip(this, tip);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        hoveredIndex = -1;
        if (!string.IsNullOrEmpty(lastTipText))
        {
            lastTipText = "";
            toolTip.SetToolTip(this, "");
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        int width = ContentWidth;
        int height = ClientSize.Height;
        if (width <= 0 || height <= 0) return;

        using (var canvasBrush = new SolidBrush(WorkspaceTheme.Canvas))
            g.FillRectangle(canvasBrush, 0, 0, ClientSize.Width, height);

        int userColW = UserColumnWidth;
        int statusColW = Math.Max(0, width - userColW);

        // 1. Header
        var headerRect = new Rectangle(0, 0, width, HeaderHeight);
        using (var headerBrush = new SolidBrush(WorkspaceTheme.Header))
            g.FillRectangle(headerBrush, headerRect);
        using (var edgePen = new Pen(WorkspaceTheme.Edge))
            g.DrawLine(edgePen, 0, HeaderHeight - 1, width, HeaderHeight - 1);

        int checkedCount = CheckedCount;
        bool allChecked = rows.Count > 0 && checkedCount == rows.Count;
        bool isPartial = checkedCount > 0 && checkedCount < rows.Count;
        DrawCheckBox(g, new Rectangle(10, (HeaderHeight - 16) / 2, 16, 16), allChecked, isPartial);
        TextRenderer.DrawText(g, "用户名", Font, new Rectangle(34, 0, Math.Max(0, userColW - 40), HeaderHeight),
            WorkspaceTheme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(g, "登录状态", Font, new Rectangle(userColW + 12, 0, Math.Max(0, statusColW - 24), HeaderHeight),
            WorkspaceTheme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

        // 2. Rows
        var bodyClip = new Rectangle(0, HeaderHeight, width, BodyHeight);
        if (bodyClip.Height <= 0 || rows.Count == 0) return;

        var savedClip = g.Save();
        g.SetClip(bodyClip);
        int firstRow = Math.Max(0, scrollOffset / RowHeight);
        int lastRow = Math.Min(rows.Count - 1, (scrollOffset + bodyClip.Height) / RowHeight + 1);

        using (var edgePen = new Pen(WorkspaceTheme.Edge))
        using (var focusPen = new Pen(WorkspaceTheme.Accent))
        using (var selectedBrush = new SolidBrush(WorkspaceTheme.Selected))
        using (var normalBrush = new SolidBrush(WorkspaceTheme.Canvas))
        {
            for (int i = firstRow; i <= lastRow; i++)
            {
                AccountWindow window = rows[i];
                int y = HeaderHeight + i * RowHeight - scrollOffset;
                bool isSelected = (i == selectedIndex);
                bool isChecked = checkedSet.Contains(window);

                g.FillRectangle(isSelected ? selectedBrush : normalBrush, 0, y, width, RowHeight);
                g.DrawLine(edgePen, 0, y + RowHeight - 1, width, y + RowHeight - 1);

                DrawCheckBox(g, new Rectangle(10, y + (RowHeight - 16) / 2, 16, 16), isChecked, false);
                TextRenderer.DrawText(g, window.AccountName, Font,
                    new Rectangle(34, y, Math.Max(0, userColW - 40), RowHeight),
                    WorkspaceTheme.Ink, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

                DrawStatusCell(g, window.SessionStatus ?? "", new Rectangle(userColW + 12, y, Math.Max(0, statusColW - 24), RowHeight));

                if (isSelected && Focused)
                    g.DrawLine(focusPen, 0, y + 1, 0, y + RowHeight - 2);
            }
        }
        g.Restore(savedClip);
    }

    private void DrawStatusCell(Graphics g, string value, Rectangle bounds)
    {
        if (bounds.Width <= 0) return;
        int split = value.IndexOf(" · ", StringComparison.Ordinal);
        string label = split < 0 ? value : value.Substring(0, split);
        int chipWidth = Math.Min(bounds.Width, TextRenderer.MeasureText(label, Font).Width + 13);
        var chip = new Rectangle(bounds.X, bounds.Y + (bounds.Height - 25) / 2, chipWidth, 25);
        Color tint, color;
        StatusColors(value, out tint, out color);
        WorkspaceTheme.PaintShape(g, chip, 7, tint, Color.Transparent);
        TextRenderer.DrawText(g, label, Font, Rectangle.Inflate(chip, -5, 0), color,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
        if (split < 0) return;

        string detail = value.Substring(split + 3);
        var detailBounds = new Rectangle(bounds.X + chipWidth + 8, bounds.Y, bounds.Width - chipWidth - 8, bounds.Height);
        if (detailBounds.Width <= 0) return;
        TextRenderer.DrawText(g, detail, Font, detailBounds, WorkspaceTheme.Muted,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    private static void DrawCheckBox(Graphics g, Rectangle box, bool isChecked, bool isPartial)
    {
        Color fill = (isChecked || isPartial) ? WorkspaceTheme.Accent : WorkspaceTheme.Surface;
        Color border = (isChecked || isPartial) ? WorkspaceTheme.Accent : Color.FromArgb(182, 190, 210);
        WorkspaceTheme.PaintShape(g, box, 4, fill, border);
        if (!isChecked && !isPartial) return;

        var previous = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pen = new Pen(Color.White, 2f))
        {
            pen.StartCap = LineCap.Round;
            pen.EndCap = LineCap.Round;
            pen.LineJoin = LineJoin.Round;
            if (isChecked)
            {
                g.DrawLines(pen, new[] {
                    new Point(box.Left + 3, box.Top + 8),
                    new Point(box.Left + 6, box.Top + 11),
                    new Point(box.Left + 12, box.Top + 5)
                });
            }
            else
            {
                int midY = box.Top + box.Height / 2;
                g.DrawLine(pen, box.Left + 4, midY, box.Right - 4, midY);
            }
        }
        g.SmoothingMode = previous;
    }

    private static void StatusColors(string status, out Color background, out Color foreground)
    {
        if (status.StartsWith("已登录", StringComparison.Ordinal))
        {
            background = Color.FromArgb(227, 247, 238);
            foreground = Color.FromArgb(14, 91, 64);
        }
        else if (status.Contains("失败") || status.Contains("已登录"))
        {
            background = Color.FromArgb(253, 234, 238);
            foreground = WorkspaceTheme.Alert;
        }
        else if (status.Contains("断开"))
        {
            background = WorkspaceTheme.Header;
            foreground = WorkspaceTheme.Muted;
        }
        else
        {
            background = Color.FromArgb(235, 235, 254);
            foreground = WorkspaceTheme.Accent;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            toolTip.Dispose();
            vScroll.Dispose();
        }
        base.Dispose(disposing);
    }
}
