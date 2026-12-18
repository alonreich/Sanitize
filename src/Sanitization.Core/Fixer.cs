using System.Security.Cryptography;
using System.Text;

namespace Sanitization.Core;

public sealed class UndoBatch
{
    internal readonly List<(string Path, byte[]? Original, byte[] WrittenHash)> Files = [];
    internal readonly List<(string Repo, string Rel)> Untracked = [];
    internal readonly List<(string Repo, string Remote, string Url)> Remotes = [];
    internal readonly List<(string Repo, string Key, string OldValue)> Configs = [];
    public string Summary { get; set; } = "";
    public bool IsEmpty => Files.Count == 0 && Untracked.Count == 0 && Remotes.Count == 0 && Configs.Count == 0;
    public int FileCount => Files.Count;
    public IEnumerable<string> Paths => Files.Select(f => f.Path).Concat(Untracked.Select(u => u.Repo)).Concat(Remotes.Select(r => r.Repo));
}

public sealed class FixOutcome
{
    public required ProjectInfo Project { get; init; }
    public int FilesChanged { get; set; }
    public int ItemsFixed { get; set; }
    public bool HistoryRewritten { get; set; }
    public bool OldObjectsPruned { get; set; }
    public string? HistoryBlocked { get; set; }
    public List<string> Errors { get; } = [];
}

