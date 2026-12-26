namespace HytaleManager;

/// <summary>One step of a wizard.</summary>
internal sealed record WizardPage(string Title, string Glyph, string About, Control Content)
{
    /// <summary>Why it can't go on, or null.</summary>
    public Func<string?>? Problem { get; init; }

    /// <summary>It is about to be shown.</summary>
    public Action? Showing { get; init; }
}

/// <summary>Asks for several things, a step at a time, in the look of the app.</summary>
internal sealed class Wizard : Form
{
    private readonly WizardPage[] _pages;
    private readonly string _finish;
    private readonly Stack _body = new() { Gap = 14, BackColor = Theme.Card };
    private readonly Note _title = new("", Theme.Heading, Theme.Text), _step = new("", Theme.Small, Theme.Muted), _about = new(), _problem = new("", Theme.Bold, Theme.Red);
    private readonly IconTile[] _icons;
    private readonly PushButton _next = new("", look: ButtonLook.Gold), _back = new(T("Back")), _cancel = new(T("Cancel"));
    private readonly PushButton? _other;
    private readonly Row _buttons;
    private int _at;

    /// <summary>The button on the first step for something else was chosen.</summary>
    public bool OtherChosen { get; private set; }

    /// <param name="other">A button on the first step, for something else than going on.</param>
    public Wizard(string name, string finish, string? other, params WizardPage[] pages)
    {
        (_pages, _finish) = (pages, finish);
        (Text, FormBorderStyle, ShowInTaskbar, StartPosition, BackColor, AutoScaleMode, KeyPreview, DoubleBuffered) =
            (name, FormBorderStyle.None, false, FormStartPosition.CenterParent, Theme.Card, AutoScaleMode.None, true, true);
        _icons = [.. pages.Select(p => new IconTile(p.Glyph))];
        var titles = new Stack { Gap = 2, Controls = { _title } };
        if (pages.Length > 1) titles.Controls.Add(_step);
        var head = new Row([.. _icons, titles]) { Fill = titles, Gap = 14 };
        _body.Controls.AddRange([head, _about, .. pages.Select(p => p.Content), _problem]);
        Box.Tint(_body, Theme.Card);
        _buttons = new Row(_next, _back) { BackColor = Theme.Card };
        if (other != null) _buttons.Controls.Add(_other = new PushButton(other));
        _buttons.Controls.Add(_cancel);
        Controls.AddRange([_body, _buttons]);
        AcceptButton = _next;

        _next.Click += (_, _) => Next();
        _back.Click += (_, _) => Show(_at - 1);
        _cancel.Click += (_, _) => DialogResult = DialogResult.Cancel;
        if (_other != null) _other.Click += (_, _) => { OtherChosen = true; DialogResult = DialogResult.OK; };
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel; };

        // As high as the highest step, so that the buttons stay where they are.
        var high = 0;
        for (var i = 0; i < pages.Length; i++) { Show(i); high = Math.Max(high, _body.GetPreferredSize(new Size(Inside, 0)).Height); }
        ClientSize = new Size(Theme.U(640), high + Theme.U(24 + 40 + 20 + 36 + 24)); // room for a problem of two lines
        Show(0);
    }

    private static int Inside => Theme.U(640 - 48);

    internal int At => _at;

    internal void Next()
    {
        if (_pages[_at].Problem?.Invoke() is { } problem)
        {
            _problem.Set(problem);
            Stack.Show(_problem, true);
            return;
        }
        if (_at + 1 < _pages.Length) Show(_at + 1); else DialogResult = DialogResult.OK;
    }

    private void Show(int index)
    {
        _at = index;
        var page = _pages[index];
        page.Showing?.Invoke();
        _title.Set(page.Title);
        _step.Set(T($"Step {index + 1} of {_pages.Length}"));
        _about.Set(page.About);
        Stack.Show(_about, page.About.Length > 0, layOut: false);
        Stack.Show(_problem, false, layOut: false);
        for (var i = 0; i < _pages.Length; i++)
        {
            Stack.Show(_pages[i].Content, i == index, layOut: false);
            Stack.Show(_icons[i], i == index, layOut: false);
        }
        var last = index == _pages.Length - 1;
        _next.Text = last ? _finish : T("Next");
        Stack.Show(_back, index > 0, layOut: false);
        if (_other != null) Stack.Show(_other, index == 0, layOut: false);
        _title.Parent?.Parent?.PerformLayout();
        _body.PerformLayout();
        _buttons.PerformLayout();
        if (First(page.Content) is { } first && IsHandleCreated) first.Focus(); else ActiveControl = First(page.Content) ?? _next;
    }

    private static Control? First(Control control) => control is TextBox ? control : control.Controls.Cast<Control>().Select(First).FirstOrDefault(c => c != null);

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (_buttons == null) return;
        _body.SetBounds(Theme.U(24), Theme.U(24), Inside, Math.Max(1, ClientSize.Height - Theme.U(24 + 20 + 36 + 24)));
        _buttons.SetBounds(Theme.U(24), ClientSize.Height - Theme.U(24 + 36), Inside, Theme.U(36));
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.Dress(this); }

    /// <summary>A setting: its name and what it does, with the control for it at the right.</summary>
    public static Row Setting(string name, string about, Control control)
    {
        if (control is not Choice) control.AccessibleName = name; // a list says its own, with what is chosen
        if (control is Field field) field.Input.AccessibleName = name;
        var texts = new Stack { Gap = 1, Controls = { new Note(name, Theme.Bold, Theme.Text) } };
        if (about.Length > 0) texts.Controls.Add(new Note(about, Theme.Small, Theme.Muted));
        return new Row(texts, control) { Fill = texts, Gap = 16 };
    }
}

