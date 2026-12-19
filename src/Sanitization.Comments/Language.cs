namespace Sanitization.Comments;

public readonly record struct Span(int Start, int End);

public sealed class LexException(string message) : Exception(message);

public enum Tidy { Full, BlankOnly, None }

public abstract class Language
{
    public virtual bool JoinWithSpace => true;

    public abstract List<Span> Find(string text);

    public virtual bool IsFunctional(string text, Span comment) => false;

    public virtual void Verify(string before, string after) { }

    public virtual Tidy Tidy => Tidy.Full;

    public virtual List<Span> Literals(string text) => [];

    public virtual int MaxBlank(string next) => 1;

    public static bool Spans(string t, Span s) => t.AsSpan(s.Start, s.End - s.Start).IndexOfAny('\n', '\r') >= 0;

    public static int LineEnd(string t, int i)
    {
        while (i < t.Length && t[i] != '\n' && t[i] != '\r') i++;
        return i;
    }

    public static int LineStart(string t, int i)
    {
        while (i > 0 && t[i - 1] != '\n' && t[i - 1] != '\r') i--;
        return i;
    }

    public static bool At(string t, int i, string s) => string.CompareOrdinal(t, i, s, 0, s.Length) == 0;

    public static bool OwnLine(string t, int i) => string.IsNullOrWhiteSpace(t[LineStart(t, i)..i]);

    public static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';

    public static IEnumerable<(int Start, int End)> Lines(string t)
    {
        for (var pos = 0; pos < t.Length;)
        {
            var end = LineEnd(t, pos);
            yield return (pos, end);
            if (end < t.Length) end += t[end] == '\r' && end + 1 < t.Length && t[end + 1] == '\n' ? 2 : 1;
            pos = end;
        }
    }

    public static LexException Unterminated(string t, int i, string what) =>
        new($"line {t.AsSpan(0, Math.Min(i, t.Length)).Count('\n') + 1}: {what} never ends (or this syntax is not understood)");
}
