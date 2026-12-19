using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sanitization.Core;

public static class VaultTerms
{
    public const string TermsFile = "private-terms.txt";
    public const string SourcesFile = "private-sources.txt";

    public static List<PrivateTerm> Load(ProjectInfo project) => project.VaultPath is { } vault ? Load(vault) : [];

    public static List<PrivateTerm> Load(string vault)
    {
        var values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in Lines(Path.Combine(vault, TermsFile))) values.Add(line);
        foreach (var line in Lines(Path.Combine(vault, SourcesFile)))
        {
            var parts = line.Split(' ', 4, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length < 3) continue;
            var folder = Environment.ExpandEnvironmentVariables(parts[1]);
            if (!Directory.Exists(folder)) continue;
            try
            {
                if (parts[0] == "json" && parts.Length == 4)
                {
                    var fields = new HashSet<string>(parts[3].Split(','), StringComparer.OrdinalIgnoreCase);
                    foreach (var file in Directory.EnumerateFiles(folder, parts[2], SearchOption.AllDirectories))
                        try
                        {
                            using var doc = JsonDocument.Parse(File.ReadAllText(file));
                            Collect(doc.RootElement, fields, values);
                        }
                        catch (JsonException) { }
                }
                else if (parts[0] == "folders")
                {
                    var rx = new Regex(parts[2], RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                    foreach (var dir in Directory.EnumerateDirectories(folder))
                        if (rx.IsMatch(Path.GetFileName(dir))) values.Add(Path.GetFileName(dir));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return [.. values.Where(v => v.Length >= 3).Select(v => new PrivateTerm { Value = v, Replacement = "REDACTED" })];
    }

    private static IEnumerable<string> Lines(string path) =>
        File.Exists(path) ? File.ReadLines(path).Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] != '#') : [];

    private static void Collect(JsonElement e, HashSet<string> fields, HashSet<string> values)
    {
        if (e.ValueKind == JsonValueKind.Array) foreach (var x in e.EnumerateArray()) Collect(x, fields, values);
        if (e.ValueKind != JsonValueKind.Object) return;
        foreach (var p in e.EnumerateObject())
        {
            if (fields.Contains(p.Name) && p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 } s) values.Add(s.Trim());
            else Collect(p.Value, fields, values);
        }
    }
}
