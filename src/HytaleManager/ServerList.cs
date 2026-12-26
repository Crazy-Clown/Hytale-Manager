using System.Net.NetworkInformation;

namespace HytaleManager;

/// <summary>All servers, and the rules that keep them out of each other's way: each its own folder and its own port.</summary>
public sealed class ServerList
{
    private readonly AppSettings _settings;
    private readonly Func<IReadOnlyCollection<int>> _portsInUse;
    private readonly List<ServerInstance> _all;

    private readonly HytaleAccount? _account;
    private readonly string? _logFolder;

    /// <param name="portsInUse">The UDP ports programs on this PC listen on.</param>
    public ServerList(AppSettings settings, Func<IReadOnlyCollection<int>>? portsInUse = null, HytaleAccount? account = null, string? logFolder = null)
    {
        (_settings, _account, _logFolder) = (settings, account, logFolder);
        _portsInUse = portsInUse ?? UdpPortsInUse;
        _all = [.. settings.Servers.Select(s => new ServerInstance(s, account, LogsOf(s)))];
    }

    public IReadOnlyList<ServerInstance> All => _all;

    public ServerInstance? Selected
    {
        get => _all.Find(s => s.Settings.Id == _settings.Selected) ?? _all.FirstOrDefault();
        set => _settings.Selected = value?.Settings.Id ?? "";
    }

    private ServerLogs? LogsOf(ServerSettings server) => _logFolder == null ? null : new ServerLogs(Path.Combine(_logFolder, server.Id), _settings);

    public ServerInstance Add(string name, string folder, string patchline = ServerVersion.Release)
    {
        var settings = new ServerSettings
        {
            Name = name, Folder = folder, Port = FreePort(), Colour = ServerColours.Next(_settings.Servers), Patchline = patchline,
        };
        var server = new ServerInstance(settings, _account, LogsOf(settings));
        _all.Add(server);
        _settings.Servers.Add(server.Settings);
        Selected = server;
        return server;
    }

    /// <summary>Takes a stopped server off the list. Its files stay where they are.</summary>
    public void Remove(ServerInstance server)
    {
        if (!server.IsStopped) throw new InvalidOperationException(T("Stop the server first."));
        _all.Remove(server);
        _settings.Servers.Remove(server.Settings);
        Selected = _all.FirstOrDefault();
    }

    /// <summary>The first port from Hytale's own on that no server here has and no program uses.</summary>
    public int FreePort()
    {
        var used = _portsInUse();
        return Enumerable.Range(LaunchOptions.DefaultPort, 1000).FirstOrDefault(p => !used.Contains(p) && _all.All(s => s.Settings.Port != p), LaunchOptions.DefaultPort);
    }

    /// <summary>The other server with the same port, or null.</summary>
    public ServerInstance? SamePort(ServerInstance server) => _all.Find(s => s != server && s.Settings.Port == server.Settings.Port);

    /// <summary>Why this server can't be started now, or null.</summary>
    public string? WhyNotStart(ServerInstance server)
    {
        var port = server.Settings.Port;
        if (_all.Find(s => s != server && !s.IsStopped && s.Settings.Port == port) is { } other)
            return T($"“{other.Settings.Name}” is already using port {port}. Give one of them another port on the Network page.");
        if (_portsInUse().Contains(port))
            return T($"Another program on this PC is already using UDP port {port}. Close it, or give this server another port on the Network page.");
        return null;
    }

    /// <summary>Why a server can't be in this folder, because of the servers that are there already; or null.</summary>
    public string? FolderProblem(string folder, ServerInstance? except = null)
    {
        var path = WithEnd(folder);
        foreach (var other in _all)
        {
            if (other == except) continue;
            var theirs = WithEnd(other.Settings.Folder);
            if (path.StartsWith(theirs, StringComparison.OrdinalIgnoreCase) || theirs.StartsWith(path, StringComparison.OrdinalIgnoreCase))
                return T($"That folder belongs to “{other.Settings.Name}” already. Every server needs a folder of its own.");
        }
        return null;
    }

    private static string WithEnd(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;

    private static IReadOnlyCollection<int> UdpPortsInUse() => IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners().Select(e => e.Port).ToHashSet();
}

/// <summary>Folders that a program copies to the internet. It can lock a server's files while they change, which damages worlds.</summary>
public static class SyncedFolders
{
    private static readonly string[] Names = ["OneDrive", "Dropbox", "Google Drive", "My Drive", "iCloudDrive"];

    /// <summary>The name of what syncs this folder, or null.</summary>
    public static string? Of(string folder)
    {
        foreach (var variable in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } root && (folder + "\\").StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return "OneDrive";
        return folder.Split('\\', '/').Select(part => Names.FirstOrDefault(n =>
            part.Equals(n, StringComparison.OrdinalIgnoreCase) || part.StartsWith(n + " - ", StringComparison.OrdinalIgnoreCase))).FirstOrDefault(n => n != null); // "OneDrive - Company"
    }
}
