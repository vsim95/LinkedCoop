using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace LinkedCoop.Launcher;

/// <summary>The app's colours, fonts and the few shapes everything is drawn from.</summary>
internal static class Look
{
    public static readonly Color Back = Color.FromArgb(16, 17, 21);
    public static readonly Color Surface = Color.FromArgb(25, 27, 33);
    public static readonly Color Field = Color.FromArgb(36, 39, 48);
    public static readonly Color FieldHover = Color.FromArgb(46, 50, 61);
    public static readonly Color Line = Color.FromArgb(48, 52, 63);
    public static readonly Color Text = Color.FromArgb(236, 238, 242);
    public static readonly Color Muted = Color.FromArgb(139, 145, 158);
    public static readonly Color Faint = Color.FromArgb(92, 97, 110);
    public static readonly Color Accent = Color.FromArgb(61, 214, 140);
    public static readonly Color AccentInk = Color.FromArgb(10, 28, 19);
    public static readonly Color Neutral = Color.FromArgb(58, 62, 75);
    public static readonly Color Warning = Color.FromArgb(240, 180, 80);
    public static readonly Color Off = Color.FromArgb(36, 39, 48);

    private static readonly HashSet<string> Installed = new(FontFamily.Families.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);

    /// <summary>Windows 11's own typeface where it exists, the older Segoe UI otherwise.</summary>
    public static Font Font(float size, bool strong = false, bool heading = false)
    {
        string modern = (heading ? "Segoe UI Variable Display" : "Segoe UI Variable Text") + (strong ? " Semibold" : string.Empty);
        return Installed.Contains(modern) ? new Font(modern, size) : new Font(strong ? "Segoe UI Semibold" : "Segoe UI", size);
    }

    public static GraphicsPath Rounded(RectangleF area, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(area.Width, area.Height));
        var path = new GraphicsPath();
        if (d <= 0)
        {
            path.AddRectangle(area);
            return path;
        }
        path.AddArc(area.X, area.Y, d, d, 180, 90);
        path.AddArc(area.Right - d, area.Y, d, d, 270, 90);
        path.AddArc(area.Right - d, area.Bottom - d, d, d, 0, 90);
        path.AddArc(area.X, area.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void FillRounded(Graphics g, Color color, RectangleF area, float radius)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using GraphicsPath path = Rounded(area, radius);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    /// <summary>The small "v" that marks a drop-down.</summary>
    public static void DrawChevron(Graphics g, Color color, float centerX, float centerY, float half)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(color, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(pen, new[]
        {
            new PointF(centerX - half, centerY - half / 2),
            new PointF(centerX, centerY + half / 2),
            new PointF(centerX + half, centerY - half / 2)
        });
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr window, string app, string? ids);

    /// <summary>Makes the window's title bar dark like the rest (Windows 10 2004 and later; older ones keep theirs).</summary>
    public static void DarkTitleBar(IntPtr window)
    {
        try
        {
            int on = 1;
            DwmSetWindowAttribute(window, 20, ref on, sizeof(int));
            // Windows 11: the title bar in the window's own colour, so it reads as one surface.
            int color = Back.R | (Back.G << 8) | (Back.B << 16);
            DwmSetWindowAttribute(window, 35, ref color, sizeof(int));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }
    }

    /// <summary>Dark scroll bars for a list.</summary>
    public static void DarkScrollBars(IntPtr window)
    {
        try
        {
            SetWindowTheme(window, "DarkMode_Explorer", null);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }
    }
}

/// <summary>A rounded panel that groups related things.</summary>
internal sealed class Card : Panel
{
    public int Radius = 12;

    public Card()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Look.Surface;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Look.Back);
        Look.FillRounded(e.Graphics, BackColor, new RectangleF(0, 0, Width, Height), Radius);
    }
}

/// <summary>A thin dividing line.</summary>
internal sealed class Divider : Control
{
    public Divider()
    {
        Height = 1;
        BackColor = Look.Line;
        TabStop = false;
    }
}

/// <summary>A button with rounded corners. Its colour is set from outside; hovering and pressing shade it.</summary>
internal sealed class RoundButton : Button
{
    private bool isOver;
    private bool isDown;

