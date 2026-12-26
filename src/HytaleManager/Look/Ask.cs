namespace HytaleManager;

/// <summary>Questions and messages, in the look of the app, over the window they belong to.</summary>
internal sealed class Ask : Form
{
    internal int Answer => _answer;
    private int _answer;
    private readonly (string Label, Field Field)[] _fields;

    internal Ask(string heading, string text, string[] buttons, ButtonLook look, int standard, int cancel, (string Label, Field Field)[] fields, string? glyph = null, (string Name, string Value)[]? facts = null)
    {
        (Text, FormBorderStyle, ShowInTaskbar, StartPosition, BackColor, AutoScaleMode, KeyPreview) =
            (heading, FormBorderStyle.None, false, FormStartPosition.CenterParent, Theme.Card, AutoScaleMode.None, true);
        (_answer, _fields) = (cancel, fields);
        var stack = new Stack { Padding = new Padding(Theme.U(24)), Gap = 14, BackColor = Theme.Card };
        var title = new Note(heading, Theme.Heading, Theme.Text) { BackColor = Theme.Card };
        stack.Controls.Add(glyph == null ? title : new Row(new IconTile(glyph), title) { Fill = title, Gap = 14, BackColor = Theme.Card });
        if (facts != null) stack.Controls.Add(new FactBox(facts));
        stack.Controls.Add(new Note(text) { BackColor = Theme.Card });
        foreach (var (label, field) in fields)
        {
            field.Input.AccessibleName = label;
            stack.Controls.Add(new Stack { Gap = 4, BackColor = Theme.Card, Controls = { new Note(label, Theme.Bold, Theme.Text) { BackColor = Theme.Card }, field } });
        }
        var row = new Row { BackColor = Theme.Card };
        for (var i = 0; i < buttons.Length; i++)
        {
            var index = i;
            var button = new PushButton(buttons[i], look: i == 0 ? look : ButtonLook.Plain);
            button.Click += (_, _) => { _answer = index; DialogResult = DialogResult.OK; };
            row.Controls.Add(button);
            if (i == standard) AcceptButton = button;
        }
        stack.Controls.Add(row);
        var width = Theme.U(500);
        ClientSize = stack.GetPreferredSize(new Size(width, 0));
        stack.Dock = DockStyle.Fill;
        Controls.Add(stack);
        ActiveControl = fields.Length > 0 ? fields[0].Field.Input : (Control)AcceptButton!; // only once they are in the window
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel; };
    }

    /// <summary>The fields belong to who asks: they are read afterwards, and shown again if something was wrong.</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing) foreach (var (_, field) in _fields) field.Parent?.Controls.Remove(field);
        base.Dispose(disposing);
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.Dress(this); }

    /// <summary>Asks to choose one of the buttons. Esc counts as <paramref name="cancel"/>.</summary>
    /// <param name="standard">The button Enter presses.</param>
    public static int Choose(IWin32Window owner, string heading, string text, string[] buttons, int cancel, ButtonLook look = ButtonLook.Gold, int standard = 0, params (string Label, Field Field)[] fields)
    {
        if (owner is Control { Visible: false } hidden && hidden.FindForm() is MainForm main) main.ShowWindow(); // it was in the notification area
        using var ask = new Ask(heading, text, buttons, look, standard, cancel, fields);
        ask.ShowDialog(owner);
        AppLog.Write(buttons.Length == 1 ? $"Told: {heading}. {text}" : $"Asked: {heading} → {buttons[ask._answer]}");
        return ask._answer;
    }

    /// <summary>Asks about a change to the PC: with an icon, and what is going to change in a table.</summary>
    public static bool SureOfChange(IWin32Window owner, string glyph, string heading, (string Name, string Value)[] facts, string text, string yes, string no)
    {
        if (owner is Control { Visible: false } hidden && hidden.FindForm() is MainForm main) main.ShowWindow();
        using var ask = new Ask(heading, text, [yes, no], ButtonLook.Gold, 0, 1, [], glyph, facts);
        ask.ShowDialog(owner);
        AppLog.Write($"Asked: {heading} → {(ask._answer == 0 ? yes : no)}");
        return ask._answer == 0;
    }

    public static bool Sure(IWin32Window owner, string heading, string text, string yes) => Choose(owner, heading, text, [yes, T("Cancel")], 1) == 0;

    /// <summary>For something that can't be undone: the button is red, and Enter doesn't press it.</summary>
    public static bool SureOfRisk(IWin32Window owner, string heading, string text, string yes, string no) =>
        Choose(owner, heading, text, [yes, no], 1, ButtonLook.Danger, standard: 1) == 0;

    public static void Tell(IWin32Window owner, string heading, string text) => Choose(owner, heading, text, [T("OK")], 0);
}

/// <summary>The icon beside the heading of a question.</summary>
internal sealed class IconTile : Control
{
    private readonly string _icon;

    public IconTile(string icon)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        SetStyle(ControlStyles.Selectable, false);
        (_icon, TabStop, BackColor) = (icon, false, Theme.Card);
    }

    public override Size GetPreferredSize(Size proposed) => new(Theme.U(40), Theme.U(40));

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        Box.IconChip(e.Graphics, _icon, ClientRectangle);
    }
}

/// <summary>Names with their values, one under the other in a darker box.</summary>
internal sealed class FactBox : Control
{
    private readonly (string Name, string Value)[] _facts;

    public FactBox((string Name, string Value)[] facts)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        (_facts, TabStop, BackColor, AccessibleRole) = (facts, false, Theme.Card, AccessibleRole.StaticText);
        AccessibleName = string.Join(". ", facts.Select(f => $"{f.Name}: {f.Value}"));
    }

    public override Size GetPreferredSize(Size proposed) => new(proposed.Width > 0 ? proposed.Width : Width, _facts.Length * Theme.U(28) + Theme.U(20));

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        Theme.Box(e.Graphics, ClientRectangle, Theme.CardDark, Theme.Border, 10);
        var (side, names) = (Theme.U(16), Theme.U(110));
        for (var i = 0; i < _facts.Length; i++)
        {
            var y = Theme.U(10) + i * Theme.U(28);
            Theme.Write(e.Graphics, _facts[i].Name, Theme.Body, new Rectangle(side, y, names, Theme.U(28)), Theme.Muted);
            Theme.Write(e.Graphics, _facts[i].Value, Theme.Bold, new Rectangle(side + names, y, Width - names - 2 * side, Theme.U(28)), Theme.Text);
        }
    }
}
