namespace Sanitization.Core;

public static class FixPlanner
{
    public static void Plan(ProjectInfo p, Finding f)
    {
        var a = FixActions.None;
        string? noFix = null;
        var remoteWord = p.GitHub is not null ? "GitHub" : "the remote";
        switch (f.Kind)
        {
            case FindingKind.TextValue:
                if (f.InsideDocument)
                {
                    noFix = "Inside an Office document. Open it in Word / Excel / PowerPoint and edit it there (File > Info > Inspect Document removes author data).";
                    break;
                }
                if (CanMoveToVault(p, f)) { a = FixActions.MoveToVault; break; }
                if (f.InWorkingTree) a |= FixActions.ReplaceInFile;
                if (f.InLocalHistory) a |= FixActions.RewriteHistory;
                if (a == FixActions.None && f.OnRemote) a = FixActions.PushToFinish;
                break;
            case FindingKind.WholeFile:
                if (f.Category == Scanner.OldObjectsCategory)
                {
                    if (p.IsGit) a = FixActions.PruneOldObjects;
                    break;
                }
                if (f.Category is Scanner.ShippedPdbCategory or Scanner.ShippedInstallerCategory)
                {
                    if (f.Files.Count > 0 && !f.InLocalHistory && !f.OnRemote) { a = FixActions.DeleteFiles; break; }
                    noFix = "Rebuild it without the folder path: NativeAOT / C++ add the linker option /PDBALTPATH:%_PDB% " +
                            "(.NET: <LinkerArg Include=\"/PDBALTPATH:%25_PDB%25\" />); managed .NET builds use <PathMap> or <DeterministicSourcePaths>.";
                    break;
                }
                if (f.Files.Count > 0)
                {
                    a = FixActions.DeleteFiles;
                    break;
                }
                if (f.Folders.Count > 0)
                {
                    a = FixActions.DeleteFolders;
                    break;
                }
                if (f.Category.StartsWith("Git backup bundle", StringComparison.Ordinal) && !(p.IsGit && f.FileState == FileState.Tracked))
                {
                    noFix = "Delete this backup yourself once you no longer need it (and never share or zip it).";
                    break;
                }
                if (f.PhotoGps)
                {
                    if (f.InWorkingTree) a |= FixActions.StripPhotoGps;
                    if (f.InLocalHistory && p.IsGit) a |= FixActions.StripPhotoGpsInHistory;
                    if (a == FixActions.None && f.OnRemote) a = FixActions.PushToFinish;
                    break;
                }
                if (CanMoveToVault(p, f)) { a = FixActions.MoveToVault; break; }
                if (!f.Inspectable) { noFix = "Can't be fixed automatically. Open it, check it, then fix or ignore it."; break; }
                if (!p.IsGit) { noFix = "Not in git. Delete or move this file yourself before you share the folder."; break; }
                if (f.InWorkingTree && f.FileState == FileState.Tracked) a |= FixActions.Untrack | FixActions.AddToGitignore;
                if (f.InWorkingTree && f.FileState == FileState.Untracked) a |= FixActions.AddToGitignore;
                if (f.InLocalHistory) a |= FixActions.DropFromHistory;
                if (a == FixActions.None && f.OnRemote) a = FixActions.PushToFinish;
                if (a == FixActions.None && f.FileState == FileState.Ignored)
                    noFix = "Already ignored by git, so it never reaches GitHub. Delete it yourself before you zip or share the folder.";
                break;
            case FindingKind.CommitIdentity:
                if (f.InLocalHistory) a |= FixActions.RewriteIdentity;
                else if (f.OnRemote) a = FixActions.PushToFinish;
                break;
            case FindingKind.RemoteUrl:
                a |= FixActions.CleanRemoteUrl;
                break;
            case FindingKind.GitConfig:
                if (f.ConfigKey?.StartsWith("worktree:", StringComparison.Ordinal) == true)
                {
                    if (f.Replacement == "prune") a = FixActions.SetGitConfig;
                    else noFix = $"This worktree still exists. Remove it with: git worktree remove \"{f.ConfigKey["worktree:".Length..]}\"";
                }
                else if (f.Replacement is not null) a = FixActions.SetGitConfig;
                break;
        }
        f.Actions = a;
        f.NoFixReason = noFix;
        f.FixDescription = Describe(a, f, remoteWord, p) ?? noFix ?? "";
    }

