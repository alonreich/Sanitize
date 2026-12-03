using Sanitization.Core;
using Xunit;

namespace Sanitization.Tests;

public class VaultAndRemoteTests
{
    private static async Task<ProjectScanResult> Scan(ProjectInfo p) =>
        await Scanner.ScanAsync(p, Fakes.Id, [], [], null, CancellationToken.None);

    private static readonly string[] Teams =
    [
        "Zq Tier 1 Support", "Zq Network Ops", "Zq Field Team North", "Zq Field Team South", "Zq Billing Desk", "Zq Identity Team",
        "Zq Storage Team", "Zq Backup Team", "Zq Firewall Team", "Zq Mail Team", "Zq Print Team", "Zq Telephony", "Zq Database Team",
        "Zq Web Team", "Zq Endpoint Team", "Zq Cloud Team", "Zq Night Shift", "Zq VIP Desk",
    ];

    private static string TeamsJson(IEnumerable<string> names) => "{ \"teams\": [\n" + string.Join(",\n", names.Select(n => $"  \"{n}\"")) + "\n] }";

    // ---- S1: never "clean" when the remote has commits this PC never downloaded ----

    [Fact]
    public async Task Remote_commits_this_PC_never_downloaded_are_reported_as_not_checked()
    {
        using var upstream = new TestRepo();
        upstream.Write("a.txt", "remote only");
        upstream.Commit("remote");
        using var repo = new TestRepo();
        repo.Write("a.txt", "local");
        repo.Commit("local");
        repo.Git("remote", "add", "origin", upstream.Path);

        var before = await Scan(repo.Info);
        Assert.Equal("unseen", before.Project.RemoteCheck);
        Assert.Equal(1, before.Project.RemoteUnseenRefs);

        repo.Git("fetch", "-q", "origin");
        var after = await Scan(repo.Info);
        Assert.Equal("ok", after.Project.RemoteCheck);
    }

