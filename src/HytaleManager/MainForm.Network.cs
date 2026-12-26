using System.Net;

namespace HytaleManager;

// The Network page: the port, Windows Firewall, and what players need to connect.
internal sealed partial class MainForm
{
    private Control _networkPage = null!;
    private readonly NumberField _port = new(T("Port"), 1024, 65535);
    private readonly Note _portNote = new(), _firewallText = new(), _routerText = new(), _addressText = new();
    private readonly Toggle _keepFirewall = new(T("Keep Windows Firewall open for the port of every server"));
    private readonly PushButton _allow = new(T("Allow in Windows Firewall"), Glyphs.Shield, ButtonLook.Gold), _checkAgain = new(T("Check Again"), Glyphs.Restart),
        _showPublic = new(T("Look Up"), Glyphs.Search), _copyAddress = new(T("Copy"), Glyphs.Copy), _restartForPort = new(T("Restart Now"), Glyphs.Restart);
    private readonly Facts _addresses = new();
    private readonly SemaphoreSlim _firewallTurn = new(1); // one question of Windows at a time
    private readonly Dictionary<string, FirewallCheck?> _firewall = []; // by the server's id; null: Windows didn't tell
    private IReadOnlyList<FirewallRule> _firewallRules = [];
    private bool _checkingFirewall;
    private IPAddress? _localAddress, _publicAddress;
    private bool _lookedUp;

    private Control BuildNetworkPage()
    {
        _port.ValueChanged += async () => await ChangePortAsync();
        _keepFirewall.Checked = _settings.ManageFirewall;
        _keepFirewall.CheckedChanged += async (_, _) =>
        {
            _settings.ManageFirewall = _keepFirewall.Checked;
            Save();
            if (_keepFirewall.Checked && Server is { } s) await KeepFirewallAsync(s, asked: true);
        };
        _allow.Click += async (_, _) => { if (Server is { } s) await KeepFirewallAsync(s, asked: true, always: true); };
        _checkAgain.Click += async (_, _) => await CheckFirewallAsync();
        _restartForPort.Click += async (_, _) => { if (Server is { } s) await RestartServerAsync(s); };
        _showPublic.Click += async (_, _) =>
        {
            _showPublic.Enabled = false;
            _publicAddress = await NetworkInfo.PublicAddressAsync(Http);
            (_lookedUp, _showPublic.Enabled) = (true, true);
            RefreshAll();
        };
        _copyAddress.Click += (_, _) => { if (Server is { } s && (_publicAddress ?? _localAddress) is { } address) Copy($"{address}:{s.Settings.Port}"); };

        return _networkPage = NewPage(
            new Box(T("Port"), Glyphs.Network, new Stack { Controls = { new Row(new Note(T("Players connect to UDP port"), Theme.Bold, Theme.Text), _port, _restartForPort), _portNote } }),
            new Box(T("Windows Firewall"), Glyphs.Shield, new Stack { Controls = { _firewallText, _keepFirewall, new Row(_allow, _checkAgain) } }),
            new Box(T("Address for Players"), Glyphs.People, new Stack { Controls = { _addresses, _addressText, new Row(_showPublic, _copyAddress) } }),
            new Box(T("Your Router"), Glyphs.Network, _routerText));
    }

    private void FillNetwork()
    {
        _networkPage.Enabled = Server != null;
        if (Server is { } server) _port.Value = server.Settings.Port;
    }

    private async Task ChangePortAsync()
    {
        if (Server is not { } server || server.Settings.Port == _port.Value) return;
        server.Settings.Port = _port.Value;
        Save();
        RefreshAll();
        // While it runs, players still come in through the old port: the firewall follows at the restart.
        if (server.IsStopped) await KeepFirewallAsync(server, asked: false);
        else _firewall.Remove(server.Settings.Id);
    }

