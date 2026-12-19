using System.Text;
using System.Text.RegularExpressions;

namespace Sanitization.Core;

public enum CheckScope { Everything, Staged, Push, Since }

public sealed class CheckResult
{
    public required ProjectInfo Project { get; init; }
    public List<Finding> Findings { get; init; } = [];
    public int Files { get; init; }
    public int Commits { get; init; }
    public int AlreadyPublic { get; init; }
    public int Allowed { get; init; }
    public int Low { get; init; }
    public string Identity { get; init; } = "";
}

public sealed partial class Scanner
{
    private const string EmptyTree = "4b825dc642cb6eb9a060e54bf8d69288fbee4904";

    public static async Task<CheckResult> CheckAsync(ProjectInfo project, MachineIdentity id, IReadOnlyList<PrivateTerm> terms,
        IEnumerable<string> ignoredValues, ScanContext context, CancellationToken ct,
        CheckScope scope = CheckScope.Everything, IReadOnlyList<string>? revisions = null)
    {
        var scanner = await CreateAsync(project, id, terms, ignoredValues.ToList(), context, ct);
        return await scanner.CheckAsync(scope, revisions is { Count: > 0 } ? revisions : ["HEAD"], ct);
    }

    private async Task<CheckResult> CheckAsync(CheckScope scope, IReadOnlyList<string> revisions, CancellationToken ct)
    {
        var branch = (await Git.TryOutAsync(_p.Path, ct, "branch", "--show-current")).Trim();
        var origin = (await Git.TryOutAsync(_p.Path, ct, "remote", "get-url", "origin")).Trim();
        var published = EmptyTree;
        if (scope == CheckScope.Since)
        {
            var since = (await Git.TryOutAsync(_p.Path, ct, "rev-parse", "--verify", "-q", revisions[0] + "^{commit}")).Trim();
            published = since.Length > 0 ? since : EmptyTree;
            revisions = since.Length > 0 ? ["HEAD", "--not", since] : ["HEAD"];
        }
        else foreach (var candidate in (string[])["@{upstream}", "refs/remotes/origin/" + branch, "refs/remotes/origin/HEAD"])
        {
            var mergeBase = (await Git.TryOutAsync(_p.Path, ct, "merge-base", "HEAD", candidate)).Trim();
            if (mergeBase.Length == 0) continue;
            published = mergeBase;
            break;
        }

        var files = new List<(string Rel, FileState State)>();
        if (scope == CheckScope.Since)
        {
            foreach (var rel in Git.SplitZ(await Git.TryOutAsync(_p.Path, ct, "diff", "--name-only", "-z", "--no-renames", "--diff-filter=d", published, "HEAD")))
                files.Add((rel, FileState.Tracked));
            Parallel.ForEach(files, new ParallelOptions { CancellationToken = ct }, f => ScanWorkingFile(f.Rel, f.State));
        }
        if (scope == CheckScope.Everything)
        {
            foreach (var rel in Git.SplitZ(await Git.TryOutAsync(_p.Path, ct, "diff", "--name-only", "-z", "--no-renames", "--diff-filter=d", published)))
                files.Add((rel, FileState.Tracked));
            foreach (var rel in Git.SplitZ(await Git.TryOutAsync(_p.Path, ct, "ls-files", "-z", "-o", "--exclude-standard")))
                files.Add((rel, FileState.Untracked));
            Parallel.ForEach(files, new ParallelOptions { CancellationToken = ct }, f => ScanWorkingFile(f.Rel, f.State));
            await ScanImagesAsync(files, null, ct);
        }
        var staged = scope is CheckScope.Push or CheckScope.Since ? 0 : await ScanStagedAsync(scope == CheckScope.Staged, ct);
        await ScanRemotesAsync(ct);

        var commits = 0;
        var noCommitYet = (await Git.TryOutAsync(_p.Path, ct, "rev-parse", "--verify", "-q", "HEAD")).Trim().Length == 0;
        if (scope != CheckScope.Staged && !(noCommitYet && revisions is ["HEAD"]))
        {
            string[] range = scope == CheckScope.Since ? [.. revisions] : [.. revisions, "--not", "--remotes"];
            commits = SplitLines(await Git.OutAsync(_p.Path, ct, ["rev-list", .. range])).Count();
            if (commits > 0)
            {
                await ScanCommitsAsync(ct, range);
                await ScanObjectsAsync(ParseObjects(await Git.OutAsync(_p.Path, ct, ["rev-list", "--objects", .. range])), [], null, ct);
            }
        }
        var identity = NextIdentity().Match(await Git.TryOutAsync(_p.Path, ct, "var", "GIT_AUTHOR_IDENT"));
        if (identity.Success && scope is not (CheckScope.Push or CheckScope.Since)) AddIdentity(identity.Groups[1].Value, identity.Groups[2].Value, NextCommit, isLocal: true, isRemote: false);

        var owner = Patterns.GitHubRemote().Match(origin) is { Success: true } m ? m.Groups[1].Value : null;
        var allow = await AllowList.LoadAsync(_p.Path, ct);
        var publicText = new Dictionary<string, string>(StringComparer.Ordinal);
        var result = new List<Finding>();
        var (alreadyPublic, allowed, low) = (0, 0, 0);
        foreach (var f in FindingOrdering.Sort(_findings.Values))
        {
            if (f.Severity == Severity.Low) { low++; continue; }
            if (allow.Allows(f)) { allowed++; continue; }
            if (f.Kind == FindingKind.TextValue && f.RelativePath.Length > 0 && f.Severity != Severity.Critical)
            {
                if (!publicText.TryGetValue(f.RelativePath, out var old))
                    publicText[f.RelativePath] = old = published == EmptyTree ? "" : await Git.TryOutAsync(_p.Path, ct, "show", published + ":" + f.RelativePath);
                if (old.Contains(f.Value, StringComparison.Ordinal) || owner is not null && OnlyInOwnLinks(f, owner)) { alreadyPublic++; continue; }
            }
            FixPlanner.Plan(_p, f);
            result.Add(f);
        }
        return new CheckResult
        {
            Project = _p, Findings = result, Files = scope == CheckScope.Staged ? staged : files.Count, Commits = commits, AlreadyPublic = alreadyPublic, Allowed = allowed, Low = low,
            Identity = identity.Success ? $"{identity.Groups[1].Value} <{identity.Groups[2].Value}>" : "not set",
        };
    }