    [Fact]
    public async Task No_remote_and_unreachable_remote_are_told_apart()
    {
        using var repo = new TestRepo();
        repo.Write("a.txt", "x");
        repo.Commit("c");
        Assert.Equal("none", (await Scan(repo.Info)).Project.RemoteCheck);

        repo.Git("remote", "add", "origin", Path.Combine(repo.Path, "no-such-remote"));
        var r = await Scan(repo.Info);
        Assert.Equal("unreachable", r.Project.RemoteCheck);
        Assert.Contains(r.Project.Notes, n => n.Contains("Couldn't reach the remote", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cli_scan_never_prints_clean_when_remote_was_not_checked()
    {
        using var upstream = new TestRepo();
        upstream.Write("a.txt", "remote only");
        upstream.Commit("remote");
        using var repo = new TestRepo();
        repo.Write("a.txt", "local");
        repo.Commit("local");
        repo.Git("remote", "add", "origin", upstream.Path);

        var o = new StringWriter();
        var old = SettingsStore.Directory_;
        SettingsStore.Directory_ = Path.Combine(Path.GetTempPath(), "sanitization-tests", "cli-" + Guid.NewGuid().ToString("N"));
        int code;
        try { code = await CliApp.RunAsync(["scan", repo.Path], o, o); }
        finally { SettingsStore.Directory_ = old; }
        var text = o.ToString();
        Assert.Equal(1, code);
        Assert.Contains("remote_check=unseen", text);
        Assert.Contains("  NOT-CHECKED ", text);
        Assert.DoesNotContain("  CLEAN", text);
    }

    // ---- S4: the private vault inside the scan folder is expected, not a problem ----

    [Fact]
    public async Task Vault_folder_inside_the_scan_folder_is_shown_as_vault_and_not_scanned()
    {
        using var root = new TestRepo(false);
        var vault = Path.Combine(root.Path, ProjectDiscovery.VaultFolderName, "App");
        Directory.CreateDirectory(vault);
        File.WriteAllText(Path.Combine(vault, "config.json"), "token " + Fakes.GitHubToken);
        Directory.CreateDirectory(Path.Combine(root.Path, "App"));
        File.WriteAllText(Path.Combine(root.Path, "App", "readme.txt"), "hello");

        var projects = ProjectDiscovery.Discover(root.Path);
        var v = Assert.Single(projects, p => p.IsVault);
        Assert.Equal(ProjectDiscovery.VaultFolderName, v.Name);
        var result = await Scan(v);
        Assert.Empty(result.Findings);
        Assert.Contains(result.Project.Notes, n => n.Contains("private vault", StringComparison.Ordinal));
    }

    // ---- S3: must-have private files move to ..\Projects_Sensitive_Data\<project>\ ----

    [Fact]
    public async Task Git_ignored_private_file_moves_to_the_vault_and_undo_brings_it_back()
    {
        using var repo = new TestRepo();
        repo.Write(".gitignore", "config.json\n");
        repo.Write("app.txt", "app");
        repo.Commit("init");
        var content = "{ \"owner\": \"" + Fakes.PersonalEmail + "\" }";
        repo.Write("config.json", content);
        var info = repo.Info;
        var vaultFile = Path.Combine(info.VaultPath!, "config.json");
        try
        {
            var result = await Scan(info);
            var f = Assert.Single(result.Findings, x => x.Value == Fakes.PersonalEmail);
            Assert.Equal(FixActions.MoveToVault, f.Actions);
            Assert.Contains(@"..\" + ProjectDiscovery.VaultFolderName + @"\", f.FixDescription);

            var undo = new UndoBatch();
            var outcome = await Fixer.ApplyAsync(info, [f], allowHistory: false, undo, null, CancellationToken.None);
            Assert.Empty(outcome.Errors);
            Assert.False(File.Exists(Path.Combine(repo.Path, "config.json")));
            Assert.Equal(content, File.ReadAllText(vaultFile));
            Assert.DoesNotContain((await Scan(repo.Info)).Findings, x => x.Value == Fakes.PersonalEmail);

            Assert.Empty(await Fixer.UndoAsync(undo));
            Assert.Equal(content, repo.Read("config.json"));
            Assert.False(File.Exists(vaultFile));
        }
        finally
        {
            try { Directory.Delete(info.VaultPath!, true); } catch { }
        }
    }

    [Fact]
    public async Task A_different_copy_already_in_the_vault_is_never_overwritten()
    {
        using var repo = new TestRepo();
        repo.Write(".gitignore", "config.json\n");
        repo.Commit("init");
        repo.Write("config.json", "{ \"owner\": \"" + Fakes.PersonalEmail + "\" }");
        var info = repo.Info;
        Directory.CreateDirectory(info.VaultPath!);
        File.WriteAllText(Path.Combine(info.VaultPath!, "config.json"), "older copy");
        try
        {
            var f = Assert.Single((await Scan(info)).Findings, x => x.Value == Fakes.PersonalEmail);
            var outcome = await Fixer.ApplyAsync(info, [f], false, new UndoBatch(), null, CancellationToken.None);
            Assert.Contains(outcome.Errors, e => e.Contains("different copy", StringComparison.Ordinal));
            Assert.True(File.Exists(Path.Combine(repo.Path, "config.json")));
            Assert.Equal("older copy", File.ReadAllText(Path.Combine(info.VaultPath!, "config.json")));
        }
        finally
        {
            try { Directory.Delete(info.VaultPath!, true); } catch { }
        }
    }

    [Fact]
    public async Task Committed_files_are_still_replaced_not_moved()
    {
        using var repo = new TestRepo();
        repo.Write("config.json", "{ \"owner\": \"" + Fakes.PersonalEmail + "\" }");
        repo.Commit("init");
        var f = Assert.Single((await Scan(repo.Info)).Findings, x => x.Value == Fakes.PersonalEmail);
        Assert.False(f.Actions.HasFlag(FixActions.MoveToVault));
        Assert.True(f.Actions.HasFlag(FixActions.ReplaceInFile));
    }

    // ---- S5: a long list of names in a git-ignored file gets a gentle flag ----

    [Fact]
    public async Task Long_name_list_in_an_ignored_file_is_flagged_and_can_move_to_the_vault()
    {
        using var repo = new TestRepo();
        repo.Write(".gitignore", "teams.json\n");
        repo.Commit("init");
        repo.Write("teams.json", TeamsJson(Teams));
        var info = repo.Info;
        var f = Assert.Single((await Scan(info)).Findings, x => x.Category == "Long list of names in a private file");
        Assert.Equal(Severity.Medium, f.Severity);
        Assert.Equal(FixActions.MoveToVault, f.Actions);
    }

    [Fact]
    public async Task Short_lists_code_words_and_committed_lists_are_not_flagged()
    {
        using var repo = new TestRepo();
        repo.Write(".gitignore", "short.json\nwords.json\n");
        repo.Write("committed.json", TeamsJson(Teams));
        repo.Commit("init");
        repo.Write("short.json", TeamsJson(Teams.Take(5)));
        repo.Write("words.json", TeamsJson(Enumerable.Range(0, 30).Select(i => "alarm" + (char)('a' + i % 26))));
        var findings = (await Scan(repo.Info)).Findings;
        Assert.DoesNotContain(findings, x => x.Category == "Long list of names in a private file");
    }

    [Fact]
    public void Yaml_lists_and_hebrew_names_count()
    {
        var yaml = string.Join("\n", Teams.Select(t => "- " + t));
        Assert.True(NameList.LongestList(yaml, ".yml") >= NameList.Threshold);
        Assert.True(NameList.IsName("צוות רשת"));
        Assert.False(NameList.IsName("storage"));
        Assert.False(NameList.IsName("https://x"));
    }
}
