namespace HytaleManager;

/// <summary>A server in the list: its name and state, and buttons to start or stop it. A click on it shows that server.</summary>
internal sealed class ServerCard : Control
{
    private readonly PushButton _start = new(T("Start"), Glyphs.Play, ButtonLook.Gold) { High = 32 }, _stop = new(T("Stop"), Glyphs.Stop, ButtonLook.Danger) { High = 32 };
    private (string Name, Color Colour, string State, Color StateColour, string Details, bool Selected) _shown;
    private bool _hover;

    public ServerInstance Server { get; }
    public event Action? StartClicked, StopClicked;

    public ServerCard(ServerInstance server)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.ContainerControl, true);
        (Server, BackColor, Cursor, AccessibleRole) = (server, Theme.Card, Cursors.Hand, AccessibleRole.Grouping);
        Controls.AddRange([_start, _stop]);
        _start.Click += (_, _) => StartClicked?.Invoke();
        _stop.Click += (_, _) => StopClicked?.Invoke();
        foreach (var control in new Control[] { _start, _stop, this })
        {
            control.MouseEnter += (_, _) => Hover();
            control.MouseLeave += (_, _) => Hover();
        }
    }

    public void Set(string state, string details, bool selected, bool canStart, bool canStop)
    {
        var colour = ServerColours.All[Server.Settings.Colour].Colour;
        (_start.Visible, _stop.Visible, _start.Enabled, _stop.Enabled) = (Server.IsStopped, !Server.IsStopped, canStart, canStop);
        (_start.AccessibleName, _stop.AccessibleName) = (T($"Start {Server.Settings.Name}"), T($"Stop {Server.Settings.Name}"));
        var now = (Server.Settings.Name, colour, state, Theme.StateColour(Server.Runner.State), details, selected);
        if (now == _shown) return;
        _shown = now;
        AccessibleName = $"{now.Name}. {state}. {details}";
        Invalidate();
    }

    private void Hover()
    {
        var hover = ClientRectangle.Contains(PointToClient(MousePosition));
        if (hover != _hover) { _hover = hover; Invalidate(); }
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        foreach (var button in new[] { _start, _stop })
        {
            var size = button.GetPreferredSize(Size.Empty);
            button.SetBounds(Width - Theme.U(18) - size.Width, Height - Theme.U(16) - size.Height, size.Width, size.Height);
        }
    }

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); PerformLayout(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Base);
        var (name, colour, state, stateColour, details, selected) = _shown;
        Theme.Box(g, ClientRectangle, Theme.Card, selected ? Theme.Gold : _hover ? Theme.Edge : Theme.Border, 14);
        var chip = new Rectangle(Theme.U(18), Theme.U(18), Theme.U(34), Theme.U(34));
        Theme.Box(g, chip, Color.FromArgb(60, colour), colour, 7);
        Theme.Write(g, Glyphs.Server, Theme.Icon, chip, colour, Theme.Line | TextFormatFlags.HorizontalCenter);
        var x = chip.Right + Theme.U(12);
        Theme.Write(g, name, Theme.Heading, new Rectangle(x, Theme.U(14), Width - x - Theme.U(16), Theme.U(24)), Theme.Text);
        Theme.Dot(g, stateColour, new Rectangle(x, Theme.U(45), Theme.U(7), Theme.U(7)));
        Theme.Write(g, state, Theme.Small, new Rectangle(x + Theme.U(13), Theme.U(39), Width - x - Theme.U(28), Theme.U(19)), stateColour);
        Theme.Write(g, details, Theme.Small, new Rectangle(Theme.U(18), Height - Theme.U(42), Width - Theme.U(130), Theme.U(20)), Theme.Muted);
    }
}

/// <summary>The cards side by side, as many as there is room for.</summary>
internal sealed class CardGrid : Panel
{
    public CardGrid() => (DoubleBuffered, BackColor) = (true, Theme.Base);

    public int High { get; init; } = 118;
    public int LeastWide { get; init; } = 274;

    private (int Columns, int High, int Gap) Measure(int width) => (Math.Clamp((width + Theme.U(16)) / Theme.U(LeastWide + 16), 1, 4), Theme.U(High), Theme.U(16));

    public override Size GetPreferredSize(Size proposed)
    {
        var (columns, high, gap) = Measure(proposed.Width);
        var rows = (Controls.Count + columns - 1) / columns;
        return new Size(proposed.Width, Math.Max(0, rows * (high + gap) - gap));
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        var (columns, high, gap) = Measure(Width);
        var wide = (Width - (columns - 1) * gap) / columns;
        for (var i = 0; i < Controls.Count; i++) Controls[i].SetBounds(i % columns * (wide + gap), i / columns * (high + gap), wide, high);
    }

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); PerformLayout(); }
}
