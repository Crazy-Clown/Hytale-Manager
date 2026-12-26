namespace HytaleManager;

// The Options page: what Hytale Manager does with a server. And the About page.
internal sealed partial class MainForm
{
    private Stack _optionsPage = null!;
    private readonly Field _name = new(T("Name"));
    private readonly Choice _colour = new(T("Colour")) { Wide = 160 };
    private readonly Note _place = new(), _memoryNote = new(), _javaPlace = new();
    private readonly PushButton _move = new(T("Choose Another Folder...")), _openPlace = new(T("Open"), Glyphs.Folder), _remove = new(T("Delete Server..."), Glyphs.Remove, ButtonLook.Danger),
        _chooseJava = new(T("Choose...")), _findJava = new(T("Find Automatically"));
    private readonly NumberField _memory = new(T("Most memory in GB"), 0, 1024);
    private readonly Toggle _restart = new(T("Start it again after a crash")), _auto = new(T("Start it when Hytale Manager opens"));
    private readonly Note _accountText = new();
    private readonly PushButton _accountButton = new("");
    private Box _serverOptions = null!;
    private bool _filling;

    private Control BuildOptionsPage()
    {
        void Change(Action<ServerSettings> change)
        {
            if (_filling || Server is not { } server) return;
            change(server.Settings);
            Save();
            RefreshAll();
        }
        _colour.Set([.. ServerColours.All.Select(c => (c.Name, (Color?)c.Colour))], 0);
        _name.Input.MaxLength = 40;
        _name.Input.TextChanged += (_, _) => { if (_name.Input.Text.Trim() is { Length: > 0 } name) Change(s => s.Name = name); };
        _colour.Chosen += i => Change(s => s.Colour = i);
        _memory.ValueChanged += () => Change(s => s.MemoryGb = _memory.Value);
        _restart.CheckedChanged += (_, _) => Change(s => s.RestartAfterCrash = _restart.Checked);
        _auto.CheckedChanged += (_, _) => Change(s => s.StartWithManager = _auto.Checked);
        _openPlace.Click += (_, _) => { if (Server is { } s) OpenFolder(this, s.Layout.Root); };
        _move.Click += (_, _) => ChooseFolder();
        _remove.Click += async (_, _) => await DeleteServerAsync();
        _chooseJava.Click += async (_, _) => await ChooseJavaAsync();
        _findJava.Click += async (_, _) => { _settings.JavaExe = ""; Save(); await FindJavaAsync(); };

        _accountButton.Click += async (_, _) =>
        {
            if (!_account.IsSignedIn) { await SignInAsync(); return; }
            if (Ask.Sure(this, T("Sign out of Hytale?"), T("Servers that run stay authorized until they stop. After that, servers without a sign-in of their own can't be joined until you sign in again."), T("Sign Out"))) await Task.Run(_account.SignOut);
        };

        static Note Label(string text) => new(text, Theme.Bold, Theme.Text);
        _serverOptions = new Box(T("Server"), Glyphs.Server, new Stack
        {
            Gap = 16,
            Controls =
            {
                new Row(Label(T("Name")), _name, Label(T("Colour")), _colour) { Fill = _name },
                new Stack { Gap = 6, Controls = { Label(T("Folder")), _place, new Row(_openPlace, _move) } },
                new Stack { Gap = 6, Controls = { new Row(Label(T("Most memory for the world, in GB")), _memory), _memoryNote } },
                _restart, _auto, new Row(_remove),
            },
        });
        return _optionsPage = NewPage(_serverOptions,
            new Box(T("Hytale account"), Glyphs.Key, new Stack { Controls = { _accountText, new Row(_accountButton) } }),
            new Box("Java", Glyphs.Java, new Stack { Controls = { _javaPlace, new Row(_chooseJava, _findJava) } }));
    }

    private void FillOptions()
    {
        if (Server?.Settings is not { } settings) return;
        _filling = true;
        (_name.Input.Text, _memory.Value, _restart.Checked, _auto.Checked) = (settings.Name, settings.MemoryGb, settings.RestartAfterCrash, settings.StartWithManager);
        _colour.Set([.. ServerColours.All.Select(c => (c.Name, (Color?)c.Colour))], settings.Colour);
        _filling = false;
    }

