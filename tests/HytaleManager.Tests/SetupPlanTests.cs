using System.Text.Json.Nodes;

namespace HytaleManager.Tests;

public sealed class SetupPlanTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("hm-plan-").FullName;
    private ServerLayout Layout => new(_folder);

    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public void LeavesWhatWasNotChangedToTheServer() => Assert.Equal("""{"DisplayName":"Home"}""", new WorldPlan("Home").ToConfig().ToJsonString());

    [Fact]
    public void WritesWhatWasChosenForAWorld()
    {
        var config = new WorldPlan("Home", -7) { Kind = WorldKind.Flat, Creative = true, Pvp = true, FallDamage = false, Creatures = false, Loss = DeathLoss.Nothing }.ToConfig();
        Assert.Equal("""{"DisplayName":"Home","Seed":-7,"WorldGen":{"Type":"Flat"},"GameMode":"Creative","IsPvpEnabled":true,"IsFallDamageEnabled":false,"IsSpawningNPC":false,"Death":{"ItemsLossMode":"None"}}""", config.ToJsonString());
    }

    [Fact]
    public void SetsUpAServerBeforeItsFirstStart()
    {
        var plan = new ServerPlan("Sam’s Server", _folder, new WorldPlan("Old Oak", 5) { Creative = true }) { Password = "pw", Message = "Hi", MaxPlayers = 9, ViewRadius = 16 };
        Assert.True(Worlds.CreateFirst(Layout, plan.World, plan.ToConfig));

        var world = Assert.Single(Worlds.All(Layout));
        Assert.Equal("old_oak", world.Name);
        var config = JsonNode.Parse(File.ReadAllText(Path.Combine(_folder, "Server", "config.json")))!;
        Assert.Equal(("Sam’s Server", "Hi", "pw", 9, 16), ((string?)config["ServerName"], (string?)config["MOTD"], (string?)config["Password"], (int)config["MaxPlayers"]!, (int)config["MaxViewRadius"]!));
        Assert.Equal(("old_oak", "Creative"), ((string?)config["Defaults"]!["World"], (string?)config["Defaults"]!["GameMode"]));

        Assert.False(Worlds.CreateFirst(Layout, new WorldPlan("Other"), plan.ToConfig)); // it has one now
        Assert.Single(Worlds.All(Layout));
        Assert.False(Worlds.NameFirst(Layout, "Other"));
    }

    [Fact]
    public void ANewWorldKeepsItsChoices()
    {
        var world = Worlds.Create(Layout, new WorldPlan("Arena") { Pvp = true });
        Assert.True((bool)JsonNode.Parse(File.ReadAllText(Worlds.ConfigOf(Layout, world)))!["IsPvpEnabled"]!);
    }
}
