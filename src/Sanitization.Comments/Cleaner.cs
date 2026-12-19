using System.Text;
using System.Text.RegularExpressions;

namespace Sanitization.Comments;

public enum EditKind { Comment, CommentLine, BlankLine, Spaces, FinalNewline }

public sealed record Edit(int Line, EditKind Kind, string Before, string After);

public sealed record Cleaned(string Text, List<Span> Removed, int Kept, int LinesGone, List<Edit> Edits, List<(int Line, string Text)> KeptComments)
{
    public int Count(EditKind kind) => Edits.Count(e => e.Kind == kind);

    public int Comments => Removed.Count;

    public int Spacing => Edits.Count(e => e.Kind is EditKind.BlankLine or EditKind.Spaces or EditKind.FinalNewline);
}

public static partial class Cleaner
{
    [GeneratedRegex(@"^\s*(#|//|') SIG \1 Begin signature block", RegexOptions.Multiline)]
    private static partial Regex Signed();

    public static Cleaned Clean(string text, Language language, IReadOnlyCollection<string>? tags = null)
    {
        if (Signed().IsMatch(text)) throw new LexException("it is digitally signed; any change would break the signature");
        var all = language.Find(text);
        var removed = new List<Span>();
        var kept = new List<string>();
        var keptAt = new List<(int, string)>();
        foreach (var c in all.OrderBy(c => c.Start))
        {
            var body = text[c.Start..c.End];
            if (Registry.IsDirective(body) || language.IsFunctional(text, c) || tags is not null && tags.Any(body.Contains))
            {
                kept.Add(body.TrimEnd());
                keptAt.Add((LineOf(text, c.Start), body.TrimEnd()));
            }
            else removed.Add(c);
        }
        var literals = language.Tidy == Tidy.None ? [] : language.Literals(text).OrderBy(s => s.Start).ToList();
        var (result, gone, edits) = Rewrite(text, removed, literals, language);
        if (result == text) return new Cleaned(text, [], kept.Count, 0, [], keptAt);
        var left = language.Find(result).OrderBy(c => c.Start).Select(c => result[c.Start..c.End].TrimEnd()).ToList();
        if (!left.SequenceEqual(kept) || !Squeeze(text, removed).SequenceEqual(Squeeze(result, [])))
            throw new LexException("the code did not read the same after removal");
        if (literals.Count > 0 && !literals.Select(s => text[s.Start..s.End]).SequenceEqual(language.Literals(result).OrderBy(s => s.Start).Select(s => result[s.Start..s.End])))
            throw new LexException("a multi-line string would have changed");
        language.Verify(text, result);
        return new Cleaned(result, removed, kept.Count, gone, edits, keptAt);
    }

    public static int LineOf(string text, int index) => text.AsSpan(0, Math.Min(index, text.Length)).Count('\n') + 1;

