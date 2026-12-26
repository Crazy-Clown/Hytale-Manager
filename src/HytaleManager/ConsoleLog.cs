using System.Text.RegularExpressions;

namespace HytaleManager;

/// <summary>What a console line is, from least to most serious; Manager is a line of Hytale Manager itself, Command one the user sent.</summary>
public enum LineLevel { Info, Command, Manager, Warning, Error }

public readonly record struct ConsoleLine(string Text, LineLevel Level);

/// <summary>What to show of a console: how serious, and a text that must be in the line.</summary>
public sealed record ConsoleFilter(LineLevel Least, string Search)
{
    public bool Shows(ConsoleLine line) =>
        line.Level >= Least && (Search.Length == 0 || line.Text.Contains(Search, StringComparison.CurrentCultureIgnoreCase));
}

/// <summary>The last lines of a server's console. Lines are added on other threads than they are read on.</summary>
public sealed partial class ConsoleLog(int most = 20_000)
{
    private readonly Queue<ConsoleLine> _lines = new();
    private long _dropped;
    private LineLevel _level; // of the server's last line that had one: a stack trace belongs to the line above it

    public void AddOutput(string text)
    {
        lock (_lines)
        {
            if (Header().Match(text) is { Success: true } m)
                _level = m.Groups[1].Value switch
                {
                    // What the server's native code reports about its memory comes in as SEVERE at every start, and is harmless.
                    "SEVERE" => text.Contains("[SERR] Reallocate: ", StringComparison.Ordinal) ? LineLevel.Info : LineLevel.Error,
                    "WARN" or "WARNING" => LineLevel.Warning,
                    _ => LineLevel.Info,
                };
            Add(text, _level);
        }
    }

    public void Add(string text, LineLevel level)
    {
        lock (_lines)
        {
            _lines.Enqueue(new ConsoleLine(text, level));
            while (_lines.Count > most) { _lines.Dequeue(); _dropped++; }
        }
    }

    /// <summary>The lines from number <paramref name="next"/> on, as far as they are still there. Afterwards it is the number of the line that comes next.</summary>
    public List<ConsoleLine> Read(ref long next)
    {
        lock (_lines)
        {
            var lines = _lines.Skip((int)Math.Max(0, next - _dropped)).ToList();
            next = _dropped + _lines.Count;
            return lines;
        }
    }

    [GeneratedRegex(@"^\[\d{4}/\d\d/\d\d \d\d:\d\d:\d\d\s+([A-Z]+)\]")]
    private static partial Regex Header();
}
