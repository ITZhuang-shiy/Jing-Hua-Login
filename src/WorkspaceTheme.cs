using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal static class WorkspaceTheme
{
    internal static readonly Color Canvas = Color.FromArgb(244, 247, 252);
    internal static readonly Color Surface = Color.White;
    internal static readonly Color Header = Color.FromArgb(248, 249, 253);
    internal static readonly Color Edge = Color.FromArgb(220, 227, 239);
    internal static readonly Color Selected = Color.FromArgb(238, 239, 255);
    internal static readonly Color Accent = Color.FromArgb(75, 63, 216);
    internal static readonly Color Ink = Color.FromArgb(24, 34, 59);
    internal static readonly Color Muted = Color.FromArgb(83, 99, 128);
    internal static readonly Color Alert = Color.FromArgb(174, 48, 69);

    internal static Font Font(float size, FontStyle style = FontStyle.Regular)
    {
        return new Font("Microsoft YaHei UI", size, style);
    }

    internal static GraphicsPath Rounded(Rectangle rect, int radius)
    {
        int d = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
        var path = new GraphicsPath();
        if (d <= 1)
        {
            path.AddRectangle(rect);
            return path;
        }
        path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static void PaintShape(Graphics g, Rectangle bounds, int radius, Color fill, Color border)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        var previous = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Rounded(bounds, radius))
        using (var brush = new SolidBrush(fill))
        {
            g.FillPath(brush, path);
            if (border.A != 0)
                using (var line = new Pen(border)) g.DrawPath(line, path);
        }
        g.SmoothingMode = previous;
    }

    internal static Panel Card(Control body)
    {
        var card = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(1), BackColor = Canvas };
        body.Dock = DockStyle.Fill;
        body.BackColor = Color.Transparent;
        card.Controls.Add(body);
        card.Paint += delegate(object sender, PaintEventArgs e) {
            PaintShape(e.Graphics, new Rectangle(0, 0, card.ClientSize.Width - 1, card.ClientSize.Height - 1), 17, Surface, Edge);
        };
        card.Resize += delegate { card.Invalidate(); };
        return card;
    }

    internal static Control Input(TextBox editor)
    {
        var frame = new Panel { Dock = DockStyle.Top, Height = 40, Margin = Padding.Empty, BackColor = Surface };
        editor.BorderStyle = BorderStyle.None;
        editor.AutoSize = false;
        editor.BackColor = Surface;
        editor.ForeColor = Ink;
        frame.Controls.Add(editor);
        Action layoutEditor = delegate {
            // Leave space for descenders when the installed font or DPI changes.
            int lineHeight = Math.Max(editor.PreferredHeight,
                TextRenderer.MeasureText("Ag国", editor.Font, Size.Empty, TextFormatFlags.NoPadding).Height);
            int height = lineHeight + 6;
            if (frame.Height < height + 8) frame.Height = height + 8;
            editor.SetBounds(11, (frame.ClientSize.Height - height) / 2,
                Math.Max(1, frame.ClientSize.Width - 22), height);
            frame.Invalidate();
        };
        frame.Resize += delegate { layoutEditor(); };
        editor.FontChanged += delegate { layoutEditor(); };
        layoutEditor();
        frame.Click += delegate { editor.Focus(); };
        frame.Paint += delegate(object sender, PaintEventArgs e) {
            PaintShape(e.Graphics, new Rectangle(0, 0, frame.Width - 1, frame.Height - 1), 8,
                Surface, editor.Focused ? Accent : Edge);
        };
        editor.GotFocus += delegate { frame.Invalidate(); };
        editor.LostFocus += delegate { frame.Invalidate(); };
        return frame;
    }

    internal static Button Button(string label, bool primary)
    {
        var button = new Button {
            Text = label, AutoSize = true, FlatStyle = FlatStyle.Flat, Height = 38, MinimumSize = new Size(0, 38),
            Margin = new Padding(0, 0, 8, 0), Padding = new Padding(14, 0, 14, 0),
            BackColor = primary ? Accent : Surface, ForeColor = primary ? Surface : Ink,
            UseVisualStyleBackColor = false, Cursor = Cursors.Hand
        };
        button.FlatAppearance.BorderSize = primary ? 0 : 1;
        button.FlatAppearance.BorderColor = Edge;
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(65, 54, 196) : Header;
        button.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(58, 45, 175) : Selected;
        button.SizeChanged += delegate {
            if (button.Width < 4 || button.Height < 4) return;
            var previous = button.Region;
            using (var path = Rounded(new Rectangle(0, 0, button.Width, button.Height), 8))
                button.Region = new Region(path);
            if (previous != null) previous.Dispose();
        };
        return button;
    }
}
