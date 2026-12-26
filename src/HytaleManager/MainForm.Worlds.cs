using System.Text.Json;

namespace HytaleManager;

// The Worlds page: the worlds of the selected server, of which one is loaded at a time.
internal sealed partial class MainForm
{
    private Stack _worldsPage = null!;
    private readonly CardGrid _worldCards = new() { High = 158, LeastWide = 320 };
    private readonly Note _worldsAbout = new(T("The server runs the world that is loaded. Load another one to switch: the server saves, stops, and starts again with it. Each world keeps its own players, with their inventories and progress.")),
        _worldsNote = new();
    private readonly PushButton _addWorld = new(T("New World"), Glyphs.Add, ButtonLook.Gold), _importWorld = new(T("Import World..."), Glyphs.Download);
    private ServerInstance? _worldsOf;
    private ServerState _worldsAt;

    private Control BuildWorldsPage()
    {
        _addWorld.Click += async (_, _) => await NewWorldAsync();
        _importWorld.Click += async (_, _) => await ImportWorldAsync();
        _gamePage.NewWorldWanted += async () => await NewWorldAsync();
        return _worldsPage = NewPage(_worldsAbout, new Row(_addWorld, _importWorld), _worldsNote, _worldCards);
    }

    /// <summary>Reads the worlds again.</summary>
    private void FillWorlds()
    {
        var server = _worldsOf = Server;
        foreach (Control old in _worldCards.Controls.Cast<Control>().ToList()) old.Dispose();
        if (server != null)
        {
            _worldsAt = server.Runner.State;
            var layout = server.Layout;
            foreach (var world in Worlds.All(layout))
            {
                var facts = Worlds.Facts(layout, world);
                var card = new WorldCard(world, facts);
                card.LoadClicked += async () => await LoadWorldAsync(server, world);
                card.MoreClicked += from => ShowWorldMenu(server, world, facts.Title, from);
                _worldCards.Controls.Add(card);
            }
        }
        RefreshWorlds();
    }

    private void RefreshWorlds()
    {
        if (!_worldsPage.Visible) return;
        if (Server != _worldsOf || Server is { } s && s.Runner.State != _worldsAt) { FillWorlds(); return; } // starting and stopping make and change worlds
        var can = Server is { IsInstalling: false, Busy: null } && !_closing;
        _addWorld.Enabled = _importWorld.Enabled = can;
        _worldsNote.Set(Server == null ? T("Add a server first, on the Servers page.") : Server.Busy is { } busy ? T($"{busy}...")
            : _worldCards.Controls.Count == 0 ? T("No worlds yet. Start the server to make its first one, or use New World.") : "");
        Stack.Show(_worldsNote, _worldsNote.Text.Length > 0, layOut: false);
        if (Server is { } server)
            foreach (WorldCard card in _worldCards.Controls)
            {
                var (active, runs) = (server.IsActive(card.World), server.IsRunning(card.World));
                card.Set(active ? runs ? T("Loaded, running") : T("Loaded") : card.World.Universe == server.Settings.Universe ? T("Runs beside the loaded world") : T("Not loaded"),
                    active ? runs ? Theme.Green : Theme.GoldLight : Theme.Muted, active, can);
            }
        _worldsPage.PerformLayout();
    }

    private void ShowWorldMenu(ServerInstance server, GameWorld world, string title, Control from)
    {
        var menu = MenuLook.NewMenu();
        void Add(string text, Action click, bool enabled = true) => menu.Items.Add(new ToolStripMenuItem(text, null, (_, _) => click()) { Enabled = enabled });
        Add(T("Settings"), () => { GoTo(_gamePage); _gamePage.ShowWorld(world); });
        Add(T("Open Folder"), () => OpenFolder(this, Worlds.FolderOf(server.Layout, world)));
        menu.Items.Add(new ToolStripSeparator());
        // While the server runs a world, its files change under the copy.
        var free = !server.IsRunning(world);
        var suffix = free ? "" : T(" (stop the server first)");
        Add(T("Copy...") + suffix, async () => await CopyWorldAsync(server, world, title), free);
        Add(T("Export...") + suffix, async () => await ExportWorldAsync(server, world, title), free);
        menu.Items.Add(new ToolStripSeparator());
        var active = server.IsActive(world);
        Add(T("Delete...") + (active ? T(" (load another world first)") : suffix), async () => await DeleteWorldAsync(server, world, title), free && !active);
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(from, new Point(from.Width, from.Height + Theme.U(4)), ToolStripDropDownDirection.BelowLeft);
    }

    /// <summary>Does something with the files of worlds, aside. False if it didn't work, which the user was told.</summary>
    private async Task<bool> WorkOnWorldsAsync(ServerInstance server, string busy, string failed, Action work)
    {
        if (server.Busy != null || server.IsInstalling || _closing) return false;
        server.Busy = busy;
        RefreshAll();
        string? wrong = null;
        try { await Task.Run(work); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or InvalidOperationException) { wrong = ex.Message; }
        finally { server.Busy = null; }
        Save();
        if (_worldsPage.Visible) FillWorlds();
        RefreshAll();
        if (wrong != null && !_closing) Ask.Tell(this, failed, wrong);
        return wrong == null;
    }

