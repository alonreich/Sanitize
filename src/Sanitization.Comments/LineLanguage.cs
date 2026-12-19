using System.Text.RegularExpressions;

namespace Sanitization.Comments;

public sealed record LineRules
{
    public string[] Marks { get; init; } = ["#"];
    public bool Indented { get; init; } = true;
    public bool ShellQuotes { get; init; }
    public bool Heredocs { get; init; }
    public bool NotAfterContinuation { get; init; }
    public (string Open, string Close)[] Regions { get; init; } = [];
    public (string Open, string Close)[] CommentBlocks { get; init; } = [];
    public string? StopAt { get; init; }
    public Func<string, int, bool>? Functional { get; init; }
    public Tidy Tidy { get; init; } = Tidy.Full;
}

public sealed partial class LineLanguage(LineRules r) : Language
{
    [GeneratedRegex(@"(?<!<)<<(?!<)([-~]?)\s*\\?([""'`]?)([A-Za-z_]\w*)\2")]
    private static partial Regex Heredoc();

    public override Tidy Tidy => r.Tidy;

    public override List<Span> Find(string text) => Scan(text).Found;

    public override List<Span> Literals(string text) => Scan(text).Literals;

    private (List<Span> Found, List<Span> Literals) Scan(string text)
    {
        var found = new List<Span>();
        var literals = new List<Span>();
        var waiting = new Queue<(string Word, bool Indented)>();
        string? region = null;
        var block = (Start: -1, Close: "");
        var quote = '\0';
        var quoteAt = 0;
        var continued = false;
        var number = 0;
        foreach (var (start, end) in Lines(text))
        {
            number++;
            var line = text[start..end];
            var body = line.TrimStart();
            var whole = new Span(start, Math.Min(end + 1, text.Length));
            if (quote != '\0') literals.Add(whole);
            if (waiting.Count > 0)
            {
                literals.Add(whole);
                var (word, indented) = waiting.Peek();
                if ((indented ? body : line).TrimEnd() == word) waiting.Dequeue();
                continue;
            }
            if (region is not null)
            {
                literals.Add(whole);
                if (body.StartsWith(region, StringComparison.Ordinal)) region = null;
                continue;
            }
            if (block.Start >= 0)
            {
                if (line.StartsWith(block.Close, StringComparison.Ordinal)) { found.Add(new Span(block.Start, end)); block.Start = -1; }
                continue;
            }
            if (r.StopAt is not null && line.TrimEnd() == r.StopAt) { literals.Add(new Span(start, text.Length)); break; }
            if (quote == '\0')
            {
                var after = continued;
                continued = line.EndsWith('\\');
                if (r.CommentBlocks.FirstOrDefault(b => line.StartsWith(b.Open, StringComparison.Ordinal)) is { Open: not null } cb) { block = (start, cb.Close); continue; }
                if (r.Regions.FirstOrDefault(b => body.StartsWith(b.Open, StringComparison.Ordinal)) is { Open: not null } rg) { region = rg.Close; literals.Add(whole); continue; }
                var first = start + line.Length - body.Length;
                var isComment = body.Length > 0 && (r.Indented || first == start) && r.Marks.Any(m => body.StartsWith(m, StringComparison.OrdinalIgnoreCase));
                if (isComment)
                {
                    var keep = number == 1 && body.StartsWith("#!", StringComparison.Ordinal) || body.StartsWith("#{", StringComparison.Ordinal)
                               || r.Functional is not null && r.Functional(body, number) || r.NotAfterContinuation && (after || continued);
                    if (!keep) found.Add(new Span(first, end));
                    continue;
                }
            }
            if (!r.ShellQuotes && !r.Heredocs) continue;
            var code = ScanLine(line, start, ref quote, ref quoteAt);
            if (quote != '\0') literals.Add(whole);
            if (r.Heredocs && quote == '\0')
                foreach (Match m in Heredoc().Matches(code)) waiting.Enqueue((m.Groups[3].Value, m.Groups[1].Length > 0));
        }
        if (waiting.Count > 0) throw new LexException($"here-document {waiting.Peek().Word} never ends (or this syntax is not understood)");
        if (block.Start >= 0) throw Unterminated(text, block.Start, "comment block");
        if (quote != '\0') throw Unterminated(text, quoteAt, "string");
        return (found, literals);
    }

    private string ScanLine(string line, int offset, ref char quote, ref int quoteAt)
    {
        if (!r.ShellQuotes) return line;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quote != '\0')
            {
                if (c == '\\' && quote != '\'') i++;
                else if (c == quote) quote = '\0';
            }
            else if (c == '\\') i++;
            else if (c is '"' or '\'') { quote = c; quoteAt = offset + i; }
            else if (c == '#' && i > 0 && char.IsWhiteSpace(line[i - 1])) return line[..i];
        }
        return line;
    }
}

public sealed partial class BatchLanguage : Language
{
    [GeneratedRegex(@"^\s*(?:@?rem(?:[\s.:,;=]|$)|::)", RegexOptions.IgnoreCase)]
    private static partial Regex CommentLine();

    [GeneratedRegex(@"\G[ \t]*(?:rem(?:[\s.:,;=]|$)|::)", RegexOptions.IgnoreCase)]
    private static partial Regex Inline();

    public override Tidy Tidy => Tidy.BlankOnly;

    public override List<Span> Find(string text)
    {
        var found = new List<Span>();
        var continued = false;
        foreach (var (start, end) in Lines(text))
        {
            var line = text[start..end];
            var from = continued ? -1 : CommentLine().IsMatch(line) ? line.Length - line.TrimStart().Length : InlineComment(line);
            continued = line.EndsWith('^');
            if (from < 0) continue;
            if (continued) throw Unterminated(text, start, "REM line ending in ^");
            found.Add(new Span(start + from, end));
        }
        return found;
    }

