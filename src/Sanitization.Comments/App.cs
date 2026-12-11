using System.Diagnostics;
using System.Text;

namespace Sanitization.Comments;

public sealed class App(string root, TextReader input, TextWriter output, bool compact)
{
    private const int MaxBytes = 5 * 1024 * 1024;
    private const int CompactLines = 200;
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    private sealed record Change(string Path, byte[] Original, bool HasBom, string Before, Cleaned Result);

    public int Run()
    {
        var changed = Git("status", "--porcelain=v1", "-z", "--no-renames", "--untracked-files=all").Where(l => l.Length > 3).Select(l => l[3..]).ToList();
        var whole = changed.Count == 0;
        var files = (whole ? Git("ls-files", "-z") : changed).Distinct(StringComparer.Ordinal).Where(f => !Registry.IsSkipped(f)).Order(StringComparer.Ordinal).ToList();
        CSharpLanguage.KeepDocComments = files.Any(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) && PublishesDocs();
        var tags = Sentinels();
        var changes = new List<Change>();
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
                if (result.Removed.Count > 0) changes.Add(new Change(file, bytes, bom, text, result));
            }
            catch (LexException e) { skipped.Add($"{file}: {e.Message}"); }
        }
        (Registry.For("x.ps1") as IDisposable)?.Dispose();

        output.WriteLine($"SCOPE    {(whole ? "whole project (no uncommitted changes)" : "uncommitted files only")}: {read} code file(s) read");
        var total = changes.Sum(c => c.Result.Removed.Count);
        List(changes);
        if (kept > 0) output.WriteLine($"KEPT     {kept} comment(s) that tools or licences need (directives, copyright, build sentinels)");
        foreach (var s in skipped) output.WriteLine($"SKIPPED  {s} (left untouched)");
        if (unknown.Count > 0) output.WriteLine($"NO RULE  {string.Join(", ", unknown.Select(u => $"{u.Key} x{u.Value}"))} (not read)");
        if (total == 0)
        {
            output.WriteLine("CLEAN    no comments to remove");
            return skipped.Count > 0 ? 1 : 0;
        }
        output.WriteLine();
        output.Write($"Remove these {total} comment(s) from {changes.Count} file(s)? [y/n]: ");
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

    private void List(List<Change> changes)
    {
        var printed = 0;
        foreach (var c in changes)
        {
            output.WriteLine();
            output.WriteLine($"{c.Path} ({c.Result.Removed.Count})");
            var line = 1;
            var at = 0;
            foreach (var s in c.Result.Removed)
            {
                line += c.Before.AsSpan(at, s.Start - at).Count('\n');
                at = s.Start;
                if (compact && printed++ >= CompactLines) continue;
                var body = c.Before[s.Start..s.End];
                var last = line + body.AsSpan().Count('\n');
                var first = string.Join(' ', body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                var width = compact ? 100 : 160;
                output.WriteLine($"  {(last > line ? $"{line}-{last}" : line)}: {(first.Length > width ? first[..width] + "..." : first)}");
            }
        }
        if (compact && printed > CompactLines) output.WriteLine($"\n... {printed - CompactLines} more comment(s) not printed (counts above are complete)");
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
        output.WriteLine($"DONE     removed {written.Sum(c => c.Result.Removed.Count)} comment(s). Line numbers moved: re-read a file below before editing it again.");
        foreach (var c in written) output.WriteLine($"  {c.Path}  -{c.Result.LinesGone} line(s)");
        return failed + skipped > 0 ? 1 : 0;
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
