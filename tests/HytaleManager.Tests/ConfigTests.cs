using System.Text.Json.Nodes;

namespace HytaleManager.Tests;

public sealed class ConfigTests : IDisposable
{
    private readonly TestServer _server = new();
    private string Config => Path.Combine(_server.Layout.ServerFolder, "config.json");

    public void Dispose() => _server.Dispose();

    private static ConfigEdits Edits(params (string[] Path, JsonNode? Value)[] changes)
    {
        var edits = new ConfigEdits();
        foreach (var (path, value) in changes) edits.Set(path, value);
        return edits;
    }

    [Fact]
    public void OnlyWhatWasChangedChanges()
    {
        _server.Write(@"Server\config.json", """{ "Version": 4, "ServerName": "Old", "Seed": 1798296898087, "Bloom": 0.30000001192092896, "Sun": 100.0, "Mods": {}, "Defaults": { "World": "default", "New": [1] }, "Text": "é <b> “x”" }""");
        ConfigFile.Write(Config, Edits((["ServerName"], "Žluť's & Co"), (["Defaults", "GameMode"], "Creative"), (["RateLimit", "Enabled"], true), (["Mods"], null), (["Gone", "Too"], null)));
        var text = File.ReadAllText(Config);
        foreach (var part in new[] { "1798296898087", "0.30000001192092896", "100.0", "é <b> “x”", "Žluť's & Co", "\"World\": \"default\"", "\"GameMode\": \"Creative\"" }) Assert.Contains(part, text);
        var root = ConfigFile.Read(Config);
        Assert.True((bool)root["RateLimit"]!["Enabled"]!);
        Assert.Equal(["Version", "ServerName", "Seed", "Bloom", "Sun", "Defaults", "Text", "RateLimit"], root.Select(p => p.Key));
    }

    [Fact]
    public void ALaterChangeReplacesAnEarlierOneAndWhatWasInIt()
    {
        var edits = Edits((["A", "B"], 1), (["A", "C"], 2), (["AB"], 3));
        edits.Set(["A"], new JsonObject { ["Type"] = "Disk" });
        edits.Set(["A", "Path"], "x");
        var root = new JsonObject();
        edits.ApplyTo(root);
        Assert.Equal("""{"AB":3,"A":{"Type":"Disk","Path":"x"}}""", root.ToJsonString());
        edits.Forget(["A"]);
        Assert.Equal(1, edits.Count);
    }

