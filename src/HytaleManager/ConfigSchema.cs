using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace HytaleManager;

public enum ConfigKind { Text, Whole, Decimal, Switch, Option, Group, Variant, Json }

/// <summary>One value of a config file, as the server describes it.</summary>
public sealed record ConfigField(string Name, ConfigKind Kind)
{
    public string? Description { get; init; }
    public JsonNode? Default { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }

    /// <summary>What can be chosen, for an Option or a Variant.</summary>
    public string[] Options { get; init; } = [];

    /// <summary>What is in a Group.</summary>
    public ConfigField[] Fields { get; init; } = [];

    /// <summary>For a Variant: the value in it that says which one it is, and what each one has besides that.</summary>
    public string Key { get; init; } = "Type";
    public Dictionary<string, ConfigField[]> Variants { get; init; } = [];

    /// <summary>The server's own bookkeeping, which would only break if it were changed.</summary>
    public bool ReadOnly => Name is "Version" or "UUID" && Kind != ConfigKind.Group;
}

/// <summary>
/// Everything that can be in config.json and in a world's config.json. It was made from what server 0.8.3 says about itself
/// (tools/make-config-schema.js); values a newer server adds are shown as well, by what is in the file.
/// </summary>
public sealed partial class ConfigSchema
{
    public ConfigField[] Server { get; init; } = [];
    public ConfigField[] World { get; init; } = [];

    private static readonly Lazy<ConfigSchema> Loaded = new(() =>
    {
        using var stream = typeof(ConfigSchema).Assembly.GetManifestResourceStream("config-schema.json")!;
        return JsonSerializer.Deserialize<ConfigSchema>(stream, new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } })!;
    });

    public static ConfigSchema Current => Loaded.Value;

    /// <summary>The fields, and after them those that are in the file only.</summary>
    public static IEnumerable<ConfigField> With(IEnumerable<ConfigField> fields, JsonObject? file)
    {
        var known = fields.ToList();
        return known.Concat((file ?? []).Where(p => !p.Key.StartsWith('$') && known.All(f => f.Name != p.Key)).Select(p => Guess(p.Key, p.Value)));
    }

    private static ConfigField Guess(string name, JsonNode? value) => value switch
    {
        JsonObject o => new(name, ConfigKind.Group) { Fields = [.. o.Select(p => Guess(p.Key, p.Value))] },
        JsonValue v when v.GetValueKind() is JsonValueKind.True or JsonValueKind.False => new(name, ConfigKind.Switch),
        JsonValue v when v.GetValueKind() == JsonValueKind.Number => new(name, ConfigKind.Decimal),
        JsonValue v when v.GetValueKind() == JsonValueKind.String => new(name, ConfigKind.Text),
        _ => new(name, ConfigKind.Json),
    };

    /// <summary>“MaxViewRadius” as people write it, or a better name where there is one.</summary>
    public static string TitleOf(ConfigField field) => field.Name switch
    {
        "MOTD" => T("Message of the Day (MOTD)"),
        "Password" => T("Server Password"),
        "World" => T("Default World"),
        "DisplayName" => T("World Name"),
        "IsPvpEnabled" => T("PvP"),
        "IsSpawningNPC" => T("Spawn NPCs"),
        "IsAllNPCFrozen" => T("Freeze All NPCs"),
        "UUID" => "UUID",
        "Defaults" => T("Gameplay"),
        "Plugin" => T("Built-in Plugins"),
        var name => Words().Replace(name.StartsWith("Is") && name.Length > 2 && char.IsUpper(name[2]) ? name[2..] : name, " "),
    };

    /// <summary>What the server says about a value, or what we do where it says nothing.</summary>
    public static string DescriptionOf(ConfigField field, bool world) => (world, field.Name) switch
    {
        (false, "ServerName") => T("The name players see in their server list."),
        (false, "MOTD") => T("A short message for players, to welcome them or share news."),
        (false, "Password") => T("Players need it to join. Leave it empty to let everyone in who may join."),
        (false, "MaxPlayers") => T("How many players can be on the server at once."),
        (false, "MaxViewRadius") => T("How far players can see, in chunks. A lower number needs much less memory and processor."),
        (false, "World") => T("The folder name of the world new players arrive in."),
        (false, "GameMode") => T("Adventure is for exploring and surviving; Creative is for building freely."),
        (false, "RequireJoinPermission") => T("Only let players in who have the permission to join."),
        (false, "DefaultModsEnabled") => T("Whether mods are on unless they are turned off."),
        (false, "ModLoadOrder") => T("The order mods are loaded in, as a list of their names."),
        (false, "Mods") => T("Mods that are turned on or off, or held at a version."),
        (false, "Plugins") => T("Plugins that are turned on or off, or held at a version."),
        (false, "LogLevels") => T("How much each part of the server writes to the log."),
        (true, "Seed") => T("What the land is made from. On a world that has been played, a new seed only changes places nobody has been to, with hard edges between old and new. For a fresh start use New World."),
        _ => field.Description ?? "",
    };

    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")]
    private static partial Regex Words();
}
