using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace HytaleManager;

/// <summary>
/// The look of Hytale Manager: midnight blue with gold, rounded cards and line icons, after alahytale.com. Everything is
/// drawn in code, and the fonts are those of Windows, so no pictures or fonts of anyone else are part of the app.
/// </summary>
internal static class Theme
{
    public static readonly Color Base = Hex(0x0D0D1A), Side = Hex(0x111128), Card = Hex(0x1A1A35), CardDark = Hex(0x131329), Hover = Hex(0x252545),
        Border = Hex(0x2A2A4A), Edge = Hex(0x4A4A6A),
        Gold = Hex(0xC9A84C), GoldLight = Hex(0xE0BC6A), GoldInk = Hex(0x14122A), GoldTint = Hex(0x3A3438),
        Text = Hex(0xE8E8E8), Second = Hex(0xB8B8CC), Muted = Hex(0x9090B4),
        Green = Hex(0x84D6A4), Red = Hex(0xF09A9A), RedFace = Hex(0x8E2F3C), RedHover = Hex(0xA83A49), Amber = Hex(0xF5B94B);

    private static readonly string Plain = "Segoe UI";
    private static readonly string Half = Has("Segoe UI Semibold") ? "Segoe UI Semibold" : "Segoe UI";
    private static readonly string Icons = Has("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets"; // Windows 11, Windows 10

    public static readonly Font Body = new(Plain, 9.75f), Bold = new(Half, 9.75f), Small = new(Plain, 9f), Caps = new(Half, 8.25f), Heading = new(Half, 12.5f),
        Title = new(Plain, 24f, FontStyle.Bold), Brand = new(Plain, 13f, FontStyle.Bold), Code = new("Consolas", 28f, FontStyle.Bold), Mono = new("Consolas", 10f),
        Icon = new(Icons, 12f), IconSmall = new(Icons, 9.5f);

    private static readonly float Scale = SystemScale();

    /// <summary>A length as on a screen at 100%, in the pixels of this one. The app is drawn at one scale on every screen.</summary>
    public static int U(int units) => (int)Math.Round(units * Scale);

    private static float SystemScale()
    {
        using var g = Graphics.FromHwnd(0);
        return g.DpiX / 96f;
    }

    private static bool Has(string family)
    {
        try { using var _ = new FontFamily(family); return true; }
        catch (ArgumentException) { return false; }
    }

    private static Color Hex(int rgb) => Color.FromArgb(unchecked((int)0xFF000000) | rgb);

    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var path = new GraphicsPath();
        if (d <= 0) { path.AddRectangle(r); return path; }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>A rounded box with a thin edge.</summary>
    public static void Box(Graphics g, Rectangle r, Color fill, Color? edge = null, int radius = 8)
    {
        if (r.Width < 2 || r.Height < 2) return;
        var before = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Rounded(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1.5f, r.Height - 1.5f), U(radius));
        using var brush = new SolidBrush(fill);
        g.FillPath(brush, path);
        if (edge is { } colour)
        {
            using var pen = new Pen(colour, Math.Max(1, U(1)));
            g.DrawPath(pen, path);
        }
        g.SmoothingMode = before;
    }

    public static void Dot(Graphics g, Color colour, Rectangle r)
    {
        var before = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(colour);
        g.FillEllipse(brush, r);
        g.SmoothingMode = before;
    }

    public const TextFormatFlags Line = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;

    public static void Write(Graphics g, string text, Font font, Rectangle r, Color colour, TextFormatFlags flags = Line) => TextRenderer.DrawText(g, text, font, r, colour, flags);

    public static int WidthOf(string text, Font font) => TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width + 1;

    public static Color StateColour(ServerState state) => state switch
    {
        ServerState.Running => Green,
        ServerState.Stopped => Muted,
        _ => Amber,
    };

    /// <summary>The title bar in the colour of the window (Windows 11; Windows 10 shows its dark one), and round corners for a window without one.</summary>
    public static void Dress(Form form)
    {
        static int Bgr(Color c) => c.R | c.G << 8 | c.B << 16;
        int dark = 1, caption = Bgr(Side), text = Bgr(Text), border = Bgr(Border), round = 2;
        _ = DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int));
        _ = DwmSetWindowAttribute(form.Handle, 35, ref caption, sizeof(int));
        _ = DwmSetWindowAttribute(form.Handle, 36, ref text, sizeof(int));
        _ = DwmSetWindowAttribute(form.Handle, 34, ref border, sizeof(int));
        _ = DwmSetWindowAttribute(form.Handle, 33, ref round, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}

/// <summary>Icons by their place in Windows' icon font.</summary>
internal static class Glyphs
{
    public const string Servers = "\uE80F", Console = "\uE756", Network = "\uE774", Settings = "\uE713", About = "\uE946",
        Play = "\uE768", Stop = "\uE71A", Restart = "\uE72C", Folder = "\uE8B7", Add = "\uE710", Download = "\uE896", Copy = "\uE8C8",
        Key = "\uE8D7", Shield = "\uEA18", Star = "\uE734", StarOn = "\uE735", Search = "\uE721", Down = "\uE70D", Remove = "\uE74D",
        Power = "\uE7E8", Server = "\uEDA2", Warning = "\uE7BA", Send = "\uE724", People = "\uE716", Log = "\uE81C", More = "\uE712", World = "\uE909", Options = "\uE9E9", Java = "\uE943", Open = "\uE8A7", Save = "\uE74E";
}

/// <summary>The menus: rounded rows of midnight blue, gold under the mouse.</summary>
internal sealed class MenuLook : ToolStripProfessionalRenderer
{
    public MenuLook() : base(new Colours()) => RoundedEdges = false;

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = !e.Item.Enabled ? Theme.Muted : e.Item.Selected ? Theme.GoldLight : Theme.Text;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        using var back = new SolidBrush(Theme.Card);
        var r = new Rectangle(Point.Empty, e.Item.Size);
        e.Graphics.FillRectangle(back, r);
        if (e.Item is { Selected: true, Enabled: true }) Theme.Box(e.Graphics, Rectangle.Inflate(r, -Theme.U(3), -Theme.U(1)), Theme.Hover, Theme.GoldTint, 5);
    }

    private sealed class Colours : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Theme.Card;
        public override Color MenuBorder => Theme.Edge;
        public override Color ImageMarginGradientBegin => Theme.Card;
        public override Color ImageMarginGradientMiddle => Theme.Card;
        public override Color ImageMarginGradientEnd => Theme.Card;
        public override Color SeparatorDark => Theme.Border;
        public override Color SeparatorLight => Theme.Card;
        public override Color CheckBackground => Theme.GoldTint;
        public override Color CheckSelectedBackground => Theme.GoldTint;
        public override Color ButtonSelectedBorder => Theme.Gold;
    }

    public static ContextMenuStrip NewMenu() => new() { Font = Theme.Body, BackColor = Theme.Card, ForeColor = Theme.Text, ShowImageMargin = false, Padding = new Padding(0, Theme.U(4), 0, Theme.U(4)) };
}