    private void RefreshNetwork()
    {
        if (Server is not { } server || !_networkPage.Visible) return;
        var port = server.Settings.Port;
        var old = !server.IsStopped && server.RunningPort != port;
        _portNote.Set(_servers.SamePort(server) is { } same ? T($"“{same.Settings.Name}” has the same port, so they can't run at the same time.")
            : old ? T($"The server still uses port {server.RunningPort}. The new port counts after a restart.")
            : T("Every server needs a port of its own. Hytale's usual one is 5520."), _servers.SamePort(server) != null || old ? Theme.Amber : Theme.Second);
        Stack.Show(_restartForPort, old, layOut: false);
        _restartForPort.Enabled = CanStop(server);

        var known = _firewall.TryGetValue(server.Settings.Id, out var check);
        var (text, colour) = !known ? (_checkingFirewall ? T("Looking at the rules of Windows Firewall...") : T($"The rule for port {port} is made when the server starts."), Theme.Second) : check?.State switch
        {
            FirewallState.Allowed => (T($"Open: players get through to UDP port {port} (rule “{check.By}”)."), Theme.Green),
            FirewallState.Blocked => (T($"Blocked: the rule “{check.By}” keeps players out. Windows makes it if you answer Cancel when it asks about Java. Allowing turns it off."), Theme.Red),
            FirewallState.NotAllowed => (T($"Closed: there is no rule that lets players through to UDP port {port} yet."), Theme.Amber),
            _ => (T("Windows did not say what its firewall allows."), Theme.Amber),
        };
        _firewallText.Set(text, colour);
        Stack.Show(_allow, known && check?.State != FirewallState.Allowed, layOut: false);
        _allow.Enabled = _checkAgain.Enabled = !_checkingFirewall;

        _addresses.Set(
            (T("On your network"), _localAddress is { } local ? $"{local}:{port}" : T("no network"), Theme.Text),
            (T("From the internet"), _publicAddress is { } far ? $"{far}:{port}" : _lookedUp ? T("could not be found") : T("not looked up yet"), Theme.Text));
        _addressText.Set(T("Looking up the internet address asks a website what address you come from (api.ipify.org)."));
        _showPublic.Text = _lookedUp ? T("Look Up Again") : T("Look Up");
        _copyAddress.Text = _publicAddress != null ? T("Copy Internet Address") : T("Copy Local Address");
        _copyAddress.Enabled = (_publicAddress ?? _localAddress) != null;
        _routerText.Set(T($"For players outside your home or office, the router or firewall of your network has to forward UDP port {port} to this PC{(_localAddress == null ? "" : $" ({_localAddress})")}. It must be UDP; Hytale doesn't use TCP. Players on your own network don't need this."));
        foreach (Control box in _networkPage.Controls) foreach (Control inside in box.Controls) { foreach (Control row in inside.Controls) row.PerformLayout(); inside.PerformLayout(); }
        _networkPage.PerformLayout();
    }

    // ───────────────────────────── Windows Firewall ─────────────────────────────

    private async Task CheckFirewallAsync()
    {
        if (_checkingFirewall) return;
        _checkingFirewall = true;
        RefreshAll();
        _localAddress = await Task.Run(NetworkInfo.LocalAddress);
        await ReadFirewallAsync();
        _checkingFirewall = false;
        RefreshAll();
    }

    private async Task ReadFirewallAsync()
    {
        var rules = await Firewall.ReadAsync(_java?.Exe);
        _firewallRules = rules ?? [];
        foreach (var server in _servers.All) _firewall[server.Settings.Id] = rules == null ? null : Firewall.Check(rules, server.Settings.Port);
    }

    /// <summary>Windows' own question doesn't say who asks, or why.</summary>
    private static string WindowsAsksNext => T("Windows asks for permission next. Its window only says “Windows PowerShell” from Microsoft Windows, because Hytale Manager uses that to change the firewall. Choose Yes there.");

    /// <summary>
    /// Makes the server's rule in Windows Firewall, or moves it to the server's port, if that is needed. Windows asks for permission.
    /// If the user says no there, it isn't asked again for this port, unless they ask for it.
    /// </summary>
    /// <param name="asked">The user asked for it, so a no from before doesn't count.</param>
    /// <param name="always">Also if keeping the firewall open is off.</param>
    private async Task KeepFirewallAsync(ServerInstance server, bool asked, bool always = false)
    {
        if (!_settings.ManageFirewall && !always) return;
        await _firewallTurn.WaitAsync();
        try
        {
            var settings = server.Settings;
            if (!_servers.All.Contains(server) || !asked && settings.FirewallRefusedPort == settings.Port) return;
            await ReadFirewallAsync();
            if (_firewall.GetValueOrDefault(settings.Id) is not { State: not FirewallState.Allowed } check) return; // open already, or nothing is known
            var port = settings.Port;
            if (_closing) return;
            var yes = Ask.SureOfChange(this, Glyphs.Shield, T("Let players through Windows Firewall?"),
                [(T("Server"), settings.Name), (T("Opens"), T($"UDP port {port}, incoming")), (T("Undone"), T("when you delete the server here"))],
                (check.State == FirewallState.Blocked ? T("A rule that blocks Java keeps players out now. It is turned off.") + "\n\n" : "") + WindowsAsksNext, T("Continue"), T("Not Now"));
            var problem = yes ? await Firewall.AllowAsync(settings, _firewallRules) : "";
            settings.FirewallRefusedPort = problem == "" ? port : 0;
            Save();
            if (problem == null) server.Note(T($"Windows Firewall now lets players through to UDP port {port}."));
            else if (problem.Length == 0) server.Note(T($"Windows Firewall was not changed, so players may not reach UDP port {port}. You can still allow it on the Network page."));
            else server.Note(T($"Windows Firewall could not be changed. {problem}"));
            await ReadFirewallAsync();
        }
        finally
        {
            _firewallTurn.Release();
            RefreshAll();
        }
    }
}
