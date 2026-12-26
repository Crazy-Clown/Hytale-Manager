using System.ComponentModel;

namespace HytaleManager;

internal enum ButtonLook { Plain, Gold, Danger }

/// <summary>A rounded button with an icon, a text, or both.</summary>
internal sealed class PushButton : Button
{
    private bool _hover, _down;

    public PushButton(string text, string? icon = null, ButtonLook look = ButtonLook.Plain)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        Font = Theme.Bold;
        Cursor = Cursors.Hand;
        (Text, Icon, Look) = (text, icon, look);
    }

    public string? Icon { get; set { field = value; Invalidate(); } }

    public ButtonLook Look { get; set { field = value; Invalidate(); } }

    public int High { get; init; } = 36;

    private int IconRoom => Icon == null ? 0 : Theme.U(16) + (Text.Length > 0 ? Theme.U(8) : 0);

    public override Size GetPreferredSize(Size proposed) =>
        new(Text.Length == 0 ? Theme.U(High) : IconRoom + Theme.WidthOf(Text, Font) + Theme.U(34), Theme.U(High));

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Base);
        var lit = Enabled && _hover && !_down;
        var (face, edge, ink) = Look switch
        {
            _ when !Enabled => (Theme.CardDark, Theme.Border, Theme.Edge),
            ButtonLook.Gold => (lit ? Theme.GoldLight : Theme.Gold, Theme.Gold, Theme.GoldInk),
            ButtonLook.Danger => (lit ? Theme.RedHover : Theme.RedFace, Theme.RedHover, Color.White),
            _ => (lit ? Theme.Hover : Theme.Card, lit ? Theme.Gold : Theme.Edge, lit ? Theme.GoldLight : Theme.Text),
        };
        Theme.Box(g, ClientRectangle, face, Focused && ShowFocusCues ? Color.White : edge, 7);
        if (Text.Length == 0)
        {
            Theme.Write(g, Icon ?? "", Theme.IconSmall, ClientRectangle, ink, Theme.Line | TextFormatFlags.HorizontalCenter);
            return;
        }
        var x = Math.Max(Theme.U(8), (Width - IconRoom - Theme.WidthOf(Text, Font)) / 2);
        if (Icon != null) Theme.Write(g, Icon, Theme.IconSmall, new Rectangle(x, 0, Theme.U(18), Height), ink);
        Theme.Write(g, Text, Font, new Rectangle(x + IconRoom, 0, Width - x - IconRoom - Theme.U(4), Height), ink);
    }

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Stack.Again(this); Invalidate(); }
    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
}

/// <summary>A page in the sidebar.</summary>
internal sealed class NavButton : RadioButton
{
    private readonly string _icon;
    private bool _hover;

    public NavButton(string text, string icon)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        (Text, _icon, Font, Cursor) = (text, icon, Theme.Bold, Cursors.Hand);
    }

    public override Size GetPreferredSize(Size proposed) => new(proposed.Width, Theme.U(42));

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Side);
        if (Checked || _hover) Theme.Box(e.Graphics, ClientRectangle, Checked ? Theme.Card : Theme.CardDark, Checked ? Theme.Edge : null, 7);
        if (Focused && ShowFocusCues) Theme.Box(e.Graphics, ClientRectangle, Theme.Card, Theme.Gold, 7);
        var ink = Checked ? Theme.GoldLight : _hover ? Theme.Text : Theme.Second;
        Theme.Write(e.Graphics, _icon, Theme.Icon, new Rectangle(Theme.U(13), 0, Theme.U(22), Height), ink);
        Theme.Write(e.Graphics, Text, Font, new Rectangle(Theme.U(45), 0, Width - Theme.U(50), Height), ink);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }
}

/// <summary>An on/off switch with its text.</summary>
internal sealed class Toggle : CheckBox
{
    public Toggle(string text)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        (Text, Font, Cursor) = (text, Theme.Body, Cursors.Hand);
    }

    public override Size GetPreferredSize(Size proposed) => new(Text.Length == 0 ? Theme.U(41) : Theme.U(56) + Theme.WidthOf(Text, Font), Theme.U(28));

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        var track = new Rectangle(0, (Height - Theme.U(22)) / 2, Theme.U(40), Theme.U(22));
        Theme.Box(g, track, Checked ? Theme.Gold : Theme.CardDark, Focused && ShowFocusCues ? Color.White : Checked ? Theme.Gold : Theme.Edge, 11);
        var knob = Theme.U(14);
        Theme.Dot(g, Checked ? Theme.GoldInk : Theme.Second, new Rectangle(Checked ? track.Right - knob - Theme.U(4) : Theme.U(4), track.Y + (track.Height - knob) / 2, knob, knob));
        Theme.Write(g, Text, Font, new Rectangle(Theme.U(52), 0, Width - Theme.U(52), Height), Enabled ? Theme.Text : Theme.Muted);
    }

    protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }
}

