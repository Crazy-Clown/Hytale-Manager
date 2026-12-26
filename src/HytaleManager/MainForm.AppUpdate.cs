using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;

namespace HytaleManager;

// Updates of Hytale Manager itself, from its releases on GitHub.
internal sealed partial class MainForm
{
    private readonly AppUpdateFiles _appFiles;
    private readonly GitHubKey _gitHubKey;
    private readonly HttpClient _gitHub;
    private AppRelease? _appRelease; // newer than this one
    private string _appSaid = "";
    private bool _appChecking, _appUpdating;
    private DateTime _nextAppCheck, _appNotBefore;

    /// <summary>A window left open on a PC that nobody has touched for this long doesn't hold up an update.</summary>
    private static readonly TimeSpan AwayAfter = TimeSpan.FromMinutes(30);

    private async Task CheckAppAsync()
    {
        if (_appChecking || _appUpdating) return;
        _appChecking = true;
        _nextAppCheck = DateTime.Now + AppCheckEvery;
        RefreshAll();
        try
        {
            var latest = await AppUpdate.GetLatestAsync(_gitHub);
            AppLog.Write($"The newest Hytale Manager on GitHub is {latest.Version}.");
            var known = _appRelease?.Version;
            _appRelease = latest.Version > AppUpdate.Current ? latest : null;
            _appSaid = T($"It is the newest, last checked {DateTime.Now:g}.");
            if (_appRelease is { } release)
            {
                if (release.Version != known && !Visible) _tray.ShowBalloonTip(8000, T("Hytale Manager can be updated"), T($"Version {release.Text} is available."), ToolTipIcon.Info);
                if (_settings.CheckForAppUpdates) _ = GetAheadAsync(release);
            }
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            AppLog.Failed("looking for a new Hytale Manager", ex);
            _appSaid = ex.StatusCode == HttpStatusCode.NotFound ? T("No version has been published on GitHub yet.")
                : _gitHubKey.IsSet ? T("GitHub doesn't accept the access key. It may have expired. Updates don't need one: remove it with Access Key.")
                : T("GitHub doesn't answer more questions from this network for now. It is asked again in an hour.");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            AppLog.Failed("looking for a new Hytale Manager", ex);
            _appSaid = ex is InvalidDataException ? ex.Message : T("GitHub could not be reached.");
            _nextAppCheck = DateTime.Now.AddMinutes(5);
        }
        finally
        {
            _appChecking = false;
            RefreshAll();
        }
    }

    private async Task AskForKeyAsync()
    {
        var field = new Field(T("Access key"));
        field.Input.UseSystemPasswordChar = true;
        while (true)
        {
            string[] buttons = _gitHubKey.IsSet ? [T("Save"), T("Make a Key on GitHub"), T("Remove Key"), T("Cancel")] : [T("Save"), T("Make a Key on GitHub"), T("Cancel")];
            var answer = Ask.Choose(this, T("Access key for updates"), T("Hytale Manager's updates are public, so they don't need a key any more. You can remove the one that is saved here.\n\nIf you do want to use one, its only permission should be Contents: Read-only.\n\nIt is kept encrypted for your Windows user, and sent only to GitHub."),
                buttons, buttons.Length - 1, fields: (T("Access key"), field));
            if (answer == buttons.Length - 1) return;
            if (answer == 1) { OpenPage(GitHubKey.NewKeyPage); continue; }
            var key = field.Input.Text.Trim();
            if (answer == 0 && !GitHubKey.LooksRight(key)) { Ask.Tell(this, T("That isn't an access key"), T("A key from GitHub starts with github_pat_ and has only letters, digits and underscores.")); continue; }
            try { _gitHubKey.Set(answer == 0 ? key : null); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Ask.Tell(this, T("The key could not be saved"), ex.Message); return; }
            _appRelease = null;
            await CheckAppAsync();
            return;
        }
    }

    /// <summary>So that installing it doesn't have to wait for the download.</summary>
    private async Task GetAheadAsync(AppRelease release)
    {
        try { await _appFiles.GetAsync(_gitHub, release); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException) { AppLog.Failed($"downloading {release.Text} ahead of time", ex); } // done when it is installed
    }

    /// <summary>Whether a restart would cut something off: an install, a server that is starting or stopping, something somebody is busy with.</summary>
    private bool RestartWouldDisturb() =>
        _install != null || _signIn != null || _javaWork != null || _backupWork != null || _addingServer || _gamePage.HasUnsaved || Application.OpenForms.Cast<Form>().Any(f => f.Modal) && SinceLastInput() < AwayAfter
        || _servers.All.Any(s => s.Busy != null || s.IsInstalling || s.Prompt != null || !s.IsStopped && s.Runner.State != ServerState.Running);

