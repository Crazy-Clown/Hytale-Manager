using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HytaleManager;

/// <summary>Changes to values of a config file. Only what was changed is written, into the file as it is by then.</summary>
public sealed class ConfigEdits
{
    private readonly List<(string[] Path, JsonNode? Value)> _edits = [];

    public int Count => _edits.Count;

    /// <summary>Changes a value; null takes it out of the file, so that the server's default counts.</summary>
    public void Set(string[] path, JsonNode? value)
    {
        Forget(path);
        _edits.Add((path, value?.DeepClone()));
    }

    /// <summary>Forgets a change, and those to what is inside that value.</summary>
    public void Forget(string[] path) => _edits.RemoveAll(e => e.Path.Length >= path.Length && e.Path.AsSpan(0, path.Length).SequenceEqual(path));

    public void Clear() => _edits.Clear();

    public void AddAll(ConfigEdits others) { foreach (var (path, value) in others._edits) Set(path, value); }

    public void ApplyTo(JsonObject root)
    {
        foreach (var (path, value) in _edits)
        {
            var at = root;
            foreach (var name in path[..^1])
            {
                if (at[name] is JsonObject inside) { at = inside; continue; }
                if (value == null) { at = null; break; } // nothing there to take out
                at[name] = inside = [];
                at = inside;
            }
            if (at == null) continue;
            if (value == null) at.Remove(path[^1]);
            else at[path[^1]] = value.DeepClone();
        }
    }
}

public static class ConfigFile
{
    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>What is in the file; nothing if there isn't one yet.</summary>
    /// <exception cref="JsonException">It isn't JSON.</exception>
    public static JsonObject Read(string file)
    {
        if (!File.Exists(file)) return [];
        return JsonNode.Parse(File.ReadAllText(file), documentOptions: new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
            ?? throw new JsonException(T("The file does not hold settings."));
    }

    public static void Write(string file, ConfigEdits edits)
    {
        var root = Read(file);
        edits.ApplyTo(root);
        Write(file, root);
    }

    public static void Write(string file, JsonObject root)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temporary = file + ".tmp";
        File.WriteAllText(temporary, root.ToJsonString(Json));
        File.Move(temporary, file, overwrite: true);
    }

    public static JsonNode? ValueAt(JsonObject root, string[] path)
    {
        JsonNode? at = root;
        foreach (var name in path) at = (at as JsonObject)?[name];
        return at;
    }
}