/// <summary>A rounded box to type in.</summary>
internal class Field : Control
{
    public TextBox Input { get; }
    private readonly string? _icon;

    public Field(string placeholder = "", string? icon = null, Font? font = null)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.ContainerControl, true);
        SetStyle(ControlStyles.Selectable, false);
        _icon = icon;
        TabStop = false;
        Cursor = Cursors.IBeam;
        Input = new TextBox
        {
            BorderStyle = BorderStyle.None, BackColor = Theme.CardDark, ForeColor = Theme.Text, Font = font ?? Theme.Body, AutoSize = false, PlaceholderText = placeholder, AccessibleName = placeholder,
        };
        Input.GotFocus += (_, _) => Invalidate();
        Input.LostFocus += (_, _) => Invalidate();
        Controls.Add(Input);
    }

    public int Wide { get; init; } = 240;

    /// <summary>Room for several lines of text.</summary>
    public bool Tall
    {
        get;
        init
        {
            field = value;
            if (!value) return;
            (Input.Multiline, Input.AcceptsReturn, Input.WordWrap, Input.ScrollBars, Input.Font) = (value, value, false, ScrollBars.Both, Theme.Mono);
        }
    }

    /// <summary>What is typed isn't right: the edge is red.</summary>
    public bool Wrong { get; set { if (field == value) return; field = value; Invalidate(); } }

    public override Size GetPreferredSize(Size proposed) => new(proposed.Width > 0 ? proposed.Width : Theme.U(Wide), Theme.U(Tall ? 120 : 36));

    protected override void OnLayout(LayoutEventArgs e)
    {
        var left = Theme.U(_icon == null ? 12 : 34);
        if (Tall) Input.SetBounds(left, Theme.U(8), Math.Max(1, Width - left - Theme.U(8)), Math.Max(1, Height - Theme.U(16)));
        else Input.SetBounds(left, (Height - Input.PreferredHeight) / 2, Math.Max(1, Width - left - Theme.U(10)), Input.PreferredHeight + Theme.U(4)); // the placeholder is drawn a little lower than text
    }

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); PerformLayout(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Input.Focus(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Card);
        Theme.Box(e.Graphics, ClientRectangle, Theme.CardDark, Wrong ? Theme.Red : Input.Focused ? Theme.Gold : Theme.Edge, 7);
        if (_icon != null) Theme.Write(e.Graphics, _icon, Theme.IconSmall, new Rectangle(Theme.U(12), 0, Theme.U(18), Height), Theme.Muted);
    }
}

/// <summary>A field for a whole number. A number is taken over when the field is left or Enter is pressed; anything else goes back to what it was.</summary>
internal sealed class NumberField : Field
{
    private readonly int _least, _most;

    public event Action? ValueChanged;

    public NumberField(string name, int least, int most)
    {
        (_least, _most) = (least, most);
        Wide = 90;
        Input.AccessibleName = name;
        Input.MaxLength = 6;
        Input.Leave += (_, _) => Take();
        Input.KeyDown += (_, e) =>
        {
            if (e.KeyCode is not (Keys.Enter or Keys.Up or Keys.Down)) return;
            e.Handled = e.SuppressKeyPress = true;
            if (e.KeyCode != Keys.Enter && int.TryParse(Input.Text, out var n)) Input.Text = $"{n + (e.KeyCode == Keys.Up ? 1 : -1)}";
            Take();
        };
    }

    public int Value { get; set { field = Math.Clamp(value, _least, _most); Input.Text = $"{field}"; } }

    private void Take()
    {
        var before = Value;
        Value = int.TryParse(Input.Text, out var typed) ? typed : before;
        if (Value != before) ValueChanged?.Invoke();
    }
}

/// <summary>Shows what is chosen, and opens a list to choose something else. The arrow keys work too.</summary>
internal sealed class Choice : Control
{
    private IReadOnlyList<(string Text, Color? Colour)> _items = [];
    private bool _hover;

    /// <summary>The user chose something else.</summary>
    public event Action<int>? Chosen;

