using System.Text.Json.Nodes;

namespace HytaleManager;

/// <summary>What the land of a new world is.</summary>
public enum WorldKind { Hytale, Flat, Empty }

/// <summary>What players lose when they die.</summary>
public enum DeathLoss { Usual, Nothing, Everything }

/// <summary>What the user chose for a new world. What isn't chosen is left to the server.</summary>
/// <param name="Seed">Null for a random one.</param>
public sealed record WorldPlan(string Name, long? Seed = null)
{
    public WorldKind Kind { get; init; }

    /// <summary>Null leaves it to the server's own setting.</summary>
    public bool? Creative { get; init; }
    public bool Pvp { get; init; }
    public bool FallDamage { get; init; } = true;
    public bool Creatures { get; init; } = true;
    public DeathLoss Loss { get; init; }

    /// <summary>The world's config.json before its first start: the server fills in the rest.</summary>
    public JsonObject ToConfig()
    {
        var config = new JsonObject { ["DisplayName"] = Name };
        if (Seed is { } seed) config["Seed"] = seed;
        if (Kind == WorldKind.Flat) config["WorldGen"] = new JsonObject { ["Type"] = "Flat" };
        if (Kind == WorldKind.Empty) config["WorldGen"] = new JsonObject { ["Type"] = "Void" };
        if (Creative is { } creative) config["GameMode"] = ModeText(creative);
        if (Pvp) config["IsPvpEnabled"] = true;
        if (!FallDamage) config["IsFallDamageEnabled"] = false;
        if (!Creatures) config["IsSpawningNPC"] = false;
        if (Loss != DeathLoss.Usual) config["Death"] = new JsonObject { ["ItemsLossMode"] = Loss == DeathLoss.Nothing ? "None" : "All" };
        return config;
    }

    internal static string ModeText(bool creative) => creative ? "Creative" : "Adventure";
}

/// <summary>What the user chose for a new server.</summary>
public sealed record ServerPlan(string Name, string Folder, WorldPlan World)
{
    public string Password { get; init; } = "";
    public string Message { get; init; } = "";
    public int MaxPlayers { get; init; } = 100;
    public int ViewRadius { get; init; } = 12;

    /// <summary>The minutes between backups; 0 is none.</summary>
    public int BackupMinutes { get; init; }

    public int Port { get; init; }
    public int MemoryGb { get; init; }
    public bool StartWithManager { get; init; }
    public bool StartNow { get; init; }

    /// <summary>The server's config.json before its first start.</summary>
    /// <param name="world">The folder name of its first world.</param>
    public JsonObject ToConfig(string world) => new()
    {
        ["ServerName"] = Name, ["MOTD"] = Message, ["Password"] = Password, ["MaxPlayers"] = MaxPlayers, ["MaxViewRadius"] = ViewRadius,
        ["Defaults"] = new JsonObject { ["World"] = world, ["GameMode"] = WorldPlan.ModeText(World.Creative == true) },
    };
}