    public RoundButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
    }

    /// <summary>Text colour while the button can be pressed.</summary>
    public Color Ink = Look.Text;

    protected override void OnMouseEnter(EventArgs e) { isOver = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { isOver = false; isDown = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { isDown = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { isDown = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Look.Back);
        Color fill = BackColor;
        if (Enabled && isDown)
        {
            fill = ControlPaint.Dark(fill, 0.08f);
        }
        else if (Enabled && isOver)
        {
            fill = ControlPaint.Light(fill, 0.25f);
        }
        Look.FillRounded(g, fill, new RectangleF(0, 0, Width, Height), 10);
        if (Focused && ShowFocusCues)
        {
            using GraphicsPath ring = Look.Rounded(new RectangleF(1.5f, 1.5f, Width - 3, Height - 3), 9);
            using var pen = new Pen(Color.FromArgb(150, Look.Text), 1.5f);
            g.DrawPath(pen, ring);
        }
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, Enabled ? Ink : Look.Faint,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

/// <summary>A drop-down drawn in the app's own colours, closed and open.</summary>
internal sealed class DarkCombo : ComboBox
{
    private bool isOver;

    public DarkCombo()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        DropDownStyle = ComboBoxStyle.DropDownList;
        DrawMode = DrawMode.OwnerDrawFixed;
        FlatStyle = FlatStyle.Flat;
        BackColor = Look.Field;
        ForeColor = Look.Text;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { isOver = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { isOver = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnSelectedIndexChanged(EventArgs e) { Invalidate(); base.OnSelectedIndexChanged(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnDropDownClosed(EventArgs e) { Invalidate(); base.OnDropDownClosed(e); }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Look.DarkScrollBars(Handle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Look.Surface);
        var area = new RectangleF(0, 0, Width, Height);
        Look.FillRounded(g, Enabled && (isOver || DroppedDown) ? Look.FieldHover : Look.Field, area, 8);
        if (Focused && Enabled)
        {
            using GraphicsPath ring = Look.Rounded(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), 8);
            using var pen = new Pen(Look.Neutral, 1f);
            g.DrawPath(pen, ring);
        }
        int arrowSpace = Height;
        var textArea = new Rectangle(10, 0, Math.Max(0, Width - 10 - arrowSpace), Height);
        TextRenderer.DrawText(g, SelectedIndex >= 0 ? GetItemText(Items[SelectedIndex]) : string.Empty, Font, textArea,
            Enabled ? Look.Text : Look.Faint, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        Look.DrawChevron(g, Enabled ? Look.Muted : Look.Faint, Width - arrowSpace / 2f - 2, Height / 2f, 4.5f);
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0)
        {
            return;
        }
        bool isPicked = (e.State & DrawItemState.Selected) != 0;
        using var back = new SolidBrush(isPicked ? Look.FieldHover : Look.Field);
        e.Graphics.FillRectangle(back, e.Bounds);
        var textArea = new Rectangle(e.Bounds.X + 10, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 14), e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, textArea, Look.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}

/// <summary>A tick box drawn in the app's own colours.</summary>
internal sealed class Tick : CheckBox
{
    public Tick()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        Size text = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPrefix);
        return new Size(text.Width + 30, Math.Max(text.Height, 20) + 4);
    }

    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Look.Surface);
        const float box = 18;
        float top = (Height - box) / 2f;
        var boxArea = new RectangleF(0.5f, top, box, box);
        bool isOn = Checked;
        Look.FillRounded(g, isOn ? (Enabled ? Look.Accent : Look.Neutral) : Look.Field, boxArea, 5);
        if (!isOn)
        {
            using GraphicsPath edge = Look.Rounded(boxArea, 5);
            using var pen = new Pen(Look.Neutral, 1f);
            g.DrawPath(pen, edge);
        }
        else
        {
            using var pen = new Pen(Enabled ? Look.AccentInk : Look.Faint, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(pen, new[]
            {
                new PointF(boxArea.X + 4.5f, top + 9.5f),
                new PointF(boxArea.X + 7.8f, top + 12.6f),
                new PointF(boxArea.X + 13.5f, top + 5.8f)
            });
        }
        var textArea = new Rectangle(28, 0, Math.Max(0, Width - 28), Height);
        TextRenderer.DrawText(g, Text, Font, textArea, Enabled ? Look.Text : Look.Faint,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        if (Focused && ShowFocusCues)
        {
            using GraphicsPath ring = Look.Rounded(RectangleF.Inflate(boxArea, 2, 2), 6);
            using var pen = new Pen(Color.FromArgb(150, Look.Text), 1f);
            g.DrawPath(pen, ring);
        }
    }
}

/// <summary>The search box: a rounded field around a plain text box.</summary>
internal sealed class SearchField : Panel
{
    public readonly TextBox Box = new();

    public SearchField()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Look.Field;
        Box.BorderStyle = BorderStyle.None;
        Box.BackColor = Look.Field;
        Box.ForeColor = Look.Text;
        Controls.Add(Box);
        Click += (_, _) => Box.Focus();
        Cursor = Cursors.IBeam;
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        Box.Location = new Point(12, (Height - Box.Height) / 2);
        Box.Width = Math.Max(0, Width - 24);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Look.Back);
        Look.FillRounded(e.Graphics, BackColor, new RectangleF(0, 0, Width, Height), 9);
    }
}

/// <summary>One line of the game list.</summary>
internal sealed record GameLine(string Name, string State, Color StateColor);

/// <summary>The game list: tall rows, the game's name on the left and how it stands on the right.</summary>
internal sealed class GameList : ListBox
{
    private int hovered = -1;
    private readonly Font nameFont = Look.Font(10.5f);
    private readonly Font stateFont = Look.Font(9.5f);

    public GameList()
    {
        DrawMode = DrawMode.OwnerDrawFixed;
        BorderStyle = BorderStyle.None;
        IntegralHeight = false;
        BackColor = Look.Surface;
        ForeColor = Look.Text;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Look.DarkScrollBars(Handle);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        SetHovered(IndexFromPoint(e.Location));
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        SetHovered(-1);
    }

    private void SetHovered(int index)
    {
        if (index == hovered)
        {
            return;
        }
        int before = hovered;
        hovered = index;
        foreach (int changed in new[] { before, index })
        {
            if (changed >= 0 && changed < Items.Count)
            {
                Invalidate(GetItemRectangle(changed));
            }
        }
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= Items.Count || Items[e.Index] is not GameLine line)
        {
            return;
        }
        Graphics g = e.Graphics;
        using (var back = new SolidBrush(BackColor))
        {
            g.FillRectangle(back, e.Bounds);
        }
        // The picked row looks the same whether or not the list has the keyboard.
        bool isPicked = e.Index == SelectedIndex;
        var row = new RectangleF(e.Bounds.X + 2, e.Bounds.Y + 2, e.Bounds.Width - 4, e.Bounds.Height - 4);
        if (isPicked || e.Index == hovered)
        {
            Look.FillRounded(g, isPicked ? Look.Field : Color.FromArgb(30, 32, 40), row, 8);
        }
        if (isPicked)
        {
            Look.FillRounded(g, Look.Accent, new RectangleF(row.X, row.Y + 10, 3, row.Height - 20), 1.5f);
        }

        Size stateSize = TextRenderer.MeasureText(g, line.State, stateFont, Size.Empty, TextFormatFlags.NoPrefix);
        int stateWidth = Math.Min(stateSize.Width, e.Bounds.Width / 2);
        var stateArea = new Rectangle(e.Bounds.Right - 16 - stateWidth, e.Bounds.Y, stateWidth, e.Bounds.Height);
        TextRenderer.DrawText(g, line.State, stateFont, stateArea, line.StateColor,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var dot = new SolidBrush(line.StateColor))
        {
            g.FillEllipse(dot, stateArea.X - 14, e.Bounds.Y + e.Bounds.Height / 2f - 3.5f, 7, 7);
        }
        var nameArea = new Rectangle(e.Bounds.X + 16, e.Bounds.Y, Math.Max(0, stateArea.X - 30 - e.Bounds.X - 16), e.Bounds.Height);
        TextRenderer.DrawText(g, line.Name, nameFont, nameArea, Look.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}
