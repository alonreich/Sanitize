using System.Text;

namespace Sanitization.Comments;

public sealed record Cleaned(string Text, List<Span> Removed, int Kept, int LinesGone);

public static class Cleaner
{
    public static Cleaned Clean(string text, Language language, IReadOnlyCollection<string>? tags = null)
    {
        var all = language.Find(text);
        var removed = new List<Span>();
        var kept = new List<string>();
        foreach (var c in all.OrderBy(c => c.Start))
        {
            var body = text[c.Start..c.End];
            if (Registry.IsDirective(body) || language.IsFunctional(text, c) || tags is not null && tags.Any(body.Contains)) kept.Add(body.TrimEnd());
            else removed.Add(c);
        }
        if (removed.Count == 0) return new Cleaned(text, removed, kept.Count, 0);
        var (result, gone) = Rewrite(text, removed, language.JoinWithSpace);
        var left = language.Find(result).OrderBy(c => c.Start).Select(c => result[c.Start..c.End].TrimEnd()).ToList();
        if (!left.SequenceEqual(kept) || !Squeeze(text, removed).SequenceEqual(Squeeze(result, [])))
            throw new LexException("the code did not read the same after removal");
        language.Verify(text, result);
        return new Cleaned(result, removed, kept.Count, gone);
    }

    private static IEnumerable<char> Squeeze(string text, List<Span> removed)
    {
        var next = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (next < removed.Count && i == removed[next].Start) { i = removed[next++].End - 1; continue; }
            if (!char.IsWhiteSpace(text[i])) yield return text[i];
        }
    }

    private static (string Text, int LinesGone) Rewrite(string text, List<Span> removed, bool joinWithSpace)
    {
        var output = new StringBuilder(text.Length);
        var next = 0;
        var gone = 0;
        var previousBlank = true;
        var afterRemoval = false;
        for (var pos = 0; pos < text.Length;)
        {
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
                if (joinWithSpace && i < end && line.Length > 0 && !char.IsWhiteSpace(line[^1]) && !char.IsWhiteSpace(text[i])) line.Append(' ');
            }
            touched |= next < removed.Count && removed[next].Start < pos;
            if (i < end) line.Append(text, i, end - i);
            var content = line.ToString();
            var blank = string.IsNullOrWhiteSpace(content);
            if (touched && blank) { gone++; afterRemoval = true; }
            else if (blank && afterRemoval && previousBlank) gone++;
            else
            {
                output.Append(touched ? content.TrimEnd() : content).Append(text, end, stop - end);
                previousBlank = blank;
                if (!blank) afterRemoval = false;
            }
            pos = stop;
        }
        return (output.ToString(), gone);
    }
}
