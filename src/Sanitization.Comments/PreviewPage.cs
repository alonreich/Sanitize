using System.Net;
using System.Text;

namespace Sanitization.Comments;

public static class PreviewPage
{
    private const string Style = """
        :root{color-scheme:dark}
        body{margin:0;background:#1e293b;color:#e2e8f0;font:15px/1.5 "Segoe UI",system-ui,sans-serif}
        main{max-width:1200px;margin:0 auto;padding:28px}
        h1{font-size:26px;margin:0 0 4px}
        .sub{color:#94a3b8;margin-bottom:18px}
        .banner{padding:14px 18px;border-radius:10px;font-weight:600;font-size:17px;margin-bottom:20px}
        .banner.preview{background:#1e3a5f;border:1px solid #60a5fa}
        .banner.ask{background:#422006;border:1px solid #fbbf24}
        .tiles{display:grid;grid-template-columns:repeat(4,1fr);gap:12px;margin-bottom:22px}
        .tile{background:#273548;border-radius:10px;padding:14px 16px;border-left:6px solid #64748b}
        .tile b{display:block;font-size:30px}
        .tile.red{border-color:#f87171}.tile.yellow{border-color:#fbbf24}.tile.green{border-color:#4ade80}
        .legend{background:#273548;border-radius:10px;padding:12px 16px;margin-bottom:22px;color:#cbd5e1}
        .legend span{display:inline-block;margin-right:18px}
        input{width:100%;box-sizing:border-box;padding:10px 12px;border-radius:8px;border:1px solid #3d4f69;background:#0f172a;color:#e2e8f0;font-size:15px;margin-bottom:16px}
        details.file{background:#273548;border-radius:10px;margin-bottom:12px;border:1px solid #334155}
        details.file>summary{cursor:pointer;padding:12px 16px;font-weight:600;font-size:16px;list-style:none}
        .badge{display:inline-block;font-size:12px;padding:2px 8px;border-radius:99px;margin-left:8px;font-weight:600}
        .b-red{background:#7f1d1d;color:#fecaca}.b-yellow{background:#713f12;color:#fde68a}.b-green{background:#14532d;color:#bbf7d0}
        .body{padding:0 16px 14px}
        table{border-collapse:collapse;width:100%;font:13px/1.45 Consolas,"Cascadia Mono",monospace}
        td{padding:1px 8px;vertical-align:top;white-space:pre-wrap;word-break:break-all}
        td.n{color:#64748b;text-align:right;width:56px;user-select:none}
        tr.ctx td{color:#94a3b8}
        tr.gone td.c{background:#450a0a;color:#fca5a5;text-decoration:line-through}
        tr.after td.c{background:#052e16;color:#86efac}
        tr.gap td{color:#475569}
        .sp{background:#b45309;color:#fff}
        h2{font-size:19px;margin:26px 0 10px}
        .note{color:#94a3b8;font-size:13px;margin:8px 0}
        ul{margin:6px 0 0 18px;padding:0}
        """;

    public static string Render(string project, string scope, List<App.Change> changes, List<(string Path, int Line, string Text)> kept, List<string> skipped, bool preview)
    {
        var h = new StringBuilder();
        var comments = changes.Sum(c => c.Result.Comments);
        var spacing = changes.Sum(c => c.Result.Spacing);
        h.Append("<!doctype html><html><head><meta charset=\"utf-8\"><title>Preview - ").Append(E(project)).Append("</title><style>").Append(Style).Append("</style></head><body><main>");
        h.Append("<h1>What the comment &amp; spacing cleaner would change</h1>");
        h.Append("<div class=\"sub\">Project <b>").Append(E(project)).Append("</b> &middot; ").Append(E(scope)).Append("</div>");
        h.Append(preview
            ? "<div class=\"banner preview\">PREVIEW ONLY &mdash; nothing has been changed. Check the red lines below. If one of them matters, do not apply.</div>"
            : "<div class=\"banner ask\">Nothing is changed yet. Check the red lines, then answer y (apply) or n (cancel) in the console window.</div>");
        h.Append("<div class=\"tiles\">");
        Tile(h, "red", comments, "comments would be removed");
        Tile(h, "yellow", spacing, "spacing fixes (blank lines, spaces at line ends)");
        Tile(h, "green", kept.Count, "comments kept on purpose (licences, tool directives)");
        Tile(h, "", skipped.Count, "files skipped (not safe to touch)");
        h.Append("</div>");
        h.Append("<div class=\"legend\"><span><span class=\"badge b-red\">red, crossed out</span> = this goes</span><span><span class=\"badge b-green\">green</span> = what the line becomes</span><span>grey = nearby code, unchanged</span><span><span class=\"sp\">&middot;</span> = a space that goes</span></div>");
        h.Append("<div class=\"note\">Strings, here-documents and other text the program uses are never changed: the tool checks that the code reads exactly the same afterwards, and skips the whole file if it cannot prove it.</div>");
        if (changes.Count > 0) h.Append("<input id=\"q\" placeholder=\"Type to filter files...\" oninput=\"for(const d of document.querySelectorAll('details.file'))d.style.display=d.dataset.p.toLowerCase().includes(this.value.toLowerCase())?'':'none'\">");
        foreach (var c in changes) File(h, c);
        if (changes.Count == 0) h.Append("<h2>Nothing to change</h2><div class=\"note\">No comments to remove and no spacing to fix.</div>");
        if (kept.Count > 0)
        {
            h.Append("<h2>Kept on purpose (").Append(kept.Count).Append(")</h2><details class=\"file\"><summary>Show the comments that stay and why they stay</summary><div class=\"body\"><table>");
            foreach (var k in kept) h.Append("<tr><td class=\"n\">").Append(k.Line).Append("</td><td>").Append(E(k.Path)).Append("</td><td>").Append(E(k.Text.Length > 200 ? k.Text[..200] + "..." : k.Text)).Append("</td></tr>");
            h.Append("</table></div></details>");
        }
        if (skipped.Count > 0)
        {
            h.Append("<h2>Skipped, left exactly as they are (").Append(skipped.Count).Append(")</h2><ul>");
            foreach (var s in skipped) h.Append("<li>").Append(E(s)).Append("</li>");
            h.Append("</ul>");
        }
        return h.Append("</main></body></html>").ToString();
    }

