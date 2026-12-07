namespace Sanitization.Core;

public enum Severity { Critical = 0, High = 1, Medium = 2, Low = 3 }

public enum FindingKind
{
    TextValue,
    WholeFile,
    CommitIdentity,
    RemoteUrl,
    GitConfig,
}

public enum FileState { None, Tracked, Untracked, Ignored, NotGit }

[Flags]
public enum FixActions
{
    None = 0,
    ReplaceInFile = 1,
    RewriteHistory = 2,
    DropFromHistory = 4,
    Untrack = 8,
    AddToGitignore = 16,
    RewriteIdentity = 32,
    CleanRemoteUrl = 64,
    PushToFinish = 128,
    StripPhotoGps = 256,
    StripPhotoGpsInHistory = 512,
    DeleteFolders = 1024,
    SetGitConfig = 2048,
    MoveToVault = 4096,
    /// <summary>Delete generated log / test-result files listed in <see cref="Finding.Files"/> (never committed; rebuilt on the next run).</summary>
    DeleteFiles = 8192,
    /// <summary>Make git forget old commits kept only by reflogs / unreachable objects (reflog expire + gc --prune=now).</summary>
    PruneOldObjects = 16384,
}

public sealed class Finding
{
    public required string ProjectPath { get; init; }
    public required FindingKind Kind { get; init; }
    public required Severity Severity { get; set; }
    public required string Category { get; init; }
    public required string Why { get; init; }
    public required string Value { get; init; }
    public string? SuggestedReplacement { get; init; }
    public string? Replacement { get; set; }
    public string RelativePath { get; init; } = "";
    public FileState FileState { get; set; }
    public List<int> Lines { get; } = [];
    public string? Snippet { get; set; }
    public bool InWorkingTree { get; set; }
    public bool InLocalHistory { get; set; }
    public bool OnRemote { get; set; }
    public int HistoryVersions { get; set; }
    public HashSet<string> CommitMessages { get; } = new(StringComparer.Ordinal);
    public bool Inspectable { get; init; } = true;
    public bool PhotoGps { get; init; }
    public bool InsideDocument { get; init; }
    public bool Propagated { get; set; }
    public string? RemoteName { get; init; }
    public string? ConfigKey { get; init; }
    public List<string> Folders { get; } = [];
    /// <summary>Generated files folded into this one row (FixActions.DeleteFiles).</summary>
    public List<string> Files { get; } = [];

    public string Key => $"{(int)Kind}|{RelativePath}|{Value}";

    public string Id => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(ProjectPath.ToLowerInvariant() + "|" + Key)))[..8].ToLowerInvariant();
    public FixActions Actions { get; set; }
    public bool CanFix => (Actions & ~FixActions.PushToFinish) != FixActions.None;
    public bool OnlyOnRemote => Actions == FixActions.PushToFinish;
    public string FixDescription { get; set; } = "";
    public string? NoFixReason { get; set; }
}

public sealed record GitHubRepoRef(string Owner, string Name)
{
    public string FullName => $"{Owner}/{Name}";
    public string Url => $"https://github.com/{Owner}/{Name}";
}

public sealed class ProjectInfo
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public bool IsGit { get; set; }
    public bool TopLevelOnly { get; init; }
    public bool HasUncommittedChanges { get; set; }
    public string? Branch { get; set; }
    public string? OriginUrl { get; set; }
    public GitHubRepoRef? GitHub { get; set; }
    public int LocalCommits { get; set; }
    public int RemoteOnlyCommits { get; set; }
    public int LocalOnlyCommits { get; set; }
    public bool NeedsForcePush => RemoteOnlyCommits > 0 && LocalOnlyCommits > 0;
    public List<string> Notes { get; } = [];
    /// <summary>none = no remote; ok = every remote branch/tag tip is on this PC; unseen = the remote has commits this PC never
    /// downloaded (so they were NOT scanned); unreachable = the remote could not be asked.</summary>
    public string RemoteCheck { get; set; } = "none";
    public int RemoteUnseenRefs { get; set; }
    public bool RemoteNotChecked => RemoteCheck == "unseen";
    /// <summary>The owner's private-data folder (ProjectDiscovery.VaultFolderName) found inside the scan folder: expected, not scanned.</summary>
    public bool IsVault { get; init; }
    /// <summary>..\Projects_Sensitive_Data\&lt;project folder&gt; next to this project; null for loose files and the vault itself.</summary>
    private string FolderName => System.IO.Path.GetFileName(Path.TrimEnd('\\', '/'));
    public string? VaultPath => TopLevelOnly || IsVault ? null
        : System.IO.Path.GetFullPath(System.IO.Path.Combine(Path, "..", ProjectDiscovery.VaultFolderName, FolderName));
    public string VaultDisplay(string rel) => $@"..\{ProjectDiscovery.VaultFolderName}\{FolderName}\{rel.Replace('/', '\\')}";
    public int FilesScanned { get; set; }
    public int BlobsScanned { get; set; }
}

public sealed class ProjectScanResult
{
    public required ProjectInfo Project { get; init; }
    public required List<Finding> Findings { get; init; }
    public TimeSpan Duration { get; init; }
}

public sealed record ScanProgress(string ProjectName, int ProjectIndex, int ProjectCount, string Phase, int Done, int Total);

public sealed class PrivateTerm
{
    public string Value { get; set; } = "";
    public string Replacement { get; set; } = "REDACTED";
}