    [Fact]
    public void ABrokenFileIsLeftAlone()
    {
        _server.Write(@"Server\config.json", "{ broken");
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => ConfigFile.Write(Config, Edits((["A"], 1))));
        Assert.Equal("{ broken", File.ReadAllText(Config));
    }

    [Fact]
    public async Task ChangesToARunningServerAreWrittenWhenItHasStopped()
    {
        const string known = """{ "ServerName": "Old", "MaxPlayers": 10 }""";
        _server.Write(@"Server\config.json", known);
        _server.Write(@"Server\rewrites-config", known); // like the real server, it saves what it knows when it stops
        var server = new ServerInstance(new ServerSettings { Name = "x", Folder = _server.Layout.Root });
        server.Start(_server.Options.JavaExe);
        for (var i = 0; i < 500 && server.Runner.State != ServerState.Running; i++) await Task.Delay(20);

        server.SaveConfig(Config, Edits((["ServerName"], "New")));
        server.SaveConfig(Config, Edits((["MOTD"], "Hello")));
        Assert.Equal(known, File.ReadAllText(Config)); // not yet
        Assert.True(server.HasWaitingConfig);
        Assert.Equal("New", (string?)server.ReadConfig(Config)["ServerName"]); // but it is shown

        Assert.True(await server.Runner.StopAsync(TimeSpan.FromSeconds(20)));
        Assert.False(server.HasWaitingConfig);
        Assert.Equal("""{"ServerName":"New","MaxPlayers":10,"MOTD":"Hello"}""", ConfigFile.Read(Config).ToJsonString());
        server.SaveConfig(Config, Edits((["MaxPlayers"], 20))); // stopped: at once
        Assert.Equal(20, (int)ConfigFile.Read(Config)["MaxPlayers"]!);
    }

    [Fact]
    public async Task ChangesAreWrittenBeforeARestartAfterACrash()
    {
        _server.Write(@"Server\config.json", "{}");
        var server = new ServerInstance(new ServerSettings { Name = "x", Folder = _server.Layout.Root });
        server.Start(_server.Options.JavaExe);
        for (var i = 0; i < 500 && server.Runner.State != ServerState.Running; i++) await Task.Delay(20);
        server.SaveConfig(Config, Edits((["ServerName"], "New")));
        server.Runner.SendCommand("exit 1");
        for (var i = 0; i < 500 && server.HasWaitingConfig; i++) await Task.Delay(50);
        Assert.Contains("New", File.ReadAllText(Config));
        await server.Runner.StopAsync(TimeSpan.FromSeconds(20));
    }

    /// <summary>Every value the real 0.8.3 server wrote into its files has a field of the right kind.</summary>
    [Fact]
    public void TheFormKnowsEverythingTheServerWrites()
    {
        var server = JsonNode.Parse("""{ "Version": 4, "ServerName": "Hytale Server", "MOTD": "", "Password": "", "MaxPlayers": 100, "MaxViewRadius": 32, "Defaults": { "World": "default", "GameMode": "Adventure", "CrashRecovery": {} }, "ConnectionTimeouts": {}, "RateLimit": {}, "Modules": {}, "LogLevels": {}, "Mods": {}, "RequireJoinPermission": false, "DisplayTmpTagsInStrings": false, "PlayerStorage": { "Type": "Hytale" }, "UniverseResourceStorage": { "Type": "Hytale" }, "BanStorage": { "Type": "Disk", "Path": "bans.json" }, "AuthCredentialStore": { "Type": "Encrypted", "Path": "auth.enc" }, "Update": {}, "Backup": {}, "Scheduler": {}, "WorkPool": {}, "WorldMap": {} }""")!.AsObject();
        var world = JsonNode.Parse("""{ "Version": 5, "UUID": {}, "Seed": 1, "WorldGen": { "Type": "HytaleAssets", "Config": "Default" }, "ChunkConfig": {}, "IsTicking": true, "GameTime": "x", "ClientEffects": { "SunHeightPercent": 100.0 }, "RequiredPlugins": {}, "GameplayConfig": "Default", "DisabledFluidTickers": [], "ResourceStorage": { "Type": "Hytale" }, "Plugin": {} }""")!.AsObject();
        Assert.Equal(ConfigSchema.Current.Server.Length, ConfigSchema.With(ConfigSchema.Current.Server, server).Count());
        Assert.Equal(ConfigSchema.Current.World.Length, ConfigSchema.With(ConfigSchema.Current.World, world).Count());
        ConfigField World(string name) => ConfigSchema.Current.World.Single(f => f.Name == name);
        Assert.Equal((ConfigKind.Whole, ConfigKind.Text, ConfigKind.Switch, ConfigKind.Variant, ConfigKind.Decimal),
            (World("Seed").Kind, World("DisplayName").Kind, World("IsPvpEnabled").Kind, World("WorldGen").Kind, World("ClientEffects").Fields[0].Kind));

        // What a newer server adds is shown too.
        var added = ConfigSchema.With(ConfigSchema.Current.Server, new JsonObject { ["Shiny"] = true, ["$Comment"] = "x" }).Last();
        Assert.Equal(("Shiny", ConfigKind.Switch), (added.Name, added.Kind));
    }

    [Theory]
    [InlineData("MaxViewRadius", "Max View Radius")]
    [InlineData("IsFallDamageEnabled", "Fall Damage Enabled")]
    [InlineData("DisplayTmpTagsInStrings", "Display Tmp Tags In Strings")]
    [InlineData("Island", "Island")]
    public void NamesAreReadable(string name, string title) => Assert.Equal(title, ConfigSchema.TitleOf(new ConfigField(name, ConfigKind.Text)));

    [Theory]
    [InlineData(ConfigKind.Whole, "777", true, "777")]
    [InlineData(ConfigKind.Whole, "-9223372036854775808", true, "-9223372036854775808")]
    [InlineData(ConfigKind.Whole, "", true, null)]
    [InlineData(ConfigKind.Whole, "1.5", false, null)]
    [InlineData(ConfigKind.Whole, "abc", false, null)]
    [InlineData(ConfigKind.Decimal, "0.25", true, "0.25")]
    [InlineData(ConfigKind.Decimal, "NaN", false, null)]
    [InlineData(ConfigKind.Text, "", true, null)]
    [InlineData(ConfigKind.Text, "5", true, "\"5\"")]
    [InlineData(ConfigKind.Json, "[1, 2]", true, "[1,2]")]
    [InlineData(ConfigKind.Json, "[1, 2", false, null)]
    public void WhatIsTypedIsRead(ConfigKind kind, string text, bool right, string? json)
    {
        Assert.Equal(right, GameSettingsPage.TryRead(new ConfigField("x", kind), text, null, out var value));
        Assert.Equal(json, value?.ToJsonString());
    }

    [Fact]
    public void NumbersStayInTheirRange()
    {
        var field = new ConfigField("x", ConfigKind.Whole) { Min = 1, Max = 100 };
        Assert.True(GameSettingsPage.TryRead(field, "100", null, out _));
        Assert.False(GameSettingsPage.TryRead(field, "0", null, out _));
        Assert.False(GameSettingsPage.TryRead(field, "101", null, out _));
    }
}