    private static IEnumerable<char> Squeeze(string text, List<Span> removed)
    {
        var next = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (next < removed.Count && i == removed[next].Start) { i = removed[next++].End - 1; continue; }
            if (!char.IsWhiteSpace(text[i])) yield return text[i];
        }
    }

    private sealed class Row
    {
        public int Number;
        public string Original = "";
        public string Content = "";
        public string Eol = "";
        public bool Touched;
        public bool LockedEnd;
        public bool LockedLine;
        public bool Gone;
        public bool CommentOnly;
        public bool Blank => string.IsNullOrWhiteSpace(Content);
    }

    private static bool Covered(List<Span> literals, int from, int to)
    {
        foreach (var s in literals)
        {
            if (s.Start >= to) break;
            if (s.End > from) return true;
        }
        return false;
    }

    private static (string Text, int LinesGone, List<Edit> Edits) Rewrite(string text, List<Span> removed, List<Span> literals, Language language)
    {
        var tidy = language.Tidy;
        var rows = new List<Row>();
        var next = 0;
        var number = 0;
        for (var pos = 0; pos < text.Length;)
        {
            number++;
            var end = Language.LineEnd(text, pos);
            var stop = end < text.Length && text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? end + 2 : Math.Min(end + 1, text.Length);
            while (next < removed.Count && removed[next].End <= pos) next++;
            var line = new StringBuilder();
            var i = pos;
            var touched = false;
            for (var k = next; k < removed.Count && removed[k].Start < end; k++)
            {
                touched = true;
                if (removed[k].Start > i) line.Append(text, i, removed[k].Start - i);
                i = Math.Max(i, Math.Min(removed[k].End, end));
                if (language.JoinWithSpace && i < end && line.Length > 0 && !char.IsWhiteSpace(line[^1]) && !char.IsWhiteSpace(text[i])) line.Append(' ');
            }
            touched |= next < removed.Count && removed[next].Start < pos;
            if (i < end) line.Append(text, i, end - i);
            var content = line.ToString();
            var trailing = pos + text.AsSpan(pos, end - pos).TrimEnd(" \t").Length;
            rows.Add(new Row
            {
                Number = number, Original = text[pos..end], Content = touched ? content.TrimEnd() : content, Eol = text[end..stop], Touched = touched,
                LockedEnd = Covered(literals, trailing, stop), LockedLine = Covered(literals, pos, stop),
                CommentOnly = touched && string.IsNullOrWhiteSpace(content),
            });
            pos = stop;
        }

        foreach (var r in rows.Where(r => r.CommentOnly)) r.Gone = true;
        if (tidy == Tidy.Full)
            foreach (var r in rows.Where(r => !r.Gone && !r.LockedEnd))
            {
                var trimmed = r.Content.TrimEnd(' ', '\t');
                if (trimmed.Length < r.Content.Length && (trimmed.Length == 0 || trimmed[^1] != '\\')) r.Content = trimmed;
            }
        if (tidy != Tidy.None) TidyBlankLines(rows, language);
        else CollapseAroundRemovals(rows);

        var live = rows.Where(r => !r.Gone).ToList();
        var edits = new List<Edit>();
        if (tidy != Tidy.None && live.Count > 0 && live[^1].Eol.Length == 0 && !live[^1].LockedLine && live[^1].Content.Length > 0)
        {
            live[^1].Eol = rows.FirstOrDefault(r => r.Eol.Length > 0)?.Eol ?? "\n";
            edits.Add(new Edit(live[^1].Number, EditKind.FinalNewline, "", ""));
        }

        var output = new StringBuilder(text.Length);
        foreach (var r in live) output.Append(r.Content).Append(r.Eol);
        foreach (var r in rows)
        {
            if (r.Gone) edits.Add(new Edit(r.Number, r.Touched ? EditKind.CommentLine : EditKind.BlankLine, r.Original, ""));
            else if (r.Content != r.Original) edits.Add(new Edit(r.Number, r.Touched ? EditKind.Comment : EditKind.Spaces, r.Original, r.Content));
        }
        edits.Sort((a, b) => a.Line.CompareTo(b.Line));
        return (output.ToString(), rows.Count(r => r.Gone), edits);
    }

    private static void TidyBlankLines(List<Row> rows, Language language)
    {
        var live = rows.Where(r => !r.Gone).ToList();
        var first = live.FindIndex(r => !r.Blank || r.LockedLine);
        if (first < 0) first = live.Count;
        for (var i = 0; i < first; i++) live[i].Gone = true;
        var last = live.FindLastIndex(r => !r.Blank || r.LockedLine);
        for (var i = last + 1; i < live.Count && last >= 0; i++) live[i].Gone = true;
        for (var i = first; i <= last;)
        {
            if (!live[i].Blank || live[i].LockedLine) { i++; continue; }
            var j = i;
            while (j <= last && live[j].Blank && !live[j].LockedLine) j++;
            var max = j <= last ? language.MaxBlank(live[j].Content) : 0;
            if (i > 0 && live[i - 1].Content.TrimEnd() is [.., '\\' or '^']) max = Math.Max(max, j - i);
            for (var k = i; k < j; k++)
            {
                if (k - i >= max) live[k].Gone = true;
                else if (language.Tidy == Tidy.Full && live[k].Content.Length > 0) live[k].Content = "";
            }
            i = j;
        }
    }

    private static void CollapseAroundRemovals(List<Row> rows)
    {
        var previousBlank = true;
        var afterRemoval = false;
        foreach (var r in rows)
        {
            if (r.Gone) { afterRemoval = true; continue; }
            if (r.Blank && afterRemoval && previousBlank && !r.LockedLine) { r.Gone = true; continue; }
            previousBlank = r.Blank;
            if (!r.Blank) afterRemoval = false;
        }
    }
}