    private void RefreshOptions()
    {
        Stack.Show(_serverOptions, Server != null, layOut: false);
        if (!_optionsPage.Visible) return;
        if (Server is { } server)
        {
            _place.Set(server.Settings.Folder);
            _move.Enabled = server is { IsStopped: true, IsInstalling: false, Busy: null };
            _remove.Enabled = _delete.Enabled;
            _memoryNote.Set(T($"0 leaves it to Java. This PC has {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1073741824.0:0} GB, and the server uses a few GB besides this. It counts from the next start."));
        }
        _accountText.Set(_account.IsSignedIn ? T($"Signed in as {_account.Name}. Servers are authorized with it when they start, new ones too.")
            : T("Not signed in. Sign in once, and all servers are authorized when they start. Servers with a sign-in of their own keep using that."));
        (_accountButton.Text, _accountButton.Enabled) = (_account.IsSignedIn ? T("Sign Out") : T("Sign In..."), _signIn == null);
        _javaPlace.Set(_java is { } java ? T($"Java {java.Major}: {java.Exe}") : _javaLooked ? T($"Java {JavaFinder.Needed} was not found on this PC.") : T("Looking for Java..."));
        _optionsPage.PerformLayout();
    }

    private async Task ChooseJavaAsync()
    {
        using var dialog = new OpenFileDialog { Filter = "java.exe|java.exe", Title = T("Choose java.exe, in the bin folder of Java") };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var exe = dialog.FileName;
        if (await Task.Run(() => JavaFinder.Read(exe)) is not { Major: >= JavaFinder.Needed })
        {
            Ask.Tell(this, T("That Java is too old"), T($"Hytale servers need Java {JavaFinder.Needed} or newer."));
            return;
        }
        _settings.JavaExe = exe;
        Save();
        await FindJavaAsync();
    }