    private static void Tile(StringBuilder h, string color, int value, string label) =>
        h.Append("<div class=\"tile ").Append(color).Append("\"><b>").Append(value).Append("</b>").Append(E(label)).Append("</div>");

    private static void File(StringBuilder h, App.Change c)
    {
        var r = c.Result;
        var lines = c.Before.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        var comments = r.Edits.Where(e => e.Kind is EditKind.Comment or EditKind.CommentLine).ToList();
        var spacing = r.Edits.Where(e => e.Kind is EditKind.BlankLine or EditKind.Spaces).ToList();
        h.Append("<details class=\"file\" data-p=\"").Append(E(c.Path)).Append('"').Append(comments.Count > 0 ? " open" : "").Append("><summary>").Append(E(c.Path));
        if (r.Comments > 0) h.Append("<span class=\"badge b-red\">").Append(r.Comments).Append(" comment(s)</span>");
        if (r.Spacing > 0) h.Append("<span class=\"badge b-yellow\">").Append(r.Spacing).Append(" spacing fix(es)</span>");
        h.Append("</summary><div class=\"body\">");
        if (comments.Count > 0)
        {
            h.Append("<table>");
            var shownTo = 0;
            foreach (var group in Groups(comments))
            {
                var first = group[0].Line;
                var last = group[^1].Line;
                if (shownTo > 0 && first - 1 > shownTo + 1) h.Append("<tr class=\"gap\"><td class=\"n\">&hellip;</td><td></td></tr>");
                if (first - 1 >= 1 && first - 1 > shownTo) Row(h, "ctx", first - 1, lines[first - 2]);
                foreach (var e in group)
                {
                    Row(h, "gone", e.Line, e.Before);
                    if (e.Kind == EditKind.Comment && e.After.Trim().Length > 0) Row(h, "after", e.Line, e.After);
                }
                if (last < lines.Length && lines[last].Length > 0 || last < lines.Length - 1) Row(h, "ctx", last + 1, lines[last]);
                shownTo = last + 1;
            }
            h.Append("</table>");
        }
        if (spacing.Count > 0)
        {
            h.Append("<details><summary class=\"note\">Spacing only (").Append(spacing.Count).Append(" line(s)): show</summary><table>");
            foreach (var e in spacing)
            {
                if (e.Kind == EditKind.BlankLine) { h.Append("<tr class=\"gone\"><td class=\"n\">").Append(e.Line).Append("</td><td class=\"c\">(extra empty line)</td></tr>"); continue; }
                var body = e.Before.TrimEnd(' ', '\t');
                h.Append("<tr class=\"ctx\"><td class=\"n\">").Append(e.Line).Append("</td><td>").Append(E(body)).Append("<span class=\"sp\">").Append(new string('·', e.Before.Length - body.Length)).Append("</span></td></tr>");
            }
            h.Append("</table></details>");
        }
        if (r.Count(EditKind.FinalNewline) > 0) h.Append("<div class=\"note\">A line break is added at the very end of the file.</div>");
        h.Append("</div></details>");
    }

    private static IEnumerable<List<Edit>> Groups(List<Edit> edits)
    {
        var group = new List<Edit>();
        foreach (var e in edits)
        {
            if (group.Count > 0 && e.Line > group[^1].Line + 1) { yield return group; group = []; }
            group.Add(e);
        }
        if (group.Count > 0) yield return group;
    }

    private static void Row(StringBuilder h, string kind, int line, string text) =>
        h.Append("<tr class=\"").Append(kind).Append("\"><td class=\"n\">").Append(line).Append("</td><td class=\"c\">").Append(E(text)).Append("</td></tr>");

    private static string E(string s) => WebUtility.HtmlEncode(s);
}