    public const string NextCommit = "next commit";

    [GeneratedRegex(@"^(.*?) <([^>]*)>")]
    private static partial Regex NextIdentity();

    private async Task<int> ScanStagedAsync(bool all, CancellationToken ct)
    {
        var unstaged = Git.SplitZ(await Git.TryOutAsync(_p.Path, ct, "diff", "--name-only", "-z", "--no-renames")).ToHashSet(StringComparer.Ordinal);
        if (!all && unstaged.Count == 0) return 0;
        var blobs = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var count = 0;
        foreach (var rel in Git.SplitZ(await Git.OutAsync(_p.Path, ct, "diff", "--cached", "--name-only", "-z", "--no-renames", "--diff-filter=d")))
        {
            if (!all && !unstaged.Contains(rel)) continue;
            var sha = (await Git.TryOutAsync(_p.Path, ct, "rev-parse", "--verify", "-q", ":" + rel)).Trim();
            if (sha.Length == 0) continue;
            count++;
            if (blobs.TryGetValue(sha, out var paths)) paths.Add(rel); else blobs[sha] = [rel];
        }
        await ScanObjectsAsync(blobs, [], null, ct);
        return count;
    }

    private bool OnlyInOwnLinks(Finding f, string owner)
    {
        if (!f.Value.Equals(owner, StringComparison.OrdinalIgnoreCase) || !f.InWorkingTree) return false;
        string? text;
        try { text = TextCodec.Decode(File.ReadAllBytes(Path.Combine(_p.Path, f.RelativePath))).Text; }
        catch (IOException) { return false; }
        if (text is null) return false;
        var all = Regex.Count(text, Heuristics.Bounded(f.Value), RegexOptions.IgnoreCase);
        var links = Regex.Count(text, @"(?:github(?:usercontent)?\.com[/:]|/repos/|img\.shields\.io/github/[^\s)""']*/)" + Regex.Escape(f.Value) + @"(?=/)", RegexOptions.IgnoreCase);
        return all > 0 && all == links;
    }
}

public sealed class AllowList
{
    private readonly List<Dictionary<string, string>> _rows = [];

    public static async Task<AllowList> LoadAsync(string project, CancellationToken ct)
    {
        var list = new AllowList();
        foreach (var rel in (string[])["build/sanitize-allowlist.txt", "developer_tools/Sanitize/allowlist.txt"])
        {
            var file = Path.Combine(project, rel);
            if (!File.Exists(file)) continue;
            foreach (var raw in await File.ReadAllLinesAsync(file, ct)) list.Add(raw);
        }
        return list;
    }

    internal void Add(string raw)
    {
        var line = raw.Trim();
        if (line.Length == 0 || line[0] == '#') return;
        var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in line.Split(';'))
        {
            var eq = part.IndexOf('=');
            if (eq > 0) row[part[..eq].Trim()] = part[(eq + 1)..].Trim();
        }
        if (row.Count > 0) _rows.Add(row);
    }

    public bool Allows(Finding f) => _rows.Any(row => row.All(kv => Field(f, kv.Key) is { } value
        && System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(kv.Value, value)));

    private static string? Field(Finding f, string key) => key.ToLowerInvariant() switch
    {
        "severity" => f.Severity.ToString(),
        "category" => f.Category,
        "value" => f.Value,
        "path" => f.RelativePath,
        "state" => CliApp.State(f),
        _ => null,
    };
}