    private async Task LoadWorldAsync(ServerInstance server, GameWorld world)
    {
        if (server.IsActive(world) || server.Busy != null) return;
        var layout = server.Layout;
        var title = Worlds.Facts(layout, world).Title;
        var beside = Worlds.In(layout, world.Universe).Where(w => w != world).Select(w => Worlds.Facts(layout, w).Title).ToList();
        var text = new List<string>();
        var was = !server.IsStopped;
        if (was) text.Add(T("The server saves the world it runs, stops, and starts again with this one. Anyone playing is disconnected."));
        if (beside.Count > 0) text.Add(T($"Until now this world shared its players with {string.Join(", ", beside)}. From now on they are separate: each keeps a copy of everyone's inventory and progress as it is now."));
        else text.Add(T("It has its own players: their inventories and progress in other worlds stay there."));
        var answer = was ? Ask.Choose(this, T($"Switch to “{title}”?"), string.Join("\n\n", text), [T("Stop and Switch"), T("Cancel")], 1)
            : Ask.Choose(this, T($"Load “{title}”?"), string.Join("\n\n", text), [T("Load and Start"), T("Only Load"), T("Cancel")], 2);
        if (answer == (was ? 1 : 2)) return;
        if (!server.IsStopped) await StopServerAsync(server);
        if (_closing || !server.IsStopped) return;
        await WorkOnWorldsAsync(server, T("Loading a world"), T($"“{title}” could not be loaded"), () => server.LoadWorld(world));
        if (was || answer == 0) StartServer(server); // if it didn't work, with the world there was
    }

    private async Task NewWorldAsync()
    {
        if (Server is not { Busy: null } server || AskForWorld() is not { } plan) return;
        GameWorld? world = null;
        if (!await WorkOnWorldsAsync(server, T("Making a world"), T("The world could not be made"), () => world = Worlds.Create(server.Layout, plan))) return;
        GoTo(_worldsPage);
        await LoadWorldAsync(server, world!);
    }

    private async Task CopyWorldAsync(ServerInstance server, GameWorld world, string title)
    {
        var name = new Field(T($"{title} copy")) { Input = { Text = T($"{title} copy"), MaxLength = 60 } };
        if (Ask.Choose(this, T($"Copy “{title}”"), T("The copy gets everything: the land, and the players with their inventories and progress."), [T("Copy"), T("Cancel")], 1, fields: [(T("Name"), name)]) != 0) return;
        await WorkOnWorldsAsync(server, T("Copying a world"), T("The world could not be copied"),
            () => { MustRest(server, world); Worlds.Copy(server.Layout, world, name.Input.Text.Trim() is { Length: > 0 } given ? given : T($"{title} copy")); });
    }

    /// <summary>The server may have been started while a question was open.</summary>
    private static void MustRest(ServerInstance server, GameWorld world)
    {
        if (server.IsRunning(world)) throw new InvalidOperationException(T("Stop the server first."));
    }

    private async Task ExportWorldAsync(ServerInstance server, GameWorld world, string title)
    {
        using var dialog = new SaveFileDialog { Filter = T("Zip file") + "|*.zip", FileName = string.Concat(title.Split(Path.GetInvalidFileNameChars())) + ".zip", Title = T("Export the world and its players") };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (await WorkOnWorldsAsync(server, T("Exporting a world"), T("The world could not be exported"), () => { MustRest(server, world); Worlds.Export(server.Layout, world, dialog.FileName); }))
            Ask.Tell(this, T("World exported"), T($"“{title}” and its players are in:\n{dialog.FileName}"));
    }

    private async Task ImportWorldAsync()
    {
        if (Server is not { Busy: null } server) return;
        var answer = Ask.Choose(this, T("Import a world"),
            T("Take in a world from a .zip, such as one exported here or a backup the server made, or from a folder, such as the save of a single-player world. What you import from stays as it is."),
            [T("A Zip File..."), T("A Folder..."), T("Cancel")], 2);
        string from;
        if (answer == 0)
        {
            using var dialog = new OpenFileDialog { Filter = T("Zip file") + "|*.zip", Title = T("Choose the world to import") };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            from = dialog.FileName;
        }
        else if (answer == 1)
        {
            using var dialog = new FolderBrowserDialog { Description = T("Choose the folder of the world, or of the save it is in"), UseDescriptionForTitle = true };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            from = dialog.SelectedPath;
        }
        else return;
        await WorkOnWorldsAsync(server, T("Importing a world"), T("The world could not be imported"), () => Worlds.Import(server.Layout, from));
    }

    private async Task DeleteWorldAsync(ServerInstance server, GameWorld world, string title)
    {
        var shared = Worlds.In(server.Layout, world.Universe).Count > 1;
        if (!Ask.SureOfRisk(this, T($"Delete “{title}” for good?"),
                (shared ? T("The world is deleted. Its players stay, because another world shares them.") : T("The world is deleted, with the inventories and progress of its players."))
                + "\n\n" + T("It doesn't go to the Recycle Bin. Export it first if you may want it back."), T("Delete for Good"), T("Cancel"))) return;
        await WorkOnWorldsAsync(server, T("Deleting a world"), T("The world was not deleted"), () =>
        {
            MustRest(server, world);
            if (server.IsActive(world)) throw new InvalidOperationException(T("It is loaded now. Load another world first."));
            Worlds.Delete(server.Layout, world);
        });
    }
}
