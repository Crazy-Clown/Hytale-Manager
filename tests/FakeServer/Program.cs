using System.Text;

// Takes the place of java.exe and of Hytale's downloader. The wording is that of server 0.8.3 and downloader 2026.05.13.
Console.OutputEncoding = Console.InputEncoding = new UTF8Encoding(false);
const string Page = "https://oauth.accounts.hytale.com/oauth2/device/verify";

if (args.Contains("-credentials-path")) return Download();

// Started in the Server folder, like the real one.
using var jar = new FileStream("HytaleServer.jar", FileMode.Open, FileAccess.Read, FileShare.Read);
Console.WriteLine("ARGS " + string.Join("|", args));
Console.WriteLine("JAR " + new StreamReader(jar).ReadToEnd());
if (File.Exists("crash-at-start")) return 1;
Log("ServerAuthManager", "No server tokens configured. Use /auth login to authenticate, or provide tokens via CLI/environment."); // at every start
var session = Environment.GetEnvironmentVariable("HYTALE_SERVER_SESSION_TOKEN");
if (session != null) Console.WriteLine($"SESSION {session} {Environment.GetEnvironmentVariable("HYTALE_SERVER_IDENTITY_TOKEN")}");
var signedIn = File.Exists("auth.enc") || session != null;
if (File.Exists("auth.enc")) Log("ServerAuthManager", "Session restored from stored credentials");
Log("HytaleServer", "         Hytale Server Booted! [Multiplayer, Fresh Universe] took 673ms 169us 900ns");
if (!signedIn) Log("HytaleServer", "No server tokens configured. Use /auth login to authenticate.");

while (Console.ReadLine() is { } line)
{
    Console.WriteLine("GOT " + line);
    if (line.StartsWith("exit ")) return int.Parse(line[5..]);
    switch (line)
    {
        case "/stop":
            if (File.Exists("rewrites-config")) File.WriteAllText("config.json", File.ReadAllText("rewrites-config")); // the real one saves what it knows
            return 0;
        case "/who" when File.Exists("players"): Console.WriteLine(File.ReadAllText("players")); break;
        case "/who": Console.WriteLine("default (0): : (empty)"); break;
        case "/backup" when File.Exists("backup-fails"): Console.WriteLine("[2026/12/25 20:19:40 SEVERE] [BackupTask] Failed"); break;
        case "/backup" when File.Exists("backup-hangs"): break;
        case "/backup":
            var universe = args.Contains("--universe") ? Value("--universe") : "universe";
            var zip = Path.Combine(Value("--backup-dir"), "2026-12-26_12-02-53.zip");
            Directory.CreateDirectory(Value("--backup-dir"));
            Console.WriteLine("Starting a backup...");
            System.IO.Compression.ZipFile.CreateFromDirectory(universe, zip);
            Log("BackupTask", "Successfully created backup " + zip);
            Console.WriteLine("Backup completed!");
            break;
        case "lose": Log("ServerAuthManager", "All refresh attempts failed. Server may lose authentication."); break;
        case "hang": Thread.Sleep(Timeout.Infinite); break;
        case "/update apply --confirm":
            Directory.CreateDirectory("../updater/staging/Server");
            File.WriteAllText("../updater/staging/Server/HytaleServer.jar", "new");
            File.WriteAllText("../updater/staging/Assets.zip", "new assets");
            return 8;
        case "/auth login device":
            Log("AbstractCommand", "DEVICE AUTHORIZATION");
            Log("AbstractCommand", $"Visit: {Page}");
            Log("AbstractCommand", "Enter code: DaupF9Nq");
            Log("AbstractCommand", $"Or visit: {Page}?user_code=DaupF9Nq");
            Log("AbstractCommand", "Waiting for authorization (expires in 600 seconds)...");
            Thread.Sleep(1500); // the user signs in
            Log("ServerAuthManager", "Authentication successful! Mode: OAUTH_DEVICE");
            break;
    }
}
return 0;

static void Log(string who, string text) => Console.WriteLine($"\u001b[m[2026/12/25 20:19:40   INFO] {"[" + who + "]",24} {text}\u001b[m");

string Value(string name) => args[Array.IndexOf(args, name) + 1];

int Download()
{
    var credentials = Value("-credentials-path");
    File.AppendAllText("calls.txt", string.Join(" ", args.TakeWhile(a => a != "-credentials-path").Where(a => a.StartsWith('-'))) + "\n");
    if (File.Exists(credentials) && File.ReadAllText(credentials) == "expired")
    {
        Console.Error.WriteLine("error: oauth2: \"invalid_grant\"");
        return 1;
    }
    if (!File.Exists(credentials))
    {
        Console.WriteLine($"Please visit the following URL to authenticate:\n{Page}?user_code=VJwVHAYY");
        Console.WriteLine($"Or visit the following URL and enter the code:\n{Page}\nAuthorization code: VJwVHAYY");
        if (File.Exists("nobody-signs-in")) Thread.Sleep(Timeout.Infinite);
        File.WriteAllText(credentials, "signed in");
    }
    if (args.Contains("-print-version") && File.Exists("no-answer")) Thread.Sleep(Timeout.Infinite);
    if (args.Contains("-print-version")) { Console.WriteLine(File.ReadAllText("version.txt")); return 0; }
    if (File.Exists("no-access")) { Console.Error.WriteLine("404 Not Found"); return 1; }
    if (File.Exists("firewall")) { Console.Error.WriteLine("2026/12/26 09:45:18 error downloading: HTTP status 403 Forbidden: header 'Content-Type' value denied"); return 1; }
    if (File.Exists("stalls")) { Console.Write("\rdownloading 12.0% (1 MB / 2 MB)\r"); Thread.Sleep(Timeout.Infinite); }
    if (File.Exists("only-grows")) // says nothing, but the file does
        using (var file = new FileStream(Value("-download-path"), FileMode.Create, FileAccess.Write, FileShare.Read))
            for (var i = 0; i < 8; i++) { file.Write(new byte[1 << 20]); file.Flush(); Thread.Sleep(400); }
    if (File.Exists("only-grows")) File.Delete(Value("-download-path"));
    if (File.Exists("talks-a-lot")) for (var i = 0; i < 20_000; i++) Console.Write($"\r[====] {i / 200.0:0.0}% ({i} MB / 20000 MB)");
    Console.Write("\rdownloading 50.0% (1 MB / 2 MB)\rdownloading 100.0% (2 MB / 2 MB)\n");
    File.Copy("package.zip", Value("-download-path"));
    return 0;
}
