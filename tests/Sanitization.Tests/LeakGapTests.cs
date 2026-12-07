using System.Text;
using Sanitization.Core;
using Xunit;

namespace Sanitization.Tests;

/// <summary>Gaps found by a real audit: S1 folder paths of this PC (text + programs you build), S2 old git data held by reflogs,
/// S3 one row (and a delete fix) for generated logs instead of three rows per file.</summary>
public class LeakGapTests
{
    private const string Parent = @"Q:\ZqWork";

    private static readonly MachineIdentity IdWithParent = new()
    {
        UserName = Fakes.Id.UserName, MachineName = Fakes.Id.MachineName, Sid = Fakes.Id.Sid, GlobalGitEmail = Fakes.Id.GlobalGitEmail,
        ProjectParent = Parent,
    };

    private static Task<ProjectScanResult> Scan(ProjectInfo p, MachineIdentity? id = null) =>
        Scanner.ScanAsync(p, id ?? Fakes.Id, [], [], null, CancellationToken.None);

    private static byte[] FakeProgram(string pdbPath)
    {
        var bytes = new List<byte> { 0x4D, 0x5A };
        bytes.AddRange(new byte[200]);
        bytes.AddRange("RSDS"u8.ToArray());
        bytes.AddRange(new byte[20]);
        bytes.AddRange(Encoding.UTF8.GetBytes(pdbPath));
        bytes.Add(0);
        bytes.AddRange(new byte[64]);
        return [.. bytes];
    }

    // ---- S1: folder paths of this PC ----

    [Theory]
    [InlineData(@"Q:\ZqWork\app", @"Q:\ZqWork")]
    [InlineData(@"Q:\ZqWork\clients\app", @"Q:\ZqWork\clients")]
    [InlineData(@"Q:\app", "")]
    [InlineData(@"C:\Users\someone\source\app", "")]
    [InlineData(@"C:\Program Files\app", "")]
    public void Parent_folder_is_reported_only_when_it_shows_this_PCs_layout(string project, string expected) =>
        Assert.Equal(expected, MachineIdentity.ParentWorthReporting(project));

    [Fact]
    public void Folder_path_rule_matches_any_slash_style_and_suggests_a_relative_path()
    {
        var rules = new RuleSet(IdWithParent, [], []);
        foreach (var text in new[] { @"see Q:\ZqWork\Vault\key.cer", "see q:/ZqWork/Vault/key.cer", @"""Q:\\ZqWork\\Vault\\key.cer""" })
        {
            var hit = Assert.Single(rules.ScanText(text, "notes.md"), h => h.Rule.Category == RuleSet.LocalFolderCategory);
            Assert.Equal("..", hit.Replacement);
        }
        Assert.DoesNotContain(rules.ScanText(@"Q:\ZqWorkshop\x and Q:\Other\ZqWork", "notes.md"), h => h.Rule.Category == RuleSet.LocalFolderCategory);
    }

    [Fact]
    public async Task Folder_path_is_medium_in_files_and_low_when_only_old_commits_have_it()
    {
        using var repo = new TestRepo();
        repo.Write("old.md", @"keys live in Q:\ZqWork\Vault");
        repo.Commit("old");
        repo.Git("rm", "-q", "old.md");
        repo.Write("now.md", @"scanner: Q:\ZqWork\Tools\scan.exe");
        repo.Write(".gitignore", "build.log\n");
        repo.Commit("now");
        repo.Write("build.log", @"Restored Q:\ZqWork\app\app.csproj");

        var r = await Scan(repo.Info, IdWithParent);
        var now = Assert.Single(r.Findings, f => f.Category == RuleSet.LocalFolderCategory && f.RelativePath == "now.md");
        Assert.Equal(Severity.Medium, now.Severity);
        Assert.True(now.Actions.HasFlag(FixActions.ReplaceInFile));
        var old = Assert.Single(r.Findings, f => f.Category == RuleSet.LocalFolderCategory && f.RelativePath == "old.md");
        Assert.Equal(Severity.Low, old.Severity);
        var log = Assert.Single(r.Findings, f => f.Category == Scanner.GeneratedLogsCategory);
        Assert.Equal(Severity.Low, log.Severity);
    }

    [Fact]
    public void Pdb_paths_are_read_from_the_debug_record()
    {
        Assert.Equal([@"Q:\ZqWork\app\bin\app.pdb"], Scanner.PdbPaths(FakeProgram(@"Q:\ZqWork\app\bin\app.pdb")));
        Assert.Empty(Scanner.PdbPaths("not a program RSDS"u8.ToArray()));
    }

