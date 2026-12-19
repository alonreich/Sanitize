using System.Diagnostics;
using Sanitization.Core;
using Xunit;

namespace Sanitization.Tests;

public class CheckTests
{
    private const string RealIp = "198." + "20.47.61";

    private static async Task<(int Code, string Out)> Check(string path, params string[] more)
    {
        var o = new StringWriter();
        var old = SettingsStore.Directory_;
        SettingsStore.Directory_ = Path.Combine(Path.GetTempPath(), "sanitization-tests", "check-" + Guid.NewGuid().ToString("N"));
        try { return (await CliApp.RunAsync(["check", path, .. more], o, o), o.ToString()); }
        finally { SettingsStore.Directory_ = old; }
    }

    private static async Task<string> Leaks(string path) =>
        string.Join('\n', (await Check(path)).Out.Split('\n').Where(l => l.StartsWith("LEAK", StringComparison.Ordinal)));

    private static TestRepo Published(TestRepo bare, params (string Path, string Text)[] files)
    {
        bare.Git("init", "-q", "--bare", "-b", "main");
        var repo = new TestRepo();
        repo.Git("config", "user.name", "Dev User");
        repo.Git("config", "user.email", "dev@example.com");
        repo.Write("readme.md", "hello\n");
        foreach (var (path, text) in files) repo.Write(path, text);
        repo.Commit("first");
        repo.Git("remote", "add", "origin", bare.Path);
        repo.Git("push", "-q", "origin", "main");
        return repo;
    }

    [Fact]
    public async Task Only_what_the_next_push_would_newly_publish_is_reported()
    {
        using var bare = new TestRepo(false);
        using var repo = Published(bare, ("old.md", "server " + RealIp + "\n"));
        var clean = await Check(repo.Path);
        Assert.True(clean.Code == 0, clean.Out);
        Assert.Contains("safe to commit and push", clean.Out);

        repo.Write("old.md", "server " + RealIp + "\nmore\n");
        var known = await Check(repo.Path);
        Assert.True(known.Code == 0, known.Out);
        Assert.Contains("already_public=1", known.Out);

        repo.Write("new.md", "server " + RealIp + "\n");
        var leak = await Check(repo.Path);
        Assert.Equal(1, leak.Code);
        Assert.Contains("at=new.md:1", leak.Out);
        Assert.DoesNotContain("at=old.md", leak.Out);
    }

    [Fact]
    public async Task Leaks_in_unpushed_commits_and_in_the_staging_area_are_found_even_when_the_file_is_clean_now()
    {
        using var bare = new TestRepo(false);
        using var repo = Published(bare);
        repo.Write("a.md", "token " + Fakes.GitHubToken + "\n");
        repo.Commit("second");
        repo.Write("a.md", "token\n");
        repo.Commit("third");
        Assert.Contains("at=a.md", (await Check(repo.Path)).Out);

        using var bare2 = new TestRepo(false);
        using var staged = Published(bare2);
        staged.Write("b.md", "token " + Fakes.GitHubToken + "\n");
        staged.Git("add", "-A");
        staged.Write("b.md", "token\n");
        var (code, text) = await Check(staged.Path);
        Assert.Equal(1, code);
        Assert.Contains("at=b.md", text);
    }

    [Fact]
    public async Task The_commit_hook_sees_only_what_is_staged()
    {
        using var bare = new TestRepo(false);
        using var repo = Published(bare);
        repo.Write("not-staged.md", "token " + Fakes.GitHubToken + "\n");
        repo.Write("good.md", "fine\n");
        repo.Git("add", "good.md");
        var clean = await Check(repo.Path, "--staged");
        Assert.True(clean.Code == 0, clean.Out);
        Assert.Contains("files=1 ", clean.Out);

        repo.Write("bad.md", "token " + Fakes.GitHubToken + "\n");
        repo.Git("add", "bad.md");
        repo.Write("bad.md", "gone\n");
        var leak = await Check(repo.Path, "--staged");
        Assert.Equal(1, leak.Code);
        Assert.Contains("at=bad.md", leak.Out);
        Assert.DoesNotContain("not-staged", leak.Out);
    }

    [Fact]
    public async Task The_push_hook_sees_only_the_pushed_commits()
    {
        using var bare = new TestRepo(false);
        using var repo = Published(bare);
        repo.Write("good.md", "fine\n");
        repo.Commit("second");
        var good = repo.Git("rev-parse", "HEAD").Trim();
        repo.Write("bad.md", "token " + Fakes.GitHubToken + "\n");
        repo.Git("add", "bad.md");
        Assert.Equal(0, (await Check(repo.Path, "--push", good)).Code);
        repo.Commit("third");
        Assert.Equal(0, (await Check(repo.Path, "--push", good)).Code);
        Assert.Equal(1, (await Check(repo.Path, "--push", repo.Git("rev-parse", "HEAD").Trim())).Code);
        Assert.Equal(2, (await Check(repo.Path, "--push", "no-such-commit")).Code);
    }