public static class Fixer
{
    public static async Task<FixOutcome> ApplyAsync(ProjectInfo p, IReadOnlyList<Finding> selected, bool allowHistory, UndoBatch undo,
        IProgress<string>? progress, CancellationToken ct)
    {
        var outcome = new FixOutcome { Project = p };
        var fixable = selected.Where(f => f.CanFix).ToList();
        if (fixable.Count == 0) return outcome;

        var historyItems = fixable.Where(FixPlanner.RewritesHistory).ToList();
        var pruneItems = fixable.Where(f => f.Actions.HasFlag(FixActions.PruneOldObjects)).ToList();
        if (historyItems.Count > 0 && p.IsGit)
        {
            if (!allowHistory) outcome.HistoryBlocked = "You chose to fix files only.";
            else if ((await Git.TryOutAsync(p.Path, ct, "status", "--porcelain", "--untracked-files=no")).Trim().Length > 0)
                outcome.HistoryBlocked = "This repo has uncommitted changes. Commit or stash them, then fix again to clean the history.";
            else
            {
                var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
                var drop = new HashSet<string>(StringComparer.Ordinal);
                var emails = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var names = new Dictionary<string, string>(StringComparer.Ordinal);
                var stripPhotos = historyItems.Any(f => f.Actions.HasFlag(FixActions.StripPhotoGpsInHistory));
                foreach (var f in historyItems)
                {
                    if (f.Actions.HasFlag(FixActions.RewriteHistory) && f.Replacement is not null) replacements.TryAdd(f.Value, f.Replacement);
                    if (f.Actions.HasFlag(FixActions.DropFromHistory)) drop.Add(f.RelativePath);
                    if (f.Actions.HasFlag(FixActions.RewriteIdentity) && f.Replacement is not null)
                    {
                        if (f.Value.Contains('@')) emails[f.Value] = f.Replacement;
                        else names[f.Value] = f.Replacement;
                    }
                }
                var keep = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                foreach (var rel in drop)
                {
                    var full = Full(p, rel);
                    if (File.Exists(full)) keep[rel] = await File.ReadAllBytesAsync(full, ct);
                }
                try
                {
                    await HistoryRewriter.RewriteAsync(p.Path, new HistoryRewriter.Plan(replacements, drop, emails, stripPhotos, names), progress, ct);
                    outcome.HistoryRewritten = true;
                    foreach (var (rel, bytes) in keep)
                    {
                        var full = Full(p, rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                        if (!File.Exists(full)) await File.WriteAllBytesAsync(full, bytes, ct);
                    }
                    if (keep.Count > 0) await AddToGitignoreAsync(p, keep.Keys, null, ct);
                }
                catch (Exception e)
                {
                    outcome.Errors.Add("History rewrite failed: " + e.Message);
                    foreach (var (rel, bytes) in keep)
                        if (!File.Exists(Full(p, rel))) await File.WriteAllBytesAsync(Full(p, rel), bytes, ct);
                }
            }
        }

        if (pruneItems.Count > 0 && p.IsGit)
        {
            if (!allowHistory) outcome.HistoryBlocked ??= "You chose to fix files only.";
            else
            {
                progress?.Report("Making git forget old data…");
                var expire = await Git.RunAsync(p.Path, ct, "reflog", "expire", "--expire=now", "--expire-unreachable=now", "--all");
                var gc = expire.Ok ? await Git.RunAsync(p.Path, ct, "gc", "--prune=now", "--quiet") : expire;
                if (gc.Ok) outcome.OldObjectsPruned = true;
                else outcome.Errors.Add("Pruning old git data failed: " + gc.StdErr.Trim());
            }
        }

        progress?.Report("Fixing files…");
        foreach (var f in fixable.Where(f => f.Actions.HasFlag(FixActions.DeleteFiles)))
            foreach (var rel in f.Files)
            {
                var full = Path.GetFullPath(Full(p, rel));
                var inside = full.StartsWith(Path.GetFullPath(p.Path).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
                if (!inside || !Heuristics.IsDeletableGenerated(rel.Replace('\\', '/'))) { outcome.Errors.Add($"{rel}: not a generated log, script bundle or build output file, left alone."); continue; }
                if (p.IsGit && (await Git.TryOutAsync(p.Path, ct, "ls-files", "-c", "--", rel)).Trim().Length > 0) { outcome.Errors.Add($"{rel}: tracked by git, left alone."); continue; }
                try
                {
                    if (!File.Exists(full)) continue;
                    File.SetAttributes(full, FileAttributes.Normal);
                    File.Delete(full);
                    outcome.FilesChanged++;
                }
                catch (Exception e) { outcome.Errors.Add($"{rel}: {e.Message}"); }
            }
        foreach (var rel in fixable.Where(f => f.Actions.HasFlag(FixActions.MoveToVault)).Select(f => f.RelativePath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try { if (await MoveToVaultAsync(p, rel, undo, ct)) outcome.FilesChanged++; }
            catch (Exception e) { outcome.Errors.Add($"{rel}: {e.Message}"); }
        }
        foreach (var group in fixable.Where(f => f.Actions.HasFlag(FixActions.ReplaceInFile) && f.Replacement is not null).GroupBy(f => f.RelativePath))
        {
            var full = Full(p, group.Key);
            try
            {
                if (!File.Exists(full)) continue;
                var original = await File.ReadAllBytesAsync(full, ct);
                var map = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var f in group) map.TryAdd(f.Value, f.Replacement!);
                var updated = new Replacer(map).Data(original);
                if (ReferenceEquals(updated, original)) continue;
                await AtomicWriteAsync(full, updated, ct);
                undo.Files.Add((full, original, SHA256.HashData(updated)));
                outcome.FilesChanged++;
            }
            catch (Exception e) { outcome.Errors.Add($"{group.Key}: {e.Message}"); }
        }

        foreach (var f in fixable.Where(f => f.Actions.HasFlag(FixActions.StripPhotoGps)))
        {
            var full = Full(p, f.RelativePath);
            try
            {
                if (!File.Exists(full)) continue;
                var original = await File.ReadAllBytesAsync(full, ct);
                var stripped = PhotoLocation.StripExif(original);
                if (ReferenceEquals(stripped, original)) continue;
                await AtomicWriteAsync(full, stripped, ct);
                undo.Files.Add((full, original, SHA256.HashData(stripped)));
                outcome.FilesChanged++;
            }
            catch (Exception e) { outcome.Errors.Add($"{f.RelativePath}: {e.Message}"); }
        }

        if (p.IsGit)
        {
            var tracked = new HashSet<string>(Git.SplitZ(await Git.TryOutAsync(p.Path, ct, "ls-files", "-z", "-c")), StringComparer.Ordinal);
            var toIgnore = new List<string>();
            foreach (var f in fixable.Where(f => f.Kind == FindingKind.WholeFile && !f.PhotoGps && (f.Actions & (FixActions.Untrack | FixActions.AddToGitignore)) != 0))
            {
                if (tracked.Contains(f.RelativePath))
                {
                    var r = await Git.RunAsync(p.Path, ct, "rm", "--cached", "-q", "--", f.RelativePath);
                    if (r.Ok) undo.Untracked.Add((p.Path, f.RelativePath));
                    else outcome.Errors.Add($"{f.RelativePath}: {r.StdErr.Trim()}");
                }
                toIgnore.Add(f.RelativePath);
            }
            if (toIgnore.Count > 0) await AddToGitignoreAsync(p, toIgnore, undo, ct);

            foreach (var f in fixable.Where(f => f.Actions.HasFlag(FixActions.SetGitConfig) && f.ConfigKey is not null))
            {
                if (f.ConfigKey!.StartsWith("worktree:", StringComparison.Ordinal))
                {
                    var r = await Git.RunAsync(p.Path, ct, "worktree", "prune");
                    if (!r.Ok) outcome.Errors.Add("git worktree prune: " + r.StdErr.Trim());
                    continue;
                }
                var set = await Git.RunAsync(p.Path, ct, "config", "--local", f.ConfigKey, f.Replacement!);
                if (set.Ok) undo.Configs.Add((p.Path, f.ConfigKey, f.Value));
                else outcome.Errors.Add($"git config {f.ConfigKey}: {set.StdErr.Trim()}");
            }

            foreach (var f in fixable.Where(f => f.Kind == FindingKind.RemoteUrl && f.RemoteName is not null && f.Replacement is not null))
            {
                var r = await Git.RunAsync(p.Path, ct, "remote", "set-url", f.RemoteName!, f.Replacement!);
                if (r.Ok) undo.Remotes.Add((p.Path, f.RemoteName!, f.Value));
                else outcome.Errors.Add($"remote {f.RemoteName}: {r.StdErr.Trim()}");
            }
        }
        foreach (var f in fixable.Where(f => f.Actions.HasFlag(FixActions.DeleteFolders)))
            foreach (var rel in f.Folders)
            {
                var full = Path.GetFullPath(Full(p, rel));
                var name = Path.GetFileName(full.TrimEnd('\\'));
                var inside = full.StartsWith(Path.GetFullPath(p.Path).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
                var allowed = Scanner.BuildDirs.Contains(name) || rel.Replace('\\', '/').EndsWith(".git/lost-found", StringComparison.OrdinalIgnoreCase);
                if (!inside || !allowed) { outcome.Errors.Add($"{rel}: not a build / lost-found folder, left alone."); continue; }
                if (p.IsGit && Scanner.BuildDirs.Contains(name) && (await Git.TryOutAsync(p.Path, ct, "ls-files", "-c", "--", rel)).Trim().Length > 0)
                {
                    outcome.Errors.Add($"{rel}: has files tracked by git, left alone.");
                    continue;
                }
                try
                {
                    if (Directory.Exists(full))
                    {
                        foreach (var file in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
                        Directory.Delete(full, true);
                        outcome.FilesChanged++;
                    }
                }
                catch (Exception e) { outcome.Errors.Add($"{rel}: {e.Message}"); }
            }

        outcome.ItemsFixed = fixable.Count(f => f.Actions.HasFlag(FixActions.PruneOldObjects) ? outcome.OldObjectsPruned
            : !FixPlanner.TouchesHistory(f) || outcome.HistoryRewritten);
        return outcome;
    }

    private static string Full(ProjectInfo p, string rel) => Path.Combine(p.Path, rel.Replace('/', '\\'));

    /// <summary>Copies the file to ..\Projects_Sensitive_Data\&lt;project&gt;\&lt;same path&gt;, checks the copy byte for byte, then removes it
    /// from the project. Never overwrites a different copy already in the vault. Undo puts it back and removes the vault copy.</summary>
    internal static async Task<bool> MoveToVaultAsync(ProjectInfo p, string rel, UndoBatch undo, CancellationToken ct)
    {
        var vault = p.VaultPath ?? throw new InvalidOperationException("this project has no private vault folder");
        var src = Path.GetFullPath(Full(p, rel));
        var dst = Path.GetFullPath(Path.Combine(vault, rel.Replace('/', '\\')));
        if (!dst.StartsWith(vault.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("path leaves the vault folder");
        if (!File.Exists(src)) return false;
        var data = await File.ReadAllBytesAsync(src, ct);
        var hash = SHA256.HashData(data);
        var copied = false;
        if (File.Exists(dst))
        {
            if (!SHA256.HashData(await File.ReadAllBytesAsync(dst, ct)).AsSpan().SequenceEqual(hash))
                throw new InvalidOperationException($"a different copy is already in {dst}; compare them by hand, nothing was moved");
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            await AtomicWriteAsync(dst, data, ct);
            if (!SHA256.HashData(await File.ReadAllBytesAsync(dst, ct)).AsSpan().SequenceEqual(hash))
            {
                File.Delete(dst);
                throw new InvalidOperationException("the copy in the vault didn't match, nothing was moved");
            }
            copied = true;
        }
        File.SetAttributes(src, FileAttributes.Normal);
        File.Delete(src);
        if (copied) undo.Files.Add((dst, null, hash));
        undo.Files.Add((src, data, SHA256.HashData(Array.Empty<byte>())));
        return true;
    }

    internal static async Task AddToGitignoreAsync(ProjectInfo p, IEnumerable<string> rels, UndoBatch? undo, CancellationToken ct)
    {
        var gi = Path.Combine(p.Path, ".gitignore");
        var original = File.Exists(gi) ? await File.ReadAllBytesAsync(gi, ct) : null;
        var (text, kind) = original is null ? ("", TextEncodingKind.Utf8) : TextCodec.Decode(original);
        text ??= "";
        var existing = new HashSet<string>(text.Split('\n').Select(l => l.Trim()), StringComparer.Ordinal);
        var nl = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var add = rels.Select(r => "/" + System.Text.RegularExpressions.Regex.Replace(r, @"([\[\]*?!#])", @"\$1")).Where(e => !existing.Contains(e)).Distinct().ToList();
        if (add.Count == 0) return;
        var sb = new StringBuilder(text);
        if (text.Length > 0 && !text.EndsWith('\n')) sb.Append(nl);
        sb.Append("# Added by Sanitization: sensitive or machine-specific files (kept on disk, never committed)").Append(nl);
        foreach (var e in add) sb.Append(e).Append(nl);
        var updated = TextCodec.Encode(sb.ToString(), kind);
        await AtomicWriteAsync(gi, updated, ct);
        undo?.Files.Add((gi, original, SHA256.HashData(updated)));
    }

    internal static async Task AtomicWriteAsync(string path, byte[] data, CancellationToken ct)
    {
        var tmp = path + ".sanitization-tmp";
        await File.WriteAllBytesAsync(tmp, data, ct);
        File.Move(tmp, path, true);
    }

    public static async Task<List<string>> UndoAsync(UndoBatch batch, CancellationToken ct = default)
    {
        var problems = new List<string>();
        foreach (var (path, original, written) in Enumerable.Reverse(batch.Files))
        {
            try
            {
                if (File.Exists(path) && !SHA256.HashData(await File.ReadAllBytesAsync(path, ct)).AsSpan().SequenceEqual(written))
                {
                    problems.Add($"{path} was changed after the fix, so it was not restored.");
                    continue;
                }
                if (original is null) File.Delete(path);
                else await AtomicWriteAsync(path, original, ct);
            }
            catch (Exception e) { problems.Add($"{path}: {e.Message}"); }
        }
        foreach (var (repo, rel) in batch.Untracked)
        {
            var r = await Git.RunAsync(repo, ct, "add", "-f", "--", rel);
            if (!r.Ok) problems.Add($"{rel}: {r.StdErr.Trim()}");
        }
        foreach (var (repo, key, old) in batch.Configs)
        {
            var r = await Git.RunAsync(repo, ct, "config", "--local", key, old);
            if (!r.Ok) problems.Add($"git config {key}: {r.StdErr.Trim()}");
        }
        foreach (var (repo, remote, url) in batch.Remotes)
        {
            var r = await Git.RunAsync(repo, ct, "remote", "set-url", remote, url);
            if (!r.Ok) problems.Add($"remote {remote}: {r.StdErr.Trim()}");
        }
        return problems;
    }
}