    public override bool IsFunctional(string text, Span c)
    {
        if (!OwnLine(text, c.Start)) return false;
        var previous = text[..c.Start].Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0 && !CommentLine().IsMatch(l));
        if (previous is null || !previous.EndsWith('(')) return false;
        return text[c.End..].Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !CommentLine().IsMatch(l))?.StartsWith(')') == true;
    }

    private static int InlineComment(string line)
    {
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"') { quoted = !quoted; continue; }
            if (quoted) continue;
            if (c == '^') { i++; continue; }
            if (c != '&' || i > 0 && line[i - 1] is '>' or '<') continue;
            var after = i + 1;
            if (after < line.Length && line[after] == '&') after++;
            if (Inline().IsMatch(line, after)) return i;
            i = after - 1;
        }
        return -1;
    }
}

public sealed class YamlLanguage : Language
{
    public override List<Span> Find(string text) => Scan(text).Found;

    public override List<Span> Literals(string text) => Scan(text).Literals;

    private static (List<Span> Found, List<Span> Literals) Scan(string text)
    {
        var found = new List<Span>();
        var literals = new List<Span>();
        var blockIndent = -1;
        var quote = '\0';
        var quoteAt = 0;
        foreach (var (start, end) in Lines(text))
        {
            var line = text[start..end];
            var indent = line.Length - line.TrimStart(' ').Length;
            var whole = new Span(start, Math.Min(end + 1, text.Length));
            if (quote != '\0') literals.Add(whole);
            if (blockIndent >= 0)
            {
                if (line.Trim().Length == 0 || indent > blockIndent) { literals.Add(whole); continue; }
                blockIndent = -1;
            }
            var comment = -1;
            var lastCode = -1;
            for (var i = 0; i < line.Length; i++)
            {
                var c = line[i];
                if (quote == '"') { if (c == '\\') i++; else if (c == '"') quote = '\0'; continue; }
                if (quote == '\'') { if (c == '\'') { if (i + 1 < line.Length && line[i + 1] == '\'') i++; else quote = '\0'; } continue; }
                if (c == '#' && (i == 0 || line[i - 1] is ' ' or '\t')) { comment = i; break; }
                if (c is '"' or '\'' && StartsValue(line, i)) { quote = c; quoteAt = start + i; }
                if (c is not (' ' or '\t')) lastCode = i;
            }
            if (comment >= 0) found.Add(new Span(start + comment, end));
            if (quote != '\0') literals.Add(whole);
            if (quote == '\0' && lastCode >= 0 && IsBlockHeader(line[..(lastCode + 1)])) blockIndent = KeyIndent(line);
        }
        if (quote != '\0') throw Unterminated(text, quoteAt, "quoted value");
        return (found, literals);
    }

    private static bool StartsValue(string line, int i)
    {
        var j = i - 1;
        while (j >= 0 && line[j] is ' ' or '\t') j--;
        if (j < 0) return true;
        if (line[j] is '[' or '{' or ',') return true;
        return j < i - 1 && (line[j] is ':' or '-' or '?' || line[(line.LastIndexOfAny([' ', '\t'], j) + 1)] is '!' or '&');
    }

    private static bool IsBlockHeader(string code)
    {
        var i = code.Length - 1;
        while (i > 0 && code.Length - i < 3 && code[i] is '+' or '-' or (>= '1' and <= '9')) i--;
        if (code[i] is not ('|' or '>')) return false;
        if (i == 0) return true;
        if (code[i - 1] != ' ') return false;
        var before = code[..i].TrimEnd();
        if (before.Length == 0 || before[^1] is ':' or '-' or '?') return true;
        var word = before[(before.LastIndexOf(' ') + 1)..];
        return word[0] is '!' or '&' || before == "---";
    }

    private static int KeyIndent(string line)
    {
        var i = 0;
        while (i < line.Length && line[i] == ' ') i++;
        while (i + 1 < line.Length && line[i] == '-' && line[i + 1] == ' ' && line.AsSpan(i + 2).TrimStart() is { Length: > 0 } rest && rest[0] is not ('|' or '>'))
        {
            i++;
            while (i < line.Length && line[i] == ' ') i++;
        }
        return i;
    }

    public override bool IsFunctional(string text, Span c)
    {
        var before = text[LineStart(text, c.Start)..c.Start];
        return before.Contains("uses:", StringComparison.Ordinal) && before.Contains('@');
    }
}

public sealed class InnoLanguage : Language
{
    private static readonly CodeLanguage Pascal = new(Registry.PascalSyntax);

    public override Tidy Tidy => Tidy.BlankOnly;

    public override List<Span> Find(string text)
    {
        var found = new List<Span>();
        var codeStart = -1;
        void FlushCode(int end)
        {
            if (codeStart < 0) return;
            found.AddRange(Pascal.Find(text[codeStart..end]).Select(s => new Span(s.Start + codeStart, s.End + codeStart)));
            codeStart = -1;
        }
        foreach (var (start, end) in Lines(text))
        {
            var line = text[start..end].Trim();
            if (line.Length > 2 && line[0] == '[' && line[^1] == ']' && line[1..^1].All(char.IsLetter))
            {
                FlushCode(start);
                if (line.Equals("[Code]", StringComparison.OrdinalIgnoreCase)) codeStart = end;
                continue;
            }
            if (codeStart < 0 && line.StartsWith(';')) found.Add(new Span(start, end));
        }
        FlushCode(text.Length);
        return found;
    }

    public override bool IsFunctional(string text, Span c) => At(text, c.Start, "{$") || At(text, c.Start, "{#");
}