    [Fact]
    public async Task Ignored_program_built_here_is_flagged_but_vendor_programs_are_not()
    {
        using var repo = new TestRepo();
        repo.Write(".gitignore", "compiled/\n");
        repo.Commit("init");
        repo.WriteBytes("compiled/app.exe", FakeProgram(Path.Combine(repo.Path, @"src\bin\Release\native\app.pdb")));
        repo.WriteBytes("compiled/vendor.dll", FakeProgram(@"D:\a\_work\1\s\out\vendor.pdb"));
        repo.WriteBytes("compiled/user.dll", FakeProgram(@"E:\Users\" + Fakes.Id.UserName + @"\x.pdb"));
        repo.WriteBytes("compiled/clean.exe", FakeProgram("app.pdb"));

        var found = (await Scan(repo.Info)).Findings.Where(f => f.Category == Scanner.ShippedPdbCategory).ToList();
        Assert.Equal(2, found.Count);
        Assert.Equal(Severity.Medium, Assert.Single(found, f => f.RelativePath == "compiled/app.exe").Severity);
        Assert.Equal(Severity.High, Assert.Single(found, f => f.RelativePath == "compiled/user.dll").Severity);
        Assert.All(found, f => Assert.Contains("/PDBALTPATH", f.NoFixReason));
    }

    // ---- S2: old git data that only reflogs still hold ----

    [Fact]
    public async Task Reflog_held_commits_are_scanned_and_pruned_only_with_history_consent()
    {
        using var repo = new TestRepo();
        repo.Write("a.txt", "fine");
        repo.Commit("init");
        repo.Git("checkout", "-q", "-b", "old");
        repo.Write("leak.txt", Fakes.UserPath);
        repo.Commit("leak");
        repo.Git("checkout", "-q", "main");
        repo.Git("branch", "-q", "-D", "old");

        var r = await Scan(repo.Info);
        var f = Assert.Single(r.Findings, x => x.Category == Scanner.OldObjectsCategory);
        Assert.Equal(Severity.High, f.Severity);
        Assert.Contains(Fakes.Id.UserName, f.Snippet);
        Assert.Equal(FixActions.PruneOldObjects, f.Actions);
        Assert.True(FixPlanner.TouchesHistory(f));
        Assert.DoesNotContain(r.Findings, x => x.RelativePath == "leak.txt");

        var blocked = await Fixer.ApplyAsync(r.Project, [f], allowHistory: false, new UndoBatch(), null, CancellationToken.None);
        Assert.NotNull(blocked.HistoryBlocked);
        Assert.Contains((await Scan(repo.Info)).Findings, x => x.Category == Scanner.OldObjectsCategory);

        repo.Write("a.txt", "uncommitted edit");
        var done = await Fixer.ApplyAsync(r.Project, [f], allowHistory: true, new UndoBatch(), null, CancellationToken.None);
        Assert.Empty(done.Errors);
        Assert.True(done.OldObjectsPruned);
        Assert.Equal("uncommitted edit", repo.Read("a.txt"));
        Assert.DoesNotContain((await Scan(repo.Info)).Findings, x => x.Category == Scanner.OldObjectsCategory);
    }

    [Fact]
    public async Task Old_objects_without_personal_data_are_only_a_note()
    {
        using var repo = new TestRepo();
        repo.Write("a.txt", "fine");
        repo.Commit("init");
        repo.Git("checkout", "-q", "-b", "old");
        repo.Write("b.txt", "nothing private");
        repo.Commit("b");
        repo.Git("checkout", "-q", "main");
        repo.Git("branch", "-q", "-D", "old");

        var r = await Scan(repo.Info);
        Assert.DoesNotContain(r.Findings, x => x.Category == Scanner.OldObjectsCategory);
        Assert.Contains(r.Project.Notes, n => n.Contains("old object", StringComparison.Ordinal));
    }

    // ---- S3: generated logs fold into one row with a delete fix ----

    [Fact]
    public async Task Generated_logs_with_PC_and_user_name_are_one_row_and_get_deleted()
    {
        using var repo = new TestRepo();
        repo.Write(".gitignore", "logs/\n");
        repo.Write("tracked.log.md", "docs");
        repo.Commit("init");
        var pcUser = Fakes.Id.MachineName + "\\" + Fakes.Id.UserName;
        var trx = $"<TestRun name=\"{Fakes.Id.UserName}@{Fakes.Id.MachineName} 2026\" runUser=\"{pcUser}\">\n<x computerName=\"{Fakes.Id.MachineName}\"/>";
        repo.Write("logs/A/A.trx", trx);
        repo.Write("logs/B/B.trx", trx);
        repo.Write("logs/run.log", "user " + pcUser);

        var r = await Scan(repo.Info);
        var row = Assert.Single(r.Findings, f => f.Category == Scanner.GeneratedLogsCategory);
        Assert.DoesNotContain(r.Findings, f => f != row && f.RelativePath.StartsWith("logs/", StringComparison.Ordinal));
        Assert.Equal(Severity.High, row.Severity);
        Assert.Equal(3, row.Files.Count);
        Assert.Equal(FixActions.DeleteFiles, row.Actions);
        Assert.False(FixPlanner.TouchesHistory(row));

        var outcome = await Fixer.ApplyAsync(r.Project, [row], allowHistory: false, new UndoBatch(), null, CancellationToken.None);
        Assert.Empty(outcome.Errors);
        Assert.Equal(3, outcome.FilesChanged);
        Assert.False(File.Exists(Path.Combine(repo.Path, "logs", "A", "A.trx")));
        Assert.True(File.Exists(Path.Combine(repo.Path, "tracked.log.md")));
        Assert.DoesNotContain((await Scan(repo.Info)).Findings, f => f.Category == Scanner.GeneratedLogsCategory);
    }

    [Fact]
    public async Task Committed_logs_are_not_folded_or_deleted()
    {
        using var repo = new TestRepo();
        repo.Write("run.log", "user " + Fakes.UserPath);
        repo.Commit("log");
        var r = await Scan(repo.Info);
        Assert.DoesNotContain(r.Findings, f => f.Category == Scanner.GeneratedLogsCategory);
        Assert.Contains(r.Findings, f => f.Category == "Log / test-result file committed to git");
    }
}
