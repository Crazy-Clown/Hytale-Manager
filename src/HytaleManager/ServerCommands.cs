namespace HytaleManager;

/// <param name="Text">What goes into the command box; with a space at the end if something has to be added. {world} stands for the default world: the console is in none.</param>
public sealed record ServerCommand(string Group, string Text, string Description);

/// <summary>Everyday commands, as the /help of server 0.8.3 has them. Those that need a player in the world, such as /op self, are left out.</summary>
public static class ServerCommands
{
    public static IReadOnlyList<ServerCommand> All { get; } =
    [
        new(T("Players"), "/who", T("List who is on the server")),
        new(T("Players"), "/say ", T("Announce a message to everyone")),
        new(T("Players"), "/kick ", T("Kick a player: name")),
        new(T("Players"), "/ban ", T("Ban a player: name")),
        new(T("Players"), "/unban ", T("Unban a player: name")),
        new(T("Players"), "/op add ", T("Make a player an operator: name")),
        new(T("Players"), "/op remove ", T("Take operator away: name")),
        new(T("Players"), "/gamemode creative ", T("Creative mode for a player: name")),
        new(T("Players"), "/gamemode adventure ", T("Adventure mode for a player: name")),
        new(T("Players"), "/tp ", T("Teleport: player, then the player to go to")),
        new(T("Players"), "/spawn ", T("Send a player to the spawn point: name")),
        new(T("Whitelist"), "/whitelist status", T("Show whether the whitelist is on")),
        new(T("Whitelist"), "/whitelist list", T("List the players on the whitelist")),
        new(T("Whitelist"), "/whitelist add ", T("Add a player: name")),
        new(T("Whitelist"), "/whitelist remove ", T("Remove a player: name")),
        new(T("Whitelist"), "/whitelist enable", T("Only let players on the whitelist in")),
        new(T("Whitelist"), "/whitelist disable", T("Let everyone in")),
        new(T("World"), "/time dawn --world {world}", T("Make it dawn")),
        new(T("World"), "/time midday --world {world}", T("Make it midday")),
        new(T("World"), "/time dusk --world {world}", T("Make it dusk")),
        new(T("World"), "/time midnight --world {world}", T("Make it midnight")),
        new(T("World"), "/time pause --world {world}", T("Stop or start the passing of time")),
        new(T("World"), "/weather get --world {world}", T("Show the weather")),
        new(T("World"), "/weather reset --world {world}", T("Back to the usual weather")),
        new(T("World"), "/world list", T("List the worlds")),
        new(T("Server"), "/world save --all --confirm", T("Save all worlds now")),
        new(T("Server"), "/backup", T("Make a backup")),
        new(T("Server"), "/maxplayers --amount ", T("Change how many players can join: number")),
        new(T("Server"), "/auth status", T("Show whether the server is authorized")),
        new(T("Server"), "/update check", T("Look for a new version")),
        new(T("Server"), "/version", T("Show the version")),
        new(T("Server"), "/help", T("List every command")),
        new(T("Server"), "/stop", T("Save and stop the server")),
    ];
}
