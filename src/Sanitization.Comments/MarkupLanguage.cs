using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;

namespace Sanitization.Comments;

public sealed class XmlLanguage : Language
{
    public override bool JoinWithSpace => false;

    public override List<Span> Literals(string t) =>
        t.Contains("xml:space=\"preserve\"", StringComparison.Ordinal) ? [new Span(0, t.Length)] : MarkupText.Literals(t, null);

    public override List<Span> Find(string t)
    {
        var found = new List<Span>();
        for (var i = 0; i < t.Length;)
        {
            if (t[i] != '<') { i++; continue; }
            if (At(t, i, "<!--")) { var end = Close(t, i, 4, "-->", "comment"); found.Add(new Span(i, end)); i = end; }
            else if (At(t, i, "<![CDATA[")) i = Close(t, i, 9, "]]>", "CDATA");
            else if (At(t, i, "<?")) i = Close(t, i, 2, "?>", "processing instruction");
            else i = MarkupTag.End(t, i);
        }
        return found;
    }

    internal static int Close(string t, int i, int skip, string close, string what)
    {
        var end = t.IndexOf(close, i + skip, StringComparison.Ordinal);
        return end < 0 ? throw Unterminated(t, i, what) : end + close.Length;
    }

    public override void Verify(string before, string after)
    {
        if (!Nodes(before).SequenceEqual(Nodes(after))) throw new LexException("removing comments would change the XML content");
    }

    private static List<string> Nodes(string text)
    {
        var nodes = new List<string>();
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings
            {
                IgnoreComments = true, IgnoreWhitespace = true, DtdProcessing = DtdProcessing.Ignore, XmlResolver = null,
            });
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Text && nodes.Count > 0 && nodes[^1].StartsWith("Text|", StringComparison.Ordinal)) { nodes[^1] += reader.Value; continue; }
                nodes.Add($"{reader.NodeType}|{reader.Name}|{reader.Value}");
                if (!reader.HasAttributes) continue;
                while (reader.MoveToNextAttribute()) nodes.Add($"@{reader.Name}={reader.Value}");
                reader.MoveToElement();
            }
        }
        catch (XmlException e)
        {
            throw new LexException($"line {e.LineNumber}: XML does not parse");
        }
        return nodes;
    }
}

internal static class MarkupText
{
    public static List<Span> Literals(string t, Func<string, int, int, List<Span>, int>? raw)
    {
        var found = new List<Span>();
        void Add(int a, int b) { if (b > a && Language.Spans(t, new Span(a, b))) found.Add(new Span(a, b)); }
        var text = 0;
        for (var i = 0; i < t.Length;)
        {
            if (t[i] != '<') { i++; continue; }
            if (t[text..i].Trim().Length > 0) Add(text, i);
            int end;
            if (Language.At(t, i, "<!--")) end = Math.Max(t.IndexOf("-->", i + 4, StringComparison.Ordinal) + 3, i + 4);
            else if (Language.At(t, i, "<![CDATA[")) { end = Math.Max(t.IndexOf("]]>", i + 9, StringComparison.Ordinal) + 3, i + 9); Add(i, end); }
            else if (Language.At(t, i, "<?")) { end = Math.Max(t.IndexOf("?>", i + 2, StringComparison.Ordinal) + 2, i + 2); Add(i, end); }
            else if (i + 1 < t.Length && (char.IsAsciiLetter(t[i + 1]) || t[i + 1] is '/' or '!'))
            {
                end = MarkupTag.End(t, i);
                for (int q = i, quote = -1; q < end; q++)
                    if (quote < 0 && t[q] is '"' or '\'') quote = q;
                    else if (quote >= 0 && t[q] == t[quote]) { Add(quote, q + 1); quote = -1; }
                if (raw?.Invoke(t, i, end, found) is int close and >= 0) end = close;
            }
            else { i++; continue; }
            i = Math.Min(end, t.Length);
            text = i;
        }
        if (t[text..].Trim().Length > 0) Add(text, t.Length);
        return found;
    }
}

internal static class MarkupTag
{
    public static int End(string t, int i)
    {
        var quote = '\0';
        for (var j = i + 1; j < t.Length; j++)
        {
            var c = t[j];
            if (quote != '\0') { if (c == quote) quote = '\0'; }
            else if (c is '"' or '\'') quote = c;
            else if (c == '>') return j + 1;
        }
        throw Language.Unterminated(t, i, "tag");
    }
}

public sealed partial class HtmlLanguage(bool razor = false) : Language
{
    public override bool JoinWithSpace => false;

    [GeneratedRegex(@"\G<(script|style|pre|textarea|xmp|plaintext)\b", RegexOptions.IgnoreCase)]
    private static partial Regex RawTag();