    private void ChooseFolder()
    {
        if (Server is not { IsStopped: true } server) return;
        using var dialog = new FolderBrowserDialog
        {
            Description = T("Choose the folder that holds Assets.zip and the Server folder"), UseDescriptionForTitle = true, SelectedPath = server.Settings.Folder,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var layout = ServerLayout.At(dialog.SelectedPath);
        if ((layout.Problem() ?? _servers.FolderProblem(layout.Root, server)) is { } problem) { Ask.Tell(this, T("That folder can't be used"), problem); return; }
        server.Settings.Folder = layout.Root;
        Save();
        Task.Run(server.ReadVersion);
        RefreshAll();
    }

    /// <summary>Deletes the server that is shown with its files, or only takes it off the list.</summary>
    private async Task DeleteServerAsync()
    {
        if (Server is not { IsInstalling: false, Busy: null } server || _closing) return;
        var (name, layout) = (server.Settings.Name, server.Layout);
        var problem = ServerDeletion.Problem(layout);
        var backups = ServerDeletion.Backups(layout);
        var what = new List<string> { layout.Root };
        if (!server.IsStopped) what.Add(T("It is running. It saves and stops first, and anyone playing on it is disconnected."));
        if (problem != null) what.Add(T($"{problem} So it can only be taken off the list."));
        else
        {
            var worlds = Worlds.All(layout);
            what.Add(worlds.Count > 0 ? T($"Deleting removes the server and its worlds for good: {string.Join(", ", worlds.Select(w => Worlds.Facts(layout, w).Title))}. They don't go to the Recycle Bin.")
                : T("Deleting removes the server for good. It doesn't go to the Recycle Bin."));
            if (backups > 0) what.Add(T($"The backups the server made in its own folder are deleted too (files: {backups}). Copy them somewhere else first if you want to keep them."));
        }
        if (problem == null) what.Add(T("Its log files and player history in Hytale Manager are deleted with it. What is on the Backups page stays."));
        what.Add(T("Only taking it off the list keeps all its files, and you can add it again later. Either way, its rule in Windows Firewall is removed. If it has one, Windows asks for permission: that prompt says Windows PowerShell."));
        var text = string.Join("\n\n", what);
        var answer = problem == null
            ? Ask.Choose(this, T($"Delete “{name}”?"), text, [T("Delete Everything..."), T("Only Take It Off the List"), T("Cancel")], 2, ButtonLook.Danger, standard: 2)
            : Ask.Choose(this, T($"Take “{name}” off the list?"), text, [T("Take It Off the List"), T("Cancel")], 1) + 1;
        if (answer == 2 || answer == 0 && !TypedTheName(name)) return;
        if (server.IsInstalling || server.Busy != null || _closing) return;

        server.Busy = T("Deleting"); // from here on it can't be started
        RefreshAll();
        IReadOnlyList<string> left = [];
        string? failed = null;
        try
        {
            if (!server.IsStopped) await StopServerAsync(server);
            if (answer == 0) left = await Task.Run(() => ServerDeletion.Delete(layout));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed = ex.Message; }
        finally { server.Busy = null; }
        if (failed != null && File.Exists(layout.Jar)) // nothing is gone, so it stays on the list
        {
            RefreshAll();
            Ask.Tell(this, T($"“{name}” was not deleted"), failed);
            return;
        }

        if (answer == 0) await Task.Run(() => server.Logs?.Delete());
        else server.Logs?.Dispose();
        var wasShown = server == Server;
        _servers.Remove(server);
        Save();
        ShowServer();
        if (wasShown) GoTo(_pages[0].Page);
        await RemoveRuleAsync(server);
        if (_closing) return;
        if (failed != null) Ask.Tell(this, T($"“{name}” was not deleted completely"), T($"{failed}\n\nIt is off the list. Delete what is left in File Explorer:\n{layout.Root}"));
        else if (left.Count > 0) Ask.Tell(this, T($"“{name}” is deleted"), T($"These weren't part of the server, so they are still in {layout.Root}:\n\n{string.Join(", ", left.Take(20))}"));
    }

    /// <summary>Worlds that are gone can't be brought back, so a click by accident isn't enough.</summary>
    private bool TypedTheName(string name)
    {
        var typed = new Field(name);
        while (true)
        {
            if (Ask.Choose(this, T($"Delete “{name}” and its worlds for good?"), T($"This can't be undone. Type the name of the server to go on: {name}"),
                    [T("Delete for Good"), T("Cancel")], 1, ButtonLook.Danger, standard: 1, fields: [(T("Name"), typed)]) != 0) return false;
            if (typed.Input.Text.Trim().Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
            typed.Wrong = true;
        }
    }

    private async Task RemoveRuleAsync(ServerInstance server)
    {
        await _firewallTurn.WaitAsync();
        try
        {
            if ((await Firewall.ReadAsync(null))?.FirstOrDefault(r => r.Name == Firewall.RuleName(server.Settings.Id)) is not { } rule || _closing) return;
            if (!Ask.SureOfChange(this, Glyphs.Shield, T("Close its port in Windows Firewall?"), [(T("Server"), server.Settings.Name), (T("Closes"), T($"UDP port {rule.LocalPort}, incoming"))],
                    T("This server's firewall rule isn't needed any more. The rules of your other servers stay.") + "\n\n" + WindowsAsksNext, T("Continue"), T("Keep the Rule"))) return;
            if (await Firewall.RemoveAsync(server.Settings.Id) is { Length: > 0 } problem) Ask.Tell(this, T("The firewall rule could not be removed"), problem);
        }
        finally { _firewallTurn.Release(); }
    }

    private Control BuildAboutPage() => NewPage(new Box(T("Hytale Manager"), Glyphs.About, new Stack
    {
        Controls =
        {
            new Note(T($"Version {typeof(MainForm).Assembly.GetName().Version?.ToString(3)}"), Theme.Bold, Theme.Text),
            new Note(T("Runs dedicated Hytale servers on Windows: it downloads and updates them, starts them again after a crash, and keeps their settings, console and firewall rules in one place.")),
            new Note(T($"Settings and downloads are in: {Path.GetDirectoryName(_settingsFile)}")),
            new Note(T("Not an official Hytale product. Not approved by or associated with Hypixel Studios."), colour: Theme.Muted),
        },
    }));
}
