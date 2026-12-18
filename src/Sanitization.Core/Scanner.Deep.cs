using System.Text;

namespace Sanitization.Core;

/// <summary>S1 (build paths inside programs you build) and S2 (old git data that only reflogs / unreachable objects still hold).</summary>
public sealed partial class Scanner
{
    public const string ShippedPdbCategory = "Program you build names a folder on this PC";
    public const string ShippedInstallerCategory = "Installer you build contains your PC info";
    public const string OldObjectsCategory = "Old git data kept only on this PC";

    private const string ShippedPdbWhy = "The program's debug record (the .pdb path written by the linker) shows where it was built: your folder layout, " +
        "sometimes your user name. Everyone who downloads the program can read it.";
    private const string OldObjectsWhy = "Commits and files you rewrote or deleted are still inside .git, kept alive by git's reflog or left over as " +
        "unreachable objects. They never reach GitHub on a normal push, but anyone you share or zip the folder with gets them.";

    private const string ShippedInstallerWhy = "A program inside this installer, or the installer's own tables, records where it was built (your folder layout) " +
        "or your user name. Everyone who downloads the installer can unpack it and read it.";

    private static readonly HashSet<string> ProgramExtensions = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".dll", ".msi" };
    private static readonly HashSet<string> ProgramWalkSkip = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "packages", ".nuget", ".vs", ".idea", "bin", "obj", "TestResults", "__pycache__", ".venv", "venv",
    };
    private const long MaxProgramBytes = 300L * 1024 * 1024;

    /// <summary>"Your PC and user name" -> "PC and user name", so "contain your …" reads right.</summary>
    internal static string Lower(string category)
    {
        var c = category.ToLowerInvariant();
        return c.StartsWith("your ", StringComparison.Ordinal) ? c[5..] : c;
    }

    /// <summary>The .pdb paths in a PE file's CodeView (RSDS) debug records.</summary>
    internal static List<string> PdbPaths(ReadOnlySpan<byte> data)
    {
        var result = new List<string>();
        if (data.Length < 64 || data[0] != 0x4D || data[1] != 0x5A) return result;
        ReadOnlySpan<byte> magic = "RSDS"u8;
        var pos = 0;
        while (pos < data.Length && result.Count < 4)
        {
            var i = data[pos..].IndexOf(magic);
            if (i < 0) break;
            var start = pos + i + 24;
            pos = pos + i + 4;
            if (start >= data.Length) break;
            var span = data[start..Math.Min(data.Length, start + 1024)];
            var end = span.IndexOf((byte)0);
            if (end < 5) continue;
            string path;
            try { path = new UTF8Encoding(false, true).GetString(span[..end]); }
            catch { continue; }
            if (path.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) && !result.Contains(path)) result.Add(path);
        }
        return result;
    }

    private static IEnumerable<string> ProgramFiles(string root, string rel, int depth)
    {
        if (depth > 6) yield break;
        foreach (var f in ProjectDiscovery.SafeFiles(Path.Combine(root, rel)))
            if (ProgramExtensions.Contains(Path.GetExtension(f))) yield return rel.Length == 0 ? Path.GetFileName(f) : rel + "/" + Path.GetFileName(f);
        foreach (var sub in ProjectDiscovery.SafeDirs(Path.Combine(root, rel)))
        {
            var name = Path.GetFileName(sub);
            // Dot folders (.dev-run, .venv, ...) hold local tool / sandbox copies, not what you ship.
            if (name.StartsWith('.') || ProgramWalkSkip.Contains(name) || Git.IsRepo(sub)) continue;
            foreach (var f in ProgramFiles(root, rel.Length == 0 ? name : rel + "/" + name, depth + 1)) yield return f;
        }
    }

    /// <summary>S1: programs built here (e.g. .\compiled\App.exe, git-ignored, so skipped by the main pass) whose debug record names a folder of
    /// this PC: the project, the folder that holds it, or any path with your user / PC name.</summary>
    private async Task ScanShippedProgramsAsync(CancellationToken ct)
    {
        if (_p.TopLevelOnly) return;
        var tracked = _p.IsGit ? new HashSet<string>(Git.SplitZ(await Git.TryOutAsync(_p.Path, ct, "ls-files", "-z", "-c")), StringComparer.OrdinalIgnoreCase) : [];
        var here = new List<string> { Path.GetFullPath(_p.Path).TrimEnd('\\') };
        if (rules.Identity.ProjectParent.Length > 0) here.Add(rules.Identity.ProjectParent);
        var count = 0;
        foreach (var rel in ProgramFiles(_p.Path, "", 0))
        {
            ct.ThrowIfCancellationRequested();
            if (tracked.Contains(rel) || ++count > 300) continue;
            var full = Path.Combine(_p.Path, rel.Replace('/', '\\'));
            if (rel.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
            {
                await ScanInstallerAsync(rel, full, here, ct);
                continue;
            }
            byte[] data;
            try
            {
                if (new FileInfo(full).Length > MaxProgramBytes) continue;
                data = await File.ReadAllBytesAsync(full, ct);
            }
            catch { continue; }
            if (BuiltHerePdb(data, here) is not { } found) continue;
            var f = AddWholeFile(rel, _p.IsGit ? FileState.Ignored : FileState.NotGit, ShippedPdbCategory, found.Identity ? Severity.High : Severity.Medium,
                ShippedPdbWhy, inTree: true, inspectable: false);
            lock (f)
            {
                f.Snippet ??= "debug record: " + found.Pdb;
                if (_p.IsGit && Patterns.BuildOutputFolder().IsMatch(rel) && !f.Files.Contains(rel)) f.Files.Add(rel);
            }
        }
    }

    private (string Pdb, bool Identity)? BuiltHerePdb(byte[] data, List<string> here)
    {
        foreach (var pdb in PdbPaths(data))
        {
            var normal = pdb.Replace('/', '\\');
            var identity = rules.ScanText(normal, "").Any(h => h.Severity <= Severity.High && h.Rule.Category != RuleSet.LocalFolderCategory);
            if (identity || here.Any(h => normal.StartsWith(h + "\\", StringComparison.OrdinalIgnoreCase))) return (pdb, identity);
        }
        return null;
    }

    private async Task ScanInstallerAsync(string rel, string full, List<string> here, CancellationToken ct)
    {
        List<(string Name, byte[] Data)> parts;
        try
        {
            if (new FileInfo(full).Length > MaxProgramBytes) return;
            parts = await MsiPackage.PartsAsync(full, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { lock (_lock) _p.Notes.Add($"Can't unpack {rel}: {e.Message}"); return; }
        var kinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? where = null;
        var identity = false;
        foreach (var (name, data) in parts)
        {
            foreach (var r in rules.ScanBinary(data).Where(r => r.Category != RuleSet.LocalFolderCategory))
            {
                kinds.Add(Lower(r.Category));
                where ??= name;
            }
            if (BuiltHerePdb(data, here) is { } found)
            {
                identity |= found.Identity;
                where ??= name + " debug record: " + found.Pdb;
            }
        }
        if (where is null) return;
        var f = AddWholeFile(rel, _p.IsGit ? FileState.Ignored : FileState.NotGit, ShippedInstallerCategory, identity || kinds.Count > 0 ? Severity.High : Severity.Medium,
            ShippedInstallerWhy, inTree: true, inspectable: false);
        lock (f)
        {
            f.Snippet ??= (kinds.Count > 0 ? "has your " + string.Join(", ", kinds) + "; " : "") + "first seen in " + where;
            if (_p.IsGit && Patterns.BuildOutputFolder().IsMatch(rel) && !f.Files.Contains(rel)) f.Files.Add(rel);
        }
    }

    /// <summary>S2: objects that no branch, tag or remote ref reaches any more (reflog-held history from before a rewrite, dropped stashes,
    /// abandoned commits). Scanned with the same rules; one row per project, fixed by expiring the reflogs and pruning.</summary>
    private async Task ScanOldObjectsAsync(IProgress<(string, int, int)>? progress, CancellationToken ct)
    {
        var fsck = await Git.TryOutAsync(_p.Path, ct, "fsck", "--unreachable", "--no-reflogs", "--no-progress");
        var types = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in SplitLines(fsck))
        {
            var p = line.Split(' ');
            if (p.Length >= 3 && p[0] == "unreachable" && p[1] is "blob" or "commit" or "tag") types[p[2]] = p[1];
        }
        if (types.Count == 0) return;
        var check = await Git.RunWithInputAsync(_p.Path, Encoding.ASCII.GetBytes(string.Join('\n', types.Keys) + "\n"), ct,
            "cat-file", "--batch-check=%(objectname) %(objectsize)");
        var wanted = new List<string>();
        foreach (var line in check.StdOut.Split('\n'))
        {
            var p = line.Trim().Split(' ');
            if (p.Length == 2 && long.TryParse(p[1], out var size) && size <= MaxBytes) wanted.Add(p[0]);
        }
        // Values the current history / files already report are fixed there; this row is about what ONLY the old data still holds.
        var known = new HashSet<string>(_findings.Values.Select(f => f.Value), StringComparer.OrdinalIgnoreCase);
        var values = new Dictionary<string, Severity>(StringComparer.OrdinalIgnoreCase);
        var kinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var objectsWithData = 0;
        var done = 0;
        await foreach (var (sha, data) in Git.CatBlobsAsync(_p.Path, wanted, ct))
        {
            if (++done % 50 == 0 || done == wanted.Count) progress?.Report(("Old git data", done, wanted.Count));
            var hit = false;
            var (text, _) = TextCodec.Decode(data);
            if (text is not null)
            {
                foreach (var h in rules.ScanText(text, "").Where(h => h.Severity <= Severity.Medium && h.Rule.Category != RuleSet.LocalFolderCategory && !known.Contains(h.Value)))
                {
                    hit = true;
                    kinds.Add(Lower(h.Rule.Category));
                    values[h.Value] = values.TryGetValue(h.Value, out var s) && s < h.Severity ? s : h.Severity;
                }
            }
            else
            {
                foreach (var r in rules.ScanBinary(data).Where(r => r.Category != RuleSet.LocalFolderCategory))
                {
                    hit = true;
                    kinds.Add(Lower(r.Category));
                    values.TryAdd("(inside a binary file)", r.Severity);
                }
            }
            if (hit) objectsWithData++;
        }
        var commits = types.Values.Count(t => t == "commit");
        if (objectsWithData == 0)
        {
            lock (_lock) _p.Notes.Add($".git still holds {types.Count} old object(s) ({commits} commit(s)) that no branch or tag uses; none of them contains personal data.");
            return;
        }
        var f = AddWholeFile(".git", FileState.Ignored, OldObjectsCategory, values.Values.Min(), OldObjectsWhy, inTree: true, inspectable: false);
        var sample = values.OrderBy(kv => kv.Value).Select(kv => kv.Key).Take(5).ToList();
        lock (f)
            f.Snippet = $"{objectsWithData} of {types.Count} old object(s) ({commits} commit(s)) contain your {string.Join(", ", kinds.Take(4))}: " +
                        string.Join(", ", sample) + (values.Count > sample.Count ? ", …" : "");
    }
}