    [GeneratedRegex(@"\b(?:type|lang)\s*=\s*[""']?([\w/+.-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex TypeAttribute();

    public override List<Span> Literals(string t) => MarkupText.Literals(t, (text, i, body, found) =>
    {
        var raw = RawTag().Match(text, i);
        if (!raw.Success || text[body - 2] == '/') return -1;
        var name = raw.Groups[1].Value.ToLowerInvariant();
        var close = text.IndexOf("</" + name, body, StringComparison.OrdinalIgnoreCase);
        if (close < 0) return -1;
        if (Inner(name, TypeAttribute().Match(text[i..body]).Groups[1].Value) is { } language)
            found.AddRange(language.Literals(text[body..close]).Select(s => new Span(s.Start + body, s.End + body)));
        else if (Spans(text, new Span(body, close))) found.Add(new Span(body, close));
        return close;
    });

    public override List<Span> Find(string t)
    {
        var found = new List<Span>();
        for (var i = 0; i < t.Length;)
        {
            if (razor && At(t, i, "@*")) { var end = XmlLanguage.Close(t, i, 2, "*@", "Razor comment"); found.Add(new Span(i, end)); i = end; continue; }
            if (t[i] != '<') { i++; continue; }
            if (At(t, i, "<!--")) { var end = XmlLanguage.Close(t, i, 4, "-->", "comment"); found.Add(new Span(i, end)); i = end; continue; }
            if (At(t, i, "<?")) { i = t.IndexOf("?>", i, StringComparison.Ordinal) is var e and >= 0 ? e + 2 : t.Length; continue; }
            if (i + 1 >= t.Length || !(char.IsAsciiLetter(t[i + 1]) || t[i + 1] is '/' or '!')) { i++; continue; }
            var raw = RawTag().Match(t, i);
            var body = MarkupTag.End(t, i);
            if (!raw.Success || t[body - 2] == '/') { i = body; continue; }
            var name = raw.Groups[1].Value.ToLowerInvariant();
            var close = t.IndexOf("</" + name, body, StringComparison.OrdinalIgnoreCase);
            if (close < 0) throw Unterminated(t, i, "<" + name + ">");
            if (Inner(name, TypeAttribute().Match(t[i..body]).Groups[1].Value) is { } language)
                found.AddRange(language.Find(t[body..close]).Where(s => !language.IsFunctional(t[body..close], s)).Select(s => new Span(s.Start + body, s.End + body)));
            i = close;
        }
        return found;
    }

    private static Language? Inner(string name, string type) => (name, type.ToLowerInvariant()) switch
    {
        ("script", "" or "module" or "text/javascript" or "application/javascript" or "js" or "ts") => Registry.JavaScript,
        ("style", "" or "text/css" or "css") => Registry.Css,
        ("style", "scss" or "less") => Registry.Scss,
        _ => null,
    };

    public override bool IsFunctional(string t, Span c) =>
        At(t, c.Start, "<!--[if") || At(t, c.Start, "<!--<!") || At(t, c.Start, "<!--#") || At(t, c.Start, "<!--$") || At(t, c.Start, "<!--/$")
        || t.IndexOf("<![endif", c.Start, c.End - c.Start, StringComparison.Ordinal) >= 0 || At(t, c.Start, "<!-- ko") || At(t, c.Start, "<!-- /ko");
}

public sealed class PhpLanguage : Language
{
    public override Tidy Tidy => Tidy.None;

    public override List<Span> Find(string t)
    {
        var found = new List<Span>();
        for (var i = 0; (i = t.IndexOf("<?", i, StringComparison.Ordinal)) >= 0;)
        {
            if (t.Contains("<<<", StringComparison.Ordinal)) throw new LexException("PHP here-documents are not supported");
            var start = i + (At(t, i, "<?php") ? 5 : At(t, i, "<?=") ? 3 : 2);
            var end = t.IndexOf("?>", start, StringComparison.Ordinal);
            if (end < 0) end = t.Length;
            found.AddRange(Registry.PhpCode.Find(t[start..end]).Select(s => new Span(s.Start + start, s.End + start)));
            i = end;
        }
        return found;
    }
}

public sealed class JsonLanguage : Language
{
    private static readonly CodeLanguage Code = new(new Syntax { Line = ["//"], Block = [("/*", "*/")], Escaped = "\"'" });

    public override List<Span> Find(string text) => Code.Find(text);

    public override void Verify(string before, string after)
    {
        var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        JsonDocument a;
        try { a = JsonDocument.Parse(before, options); }
        catch (JsonException) { return; }
        using (a)
        using (var b = JsonDocument.Parse(after, options))
            if (!JsonElement.DeepEquals(a.RootElement, b.RootElement)) throw new LexException("removing comments would change the JSON content");
    }
}
