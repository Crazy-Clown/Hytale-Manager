# Hytale Manager

Runs dedicated Hytale servers on Windows, several at once.

- **Servers**: downloads, updates, starts and stops them, helps to authorize them, installs the updates they download (exit code 8), and starts them again after a crash. Delete removes one with its worlds, or only takes it off the list.
- **New Server**: asks step by step for the name, password, number of players, view distance, first world, memory, port and backups, then downloads and starts the server with those settings. New World asks the same things about a world: seed, land (Hytale's own, flat or empty), game mode, PvP and so on.
- **Java**: if Java 25 is missing, Install Java 25 downloads Eclipse Temurin from Adoptium, checks it against its published checksum and runs its installer.
- **Console**: with a filter, and a list of commands with your favourites.
- **Game Settings**: everything in the server's `config.json` and in that of each world, such as its name and seed. What you save while a server runs is written once it has stopped, because a running server overwrites its files.
- **Worlds**: several for one server, one loaded at a time. The first one gets the name of the server. Load World stops the server and starts it again with that world. Also makes, copies, exports, imports and deletes worlds. Each world has players of its own: Hytale keeps those in a "universe", so every world gets one, in `Server\universes`. Worlds that shared the server's first universe get theirs, with a copy of its players, when they are loaded. Bans, permissions, the whitelist and mods belong to the server, for all its worlds.
- **Backups**: of all servers or one, by hand or every so often while a server runs, with or without its worlds; settings and mods are always in them. A new server starts with No Backups. A running server copies the world it has loaded itself (`/backup`), so it needn't stop. Restore first backs up what there is. They are in `Data\backups`, or a folder of your choice. The sign-in of a server isn't in them, but its password is. Hytale Manager no longer has the server make periodic backups of its own; those made before stay in `Server\backups` and `Server\world-backups`, and Import on the Worlds page takes them in.
- **Logs**: who was on a server, in which world, from when to when and for how long, with export to a spreadsheet; it begins with what the server's own log files tell. Also a file for each day with a server's console, and one with what Hytale Manager itself did and what went wrong, for troubleshooting. All of it is in `Data\logs`.
- **Updates**: looks for new versions of the server and of Hytale Manager. It only tells you, or installs a server's update once nobody is playing or after warning the players. Hytale Manager can update itself when nobody plays; servers that ran are started again.
- **Hytale account**: sign in once, and all servers start authorized. A server that has a sign-in of its own keeps that. New Server offers to sign in first. To sign in on another PC or a phone, use Copy Link.
- **Network**: a UDP port for each server, with a rule in Windows Firewall that follows it. Windows asks for permission when a rule is made or changed. The port isn't in `config.json`: Hytale takes it as a start option.
- **Notification area**: closing or minimizing the window leaves the app and its servers running there. Exit warns if servers are running, and lets them save and stop first.

## You need

- The [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) to build it
- [Java 25](https://adoptium.net/temurin/releases/?version=25) to run the Hytale server; Hytale Manager can install it. Behind a filtering proxy, allow `api.adoptium.net`, `github.com` and `release-assets.githubusercontent.com` for that
- A Hytale account, to download and authorize the server

## Building

```powershell
dotnet test
dotnet run --project src/HytaleManager
```

To make the single `.exe`, in `publish` (it needs the .NET 10 Desktop Runtime, and keeps its settings, downloads and sign-in in `Data` next to it):

```powershell
dotnet publish src/HytaleManager -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=embedded -o publish
```

## Publishing a version

Hytale Manager looks for updates in the releases of this repository. Raise `Version` in `src/HytaleManager/HytaleManager.csproj`, commit and push, make the `.exe` as above, and publish it with the same number:

```powershell
gh release create v0.5.0 publish/Hytale-Manager.exe --title "Version 0.5.0" --notes "What is new"
```

Attach only the `.exe`, never the `publish` folder: `Data` in it has your sign-ins, and `Servers` your servers.

## What is where

| Subject | Files in `src/HytaleManager` |
| --- | --- |
| Running a server | `ServerRunner.cs`, `LaunchOptions.cs`, `CrashRestarts.cs`, `ExitCodes.cs` |
| Downloading and installing | `HytaleDownloader.cs`, `ServerPackage.cs`, `ServerVersion.cs` |
| The server's folder, updates and deletion | `ServerLayout.cs`, `StagedUpdate.cs`, `ServerDeletion.cs` |
| Finding and installing Java | `JavaFinder.cs`, `JavaInstaller.cs`, `Download.cs` |
| Setting up a server or world | `SetupPlan.cs`, `Look/Wizard.cs`, `MainForm.Setup.cs` |
| Authorizing the server | `DeviceLogin.cs`, `HytaleAccount.cs` |
| Updating Hytale Manager itself | `AppUpdate.cs`, `AppUpdateFiles.cs`, `GitHubKey.cs`, `UpdateWindow.cs`, `MainForm.AppUpdate.cs` |
| Logs | `ActivityLog.cs`, `ServerLogs.cs`, `PlayerHistory.cs`, `PlayerActivity.cs`, `AppLog.cs`, `MainForm.Logs.cs`, `Look/VisitList.cs` |
| The list of servers and what is remembered | `ServerList.cs`, `ServerInstance.cs`, `AppSettings.cs` |
| Config files | `ConfigFile.cs`, `ConfigSchema.cs`, `config-schema.json`, `GameSettingsPage.cs` |
| Worlds | `Worlds.cs`, `MainForm.Worlds.cs`, `Look/WorldCard.cs` |
| Backups | `Backups.cs`, `MainForm.Backups.cs` |
| Console | `ConsoleLog.cs`, `ServerCommands.cs`, `CommandHistory.cs` |
| Firewall and addresses | `Firewall.cs`, `NetworkInfo.cs` |
| Window | `MainForm.cs` and `MainForm.*.cs`, one for each page; `MainForm.Tray.cs` for the notification area and exit |
| Colours, controls and the blur behind pop-ups | `Look`, `MainForm.Blur.cs` |
| Texts | `Lang.cs` |

`tools/make-config-schema.js` makes `config-schema.json` from what the server writes with `--generate-config-schema`. Run that on a copy of a server, for it saves its config too. `tools/make-icon.cs` makes the icon.

The tests run `tests/FakeServer` in place of Java and Hytale's downloader, so they need neither Java nor Hytale.

Hytale Manager is not an official Hytale product, and is not approved by or associated with Hypixel Studios.