    public Choice(string name, params string[] items)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        (Font, Cursor, AccessibleRole) = (Theme.Body, Cursors.Hand, AccessibleRole.ComboBox);
        Name = name;
        Set([.. items.Select(i => (i, (Color?)null))], 0);
    }

    public int Wide { get; init; } = 180;

    public int Selected { get; private set; }

    public void Set(IReadOnlyList<(string Text, Color? Colour)> items, int selected)
    {
        if (_items.SequenceEqual(items) && Selected == selected) return;
        (_items, Selected) = (items, selected);
        AccessibleName = $"{Name}: {(selected >= 0 && selected < items.Count ? items[selected].Text : "")}";
        Invalidate();
    }

    private void Choose(int index)
    {
        if (index < 0 || index >= _items.Count || index == Selected) return;
        Set(_items, index);
        Chosen?.Invoke(index);
    }

    public override Size GetPreferredSize(Size proposed) => new(proposed.Width > 0 ? proposed.Width : Theme.U(Wide), Theme.U(36));

    private void Open()
    {
        if (_items.Count == 0) return;
        var menu = MenuLook.NewMenu();
        menu.ShowImageMargin = _items.Any(i => i.Colour != null);
        menu.MinimumSize = new Size(Width, 0);
        for (var i = 0; i < _items.Count; i++)
        {
            var index = i;
            var item = new ToolStripMenuItem(_items[i].Text.Replace("&", "&&")) { Padding = new Padding(0, Theme.U(4), 0, Theme.U(4)), Font = i == Selected ? Theme.Bold : Theme.Body };
            if (_items[i].Colour is { } colour)
            {
                var picture = new Bitmap(16, 16);
                using (var g = Graphics.FromImage(picture)) Theme.Dot(g, colour, new Rectangle(3, 3, 10, 10));
                item.Image = picture;
            }
            item.Click += (_, _) => Choose(index);
            menu.Items.Add(item);
        }
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(this, new Point(0, Height + Theme.U(2)));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        Theme.Box(g, ClientRectangle, _hover && Enabled ? Theme.Hover : Theme.CardDark, Focused ? Theme.Gold : Theme.Edge, 7);
        var x = Theme.U(12);
        if (Selected >= 0 && Selected < _items.Count)
        {
            var (text, colour) = _items[Selected];
            if (colour is { } c) { Theme.Dot(g, c, new Rectangle(x, (Height - Theme.U(10)) / 2, Theme.U(10), Theme.U(10))); x += Theme.U(18); }
            Theme.Write(g, text, Font, new Rectangle(x, 0, Width - x - Theme.U(30), Height), Enabled ? Theme.Text : Theme.Muted);
        }
        Theme.Write(g, Glyphs.Down, Theme.IconSmall, new Rectangle(Width - Theme.U(26), 0, Theme.U(18), Height), Enabled ? Theme.Second : Theme.Edge);
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Up or Keys.Down && !e.Alt) Choose(Selected + (e.KeyCode == Keys.Up ? -1 : 1));
        else if (e.KeyCode is Keys.Space or Keys.Enter or Keys.F4 or Keys.Down) Open();
        else return;
        e.Handled = e.SuppressKeyPress = true;
    }

    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); if (e.Button == MouseButtons.Left) Open(); }
    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
}

/// <summary>How far something is, in percent; a moving piece while that isn't known.</summary>
internal sealed class ProgressLine : Control
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 40 };
    private double? _percent;

    public ProgressLine()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        AccessibleRole = AccessibleRole.ProgressBar;
        _timer.Tick += (_, _) => Invalidate();
    }

    public void Set(double? percent)
    {
        _percent = percent;
        _timer.Enabled = percent == null && Visible;
        Invalidate();
    }

    public override Size GetPreferredSize(Size proposed) => new(proposed.Width > 0 ? proposed.Width : Theme.U(200), Theme.U(10));

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Card);
        Theme.Box(e.Graphics, ClientRectangle, Theme.CardDark, Theme.Border, 5);
        var piece = Width / 4;
        var r = _percent is { } p ? new Rectangle(0, 0, (int)(Width * Math.Clamp(p, 0, 100) / 100), Height)
            : new Rectangle((int)(Environment.TickCount64 / 5 % (Width + piece)) - piece, 0, piece, Height);
        Theme.Box(e.Graphics, Rectangle.Intersect(r, ClientRectangle), Theme.Gold, null, 5);
    }

    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); _timer.Enabled = Visible && _percent == null; }
    protected override void Dispose(bool disposing) { if (disposing) _timer.Dispose(); base.Dispose(disposing); }
}
