using System.Text.RegularExpressions;

namespace Sanitization.Core;

/// <summary>Names (teams, people, customers) can't be told apart from ordinary words, but a long list of them in a git-ignored
/// data file is usually private. Counts the longest list of name-like strings: a JSON / JS array or a YAML "- item" block.</summary>
public static partial class NameList
{
    public const int Threshold = 15;
    public const string Why = "A git-ignored file holds a long list of names (people, teams or customers?). It can't tell whether they are private. "
        + "If they are, move the file to your private vault; if not, ignore this.";

    private static readonly HashSet<string> DataExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".json", ".jsonc", ".yaml", ".yml", ".txt", ".csv", ".ini", ".toml", ".xml", ".config", ".js", ".ts",
    };

    [GeneratedRegex(@"\[([^\[\]]*)\]", RegexOptions.Singleline)]
    private static partial Regex Array();

    [GeneratedRegex(@"""((?:[^""\\\r\n]|\\.){2,80})""|'((?:[^'\\\r\n]|\\.){2,80})'")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"^[ \t]*-[ \t]+[""']?([^""'\r\n#:]{2,80}?)[""']?[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex YamlItem();

    [GeneratedRegex(@"^[\p{L}][\p{L}\p{N} .&'()_-]*$")]
    private static partial Regex NameLike();

    public static int LongestList(string text, string ext)
    {
        if (!DataExtensions.Contains(ext)) return 0;
        var best = 0;
        foreach (Match a in Array().Matches(text))
        {
            var n = 0;
            foreach (Match q in Quoted().Matches(a.Groups[1].Value))
                if (IsName(q.Groups[1].Success ? q.Groups[1].Value : q.Groups[2].Value)) n++;
            best = Math.Max(best, n);
        }
        var run = 0;
        var last = -2;
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var m = YamlItem().Match(lines[i].TrimEnd('\r'));
            if (m.Success && IsName(m.Groups[1].Value.Trim())) { run = i == last + 1 ? run + 1 : 1; last = i; best = Math.Max(best, run); }
        }
        return best;
    }

    /// <summary>Looks like a name: starts with a letter, letters / digits / spaces only, and either has a space, a capital or a
    /// non-Latin letter (so lists of code words like "alarms", "storage" don't count).</summary>
    internal static bool IsName(string v)
    {
        v = v.Trim();
        if (v.Length < 2 || !NameLike().IsMatch(v)) return false;
        return v.Contains(' ') || char.IsUpper(v[0]) || v.Any(c => c > 0x24F && char.IsLetter(c));
    }
}
