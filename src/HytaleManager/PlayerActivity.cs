using System.Globalization;
using System.Text.RegularExpressions;

namespace HytaleManager;

/// <summary>A player who comes or goes.</summary>
public sealed record PlayerLine(bool Joins, string Name, string Id, DateTime Time);

/// <summary>Who is on a server, and for how long nobody has been, from what the server prints.</summary>
/// <param name="started">Nothing is known from before this.</param>
public sealed partial class PlayerActivity(DateTime started)
{
    private readonly Dictionary<string, string> _online = []; // names by id
    private DateTime _lastSeen = started;

    /// <summary>Follows a line of the console. Chat has another part's name in front, so a player can't fake these.</summary>
    public void OnLine(string line, DateTime now)
    {
        if (Parse(line) is not { } player) return;
        lock (_online)
        {
            if (player.Joins) _online[player.Id] = player.Name; else _online.Remove(player.Id);
            _lastSeen = now;
        }
    }

    /// <summary>The player who comes or goes in this line, or null. The time is UTC.</summary>
    public static PlayerLine? Parse(string line) => Player().Match(line) is { Success: true } m
        && DateTime.TryParseExact(m.Groups[1].Value, "yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time)
        ? new PlayerLine(m.Groups[2].Value == "Adding", m.Groups[3].Value, m.Groups[4].Value, time) : null;

    public IReadOnlyList<string> Names { get { lock (_online) return [.. _online.Values.Order(StringComparer.CurrentCultureIgnoreCase)]; } }

    /// <summary>The server has stopped, or starts: nobody is on it.</summary>
    public void Nobody(DateTime now)
    {
        lock (_online)
        {
            if (_online.Count == 0) return;
            _online.Clear();
            _lastSeen = now;
        }
    }

    /// <summary>The server was asked, and there are players on it.</summary>
    public void Seen(DateTime now) { lock (_online) _lastSeen = now; }

    public int Online { get { lock (_online) return _online.Count; } }

    /// <summary>How long nobody has been on the server.</summary>
    public TimeSpan QuietFor(DateTime now) { lock (_online) return _online.Count > 0 || now < _lastSeen ? TimeSpan.Zero : now - _lastSeen; }

    /// <summary>How long nobody has been on any server.</summary>
    public static TimeSpan QuietEverywhere(DateTime started, IEnumerable<PlayerActivity> servers, DateTime now) =>
        servers.Select(s => s.QuietFor(now)).Append(now > started ? now - started : TimeSpan.Zero).Min();

    /// <summary>The players in one line of the answer to /who, which has a line for each world: "default (2): : Alex, Kim". Null if it is something else.</summary>
    public static int? WhoCount(string line) => Who().Match(line) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var count) ? count : null;

    [GeneratedRegex(@"^\[(\d{4}/\d\d/\d\d \d\d:\d\d:\d\d)[^\]]*\]\s+\[Universe\|P\]\s+(Adding|Removing) player '(.*?)'? \(([0-9a-fA-F-]{36})\)\s*$")]
    private static partial Regex Player();

    [GeneratedRegex(@"^[^\[].* \((\d+)\): :")]
    private static partial Regex Who();
}
