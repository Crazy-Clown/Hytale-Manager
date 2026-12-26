using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HytaleManager;

/// <summary>
/// Everything in a server's config.json and in the config.json of its worlds, as a form. It is built from what the server says
/// about its own settings, so nothing is left out. What isn't filled in isn't in the file, and the server's default counts.
/// </summary>
internal sealed class GameSettingsPage : Panel
{
    private readonly Choice _which = new(T("Settings of")) { Wide = 260 };
    private readonly Field _search = new(T("Search settings"), Glyphs.Search) { Wide = 220 };
    private readonly PushButton _newWorld = new(T("New World"), Glyphs.Add), _openFolder = new("", Glyphs.Folder);
    private readonly PushButton _save = new(T("Save")), _saveRestart = new(T("Save & Restart"), look: ButtonLook.Gold), _revert = new(T("Revert"));
    private readonly Note _barText = new("", Theme.Bold, Theme.Amber), _nothing = new(T("No setting matches."));
    private readonly Stack _top, _bar, _list = new() { AutoScroll = true, Padding = new Padding(Theme.U(28), Theme.U(4), Theme.U(28), Theme.U(28)), Gap = 16, BackColor = Theme.Base };

    private readonly List<Section> _sections = [];
    private readonly HashSet<string> _wrong = []; // the paths of values that can't be saved as they are typed
    private readonly ConfigEdits _edits = new();
    private ServerInstance? _server;
    private IReadOnlyList<GameWorld> _worlds = [];
    private GameWorld? _world; // null: the server itself
    private bool _wasStopped = true;
    private JsonObject _file = [];

    /// <summary>Stop the server, and start it again.</summary>
    public event Action<ServerInstance>? RestartWanted;

    public event Action? NewWorldWanted;

    public GameSettingsPage()
    {
        BackColor = Theme.Base;
        _openFolder.AccessibleName = T("Open the folder of this file");
        _bar = new Stack { Gap = 8, BackColor = Theme.Card, Controls = { _barText, new Row(_saveRestart, _save, _revert) { BackColor = Theme.Card } } };
        _top = new Stack { Padding = new Padding(Theme.U(28), Theme.U(24), Theme.U(28), Theme.U(12)), Gap = 12, BackColor = Theme.Base };
        _top.Controls.Add(new Row(_which, _search, _newWorld, _openFolder) { Fill = _search, BackColor = Theme.Base });
        _top.Controls.Add(new Box("", "", _bar) { EdgeColour = Theme.Gold });
        Controls.Add(_list);
        Controls.Add(_top);

        _which.Chosen += index => { if (MayLeave()) Open(index == 0 ? null : _worlds[index - 1]); else ShowChoice(); };
        _search.Input.TextChanged += (_, _) => Search();
        _revert.Click += (_, _) => Open(_world);
        _save.Click += (_, _) => Save();
        _saveRestart.Click += (_, _) => { if (Save()) RestartWanted?.Invoke(_server!); };
        _newWorld.Click += (_, _) => { if (_server != null && MayLeave()) NewWorldWanted?.Invoke(); };
        _openFolder.Click += (_, _) => { if (_server != null) MainForm.OpenFolder(this, Path.GetDirectoryName(FileOf(_world))!); };
        ShowBar();
    }

    private string FileOf(GameWorld? world) => world == null ? _server!.ConfigPath : Worlds.ConfigOf(_server!.Layout, world);

