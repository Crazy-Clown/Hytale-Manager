namespace HytaleManager;

/// <summary>What is in it, one under the other over the whole width, each as high as it needs at that width. Scrolls if asked to.</summary>
internal class Stack : Panel
{
    public int Gap { get; init; } = 12;

    /// <summary>Wider than this, what is in it stays this wide.</summary>
    public int MostWidth { get; init; } = int.MaxValue;

    public Stack()
    {
        DoubleBuffered = true;
        Margin = Padding.Empty;
    }

    private int WidthFor(int width) => Math.Max(1, Math.Min(width - Padding.Horizontal, MostWidth == int.MaxValue ? int.MaxValue : Theme.U(MostWidth)));

    public override Size GetPreferredSize(Size proposed)
    {
        var width = proposed.Width is > 0 and < int.MaxValue ? proposed.Width : Width;
        return new Size(width, Arrange(WidthFor(width), 0, move: false));
    }

    /// <summary>Puts everything in its place, or only finds out how high it gets.</summary>
    private int Arrange(int width, int top, bool move)
    {
        var y = Padding.Top;
        var any = false;
        foreach (Control child in Controls)
        {
            if (!IsShown(child)) continue;
            if (any) y += Theme.U(Gap);
            var height = child.GetPreferredSize(new Size(width, 0)).Height;
            if (move) child.SetBounds(Padding.Left, y + top, width, height);
            y += height;
            any = true;
        }
        return y + Padding.Bottom;
    }

    /// <summary>Visible as set: Visible itself is false for everything on a page that isn't shown.</summary>
    internal static bool IsShown(Control control) => !Hidden.TryGetValue(control, out _);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, object> Hidden = [];

    /// <param name="layOut">False if many change at once: the caller lays out afterwards, with <see cref="Again"/>.</param>
    public static void Show(Control control, bool visible, bool layOut = true)
    {
        if (IsShown(control) == visible) return;
        if (visible) Hidden.Remove(control); else Hidden.Add(control, Hidden);
        control.Visible = visible;
        if (!layOut) return;
        // Everything around it gets another height too.
        for (var parent = control.Parent; parent != null; parent = parent.Parent) parent.PerformLayout();
    }

    /// <summary>Lays out again from here up, after a text in here became longer or shorter.</summary>
    public static void Again(Control control)
    {
        for (var parent = control.Parent; parent is Stack or Row or Box; parent = parent.Parent) parent.PerformLayout();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (!AutoScroll) { Arrange(WidthFor(Width), 0, move: true); return; }
        // First how high it gets, which decides whether there is a scroll bar, and with it the width.
        var bar = SystemInformation.VerticalScrollBarWidth;
        var height = Arrange(WidthFor(Width), 0, move: false);
        var width = WidthFor(height > Height ? Width - bar : Width);
        if (height > Height) height = Arrange(width, 0, move: false);
        if (AutoScrollMinSize.Height != height) AutoScrollMinSize = new Size(0, height);
        Arrange(width, AutoScrollPosition.Y, move: true);
        base.OnLayout(e);
    }

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); PerformLayout(); }

    /// <summary>Clicking something doesn't scroll the page.</summary>
    protected override Point ScrollToControl(Control activeControl) =>
        KeyboardIsUsed ? base.ScrollToControl(activeControl) : AutoScrollPosition;

    private static bool KeyboardIsUsed => (Control.ModifierKeys & Keys.Shift) != 0 || (GetKeyState((int)Keys.Tab) & 0x8000) != 0;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetKeyState(int key);
}

/// <summary>What is in it, side by side at the height of the highest, on more lines if there isn't room. One of them can take the width that is left.</summary>
internal class Row : Panel
{
    public int Gap { get; init; } = 10;
    public Control? Fill { get; init; }

    /// <summary>The least room for <see cref="Fill"/>, before the others go to another line.</summary>
    public int LeastFill { get; init; } = 160;

    public Row(params Control[] controls)
    {
        DoubleBuffered = true;
        Margin = Padding.Empty;
        Controls.AddRange(controls);
    }

    public override Size GetPreferredSize(Size proposed)
    {
        var width = proposed.Width is > 0 and < int.MaxValue ? proposed.Width : Fill == null ? int.MaxValue : Width;
        return Arrange(width, move: false);
    }

    protected override void OnLayout(LayoutEventArgs e) => Arrange(Width, move: true);
    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); PerformLayout(); }

    private Size Arrange(int width, bool move)
    {
        var gap = Theme.U(Gap);
        var shown = Controls.Cast<Control>().Where(Stack.IsShown).ToList();
        int NeedOf(Control c) => c == Fill ? Theme.U(LeastFill) : Math.Min(width, c.GetPreferredSize(Size.Empty).Width);
        int y = 0, widest = 0;
        for (var first = 0; first < shown.Count;)
        {
            var used = NeedOf(shown[first]);
            var end = first + 1;
            while (end < shown.Count && used + gap + NeedOf(shown[end]) <= width) used += gap + NeedOf(shown[end++]);
            var line = shown[first..end];
            var left = width == int.MaxValue ? 0 : width - used;
            var sizes = line.Select(c =>
            {
                var w = NeedOf(c) + (c == Fill ? left : 0);
                return new Size(w, c.GetPreferredSize(new Size(w, 0)).Height);
            }).ToList();
            var high = sizes.Max(s => s.Height);
            var x = 0;
            for (var i = 0; i < line.Count; i++)
            {
                if (move) line[i].SetBounds(x, y + (high - sizes[i].Height) / 2, sizes[i].Width, sizes[i].Height);
                x += sizes[i].Width + gap;
            }
            widest = Math.Max(widest, x - gap);
            y += high;
            first = end;
            if (first < shown.Count) y += gap;
        }
        return new Size(widest, y);
    }
}

