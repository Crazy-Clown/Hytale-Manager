using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace HytaleManager;

/// <summary>A rule of Windows Firewall, as read back from Windows.</summary>
public sealed record FirewallRule(string Name, string Display, bool Enabled, bool Allow, string Protocol, string LocalPort, string Program, string Profile)
{
    public bool Covers(int port) => Enabled && (Protocol is "UDP" or "Any" or "17") && LocalPort.Split(',').Any(part =>
        part == "Any" || (part.Split('-') is [var from, var to]
            ? int.TryParse(from, out var a) && int.TryParse(to, out var b) && port >= a && port <= b
            : int.TryParse(part, out var single) && single == port));
}

public enum FirewallState { Allowed, NotAllowed, Blocked }

/// <param name="By">The rule that decides it.</param>
public sealed record FirewallCheck(FirewallState State, string By = "");

/// <summary>
/// Lets players through Windows Firewall. Every Hytale server is the same java.exe, so the rules are for a server's UDP port and
/// not for the program. Changing rules needs an administrator: that runs in a PowerShell of its own, for which Windows asks
/// permission. Reading them doesn't.
/// </summary>
public static class Firewall
{
    public const string Group = "Hytale Manager";
    private static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(40), ChangeLimit = TimeSpan.FromMinutes(2);

    public static string RuleName(string id) => $"HytaleManager-{id}";

    /// <summary>A PowerShell text. PowerShell takes curly quotes for quotes as well, so “Sam’s server” would end the text early.</summary>
    internal static string Quote(string text) => "'" + string.Concat(text.Select(c => c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B' ? new string(c, 2) : c.ToString())) + "'";

    /// <summary>
    /// The command that makes the rule of a server, or changes the one there is. Windows shows it under "Show more details" when it
    /// asks for permission, so it is short and can be read there.
    /// </summary>
    /// <param name="rules">What there is now. Rules of Java that block are turned off.</param>
    internal static string AllowCommand(ServerSettings server, IEnumerable<FirewallRule> rules)
    {
        var all = rules.ToList();
        var own = RuleName(server.Id);
        var display = Quote($"Hytale server ({string.Concat(server.Name.Where(c => !char.IsControl(c)))}) UDP {server.Port}");
        var blocks = all.Where(r => r is { Enabled: true, Allow: false } && r.Name != own).Select(r => Quote(r.Name)).ToList();
        return (blocks.Count > 0 ? $"Disable-NetFirewallRule -Name {string.Join(',', blocks)}; " : "")
            + (all.Any(r => r.Name == own)
                ? $"Set-NetFirewallRule -Name {Quote(own)} -NewDisplayName {display} -Direction Inbound -Action Allow -Protocol UDP -LocalPort {server.Port} -Profile Any -Enabled True"
                : $"New-NetFirewallRule -DisplayName {display} -Direction Inbound -Action Allow -Protocol UDP -LocalPort {server.Port} -Name {Quote(own)} -Group {Quote(Group)}");
    }

    internal static string RemoveCommand(string id) => $"Remove-NetFirewallRule -Name {Quote(RuleName(id))}";

    /// <summary>Lists the incoming rules of Hytale Manager, and those Windows has for this java.exe.</summary>
    internal static string ReadScript(string? javaExe) => $$"""
        $ErrorActionPreference = $ProgressPreference = 'SilentlyContinue'
        [Console]::OutputEncoding = [Text.Encoding]::UTF8
        $rules = @(Get-NetFirewallRule -Group {{Quote(Group)}})
        {{(javaExe == null ? "" : $"$rules += Get-NetFirewallApplicationFilter -Program {Quote(javaExe)} | Get-NetFirewallRule")}}
        $out = @($rules | Where-Object { $_ -and [string]$_.Direction -eq 'Inbound' } | Sort-Object Name -Unique | ForEach-Object {
          $port = $_ | Get-NetFirewallPortFilter
          [pscustomobject]@{ Name = [string]$_.Name; Display = [string]$_.DisplayName; Enabled = ([string]$_.Enabled -eq 'True'); Allow = ([string]$_.Action -eq 'Allow')
            Protocol = [string]$port.Protocol; LocalPort = (@($port.LocalPort) -join ','); Program = [string]($_ | Get-NetFirewallApplicationFilter).Program; Profile = [string]$_.Profile }
        })
        ConvertTo-Json -InputObject $out -Compress
        """;

    /// <summary>Whether players get through to a port. A rule that blocks wins, as it does in Windows. One that only counts on some networks isn't enough.</summary>
    public static FirewallCheck Check(IEnumerable<FirewallRule> rules, int port)
    {
        var covering = rules.Where(r => r.Covers(port)).ToList();
        if (covering.Find(r => !r.Allow) is { } block) return new FirewallCheck(FirewallState.Blocked, block.Display);
        return covering.Find(r => r is { Allow: true, Profile: "Any" }) is { } allow ? new FirewallCheck(FirewallState.Allowed, allow.Display) : new FirewallCheck(FirewallState.NotAllowed);
    }

    /// <summary>The rules that matter, or null if Windows didn't tell.</summary>
    public static async Task<IReadOnlyList<FirewallRule>?> ReadAsync(string? javaExe)
    {
        var info = PowerShell(ReadScript(javaExe));
        (info.RedirectStandardOutput, info.StandardOutputEncoding) = (true, Encoding.UTF8);
        try
        {
            using var process = Process.Start(info);
            if (process == null) return null;
            var output = process.StandardOutput.ReadToEndAsync();
            if (!await EndsAsync(process, ReadLimit).ConfigureAwait(false)) return null;
            return Parse(await output.ConfigureAwait(false));
        }
        catch (Win32Exception) { return null; }
    }

    internal static IReadOnlyList<FirewallRule>? Parse(string json)
    {
        try { return JsonSerializer.Deserialize<List<FirewallRule>>(json); }
        catch (JsonException) { return null; }
    }

    /// <summary>Null if it worked, else what went wrong; empty if the user said no to Windows.</summary>
    public static Task<string?> AllowAsync(ServerSettings server, IEnumerable<FirewallRule> rules) => ChangeAsync(AllowCommand(server, rules));

    public static Task<string?> RemoveAsync(string id) => ChangeAsync(RemoveCommand(id));

    private static async Task<string?> ChangeAsync(string command)
    {
        var info = new ProcessStartInfo(PowerShellExe) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden }; // Windows asks for permission
        foreach (var argument in new[] { "-NoProfile", "-Command", command }) info.ArgumentList.Add(argument);
        try
        {
            using var process = await Task.Run(() => Process.Start(info)).ConfigureAwait(false); // it only returns once Windows has its answer
            if (process == null) return T("PowerShell could not be started.");
            if (!await EndsAsync(process, ChangeLimit).ConfigureAwait(false)) return T("Windows took too long to change the firewall.");
            return process.ExitCode == 0 ? null : T("Windows didn't accept the change. The firewall of this PC may be managed by an organization or by another program.");
        }
        catch (Win32Exception ex) { return ex.NativeErrorCode == 1223 ? "" : ex.Message; } // 1223: the user said no
    }

    private static async Task<bool> EndsAsync(Process process, TimeSpan limit)
    {
        using var timeout = new CancellationTokenSource(limit);
        try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); return true; }
        catch (OperationCanceledException)
        {
            try { process.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
            return false;
        }
    }

    private static readonly string PowerShellExe = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");

    private static ProcessStartInfo PowerShell(string script) =>
        new(PowerShellExe,
            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)))
        { UseShellExecute = false, CreateNoWindow = true };
}