    private async Task UpdateAppByItselfAsync()
    {
        if (_settings is not { CheckForAppUpdates: true, AutoInstallAppUpdates: true } || _appRelease is not { } release || _settings.AppUpdateTried == release.Text) return;
        if (_appUpdating || _appChecking || DateTime.Now < _appNotBefore || RestartWouldDisturb() || !await NobodyPlaysAsync()) return;
        await UpdateAppAsync(automatic: true);
    }

    private async Task<bool> NobodyPlaysAsync()
    {
        bool Quiet() => PlayerActivity.QuietEverywhere(_openedAt, _servers.All.Select(s => s.Players), DateTime.Now) >= TimeSpan.FromMinutes(_settings.AppQuietMinutes);
        if (!Quiet()) return false;
        foreach (var server in RunningServers)
        {
            var count = await server.CountPlayersAsync();
            if (count == 0) continue;
            if (count > 0) server.Players.Seen(DateTime.Now); else _appNotBefore = DateTime.Now + TryAgainAfter; // no answer
            return false;
        }
        return Quiet();
    }

    /// <summary>Downloads the new version, stops the servers and closes, so that it can take this one's place. It starts the same servers again.</summary>
    private async Task UpdateAppAsync(bool automatic)
    {
        if (Environment.ProcessPath is not { } exe || _appRelease == null || _appUpdating || _closing) return;
        if (!automatic)
        {
            if (_install != null || _backupWork != null || _servers.All.Any(s => s.Busy != null)) { Ask.Tell(this, T("Not just now"), T("Wait until the server's files are in place.")); return; }
            if (!_gamePage.MayLeave()) return;
            await CheckAppAsync(); // so that the question names the newest
            if (_appRelease is not { } offered || _closing) return;
            if (!Ask.Sure(this, T($"Update Hytale Manager to {offered.Text}?"), T($"This is version {AppUpdate.Current}. The new one is downloaded from GitHub ({offered.Size / 1048576.0:0.0} MB), takes the place of this one, and opens by itself. Your servers and settings stay.")
                    + (RunningServers.Count > 0 ? "\n\n" + T("Servers that run are stopped safely first, and started again afterwards. Anyone playing is disconnected.") : ""), T("Update"))) return;
        }
        if (_appRelease is not { } release) return;

        _appUpdating = true;
        AppLog.Write($"Updating Hytale Manager to {release.Text}{(automatic ? ", by itself" : "")}.");
        RefreshAll();
        List<ServerInstance> stopped = [];
        string? failed = null;
        try
        {
            await AppUpdate.PrepareAsync(_gitHub, release, exe, _appFiles);
            if (_closing || automatic && (RestartWouldDisturb() || !await NobodyPlaysAsync()))
            {
                AppLog.Write("The update waits: a restart would disturb somebody now.");
                return;
            } // somebody came while it downloaded
            stopped = RunningServers;
            _settings.StartAfterUpdate = [.. stopped.Select(s => s.Settings.Id)]; // before they stop: right too if this is cut off
            if (automatic) _settings.AppUpdateTried = release.Text;
            Save();
            _closing = true; // nothing else is started now
            RefreshAll();
            await Task.WhenAll(stopped.Select(async s =>
            {
                s.Note(T("Stopping for an update of Hytale Manager."));
                if (!automatic) { await StopServerAsync(s); return; }
                if (await s.Runner.StopAsync(StopLimit)) return;
                s.Runner.Kill();
                await s.Runner.Finished;
            }));
            List<string> arguments = [AppUpdate.UpdatedArgument];
            if (!Visible) arguments.Add(Program.HiddenArgument);
            await Task.Run(() => AppUpdate.StartReplacing(exe, arguments)); // a virus scanner can hold this up for a while
            _exiting = true;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException or Win32Exception)
        {
            failed = ex is UnauthorizedAccessException ? T("Hytale Manager can't write to the folder it runs from.") : ex.Message;
            _appFiles.Log($"Not updated to {release.Text}: {failed}");
            _appNotBefore = DateTime.Now + TryAgainAfter;
        }
        finally
        {
            _appUpdating = false;
            if (!_exiting)
            {
                _closing = false;
                _settings.StartAfterUpdate = [];
                Save();
                _ = AppUpdate.CleanUpAsync(exe);
                foreach (var server in stopped.Where(s => s.IsStopped)) StartServer(server);
                RefreshAll();
            }
        }
        if (_exiting) Close();
        else if (failed != null && !automatic) Ask.Tell(this, T("Hytale Manager was not updated"), failed);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size, Tick; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInput info);

    /// <summary>How long nobody has used the mouse or keyboard of this PC.</summary>
    private static TimeSpan SinceLastInput()
    {
        var info = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref info) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Tick)) : TimeSpan.Zero;
    }
}