/// <summary>A rounded card with one thing in it, and a title with an icon if it has one.</summary>
internal sealed class Box : Panel
{
    private readonly Control _content;
    private readonly string _icon;

    public Box(string title, string icon, Control content)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        (_content, _icon) = (content, icon);
        Text = title;
        AccessibleName = title;
        AccessibleRole = AccessibleRole.Grouping;
        BackColor = Theme.Base;
        Tint(content, Theme.Card);
        Controls.Add(content);
    }

    /// <summary>The card's colour behind everything that has none of its own.</summary>
    internal static void Tint(Control control, Color colour)
    {
        control.BackColor = colour;
        if (control is not (Stack or Row)) return;
        foreach (Control child in control.Controls) if (child is Stack or Row or Note) Tint(child, colour);
    }

    /// <summary>The colour of the line around it.</summary>
    public Color EdgeColour { get; init; } = Theme.Border;

    private int Side => Theme.U(20);
    private int Head => Text.Length > 0 ? Theme.U(64) : Theme.U(18);

    public override Size GetPreferredSize(Size proposed)
    {
        var width = proposed.Width > 0 ? proposed.Width : Width;
        return new Size(width, Head + _content.GetPreferredSize(new Size(Math.Max(1, width - 2 * Side), 0)).Height + Theme.U(20));
    }

    protected override void OnLayout(LayoutEventArgs e) =>
        _content.SetBounds(Side, Head, Math.Max(1, Width - 2 * Side), Math.Max(1, Height - Head - Theme.U(20)));

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); AccessibleName = Text; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        Theme.Box(e.Graphics, ClientRectangle, Theme.Card, EdgeColour, 14);
        if (Text.Length == 0) return;
        var chip = new Rectangle(Side, Theme.U(16), Theme.U(34), Theme.U(34));
        IconChip(e.Graphics, _icon, chip);
        Theme.Write(e.Graphics, Text, Theme.Heading, new Rectangle(chip.Right + Theme.U(12), chip.Y, Width - chip.Right - Theme.U(32), chip.Height), Theme.Text);
    }

    /// <summary>A gold icon on a small rounded tile.</summary>
    public static void IconChip(Graphics g, string icon, Rectangle r)
    {
        Theme.Box(g, r, Theme.GoldTint, Color.FromArgb(0x5A, 0x4F, 0x40), 7);
        Theme.Write(g, icon, Theme.Icon, r, Theme.Gold, Theme.Line | TextFormatFlags.HorizontalCenter);
    }
}

/// <summary>A text that wraps at the width it gets.</summary>
internal sealed class Note : Control
{
    private const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl;

    public Note(string text = "", Font? font = null, Color? colour = null)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        AccessibleRole = AccessibleRole.StaticText;
        Font = font ?? Theme.Body;
        ForeColor = colour ?? Theme.Second;
        BackColor = Theme.Base;
        Text = text;
    }

    public void Set(string text, Color? colour = null)
    {
        if (colour is { } c && c != ForeColor) ForeColor = c;
        if (text == Text) return;
        Text = text;
        Stack.Again(this);
    }

    public override Size GetPreferredSize(Size proposed) =>
        TextRenderer.MeasureText(Text.Length == 0 ? " " : Text, Font, new Size(proposed.Width > 0 ? proposed.Width : int.MaxValue, int.MaxValue), Wrap) + new Size(Theme.U(2), 0);

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); AccessibleName = Text; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor, Wrap);
    }
}

/// <summary>Names with their values, in as many columns as there is room for.</summary>
internal sealed class Facts : Control
{
    private IReadOnlyList<(string Name, string Value, Color Colour)> _facts = [];

    public Facts()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        AccessibleRole = AccessibleRole.StaticText;
        BackColor = Theme.Card;
    }

    public void Set(params (string Name, string Value, Color Colour)[] facts)
    {
        if (_facts.SequenceEqual(facts)) return;
        var more = _facts.Count != facts.Length;
        _facts = facts;
        AccessibleName = string.Join(". ", facts.Select(f => $"{f.Name}: {f.Value}"));
        Invalidate();
        if (more) Stack.Again(this);
    }

    private static int Columns(int width) => Math.Clamp(width / Theme.U(210), 1, 4);

    public override Size GetPreferredSize(Size proposed)
    {
        var width = proposed.Width > 0 ? proposed.Width : Width;
        var columns = Columns(width);
        return new Size(width, (_facts.Count + columns - 1) / columns * Theme.U(50));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        var columns = Columns(Width);
        var wide = Width / columns;
        for (var i = 0; i < _facts.Count; i++)
        {
            var (x, y) = (i % columns * wide, i / columns * Theme.U(50));
            Theme.Write(e.Graphics, _facts[i].Name, Theme.Small, new Rectangle(x, y, wide - Theme.U(12), Theme.U(20)), Theme.Muted);
            Theme.Write(e.Graphics, _facts[i].Value, Theme.Bold, new Rectangle(x, y + Theme.U(20), wide - Theme.U(12), Theme.U(22)), _facts[i].Colour);
        }
    }
}
