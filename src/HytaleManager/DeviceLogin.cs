using System.Text.RegularExpressions;

namespace HytaleManager;

/// <summary>What to open in a browser to sign in, and the code shown there.</summary>
public sealed record LoginPrompt(string Url, string Code)
{
    /// <summary>The code in two halves, which are easier to compare: VJwV-HAYY.</summary>
    public string ReadableCode => Code.Length == 8 && !Code.Contains('-') ? $"{Code[..4]}-{Code[4..]}" : Code;
}

/// <summary>
/// Finds the sign-in page and its code in what the server or Hytale's downloader prints. The two word it differently,
/// and the server's manual gives another address than the server itself, so the page is opened as printed.
/// </summary>
public sealed partial class LoginPromptReader
{
    private const string DefaultPage = "https://oauth.accounts.hytale.com/oauth2/device/verify";

    private bool _done;
    private string? _page;
    private string? _code;

    /// <summary>The prompt, once, as soon as it is complete.</summary>
    public LoginPrompt? Read(string line)
    {
        if (_done) return null;
        if (Page().Match(line) is { Success: true } page)
        {
            if (page.Groups["code"] is { Success: true, Value: var code })
            {
                _done = true;
                return new LoginPrompt(page.Value, code);
            }
            _page = page.Value;
        }
        else if (_code != null) // a line after the code, and still no link with the code in it
        {
            _done = true;
            return new LoginPrompt($"{_page ?? DefaultPage}?user_code={_code}", _code);
        }
        else if (CodeLine().Match(line) is { Success: true } match) _code = match.Groups[1].Value;
        return null;
    }

    [GeneratedRegex(@"https://(?:oauth\.)?accounts\.hytale\.com/(?:oauth2/)?device(?:/verify)?(?![\w/.-])(?:\?user_code=(?<code>[A-Za-z0-9-]+))?")]
    private static partial Regex Page();

    [GeneratedRegex(@"(?:Enter|Authorization) code:\s*([A-Za-z0-9-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex CodeLine();
}

/// <summary>
/// Follows "/auth login device" in what the server prints. It only looks while a sign-in was asked for: chat is printed
/// too, and a player could otherwise post a link that makes the owner sign in somebody else's server.
/// </summary>
public sealed partial class DeviceLogin
{
    public const string Command = "/auth login device";

    /// <summary>Newer servers keep the sign-in by themselves; older ones forgot it when they stopped.</summary>
    public const string KeepCommand = "/auth persistence Encrypted";

    private LoginPromptReader? _reader; // only while a sign-in is going on
    private bool _prompted;
    private bool _needed;

    public event Action<LoginPrompt>? Prompted;
    public event Action? Succeeded;

    /// <summary>The server has no sign-in, so nobody can join. Raised once.</summary>
    public event Action? Needed;

    /// <summary>It turned out to have one after all: it came back from what the server keeps in auth.enc.</summary>
    public event Action? Restored;

    /// <summary>The running server couldn't renew its sign-in, and doesn't try again: from now on nobody can join.</summary>
    public event Action? Lost;

    public void CommandSent(string command)
    {
        if (!Spaces().Replace(command.Trim().TrimStart('/'), " ").Equals(Command[1..], StringComparison.OrdinalIgnoreCase)) return;
        (_reader, _prompted) = (new LoginPromptReader(), false);
    }

    public void Read(string line)
    {
        if (!_needed && NoSignIn().IsMatch(line))
        {
            _needed = true;
            Needed?.Invoke();
        }
        else if (_needed && _reader == null && SignedIn().IsMatch(line))
        {
            _needed = false;
            Restored?.Invoke();
        }
        if (GivenUp().IsMatch(line)) Lost?.Invoke();
        if (_reader == null) return;
        if (!_prompted)
        {
            if (_reader.Read(line) is not { } prompt) return;
            _prompted = true;
            Prompted?.Invoke(prompt);
        }
        else if (line.Contains("Authentication successful", StringComparison.OrdinalIgnoreCase))
        {
            (_reader, _needed) = (null, false);
            Succeeded?.Invoke();
        }
    }

    /// <summary>
    /// Only what [HytaleServer] says once it has booted counts. [ServerAuthManager] prints the same at every start, before it
    /// has even looked for the sign-in it keeps. Chat has the name of another part in front, so a player can't fake these.
    /// </summary>
    [GeneratedRegex(@"^\[[^\]]*\]\s+\[HytaleServer\]\s+No server tokens configured", RegexOptions.IgnoreCase)]
    private static partial Regex NoSignIn();

    [GeneratedRegex(@"^\[[^\]]*\]\s+\[ServerAuthManager\]\s+(?:Authentication successful|Session restored)", RegexOptions.IgnoreCase)]
    private static partial Regex SignedIn();

    [GeneratedRegex(@"^\[[^\]]*\]\s+\[ServerAuthManager\]\s+All refresh attempts failed", RegexOptions.IgnoreCase)]
    private static partial Regex GivenUp();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