    [Fact]
    public async Task Ci_checks_only_what_the_commits_after_the_base_add()
    {
        using var bare = new TestRepo(false);
        using var repo = Published(bare, ("old.md", "token " + Fakes.GitHubToken + "\n"));
        var basis = repo.Git("rev-parse", "HEAD").Trim();
        repo.Git("push", "-q", "origin", "main");
        repo.Write("good.md", "fine\n");
        repo.Commit("second");
        repo.Git("push", "-q", "origin", "main");
        Assert.Equal(0, (await Check(repo.Path, "--since", basis)).Code);
        repo.Write("bad.md", "key " + Fakes.GitHubToken + "\n");
        repo.Commit("third");
        repo.Git("push", "-q", "origin", "main");
        var r = await Check(repo.Path, "--since", basis);
        Assert.Equal(1, r.Code);
        Assert.Contains("bad.md", r.Out);
        Assert.DoesNotContain("old.md", r.Out);
    }

    [Fact]
    public async Task A_project_without_any_commit_can_be_checked()
    {
        using var repo = new TestRepo();
        repo.Git("config", "user.name", "Dev User");
        repo.Git("config", "user.email", "dev@example.com");
        repo.Write("bad.md", "token " + Fakes.GitHubToken + "\n");
        Assert.Equal(1, (await Check(repo.Path)).Code);
        repo.Git("add", "bad.md");
        Assert.Equal(1, (await Check(repo.Path, "--staged")).Code);
    }

    [Fact]
    public async Task Git_ignored_files_are_not_reported()
    {
        using var bare = new TestRepo(false);
        using var repo = Published(bare, (".gitignore", "private.txt\n"));
        repo.Write("private.txt", "token " + Fakes.GitHubToken);
        Assert.Equal("", await Leaks(repo.Path));
    }

    [Fact]
    public async Task The_allow_list_of_the_release_gate_also_works_here()
    {
        using var bare = new TestRepo(false);
        using var repo = Published(bare);
        repo.Write("new.md", "server " + RealIp + "\n");
        repo.Write("build/sanitize-allowlist.txt", "# why\ncategory=Public IP address;path=new.md\ncategory=Public IP address;path=build/*\n");
        var (code, text) = await Check(repo.Path);
        Assert.True(code == 0, text);
        Assert.Contains("allowed=1", text);
    }

    [Fact]
    public async Task A_real_identity_on_the_next_commit_is_a_leak()
    {
        using var bare = new TestRepo(false);
        using var repo = Published(bare);
        repo.Git("config", "user.email", "jane.roe@" + "corp-mail.org");
        var (code, text) = await Check(repo.Path);
        Assert.Equal(1, code);
        Assert.Contains("next=git config user.name", text);
    }

    [Fact]
    public async Task The_owner_name_in_the_projects_own_github_links_is_not_a_leak()
    {
        using var bare = new TestRepo(false);
        using var repo = Published(bare);
        repo.Git("remote", "set-url", "origin", "https://github.com/quokkadev/app.git");
        repo.Write("a.md", "https://github.com/quokkadev/app/releases\n");
        Assert.Equal("", await Leaks(repo.Path));
        repo.Write("a.md", "https://github.com/quokkadev/app by quokkadev\n");
        Assert.Equal(1, (await Check(repo.Path)).Code);
    }

    [Theory]
    [InlineData("a.cs", "var l = 0.0514459929 * r;")]
    [InlineData("a.html", "<path d=\"M5.75v12.5a.75.75 0 0 1-.75 198.20.47.61 0\"/>")]
    [InlineData("a.txt", "time 12.38.20.03 end")]
    public void Numbers_that_only_look_like_phones_or_addresses_are_dropped(string file, string text) =>
        Assert.DoesNotContain(new RuleSet(Fakes.Id, [], [], [], []).ScanText(text, file), h => h.Rule.Category is "Phone number" or "Public IP address");

    [Fact]
    public void Thousands_of_saved_duplicate_placeholders_load_fast()
    {
        var store = Enumerable.Range(0, 7000).ToDictionary(i => "k" + i, i => "ipv4:203.0.113.49");
        var sw = Stopwatch.StartNew();
        var map = new PlaceholderMap(store);
        Assert.StartsWith("203.0.113.", map.For("ipv4", "1.2.3.4"));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), sw.Elapsed.ToString());
    }
}
