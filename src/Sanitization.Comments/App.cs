using System.Diagnostics;
using System.Text;

namespace Sanitization.Comments;

public sealed record Options(bool Preview = false, bool All = false, bool OpenPage = false, string? PageFolder = null);

public sealed class App(string root, TextReader input, TextWriter output, bool compact, Options? options = null)
{
    private const int MaxBytes = 5 * 1024 * 1024;
    private const int CompactLines = 200;
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];
    private readonly Options _o = options ?? new Options();

    public sealed record Change(string Path, byte[] Original, bool HasBom, string Before, Cleaned Result);

    public string? PagePath { get; private set; }

    public int Run()
    {
        var changed = _o.All ? [] : Git("status", "--porcelain=v1", "-z", "--no-renames", "--untracked-files=all").Where(l => l.Length > 3).Select(l => l[3..]).ToList();
        var whole = changed.Count == 0;
        var files = (whole ? Git("ls-files", "-z") : changed).Distinct(StringComparer.Ordinal).Where(f => !Registry.IsSkipped(f)).Order(StringComparer.Ordinal).ToList();
        CSharpLanguage.KeepDocComments = files.Any(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) && PublishesDocs();
        var tags = Sentinels();
        var changes = new List<Change>();
        var keptAll = new List<(string Path, int Line, string Text)>();
        var skipped = new List<string>();
        var unknown = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var read = 0;
        var kept = 0;
        foreach (var file in files)
        {
            var info = new FileInfo(Path.Combine(root, file));
            if (!info.Exists || info.Length == 0 || info.LinkTarget is not null) continue;
            if (Registry.For(file) is not { } language)
            {
                var kind = Path.GetExtension(file) is { Length: > 0 } e ? e : Path.GetFileName(file);
                unknown[kind] = unknown.GetValueOrDefault(kind) + 1;
                continue;
            }
            if (info.Length > MaxBytes) { skipped.Add($"{file}: over 5 MB"); continue; }
            var bytes = File.ReadAllBytes(info.FullName);
            var bom = bytes.AsSpan().StartsWith(Bom);
            string text;
            try { text = new UTF8Encoding(false, true).GetString(bytes.AsSpan(bom ? 3 : 0)); }
            catch (DecoderFallbackException) { skipped.Add($"{file}: not UTF-8"); continue; }
            if (text.Contains('\0')) { skipped.Add($"{file}: not a text file"); continue; }
            read++;
            try
            {
                var result = Cleaner.Clean(text, language, tags.GetValueOrDefault(file));
                kept += result.Kept;
                keptAll.AddRange(result.KeptComments.Select(k => (file, k.Line, k.Text)));
                if (result.Text != text) changes.Add(new Change(file, bytes, bom, text, result));
            }
            catch (LexException e) { skipped.Add($"{file}: {e.Message}"); }
        }
        (Registry.For("x.ps1") as IDisposable)?.Dispose();

        var scope = whole ? "whole project" + (_o.All ? "" : " (no uncommitted changes)") : "uncommitted files only";
        output.WriteLine($"SCOPE    {scope}: {read} code file(s) read{(_o.Preview ? " | PREVIEW: nothing will be changed" : "")}");
        var comments = changes.Sum(c => c.Result.Comments);
        var spacing = changes.Sum(c => c.Result.Spacing);
        List(changes);
        if (kept > 0) output.WriteLine($"KEPT     {kept} comment(s) that tools or licences need (directives, copyright, build sentinels)");
        foreach (var s in skipped) output.WriteLine($"SKIPPED  {s} (left untouched)");
        if (unknown.Count > 0) output.WriteLine($"NO RULE  {string.Join(", ", unknown.Select(u => $"{u.Key} x{u.Value}"))} (not read)");
        output.WriteLine($"TOTAL    comments={comments} | spacing_fixes={spacing} | files={changes.Count}");
        if (_o.OpenPage || _o.PageFolder is not null) Page(changes, keptAll, skipped, scope);
        if (changes.Count == 0)
        {
            output.WriteLine("CLEAN    no comments to remove and no spacing to fix");
            return skipped.Count > 0 ? 1 : 0;
        }
        if (_o.Preview)
        {
            output.WriteLine("END      preview only: nothing was changed. To apply: run it again without \"preview\" and answer y.");
            return 0;
        }
        output.WriteLine();
        output.Write($"Remove these {comments} comment(s) and fix {spacing} spacing problem(s) in {changes.Count} file(s)? [y/n]: ");
        output.Flush();
        if (!Yes())
        {
            output.WriteLine("\nCANCELLED nothing was changed");
            return 2;
        }
        output.WriteLine();
        return Write(changes, skipped.Count);
    }

    private bool Yes()
    {
        while (input.ReadLine() is { } answer)
        {
            answer = answer.Trim().Trim('﻿').ToLowerInvariant();
            if (answer is "y" or "yes") return true;
            if (answer is "n" or "no") return false;
            output.Write("Please type y or n: ");
            output.Flush();
        }
        return false;
    }

    private static string Short(string s, int width)
    {
        var one = string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return one.Length > width ? one[..width] + "..." : one;
    }

    private static string Ranges(IEnumerable<int> lines)
    {
        var parts = new List<string>();
        int? from = null, to = null;
        foreach (var n in lines.Order())
        {
            if (from is null) { from = to = n; continue; }
            if (n == to + 1) { to = n; continue; }
            parts.Add(from == to ? $"{from}" : $"{from}-{to}");
            from = to = n;
        }
        if (from is not null) parts.Add(from == to ? $"{from}" : $"{from}-{to}");
        return string.Join(", ", parts);
    }

    private void List(List<Change> changes)
    {
        var printed = 0;
        var width = compact ? 100 : 160;
        foreach (var c in changes)
        {
            var r = c.Result;
            output.WriteLine();
            output.WriteLine($"{c.Path} | comments={r.Comments} | blank_lines={r.Count(EditKind.BlankLine)} | line_ends={r.Count(EditKind.Spaces)}{(r.Count(EditKind.FinalNewline) > 0 ? " | final_newline=added" : "")}");
            var line = 1;
            var at = 0;
            foreach (var s in r.Removed)
            {
                line += c.Before.AsSpan(at, s.Start - at).Count('\n');
                at = s.Start;
                if (compact && printed++ >= CompactLines) continue;
                var body = c.Before[s.Start..s.End];
                var last = line + body.AsSpan().Count('\n');
                output.WriteLine($"  {(last > line ? $"{line}-{last}" : line)}: {Short(body, width)}");
            }
            var blank = r.Edits.Where(e => e.Kind == EditKind.BlankLine).Select(e => e.Line).ToList();
            var spaces = r.Edits.Where(e => e.Kind == EditKind.Spaces).Select(e => e.Line).ToList();
            if (blank.Count > 0) output.WriteLine($"  BLANK    empty line(s) removed: {Ranges(blank)}");
            if (spaces.Count > 0) output.WriteLine($"  SPACES   spaces removed at the end of line(s): {Ranges(spaces)}");
            if (r.Count(EditKind.FinalNewline) > 0) output.WriteLine("  NEWLINE  a line break is added at the end of the file");
        }
        if (compact && printed > CompactLines) output.WriteLine($"\n... {printed - CompactLines} more comment(s) not printed (counts above are complete; run with --all in preview to see a page)");
        if (changes.Count > 0) output.WriteLine();
    }

    private int Write(List<Change> changes, int skipped)
    {
        var written = new List<Change>();
        var failed = 0;
        foreach (var c in changes)
        {
            var path = Path.Combine(root, c.Path);
            var temp = path + ".rmc-" + Environment.ProcessId + ".tmp";
            try
            {
                if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(c.Original)) throw new IOException("it changed while this tool was running");
                byte[] body = new UTF8Encoding(false).GetBytes(c.Result.Text);
                File.WriteAllBytes(temp, c.HasBom ? [.. Bom, .. body] : body);
                File.Move(temp, path, overwrite: true);
                written.Add(c);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed++;
                if (File.Exists(temp)) File.Delete(temp);
                output.WriteLine($"FAILED   {c.Path}: {e.Message} (left untouched)");
            }
        }
        output.WriteLine($"DONE     removed {written.Sum(c => c.Result.Comments)} comment(s), fixed {written.Sum(c => c.Result.Spacing)} spacing problem(s). Line numbers moved: re-read a file below before editing it again.");
        foreach (var c in written) output.WriteLine($"  {c.Path}  -{c.Result.LinesGone} line(s)");
        return failed + skipped > 0 ? 1 : 0;
    }

    private void Page(List<Change> changes, List<(string Path, int Line, string Text)> kept, List<string> skipped, string scope)
    {
        var folder = _o.PageFolder ?? Path.Combine(Path.GetTempPath(), "remove-comments-preview");
        Directory.CreateDirectory(folder);
        PagePath = Path.Combine(folder, Path.GetFileName(root.TrimEnd('/', '\\')) + ".html");
        File.WriteAllText(PagePath, PreviewPage.Render(Path.GetFileName(root.TrimEnd('/', '\\')), scope, changes, kept, skipped, _o.Preview), new UTF8Encoding(false));
        output.WriteLine($"PAGE     {PagePath}");
        if (!_o.OpenPage) return;
        try { Process.Start(new ProcessStartInfo(PagePath) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { output.WriteLine("NOTE     the page could not be opened; open the file above by hand"); }
    }

    private bool PublishesDocs() =>
        Git("grep", "-l", "-z", "-i", "-E", "<GenerateDocumentationFile>\\s*true", "--", "*.csproj", "*.props", "*.targets").Count > 0;

    private Dictionary<string, List<string>> Sentinels()
    {
        var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var file = Path.Combine(root, "build", "sentinels.txt");
        if (!File.Exists(file)) return map;
        foreach (var raw in File.ReadLines(file))
        {
            var line = raw.Trim();
            var eq = line.IndexOf('=');
            if (eq <= 0 || line[0] == '#') continue;
            var path = line[(eq + 1)..].Trim();
            if (path.Contains('#')) continue;
            if (!map.TryGetValue(path, out var list)) map[path] = list = [];
            list.Add(line[..eq].Trim());
        }
        return map;
    }

    private List<string> Git(params string[] args) => GitAt(root, args) ?? throw new InvalidOperationException("git " + args[0] + " failed");

    public static List<string>? GitAt(string folder, params string[] args)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("core.quotepath=false");
        foreach (var a in args) info.ArgumentList.Add(a);
        using var p = Process.Start(info) ?? throw new InvalidOperationException("git could not be started");
        var error = p.StandardError.ReadToEndAsync();
        var text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        error.Wait();
        if (p.ExitCode != 0 && !(args[0] == "grep" && p.ExitCode == 1)) return null;
        return [.. text.Split('\0', StringSplitOptions.RemoveEmptyEntries)];
    }
}
