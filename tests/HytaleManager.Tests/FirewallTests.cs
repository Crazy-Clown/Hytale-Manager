using System.Diagnostics;
using System.Text;

namespace HytaleManager.Tests;

public sealed class FirewallTests
{
    private static readonly ServerSettings Server = new() { Name = "Sam’s 'best' $(server)", Port = 5521 };

    private static FirewallRule Rule(string port, bool allow = true, bool enabled = true, string protocol = "UDP", string profile = "Any") =>
        new("n", "The rule", enabled, allow, protocol, port, "Any", profile);

    [Fact]
    public void ARuleHasToCoverThePort()
    {
        FirewallState With(params FirewallRule[] rules) => Firewall.Check(rules, 5521).State;
        Assert.Equal(FirewallState.NotAllowed, With());
        Assert.Equal(FirewallState.Allowed, With(Rule("5521")));
        Assert.Equal(FirewallState.Allowed, With(Rule("80,5500-5600")));
        Assert.Equal(FirewallState.Allowed, With(Rule("Any", protocol: "Any")));
        Assert.Equal(FirewallState.NotAllowed, With(Rule("5520"), Rule("5521", enabled: false), Rule("5521", protocol: "TCP"), Rule("5521", profile: "Private")));
        Assert.Equal(FirewallState.Blocked, With(Rule("5521"), Rule("Any", allow: false)));
    }

    [Fact]
    public void WhatWindowsSaysIsRead()
    {
        var rules = Firewall.Parse("""[{"Name":"HytaleManager-1","Display":"Hytale server (A) UDP 5520","Enabled":true,"Allow":true,"Protocol":"UDP","LocalPort":"5520","Program":"Any","Profile":"Any"}]""");
        Assert.Equal(new FirewallCheck(FirewallState.Allowed, "Hytale server (A) UDP 5520"), Firewall.Check(rules!, 5520));
        Assert.Empty(Firewall.Parse("[]")!);
        Assert.Null(Firewall.Parse(""));
    }

    // The commands run for real, with stand-ins for what would change the firewall.
    private const string StandIns = """
        function New-NetFirewallRule { param($Name, $DisplayName, $Group, $Direction, $Action, $Protocol, $LocalPort) [Console]::WriteLine("NEW|$Name|$DisplayName|$Group|$Direction|$Action|$Protocol|$LocalPort") }
        function Set-NetFirewallRule { param($Name, $NewDisplayName, $Direction, $Action, $Protocol, $LocalPort, $Profile, $Enabled) [Console]::WriteLine("SET|$Name|$NewDisplayName|$Direction|$Action|$Protocol|$LocalPort|$Profile|$Enabled") }
        function Disable-NetFirewallRule { param([string[]]$Name) [Console]::WriteLine("OFF|$($Name -join '|')") }
        function Remove-NetFirewallRule { param($Name) [Console]::WriteLine("REMOVE|$Name") }
        """;

    private static async Task<string[]> RunAsync(string command)
    {
        var info = new ProcessStartInfo("powershell.exe") { RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "-NoProfile", "-Command", $"[Console]::OutputEncoding = [Text.Encoding]::UTF8; {StandIns.ReplaceLineEndings("; ")}; {command}" }) info.ArgumentList.Add(argument); // as the app passes it
        using var process = Process.Start(info)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        return output.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
    }

    [Fact]
    public async Task ANewRuleIsMadeForTheUdpPort() =>
        Assert.Equal([$"NEW|HytaleManager-{Server.Id}|Hytale server (Sam’s 'best' $(server)) UDP 5521|Hytale Manager|Inbound|Allow|UDP|5521"], await RunAsync(Firewall.AllowCommand(Server, [])));

    [Fact]
    public async Task ARuleThatIsThereMovesToTheNewPortAndJavaIsUnblocked()
    {
        FirewallRule own = Rule("5520") with { Name = Firewall.RuleName(Server.Id) }, java = Rule("Any", allow: false) with { Name = @"UDP Query User{1}C:\Java’s\java.exe" };
        Assert.Equal([$@"OFF|{java.Name}|second", $"SET|{own.Name}|Hytale server (Sam’s 'best' $(server)) UDP 5521|Inbound|Allow|UDP|5521|Any|True"],
            await RunAsync(Firewall.AllowCommand(Server, [own, java, java with { Name = "second" }, java with { Name = "off already", Enabled = false }])));
    }

    [Theory]
    [InlineData("x'; Remove-Item C:\\x; '")]
    [InlineData("a \"quoted\" name \\\"")]
    [InlineData("two\r\nlines; exit 5")]
    [InlineData("‘; exit 5; ’")]
    public async Task ANameIsNeverRunAsACommand(string name)
    {
        var line = Assert.Single(await RunAsync(Firewall.AllowCommand(new ServerSettings { Name = name, Port = 5521 }, [])));
        Assert.Contains($"|Hytale server ({name.Replace("\r\n", "")}) UDP 5521|", line);
    }

    [Fact]
    public async Task TheRuleOfARemovedServerGoes() => Assert.Equal([$"REMOVE|HytaleManager-{Server.Id}"], await RunAsync(Firewall.RemoveCommand(Server.Id)));

    [Fact]
    public void TheCommandCanBeReadWhereWindowsShowsIt() =>
        Assert.StartsWith("New-NetFirewallRule -DisplayName 'Hytale server (Orbis) UDP 5520' -Direction Inbound -Action Allow -Protocol UDP -LocalPort 5520 ", Firewall.AllowCommand(new ServerSettings { Name = "Orbis", Port = 5520 }, []));
}
