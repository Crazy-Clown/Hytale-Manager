namespace HytaleManager;

// Setting up: the wizards for a new server and a new world, and getting Java if there is none.
internal sealed partial class MainForm
{
    private static readonly int[] ViewRadii = [8, 12, 16, 24, 32]; // in the order of the list

    private CancellationTokenSource? _javaWork; // while Java is downloaded and installed
    private bool _javaInstalling;               // its installer runs

    /// <summary>Asks what a new server should be like. Null if the user cancelled it.</summary>
    /// <param name="existing">The user wants to add a server that is on this PC already.</param>
    private ServerPlan? AskForServer(out bool existing)
    {
        const int wide = 250;
        var name = new Field(T("My Hytale Server")) { Wide = wide };
        name.Input.MaxLength = 40;
        string Name() => name.Input.Text.Trim() is { Length: > 0 } typed ? typed : T("My Hytale Server");
        string? chosen = null;
        string Folder() => chosen ?? FreeFolder(Name());
        var place = new Note();
        void ShowPlace()
        {
            var synced = SyncedFolders.Of(Folder());
            place.Set(Folder() + (synced != null ? "\n" + T($"{synced} copies this folder to the internet, which can damage a world. Better choose another one.") : ""), synced != null ? Theme.Amber : Theme.Second);
        }
        name.Input.TextChanged += (_, _) => ShowPlace();
        var otherFolder = new PushButton(T("Another Folder..."), Glyphs.Folder);

        var password = new Field(T("None: everyone can join")) { Wide = wide };
        var message = new Field(T("None")) { Wide = wide };
        var players = new NumberField(T("Most players"), 1, 10_000) { Value = 20 };
        var view = new Choice(T("View distance")) { Wide = wide };
        view.Set(new[] { T("8 chunks (light)"), T("12 chunks (recommended)"), T("16 chunks"), T("24 chunks"), T("32 chunks (heavy)") }.Select(t => (t, (Color?)null)).ToList(), 1);

        var pcMemory = (int)Math.Round(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1073741824.0);
        var memory = new NumberField(T("Memory in GB"), 0, 1024) { Value = pcMemory >= 12 ? 4 : pcMemory >= 8 ? 3 : 0 };
        var port = new NumberField(T("Port"), 1024, 65535) { Value = _servers.FreePort() };
        var backups = new Choice(T("Backups")) { Wide = wide };
        backups.Set(BackupTimeItems, 0);
        var auto = new Toggle("");
        var world = new WorldQuestions(T("My World"), T("If this is empty, it gets the name of the server."));
        var startNow = new Toggle(T("Start the server when it is ready")) { Checked = true };
        var summary = new Stack { Gap = 14 };

        ServerPlan Plan() => new(Name(), Folder(), world.Plan)
        {
            Password = password.Input.Text.Trim(), Message = message.Input.Text.Trim(), MaxPlayers = players.Value, ViewRadius = ViewRadii[view.Selected], BackupMinutes = Backups.Times[backups.Selected],
            Port = port.Value, MemoryGb = memory.Value, StartWithManager = auto.Checked, StartNow = startNow.Checked,
        };

        using var wizard = new Wizard(T("New server"), T("Create Server"), T("Add an Existing One..."),
            new WizardPage(T("New server"), Glyphs.Server, T("This sets up a Hytale server with its first world in a few steps. Most of it can be changed later. The seed and the land of a world stay as they are once it is made."), new Stack
            {
                Gap = 16,
                Controls =
                {
                    Wizard.Setting(T("Name"), T("Players see it too."), name),
                    new Stack { Gap = 6, Controls = { new Note(T("Folder (it needs about 6 GB)"), Theme.Bold, Theme.Text), place, new Row(otherFolder) } },
                },
            })
            { Showing = ShowPlace, Problem = () => _servers.FolderProblem(Folder()) ?? (IsFilled(Folder()) ? T("That folder isn't empty. Choose or make an empty one, so nothing is replaced.") : null) },
            new WizardPage(T("Players"), Glyphs.People, "", new Stack
            {
                Gap = 16,
                Controls =
                {
                    Wizard.Setting(T("Password"), T("Players need it to join. If this is empty, everyone can join."), password),
                    Wizard.Setting(T("Welcome message"), "", message),
                    Wizard.Setting(T("Most players at once"), "", players),
                    Wizard.Setting(T("View distance"), T("How far players see. It decides more than anything else how much memory the server needs; Hytale recommends 12."), view),
                },
            }),
            new WizardPage(T("Its first world"), Glyphs.World, "", world.Content) { Showing = () => world.Usual = Name(), Problem = world.Problem },
            new WizardPage(T("Running it"), Glyphs.Options, "", new Stack
            {
                Gap = 16,
                Controls =
                {
                    Wizard.Setting(T("Most memory for the server, in GB"), T($"This PC has {pcMemory} GB. 0 leaves it to Java."), memory),
                    Wizard.Setting(T("Port (UDP)"), T("Hytale's usual one is 5520. Every server needs its own."), port),
                    Wizard.Setting(T("Automatic backups"), T("Of the worlds, settings and mods, while it runs. The Backups page has more choices."), backups),
                    Wizard.Setting(T("Start it when Hytale Manager opens"), "", auto),
                },
            })
            { Problem = () => _servers.All.FirstOrDefault(s => s.Settings.Port == port.Value) is { } same ? T($"“{same.Settings.Name}” has port {port.Value} already. Choose another one.") : null },
            new WizardPage(T("Ready to create"), Glyphs.Play, "", summary)
            {
                Showing = () =>
                {
                    foreach (Control old in summary.Controls.Cast<Control>().ToList()) { summary.Controls.Remove(old); if (old != startNow) old.Dispose(); }
                    var plan = Plan();
                    summary.Controls.Add(new FactBox(
                    [
                        (T("Server"), plan.Name), (T("Folder"), plan.Folder), (T("Players"), T($"up to {plan.MaxPlayers}, ") + (plan.Password.Length > 0 ? T("with a password") : T("without a password"))),
                        (T("World"), $"{plan.World.Name}: {world.LandText}, {(plan.World.Creative == true ? T("Creative") : T("Adventure"))}"), (T("Seed"), plan.World.Seed?.ToString() ?? T("random")), (T("Port"), $"UDP {plan.Port}"), (T("Backups"), BackupTimeText(plan.BackupMinutes)),
                    ]));
                    var next = new List<string> { T("The server is downloaded next, about 1.7 GB, unless this version is on this PC already.") };
                    if (_java == null) next.Add(T($"Java {JavaFinder.Needed} is missing on this PC. You are asked to install it first."));
                    if (!_account.IsSignedIn) next.Add(T("You are asked to sign in to Hytale, so that players can join."));
                    summary.Controls.Add(new Note(string.Join("\n", next)) { BackColor = Theme.Card });
                    summary.Controls.Add(startNow);
                    startNow.BackColor = Theme.Card;
                },
            });
        otherFolder.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { Description = T("Choose an empty folder for the new server"), UseDescriptionForTitle = true, ShowNewFolderButton = true };
            if (dialog.ShowDialog(wizard) != DialogResult.OK) return;
            chosen = Path.TrimEndingDirectorySeparator(dialog.SelectedPath);
            ShowPlace();
        };
        var done = wizard.ShowDialog(this) == DialogResult.OK;
        existing = done && wizard.OtherChosen;
        AppLog.Write($"New server: {(existing ? "an existing one" : done ? "set up" : "cancelled")}");
        return done ? Plan() : null;
    }

    private static bool IsFilled(string folder) => Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any();

    /// <summary>A folder beside the app that isn't there yet.</summary>
    private static string FreeFolder(string name)
    {
        var plain = string.Concat(name.Split(Path.GetInvalidFileNameChars())).Trim(' ', '.');
        if (plain.Length == 0) plain = "Server";
        var folder = Path.Combine(AppContext.BaseDirectory, "Servers", plain);
        for (var i = 2; Directory.Exists(folder); i++) folder = Path.Combine(AppContext.BaseDirectory, "Servers", $"{plain} {i}");
        return folder;
    }

    /// <summary>Downloads the server and sets it up as planned.</summary>
    private async Task InstallNewAsync(ServerPlan plan)
    {
        if (!await RunInstallAsync(plan.Name, new ServerLayout(plan.Folder), ServerVersion.Release)) return;
        try { await Task.Run(() => Worlds.CreateFirst(new ServerLayout(plan.Folder), plan.World, plan.ToConfig)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Ask.Tell(this, T("Your choices could not be saved"), T($"{ex.Message}\n\nThe server is there, with Hytale's own settings. You can change them on the Game Settings page.")); }
        var server = AddServer(plan.Name, plan.Folder, s => (s.Port, s.MemoryGb, s.StartWithManager, s.BackupMinutes) = (plan.Port, plan.MemoryGb, plan.StartWithManager, plan.BackupMinutes));
        if (plan.StartNow) StartServer(server);
    }

    /// <summary>Asks what a new world should be like. Null if the user cancelled it.</summary>
    private WorldPlan? AskForWorld()
    {
        var world = new WorldQuestions(T("My World"), T("You can change it later."));
        using var wizard = new Wizard(T("New world"), T("Create"), null,
            new WizardPage(T("New world"), Glyphs.World, T("It starts without players, and your other worlds stay as they are."), world.Content) { Problem = world.Problem });
        return wizard.ShowDialog(this) == DialogResult.OK ? world.Plan : null;
    }

    // ───────────────────────────── Java ─────────────────────────────

    /// <summary>Offers to install Java if there is none. False if there still is none afterwards.</summary>
    private async Task<bool> OfferJavaAsync()
    {
        if (!_javaLooked) await FindJavaAsync();
        if (_java != null) return true;
        if (_javaWork != null || _closing) return false;
        using var work = _javaWork = new CancellationTokenSource();
        string? failed = null;
        try
        {
            _javaText.Set(T("Looking for the newest version on adoptium.net..."));
            RefreshAll();
            var release = await JavaInstaller.LatestAsync(Http, work.Token);
            if (!Ask.SureOfChange(this, Glyphs.Java, T($"Install Java {JavaFinder.Needed}?"),
                    [(T("Program"), T($"Eclipse Temurin {release.Version}")), (T("From"), T("Eclipse Adoptium, adoptium.net")), (T("Download"), T($"{release.Size / 1048576.0:0} MB"))],
                    T("Hytale servers need it, and this is the one Hytale recommends. It is free.\n\nAfter the download Windows asks for permission to install it. Its window should name the Eclipse Foundation as the publisher. Choose Yes there."), T("Download and Install"), T("Not Now"))) return false;
            var progress = new Progress<InstallProgress>(p => { if (_javaWork == work && !_javaInstalling) _javaText.Set($"{p.Text} {p.Percent:0}%"); });
            failed = await JavaInstaller.InstallAsync(Http, release, Path.Combine(Path.GetDirectoryName(_settingsFile)!, "downloads"), progress, () => OnUi(() =>
            {
                _javaInstalling = true;
                _javaText.Set(T("Installing Java. Windows may ask for permission; if you don't see its window, look for a flashing icon in the taskbar."));
                RefreshAll();
            }), work.Token);
            AppLog.Write(failed == null ? $"Java {release.Version} was installed." : $"Java was not installed. {failed}");
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { return false; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            AppLog.Failed("installing Java", ex);
            failed = ex is HttpRequestException or OperationCanceledException ? T("adoptium.net could not be reached.") : ex.Message;
        }
        finally
        {
            (_javaWork, _javaInstalling) = (null, false);
            _javaText.Set(NoJava);
            await FindJavaAsync();
        }
        if (_java == null && failed != "" && !_closing) Ask.Tell(this, T("Java was not installed"), T($"{failed ?? T("The installer is done, but Java wasn't found.")}\n\nYou can also download it yourself with Download Page, and run its installer."));
        return _java != null;
    }

    private static string NoJava => T($"Java {JavaFinder.Needed} was not found on this PC, and Hytale servers need it.");
}