/// <summary>The settings of a new world, for the wizards.</summary>
internal sealed class WorldQuestions
{
    private readonly Field _name, _seed = new(T("Random")) { Wide = 250 };
    private readonly Choice _kind = new(T("Land"), T("Hytale's own world"), T("Flat"), T("Empty")) { Wide = 250 }, _mode = new(T("Game mode"), T("Adventure"), T("Creative")) { Wide = 250 },
        _loss = new(T("When players die"), T("Hytale's usual rules"), T("They keep everything"), T("They lose everything")) { Wide = 250 };
    private readonly Toggle _pvp = new(""), _fall = new("") { Checked = true }, _creatures = new("") { Checked = true };
    private long? _number;

    /// <param name="about">What is said of the name.</param>
    public WorldQuestions(string name, string about)
    {
        _name = new Field(name) { Wide = 250 };
        _name.Input.MaxLength = 60;
        _seed.Input.MaxLength = 20;
        _seed.Input.TextChanged += (_, _) => _seed.Wrong = false;
        Content = new Stack
        {
            Gap = 12,
            Controls =
            {
                Wizard.Setting(T("World name"), about, _name),
                Wizard.Setting(T("Seed"), T("A number, or empty for a random one."), _seed),
                Wizard.Setting(T("Land"), T("Flat and empty worlds are for building."), _kind),
                Wizard.Setting(T("Game mode"), T("To explore and survive, or to build freely."), _mode),
                Wizard.Setting(T("When players die"), "", _loss),
                Wizard.Setting(T("Players can hurt each other (PvP)"), "", _pvp),
                Wizard.Setting(T("Falling hurts"), "", _fall),
                Wizard.Setting(T("Creatures appear"), T("Animals, enemies and other characters."), _creatures),
            },
        };
    }

    public Stack Content { get; }

    /// <summary>The name if none is typed.</summary>
    public string Usual { get; set { field = value; _name.Input.PlaceholderText = value; } } = "";

    public string? Problem()
    {
        var typed = _seed.Input.Text.Trim();
        _number = null;
        if (typed.Length == 0) return null;
        if (long.TryParse(typed, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var number)) { _number = number; return null; }
        _seed.Wrong = true;
        return T("The seed has to be a whole number. Leave it empty for a random one.");
    }

    public string LandText => _kind.Selected switch { 1 => T("Flat"), 2 => T("Empty"), _ => T("Hytale's own world") };

    public WorldPlan Plan => new(_name.Input.Text.Trim() is { Length: > 0 } typed ? typed : Usual.Length > 0 ? Usual : _name.Input.PlaceholderText, _number)
    {
        Kind = (WorldKind)_kind.Selected, Creative = _mode.Selected == 1, Pvp = _pvp.Checked, FallDamage = _fall.Checked, Creatures = _creatures.Checked, Loss = (DeathLoss)_loss.Selected,
    };
}