    protected override void OnLayout(LayoutEventArgs e)
    {
        var high = _top.GetPreferredSize(new Size(Width, 0)).Height;
        _top.SetBounds(0, 0, Width, high);
        _list.SetBounds(0, high, Width, Math.Max(0, Height - high));
    }

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); PerformLayout(); }

    /// <summary>Shows a server's settings, as they are in its files now; what is being changed stays.</summary>
    public void Show(ServerInstance? server)
    {
        if (server == _server && _edits.Count + _wrong.Count > 0) return;
        if (server != _server) _world = null;
        _server = server;
        Open(_world);
    }

    /// <summary>The state of the server changed.</summary>
    public void ShowState()
    {
        if (_server == null) return;
        // The server writes its files when it stops, so what is shown may be old then.
        if (_server.IsStopped && !_wasStopped && Visible) Show(_server);
        if (Visible || !_server.IsStopped) _wasStopped = _server.IsStopped; // while it is hidden, that waits until it is seen
        ShowBar();
    }

    public bool HasUnsaved => _edits.Count + _wrong.Count > 0;

    /// <summary>True if there is nothing to save, or the user saved it or let it go.</summary>
    public bool MayLeave()
    {
        if (!HasUnsaved) return true;
        switch (Ask.Choose(this, T("Unsaved changes"), T($"You changed settings of “{_server!.Settings.Name}” that aren't saved yet."), [T("Save"), T("Discard"), T("Cancel")], 2))
        {
            case 0: return Save();
            case 1: _edits.Clear(); _wrong.Clear(); return true;
            default: return false;
        }
    }

    /// <summary>Shows only the settings with this text.</summary>
    public void SearchFor(string text) => _search.Input.Text = text;

    /// <summary>Shows the settings of a world, as chosen on the Worlds page.</summary>
    public void ShowWorld(GameWorld world) { if (_server != null && MayLeave()) Open(world); }

    private void Open(GameWorld? world)
    {
        _edits.Clear();
        _wrong.Clear();
        _worlds = _server == null ? [] : Worlds.All(_server.Layout);
        _world = world != null && _worlds.Contains(world) ? world : null;
        ShowChoice();
        _list.SuspendLayout();
        foreach (Control old in _list.Controls.Cast<Control>().ToList()) if (old != _nothing) old.Dispose();
        _list.Controls.Clear();
        _sections.Clear();
        _which.Enabled = _search.Enabled = _newWorld.Enabled = _openFolder.Enabled = _server != null;
        if (_server == null) _list.Controls.Add(new Note(T("Add a server first, on the Servers page.")));
        else
        {
            try
            {
                _file = _server.ReadConfig(FileOf(_world));
                Build();
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                _list.Controls.Add(new Note(T($"The settings can't be read, so they can't be changed here. {ex.Message}"), colour: Theme.Red));
            }
        }
        _list.ResumeLayout(performLayout: true);
        Search();
        ShowBar();
    }

    private void ShowChoice() => _which.Set([(T("Server settings"), null), .. _worlds.Select(w => (T($"World: {Worlds.Facts(_server!.Layout, w).Title}") + (_server.IsActive(w) ? T(" (loaded)") : ""), (Color?)null))], _world == null ? 0 : _worlds.ToList().IndexOf(_world) + 1);

    // ───────────────────────────── The form ─────────────────────────────

    private sealed class Entry(string words, Control row)
    {
        public string Words => words;
        public Control Row => row;
    }

    /// <summary>A card with settings that belong together. Its rows are made when it is first unfolded.</summary>
    private sealed class Section
    {
        private readonly Func<List<Entry>> _make;
        private readonly Stack _rows = new() { Gap = 18, BackColor = Theme.Card };
        private readonly Row _head;
        private readonly PushButton _fold = new(T("Show")) { High = 32 };
        private List<Entry>? _entries;
        private bool _open;
        public Box Box { get; }

        public Section(string title, string icon, string about, bool open, Func<List<Entry>> make)
        {
            _make = make;
            var inside = new Stack { Gap = 14, BackColor = Theme.Card };
            var note = new Note(about, colour: Theme.Muted);
            _head = new Row(note, _fold) { Fill = note, BackColor = Theme.Card };
            inside.Controls.Add(_head);
            inside.Controls.Add(_rows);
            Box = new Box(title, icon, inside);
            _fold.AccessibleName = T($"Show or hide {title}");
            _fold.Click += (_, _) => { _open = !_open; Filter(""); Stack.Again(Box); Stack.Again(_rows); };
            _open = open;
            Filter("");
        }

        /// <summary>Shows the rows with this text in them; without a text all, if it is unfolded. False if there are none.</summary>
        public bool Filter(string search)
        {
            var show = _open || search.Length > 0;
            if (show && _entries == null)
            {
                _entries = _make();
                _rows.SuspendLayout();
                _rows.Controls.AddRange([.. _entries.Select(e => e.Row)]);
                _rows.ResumeLayout(performLayout: false);
            }
            var any = false;
            foreach (var entry in _entries ?? [])
            {
                var match = Box.Text.Contains(search, StringComparison.CurrentCultureIgnoreCase) || entry.Words.Contains(search, StringComparison.CurrentCultureIgnoreCase);
                Stack.Show(entry.Row, match, layOut: false);
                any |= match;
            }
            Stack.Show(_rows, show && any, layOut: false);
            _fold.Text = _open ? T("Hide") : T("Show");
            Stack.Show(_head, search.Length == 0, layOut: false); // folding doesn't matter while looking for something
            var visible = any || search.Length == 0;
            Stack.Show(Box, visible, layOut: false);
            Box.Controls[0].PerformLayout();
            return visible;
        }
    }

    private void Search()
    {
        var search = _search.Input.Text.Trim();
        _list.SuspendLayout();
        var any = false;
        foreach (var section in _sections) any |= section.Filter(search);
        if (_nothing.Parent != _list) _list.Controls.Add(_nothing);
        Stack.Show(_nothing, !any && _sections.Count > 0, layOut: false);
        _list.ResumeLayout(performLayout: false);
        _list.PerformLayout();
    }

    private void Build()
    {
        var fields = ConfigSchema.With(_world == null ? ConfigSchema.Current.Server : ConfigSchema.Current.World, _file).ToList();
        // The name and the seed first, as those are what people look for.
        string[] first = _world == null ? ["ServerName", "MOTD", "Password", "MaxPlayers", "MaxViewRadius"] : ["DisplayName", "Seed", "GameMode", "IsPvpEnabled", "IsFallDamageEnabled"];
        int PlaceOf(ConfigField f) => Array.IndexOf(first, f.Name) is >= 0 and var i ? i : f.ReadOnly ? first.Length + 1 : first.Length;
        var plain = fields.Where(f => f.Kind is not (ConfigKind.Group or ConfigKind.Variant or ConfigKind.Json)).OrderBy(PlaceOf).ToList();
        Add(new Section(_world == null ? T("Server") : T("World"), _world == null ? Glyphs.Server : Glyphs.Network, _world == null
            ? T("What players see and who gets in. An empty box means the server's own default.")
            : T("These settings only count for this world. An empty box means the server's own default."), true, () => Rows(plain, [], "")));
        foreach (var group in fields.Where(f => f.Kind is ConfigKind.Group or ConfigKind.Variant).OrderBy(f => f.Name == "Defaults" ? 0 : 1))
            Add(new Section(ConfigSchema.TitleOf(group), Glyphs.Settings, ConfigSchema.DescriptionOf(group, _world != null), group.Name == "Defaults",
                () => group.Kind == ConfigKind.Variant ? [.. VariantRows(group, [group.Name], "")] : Rows(ConfigSchema.With(group.Fields, _file[group.Name] as JsonObject), [group.Name], "")));
        var lists = fields.Where(f => f.Kind == ConfigKind.Json).ToList();
        if (lists.Count > 0)
            Add(new Section(T("Lists and Details"), Glyphs.Console, T("Settings that are lists. They are written here as in the file itself, in JSON."), false, () => Rows(lists, [], "")));

        void Add(Section section)
        {
            _sections.Add(section);
            _list.Controls.Add(section.Box);
        }
    }

    /// <summary>A row for every value, with those of groups in groups after them; their names say where they belong.</summary>
    private List<Entry> Rows(IEnumerable<ConfigField> fields, string[] at, string before)
    {
        var rows = new List<Entry>();
        foreach (var field in fields)
        {
            string[] path = [.. at, field.Name];
            var title = before + ConfigSchema.TitleOf(field);
            if (field.Kind == ConfigKind.Group) rows.AddRange(Rows(ConfigSchema.With(field.Fields, ConfigFile.ValueAt(_file, path) as JsonObject), path, title + " › "));
            else if (field.Kind == ConfigKind.Variant) rows.AddRange(VariantRows(field, path, title));
            else rows.Add(NewEntry(field, title, EditorFor(field, title, path)));
        }
        return rows;
    }

    private Entry NewEntry(ConfigField field, string title, Control editor)
    {
        var about = ConfigSchema.DescriptionOf(field, _world != null);
        var text = new Stack { Gap = 3, BackColor = Theme.Card, Controls = { new Note(title, Theme.Bold, Theme.Text) } };
        if (about.Length > 0) text.Controls.Add(new Note(about, Theme.Small, Theme.Muted));
        foreach (Control note in text.Controls) note.BackColor = Theme.Card;
        return new Entry($"{title}\n{field.Name}\n{about}", new Row(text, editor) { Fill = text, LeastFill = 220, Gap = 24, BackColor = Theme.Card });
    }

    /// <summary>First which one it is, then the settings that one has. Another choice starts with none of them.</summary>
    private IEnumerable<Entry> VariantRows(ConfigField field, string[] path, string title)
    {
        var is_ = TextOf(ConfigFile.ValueAt(_file, [.. path, field.Key]));
        var options = is_ == null || field.Options.Contains(is_) ? field.Options : [.. field.Options, is_];
        var usual = field.Default is { } d ? T($"Default ({TextOf(d)})") : T("Default");
        var choice = new Choice(title.Length > 0 ? title : field.Key, [usual, .. options]) { Wide = Wide };
        choice.Set([.. new[] { usual }.Concat(options).Select(o => (o, (Color?)null))], is_ == null ? 0 : Array.IndexOf(options, is_) + 1);
        var inside = new Stack { Gap = 18, BackColor = Theme.Card };
        void Fill(string? kind)
        {
            foreach (Control old in inside.Controls.Cast<Control>().ToList()) old.Dispose();
            var kinds = field.Variants.GetValueOrDefault(kind ?? TextOf(field.Default) ?? "") ?? [];
            foreach (var row in Rows(kinds, path, title.Length > 0 ? title + " › " : "")) inside.Controls.Add(row.Row);
            Stack.Show(inside, inside.Controls.Count > 0, layOut: false);
        }
        choice.Chosen += index =>
        {
            var kind = index == 0 ? null : options[index - 1];
            _wrong.RemoveWhere(w => w.StartsWith(string.Join('/', path) + "/"));
            if (kind == is_) _edits.Forget(path);
            else _edits.Set(path, kind == null ? null : new JsonObject { [field.Key] = kind });
            Fill(kind);
            Stack.Again(inside);
            ShowBar();
        };
        Fill(is_);
        yield return NewEntry(field with { Description = title.Length > 0 ? field.Description : null }, title.Length > 0 ? title : field.Key, choice);
        yield return new Entry(string.Join('\n', field.Variants.Values.SelectMany(v => v).Select(v => ConfigSchema.TitleOf(v))), inside);
    }

    private const int Wide = 280;

    /// <summary>A text or number as people write it.</summary>
    private static string? TextOf(JsonNode? value) => value switch
    {
        null => null,
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
        _ => value.ToJsonString(ConfigFile.Json),
    };

    private Control EditorFor(ConfigField field, string title, string[] path)
    {
        var value = ConfigFile.ValueAt(_file, path);
        var usual = TextOf(field.Default);
        void Change(JsonNode? to)
        {
            _wrong.Remove(string.Join('/', path));
            if (JsonNode.DeepEquals(to, value)) _edits.Forget(path); else _edits.Set(path, to);
            ShowBar();
        }

        if (field.Kind == ConfigKind.Switch && (value ?? field.Default) is JsonValue on && on.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
        {
            var toggle = new Toggle("") { Checked = on.GetValue<bool>(), AccessibleName = title };
            toggle.CheckedChanged += (_, _) => Change(toggle.Checked);
            return toggle;
        }
        if (field.Kind is ConfigKind.Switch or ConfigKind.Option)
        {
            string[] options = field.Kind == ConfigKind.Switch ? [T("On"), T("Off")] : field.Options;
            var now = TextOf(value);
            if (now != null && field.Kind == ConfigKind.Option && !options.Contains(now)) options = [.. options, now];
            var choice = new Choice(title) { Wide = Wide };
            choice.Set([.. options.Prepend(usual is { Length: > 0 } ? T($"Default ({usual})") : T("Default")).Select(o => (o, (Color?)null))], now == null ? 0 : Array.IndexOf(options, now) + 1);
            choice.Chosen += index => Change(index == 0 ? null : field.Kind == ConfigKind.Switch ? index == 1 : options[index - 1]);
            return choice;
        }

        var isJson = field.Kind == ConfigKind.Json;
        var box = new Field(isJson ? "" : usual is { Length: > 0 } ? usual : T("Default")) { Wide = isJson ? 360 : Wide, Tall = isJson };
        box.Input.AccessibleName = title;
        box.Input.Text = isJson || value is JsonObject && field.ReadOnly ? value?.ToJsonString(ConfigFile.Json).ReplaceLineEndings() ?? "" : TextOf(value) ?? "";
        if (field.ReadOnly)
        {
            (box.Input.ReadOnly, box.Input.ForeColor) = (true, Theme.Muted);
            return box;
        }
        box.Input.TextChanged += (_, _) =>
        {
            box.Wrong = !TryRead(field, box.Input.Text, value, out var typed);
            if (!box.Wrong) { Change(typed); return; }
            _wrong.Add(string.Join('/', path));
            ShowBar();
        };
        if (field.Name != "Password") return box;

        box.Input.UseSystemPasswordChar = true;
        var show = new PushButton(T("Show")) { High = 32 };
        show.Click += (_, _) => show.Text = (box.Input.UseSystemPasswordChar = !box.Input.UseSystemPasswordChar) ? T("Show") : T("Hide");
        var generate = new PushButton(T("Generate"), Glyphs.Restart) { High = 32 };
        generate.Click += (_, _) =>
        {
            box.Input.Text = RandomNumberGenerator.GetString("abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789", 14); // without letters that look alike
            box.Input.UseSystemPasswordChar = false;
            show.Text = T("Hide");
        };
        return new PasswordBox(box, new Row(show, generate) { BackColor = Theme.Card });
    }

    /// <summary>The password with its buttons under it.</summary>
    private sealed class PasswordBox : Stack
    {
        public PasswordBox(Control box, Control buttons)
        {
            (Gap, BackColor) = (6, Theme.Card);
            Controls.AddRange([box, buttons]);
        }

        public override Size GetPreferredSize(Size proposed) => base.GetPreferredSize(proposed.Width > 0 ? proposed : new Size(Theme.U(Wide), 0));
    }

    /// <summary>What is typed, as it goes into the file. Nothing typed takes the value out, except for a text that was there, which becomes empty.</summary>
    internal static bool TryRead(ConfigField field, string text, JsonNode? before, out JsonNode? value)
    {
        value = null;
        if (field.Kind == ConfigKind.Text)
        {
            if (text.Length > 0 || before != null) value = text;
            return true;
        }
        text = text.Trim();
        if (text.Length == 0) return true;
        if (field.Kind == ConfigKind.Json)
        {
            try { value = JsonNode.Parse(text); return value != null; }
            catch (JsonException) { return false; }
        }
        bool InRange(double number) => number >= (field.Min ?? double.MinValue) && number <= (field.Max ?? double.MaxValue);
        if (field.Kind == ConfigKind.Whole)
        {
            if (!long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole) || !InRange(whole)) return false;
            value = whole;
            return true;
        }
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number) || !InRange(number)) return false;
        value = before != null && TextOf(before) == text ? before.DeepClone() : number;
        return true;
    }

    // ───────────────────────────── Saving ─────────────────────────────

    private void ShowBar()
    {
        var running = _server is { IsStopped: false } && (_world == null || _server.IsRunning(_world)); // it reads the others when they are loaded
        var waiting = _server is { HasWaitingConfig: true };
        var changed = _edits.Count + _wrong.Count > 0;
        _barText.Set(_wrong.Count > 0 ? T("Something isn't right: look for the red box. Numbers must be whole, or in the range it says.")
            : changed ? running ? T("You have unsaved changes. The server needs a restart to use them.") : T("You have unsaved changes.")
            : T("Your changes are saved, and count from the next restart."), _wrong.Count > 0 ? Theme.Red : Theme.Amber);
        _save.Enabled = _saveRestart.Enabled = _wrong.Count == 0;
        Stack.Show(_save, changed, layOut: false);
        Stack.Show(_revert, changed, layOut: false);
        Stack.Show(_saveRestart, running, layOut: false);
        _saveRestart.Text = changed ? T("Save & Restart") : T("Restart Now");
        _save.Text = running ? T("Save Only") : T("Save");
        Stack.Show(_top.Controls[1], changed || running && waiting, layOut: false);
        _bar.PerformLayout();
        foreach (Control row in _bar.Controls) row.PerformLayout();
        PerformLayout();
    }

    private bool Save()
    {
        if (_server == null) return false;
        if (_wrong.Count > 0) { Ask.Tell(this, T("That can't be saved yet"), T("A value isn't right. Look for the box with the red edge.")); return false; }
        try { _server.SaveConfig(FileOf(_world), _edits); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Ask.Tell(this, T("The settings could not be saved"), ex.Message);
            return false;
        }
        var place = _list.AutoScrollPosition;
        Open(_world);
        _list.AutoScrollPosition = new Point(0, -place.Y);
        return true;

    }
}
