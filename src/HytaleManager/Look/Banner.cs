using System.Drawing.Drawing2D;

namespace HytaleManager;

/// <summary>The picture at the top: mountains at night with a portal, drawn in code. The portal glows while the server runs.</summary>
internal sealed class Banner : Panel
{
    private readonly Control _buttons;
    private string _above = "", _name = "", _below = "";
    private bool _lit;
    private Bitmap? _picture;

    public Banner(Control buttons)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Base;
        _buttons = buttons;
        _buttons.BackColor = Color.FromArgb(0x10, 0x10, 0x26);
        Controls.Add(buttons);
    }

    public void Set(string above, string name, string below, bool lit)
    {
        if ((_above, _name, _below, _lit) == (above, name, below, lit)) return;
        if (_lit != lit) { _picture?.Dispose(); _picture = null; }
        (_above, _name, _below, _lit) = (above, name, below, lit);
        AccessibleName = $"{above}. {name}. {below}";
        Invalidate();
    }

    public override Size GetPreferredSize(Size proposed) => new(proposed.Width, Theme.U(236));

    protected override void OnLayout(LayoutEventArgs e)
    {
        var width = Math.Max(1, Width - Theme.U(64));
        var size = _buttons.GetPreferredSize(new Size(width, 0));
        _buttons.SetBounds(Theme.U(32), Height - Theme.U(28) - size.Height, Math.Min(width, size.Width), size.Height);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        _picture?.Dispose();
        _picture = null;
        PerformLayout();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (Width < 2 || Height < 2) return;
        g.DrawImageUnscaled(_picture ??= Draw(Width, Height, _lit), 0, 0);
        var (x, width) = (Theme.U(32), Width - Theme.U(64));
        Theme.Write(g, _above.ToUpperInvariant(), Theme.Caps, new Rectangle(x, Theme.U(28), width, Theme.U(20)), Theme.Gold);
        Theme.Write(g, _name, Theme.Title, new Rectangle(x - Theme.U(2), Theme.U(50), width, Theme.U(52)), Color.White);
        Theme.Write(g, _below, Theme.Body, new Rectangle(x, Theme.U(106), width, Theme.U(24)), Theme.Second);
    }

    internal static Bitmap Draw(int width, int height, bool lit)
    {
        var picture = new Bitmap(width, height);
        using var g = Graphics.FromImage(picture);
        g.Clear(Theme.Base);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var shape = Theme.Rounded(new RectangleF(0.5f, 0.5f, width - 1.5f, height - 1.5f), Theme.U(14));
        g.SetClip(shape);
        using (var sky = new LinearGradientBrush(new Rectangle(0, 0, width, height), Color.FromArgb(0x14, 0x12, 0x34), Color.FromArgb(0x3A, 0x24, 0x5E), 60f)) g.FillRectangle(sky, 0, 0, width, height);

        var random = new Random(7); // the same sky every time
        for (var i = 0; i < 90; i++)
        {
            using var star = new SolidBrush(Color.FromArgb(random.Next(60, 200), 230, 225, 255));
            var size = Theme.U(random.Next(1, 3));
            g.FillRectangle(star, random.Next(width), random.Next(height * 2 / 3), size, size);
        }

        Mountains(g, random, width, height, 0.42, 0.20, Color.FromArgb(0x2C, 0x25, 0x58));
        Mountains(g, random, width, height, 0.60, 0.16, Color.FromArgb(0x20, 0x1D, 0x46));

        // The portal, at the right.
        var portal = new RectangleF(width - Theme.U(190), height - Theme.U(176), Theme.U(84), Theme.U(136));
        if (lit)
        {
            using var halo = new GraphicsPath();
            halo.AddEllipse(RectangleF.Inflate(portal, portal.Width, portal.Height * 0.6f));
            using var glow = new PathGradientBrush(halo) { CenterColor = Color.FromArgb(150, 0xA0, 0x5C, 0xFF), SurroundColors = [Color.Transparent] };
            g.FillPath(glow, halo);
        }
        using (var frame = new Pen(Color.FromArgb(0x54, 0x4A, 0x78), Theme.U(12))) g.DrawEllipse(frame, portal);
        using (var rim = new Pen(lit ? Theme.GoldLight : Color.FromArgb(0x7A, 0x6A, 0x50), Theme.U(3))) g.DrawEllipse(rim, RectangleF.Inflate(portal, -Theme.U(5), -Theme.U(5)));
        using (var inside = new LinearGradientBrush(portal, lit ? Color.FromArgb(0xD9, 0xA6, 0xFF) : Color.FromArgb(0x24, 0x20, 0x44), lit ? Color.FromArgb(0x6A, 0x2C, 0xD8) : Color.FromArgb(0x18, 0x16, 0x34), 90f))
            g.FillEllipse(inside, RectangleF.Inflate(portal, -Theme.U(7), -Theme.U(7)));

        Mountains(g, random, width, height, 0.86, 0.05, Color.FromArgb(0x11, 0x10, 0x28));
        // Darker at the left, where the text is.
        using (var shade = new LinearGradientBrush(new Rectangle(-1, 0, width + 2, height), Color.FromArgb(215, 0x0D, 0x0D, 0x1A), Color.FromArgb(0, 0x0D, 0x0D, 0x1A), 0f)) g.FillRectangle(shade, 0, 0, width, height);
        g.ResetClip();
        using var edge = new Pen(Theme.Border, Theme.U(1));
        g.DrawPath(edge, shape);
        return picture;
    }

    /// <summary>A row of blocky mountains.</summary>
    private static void Mountains(Graphics g, Random random, int width, int height, double middle, double range, Color colour)
    {
        using var brush = new SolidBrush(colour);
        var step = Theme.U(16);
        var y = middle;
        for (var x = 0; x < width; x += step)
        {
            y = Math.Clamp(y + (random.NextDouble() - 0.5) * range * 0.7, middle - range, middle + range);
            var top = (int)(height * y) / Theme.U(8) * Theme.U(8);
            g.FillRectangle(brush, x, top, step + 1, height - top);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _picture?.Dispose();
        base.Dispose(disposing);
    }
}
