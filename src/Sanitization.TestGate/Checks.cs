using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sanitization.TestGate;

public sealed record Check(string Title, List<string> Run)
{
    public bool IsDotnetTest => Run.Count >= 2 && Run[0].Equals("dotnet", StringComparison.OrdinalIgnoreCase) && Run[1].Equals("test", StringComparison.OrdinalIgnoreCase)
        && !Run.Any(a => a is "--project" or "--solution" or "--test-modules");
}

public static class Checks
{
    public static string ConfigPath(string root) => Path.Combine(root, "build", "app.json");

    public static List<Check> Load(string root, string mode)
    {
        var path = ConfigPath(root);
        if (!File.Exists(path)) throw new InvalidOperationException("build\\app.json was not found, so there is no list of tests to run");
        using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var list = new List<Check>();
        if (!doc.RootElement.TryGetProperty("checks", out var checks) || checks.ValueKind != JsonValueKind.Array) return list;
        foreach (var c in checks.EnumerateArray())
        {
            var when = c.TryGetProperty("when", out var w) ? w.GetString() ?? "always" : "always";
            var applies = when switch { "dev" => mode == "dev", "release" => mode == "release", "devrun" or "ci" => false, _ => true };
            if (!applies || !c.TryGetProperty("run", out var run)) continue;
            var title = c.TryGetProperty("title", out var t) ? t.GetString() ?? "Check" : "Check";
            list.Add(new Check(title, run.EnumerateArray().Select(a => (a.GetString() ?? "").Replace("{repo}", root, StringComparison.Ordinal).Replace("{version}", "0.0.1", StringComparison.Ordinal)).ToList()));
        }
        return list;
    }
}

public sealed partial class OutputParser
{
    public int Passed { get; private set; }
    public int Failed { get; private set; }
    public int Skipped { get; private set; }
    public string Current { get; private set; } = "";
    public List<string> Failures { get; } = [];
    private int _detail = -1;

    [GeneratedRegex(@"^\s*(Passed|Failed|Skipped)\s+(\S.*?)\s+\[[^\]]*\]\s*$")]
    private static partial Regex Dotnet();

    [GeneratedRegex(@"^(\S.*?) \((\S+)\)(?: \.\.\.| -).*?(ok|FAIL|ERROR|skipped.*)$")]
    private static partial Regex Unittest();

    [GeneratedRegex(@"^(not ok|ok) \d+ (?:- )?(.*?)(\s+#\s*(SKIP|TODO).*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Tap();

    [GeneratedRegex(@"^(\S+::\S+)\s+(PASSED|FAILED|ERROR|SKIPPED|XFAIL|XPASS)")]
    private static partial Regex Pytest();

    [GeneratedRegex(@"^\s*[✔✓√]\s+(.*?)(\s+\(\d.*\))?$")]
    private static partial Regex NodeOk();

    [GeneratedRegex(@"^\s*[✖✗×]\s+(.*?)(\s+\(\d.*\))?$")]
    private static partial Regex NodeFail();

    public bool Feed(string line, out string? important)
    {
        important = null;
        var m = Dotnet().Match(line);
        if (m.Success)
        {
            _detail = -1;
            var name = m.Groups[2].Value;
            Current = Group(name);
            return Count(m.Groups[1].Value, name, ref important);
        }
        if ((m = Unittest().Match(line)).Success)
        {
            Current = m.Groups[2].Value;
            var r = m.Groups[3].Value;
            var full = m.Groups[2].Value.EndsWith("." + m.Groups[1].Value, StringComparison.Ordinal) ? m.Groups[2].Value : $"{m.Groups[2].Value}.{m.Groups[1].Value}";
            Current = OutputParser.Group(full);
            return Count(r == "ok" ? "Passed" : r.StartsWith("skipped", StringComparison.Ordinal) ? "Skipped" : "Failed", full, ref important);
        }
        if ((m = Pytest().Match(line)).Success)
        {
            Current = m.Groups[1].Value.Split("::")[0];
            var r = m.Groups[2].Value;
            return Count(r is "PASSED" or "XFAIL" ? "Passed" : r == "SKIPPED" ? "Skipped" : "Failed", m.Groups[1].Value, ref important);
        }
        if ((m = Tap().Match(line)).Success)
        {
            Current = m.Groups[2].Value;
            return Count(m.Groups[3].Success ? "Skipped" : m.Groups[1].Value.Equals("ok", StringComparison.OrdinalIgnoreCase) ? "Passed" : "Failed", m.Groups[2].Value, ref important);
        }
        if ((m = NodeOk().Match(line)).Success) { Current = m.Groups[1].Value; return Count("Passed", m.Groups[1].Value, ref important); }
        if ((m = NodeFail().Match(line)).Success) { Current = m.Groups[1].Value; return Count("Failed", m.Groups[1].Value, ref important); }
        if (_detail >= 0 && _detail < 12 && line.Trim().Length > 0)
        {
            _detail++;
            important = "      " + line.Trim();
        }
        return false;
    }

    private bool Count(string result, string name, ref string? important)
    {
        switch (result)
        {
            case "Passed": Passed++; break;
            case "Skipped": Skipped++; break;
            default:
                Failed++;
                if (Failures.Count < 50) Failures.Add(name);
                important = "  FAILED " + name;
                _detail = 0;
                break;
        }
        return true;
    }

    public static string Group(string testName)
    {
        var paren = testName.IndexOf('(');
        var plain = paren > 0 ? testName[..paren] : testName;
        var dot = plain.LastIndexOf('.');
        return dot > 0 ? plain[..dot] : plain;
    }

    public static int CountListed(IEnumerable<string> listOutput)
    {
        var count = 0;
        var started = false;
        foreach (var line in listOutput)
        {
            if (line.Contains("The following Tests are available", StringComparison.OrdinalIgnoreCase)) { started = true; continue; }
            if (started && line.StartsWith("    ", StringComparison.Ordinal) && line.Trim().Length > 0) count++;
        }
        return count;
    }
}
