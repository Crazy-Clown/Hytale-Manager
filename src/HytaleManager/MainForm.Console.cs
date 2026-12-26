namespace HytaleManager;

// The Console page: what the selected server prints, and commands to it.
internal sealed partial class MainForm
{
    private readonly GameSettingsPage _gamePage = new();
    private readonly Choice _level = new(T("Show"), T("Everything"), T("Warnings and errors"), T("Errors only")) { Wide = 200 };
    private readonly Field _find = new(T("Only lines with this text"), Glyphs.Search);
    private readonly PushButton _commands = new(T("Commands"), Glyphs.Down), _send = new(T("Send"), Glyphs.Send, ButtonLook.Gold);
    private readonly Field _command = new(T("Type a command and press Enter"), font: Theme.Mono);
    private readonly ConsoleView _console = new();
    private readonly System.Windows.Forms.Timer _drawTimer = new() { Interval = 120 };
    private long _nextLine;
    private bool _drawFromEnd;
    private ConsoleFilter _filter = new(LineLevel.Info, "");

    /// <summary>The top, the console over all that is left, and the command under it.</summary>
    private sealed class ConsolePage : Panel
    {
        private readonly Control _top, _middle, _bottom;
        public ConsolePage(Control top, Control middle, Control bottom)
        {
            (_top, _middle, _bottom, BackColor, DoubleBuffered) = (top, middle, bottom, Theme.Base, true);
            Controls.AddRange([top, middle, bottom]);
        }

        private Rectangle Frame => new(Theme.U(28), Theme.U(76), Width - Theme.U(56), Math.Max(0, Height - Theme.U(154)));

        protected override void OnLayout(LayoutEventArgs e)
        {
            var width = Math.Max(1, Width - Theme.U(56));
            _top.SetBounds(Theme.U(28), Theme.U(24), width, Theme.U(36));
            _bottom.SetBounds(Theme.U(28), Height - Theme.U(60), width, Theme.U(36));
            _middle.Bounds = Rectangle.Inflate(Frame, -Theme.U(12), -Theme.U(10));
        }

        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); PerformLayout(); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e) => Theme.Box(e.Graphics, Frame, Theme.CardDark, Theme.Border, 12);
    }

    private Control BuildConsolePage()
    {
        _level.Chosen += _ => ShowConsoleAgain();
        _find.Input.TextChanged += (_, _) => ShowConsoleAgain();
        _commands.Click += (_, _) => ShowCommands();
        _send.Click += (_, _) => SendCommand();
        _command.Input.KeyDown += OnCommandKey;
        _drawTimer.Tick += (_, _) => DrawLines();
        _drawTimer.Start();
        Disposed += (_, _) => _drawTimer.Dispose();
        return new ConsolePage(new Row(_level, _find) { Fill = _find, BackColor = Theme.Base }, _console, new Row(_commands, _command, _send) { Fill = _command, BackColor = Theme.Base });
    }

    private void RefreshConsole() => _command.Enabled = _send.Enabled = Server?.Runner.State is ServerState.Starting or ServerState.Running;

    /// <summary>Another server or another filter: everything is shown again from the start.</summary>
    private void ShowConsoleAgain()
    {
        _filter = new ConsoleFilter(_level.Selected switch { 1 => LineLevel.Warning, 2 => LineLevel.Error, _ => LineLevel.Info }, _find.Input.Text);
        _nextLine = 0;
        _console.Clear();
        _drawFromEnd = true;
        DrawLines();
    }

    private void DrawLines()
    {
        if (Server is not { } server) return;
        if (!_console.Visible) { _drawFromEnd = true; return; } // it has no size yet, and nobody sees it
        var lines = server.Console.Read(ref _nextLine).Where(_filter.Shows).ToList();
        if (lines.Count == 0) return;
        _console.AddLines(lines, follow: _drawFromEnd);
        _drawFromEnd = false;
    }

    private void SendCommand()
    {
        if (_command.Input.Text.Trim() is { Length: > 0 } command && Server?.Send(command) == true) _command.Input.Clear();
    }

    private void OnCommandKey(object? sender, KeyEventArgs e)
    {
        var history = Server?.History;
        switch (e.KeyCode)
        {
            case Keys.Enter: SendCommand(); break;
            case Keys.Up when history?.Older(_command.Input.Text) is { } older: PutCommand(older); break;
            case Keys.Down when history?.Newer(_command.Input.Text) is { } newer: PutCommand(newer); break;
            default: return;
        }
        e.Handled = e.SuppressKeyPress = true;
    }

    private void PutCommand(string text)
    {
        _command.Input.Text = text;
        _command.Input.SelectionStart = text.Length;
        _command.Input.Focus();
    }

    /// <summary>The favourites, and everyday commands by subject. Choosing one puts it in the box, to finish and send.</summary>
    private void ShowCommands()
    {
        var menu = MenuLook.NewMenu();
        var world = Server?.DefaultWorld ?? "default";
        void Add(ToolStripItemCollection to, string text, string shown) => to.Add(new ToolStripMenuItem(shown.Replace("&", "&&"), null, (_, _) => PutCommand(text)));
        foreach (var favourite in _settings.FavouriteCommands) Add(menu.Items, favourite, "★  " + favourite);
        if (_command.Input.Text.Trim() is { Length: > 0 } typed)
        {
            var known = _settings.FavouriteCommands.Contains(typed);
            menu.Items.Add(new ToolStripMenuItem((known ? T($"Remove from favourites: {typed}") : T($"Add to favourites: {typed}")).Replace("&", "&&"), null, (_, _) =>
            {
                if (known) _settings.FavouriteCommands.Remove(typed); else _settings.FavouriteCommands.Add(typed);
                Save();
            }));
        }
        if (menu.Items.Count > 0) menu.Items.Add(new ToolStripSeparator());
        foreach (var group in ServerCommands.All.GroupBy(c => c.Group))
        {
            var sub = new ToolStripMenuItem(group.Key);
            sub.DropDown.BackColor = Theme.Card;
            ((ToolStripDropDownMenu)sub.DropDown).ShowImageMargin = false;
            foreach (var command in group) Add(sub.DropDownItems, command.Text.Replace("{world}", world), $"{command.Description}   —   {command.Text.Replace("{world}", world).Trim()}");
            menu.Items.Add(sub);
        }
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(_commands, new Point(0, -Theme.U(4)), ToolStripDropDownDirection.AboveRight);
    }
}
