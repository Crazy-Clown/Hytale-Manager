namespace HytaleManager;

/// <summary>A world in the list: whether it is loaded, and buttons to load it or do something else with it.</summary>
internal sealed class WorldCard : Control
{
    private readonly PushButton _load = new(T("Load World"), Glyphs.Play, ButtonLook.Gold) { High = 32 }, _more = new("", Glyphs.More) { High = 32 };
    private readonly WorldFacts _facts;
    private (string State, Color Colour, bool Active) _shown;

    public GameWorld World { get; }
    public event Action? LoadClicked;
    public event Action<Control>? MoreClicked;

    public WorldCard(GameWorld world, WorldFacts facts)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.ContainerControl, true);
        (World, _facts, BackColor, AccessibleRole) = (world, facts, Theme.Card, AccessibleRole.Grouping);
        (_load.AccessibleName, _more.AccessibleName) = (T($"Load {facts.Title}"), T($"More for {facts.Title}"));
        Controls.AddRange([_load, _more]);
        _load.Click += (_, _) => LoadClicked?.Invoke();
        _more.Click += (_, _) => MoreClicked?.Invoke(_more);
    }

    public void Set(string state, Color colour, bool active, bool canChange)
    {
        (_load.Visible, _load.Enabled, _more.Enabled) = (!active, canChange, canChange);
        if (_shown == (state, colour, active)) return;
        _shown = (state, colour, active);
        AccessibleName = $"{_facts.Title}. {state}";
        Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        var x = Width - Theme.U(18);
        foreach (var button in new[] { _more, _load })
        {
            var size = button.GetPreferredSize(Size.Empty);
            button.SetBounds(x -= size.Width, Height - Theme.U(16) - size.Height, size.Width, size.Height);
            x -= Theme.U(8);
        }
    }

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); PerformLayout(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Base);
        var (state, colour, active) = _shown;
        Theme.Box(g, ClientRectangle, Theme.Card, active ? Theme.Gold : Theme.Border, 14);
        var chip = new Rectangle(Theme.U(18), Theme.U(18), Theme.U(34), Theme.U(34));
        Theme.Box(g, chip, Theme.GoldTint, Theme.Gold, 7);
        Theme.Write(g, Glyphs.World, Theme.Icon, chip, Theme.Gold, Theme.Line | TextFormatFlags.HorizontalCenter);
        var x = chip.Right + Theme.U(12);
        Theme.Write(g, _facts.Title, Theme.Heading, new Rectangle(x, Theme.U(14), Width - x - Theme.U(16), Theme.U(24)), Theme.Text);
        Theme.Dot(g, colour, new Rectangle(x, Theme.U(45), Theme.U(7), Theme.U(7)));
        Theme.Write(g, state, Theme.Small, new Rectangle(x + Theme.U(13), Theme.U(39), Width - x - Theme.U(28), Theme.U(19)), colour);
        Theme.Write(g, T($"Seed {_facts.Seed ?? T("random")}"), Theme.Small, new Rectangle(Theme.U(18), Theme.U(64), Width - Theme.U(36), Theme.U(20)), Theme.Muted);
        Theme.Write(g, _facts.LastPlayed is { } played ? T($"Last played {played:g}") : T("Not made yet: made at its first start"), Theme.Small, new Rectangle(Theme.U(18), Theme.U(84), Width - Theme.U(36), Theme.U(20)), Theme.Muted);
    }
}