    /// <summary>A must-have private file (git-ignored, never committed, not on the remote) belongs in the vault next to the
    /// project, not in it: moving keeps the real values for the owner's own deployment instead of replacing them with fakes.</summary>
    public static bool CanMoveToVault(ProjectInfo p, Finding f) =>
        p.IsGit && p.VaultPath is not null && f.InWorkingTree && f.FileState == FileState.Ignored && !f.InLocalHistory && !f.OnRemote
        && !f.InsideDocument && f.RelativePath.Length > 0 && f.Folders.Count == 0;

    private static string? Describe(FixActions a, Finding f, string remoteWord, ProjectInfo p)
    {
        if (a == FixActions.None) return null;
        if (a == FixActions.MoveToVault)
            return $"Move the file to {p.VaultDisplay(f.RelativePath)} (copied, checked, then removed from the project). Your app must read it from there or get it at deployment.";
        if (a == FixActions.PushToFinish) return $"Already removed here. Push to {remoteWord} to finish.";
        var parts = new List<string>();
        if (a.HasFlag(FixActions.ReplaceInFile)) parts.Add(f.FileState == FileState.Ignored ? "replace in the local file" : "replace in the file");
        if (a.HasFlag(FixActions.RewriteHistory)) parts.Add("remove from git history");
        if (a.HasFlag(FixActions.Untrack)) parts.Add("stop tracking it (file stays on disk)");
        if (a.HasFlag(FixActions.AddToGitignore)) parts.Add("add to .gitignore");
        if (a.HasFlag(FixActions.DropFromHistory)) parts.Add("remove the file from git history");
        if (a.HasFlag(FixActions.RewriteIdentity)) parts.Add(f.Value.Contains('@') ? "change the author e-mail in all commits" : "change the author name in all commits");
        if (a.HasFlag(FixActions.StripPhotoGps)) parts.Add("remove the location / camera data from the photo (the picture itself is unchanged)");
        if (a.HasFlag(FixActions.StripPhotoGpsInHistory)) parts.Add("strip it from every old version in git history");
        if (a.HasFlag(FixActions.CleanRemoteUrl)) parts.Add("remove the password from the remote URL");
        if (a.HasFlag(FixActions.DeleteFolders)) parts.Add($"delete {(f.Folders.Count == 1 ? "the folder" : $"these {f.Folders.Count} folders")} (build output is rebuilt next build; this can't be undone)");
        if (a.HasFlag(FixActions.DeleteFiles)) parts.Add($"delete {(f.Files.Count == 1 ? "the file" : $"these {f.Files.Count} generated files")} (rebuilt on the next run; this can't be undone)");
        if (a.HasFlag(FixActions.PruneOldObjects)) parts.Add("make git forget the old data for good (git reflog expire --all + git gc --prune=now; branches, tags and your files are untouched; this can't be undone)");
        if (a.HasFlag(FixActions.SetGitConfig))
            parts.Add(f.ConfigKey?.StartsWith("worktree:", StringComparison.Ordinal) == true ? "make git forget the missing worktree (git worktree prune)"
                : $"set this repo's git {f.ConfigKey} to {f.Replacement}");
        var s = string.Join(", ", parts);
        return char.ToUpperInvariant(s[0]) + s[1..] + ".";
    }

    public static bool TouchesHistory(Finding f) => (f.Actions & (FixActions.RewriteHistory | FixActions.DropFromHistory | FixActions.RewriteIdentity | FixActions.StripPhotoGpsInHistory | FixActions.PruneOldObjects)) != 0;

    /// <summary>History work that rewrites commits (needs a clean working tree), as opposed to only pruning old objects.</summary>
    public static bool RewritesHistory(Finding f) => (f.Actions & (FixActions.RewriteHistory | FixActions.DropFromHistory | FixActions.RewriteIdentity | FixActions.StripPhotoGpsInHistory)) != 0;
}
