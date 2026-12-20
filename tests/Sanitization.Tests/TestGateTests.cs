using Sanitization.TestGate;
using Xunit;

namespace Sanitization.Tests;

[Collection("TestGate home")]
public sealed class TestGateTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "testgate-tests", Guid.NewGuid().ToString("N"));

    public TestGateTests()
    {
        Directory.CreateDirectory(_home);
        Environment.SetEnvironmentVariable("TESTGATE_HOME", _home);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("TESTGATE_HOME", null);
        try { Directory.Delete(_home, true); } catch (IOException) { }
    }

    [Theory]
    [InlineData("  Passed My.Tests.CoreTests.Works [3 ms]", 1, 0, 0, "My.Tests.CoreTests")]
    [InlineData("  Failed My.Tests.CoreTests.Breaks(x: 1) [3 ms]", 0, 1, 0, "My.Tests.CoreTests")]
    [InlineData("  Skipped My.Tests.CoreTests.Later [1 ms]", 0, 0, 1, "My.Tests.CoreTests")]
    [InlineData("test_a (tests.test_x.Demo.test_a) ... ok", 1, 0, 0, "tests.test_x.Demo")]
    [InlineData("test_b (tests.test_x.Demo) ... FAIL", 0, 1, 0, "tests.test_x.Demo")]
    [InlineData("tests/test_x.py::test_c PASSED", 1, 0, 0, "tests/test_x.py")]
    [InlineData("not ok 3 - opens the popup", 0, 1, 0, "opens the popup")]
    [InlineData("ok 4 - later # SKIP no browser", 0, 0, 1, "later")]
    [InlineData("✔ adds numbers (1.2ms)", 1, 0, 0, "adds numbers")]
    public void Every_common_test_runner_is_understood(string line, int passed, int failed, int skipped, string current)
    {
        var p = new OutputParser();
        Assert.True(p.Feed(line, out _));
        Assert.Equal((passed, failed, skipped, current), (p.Passed, p.Failed, p.Skipped, p.Current));
    }

    [Fact]
    public void A_failure_brings_its_error_lines_with_it()
    {
        var p = new OutputParser();
        p.Feed("  Failed A.B.C [1 ms]", out var first);
        p.Feed("  Error Message:", out var second);
        p.Feed("   Assert.Equal() Failure", out var third);
        Assert.Equal("  FAILED A.B.C", first);
        Assert.Contains("Error Message", second);
        Assert.Contains("Assert.Equal", third);
        Assert.Equal(["A.B.C"], p.Failures);
    }

    [Fact]
    public void Listed_tests_are_counted() =>
        Assert.Equal(2, OutputParser.CountListed(["Build ok", "The following Tests are available:", "    A.B.C", "    A.B.D", ""]));

    [Fact]
    public void Checks_follow_the_build_mode_and_know_the_repo()
    {
        var root = Path.Combine(_home, "repo");
        Directory.CreateDirectory(Path.Combine(root, "build"));
        File.WriteAllText(Path.Combine(root, "build", "app.json"), """
            { "checks": [
              { "title": "Unit", "run": ["dotnet", "test", "x.csproj"] },
              { "title": "Dev only", "when": "dev", "run": ["a", "{repo}/b"] },
              { "title": "Release only", "when": "release", "run": ["c"] } ] }
            """);
        var dev = Checks.Load(root, "dev");
        Assert.Equal(["Unit", "Dev only"], dev.Select(c => c.Title));
        Assert.True(dev[0].IsDotnetTest);
        Assert.Equal(root + "/b", dev[1].Run[1]);
        Assert.Equal(["Unit", "Release only"], Checks.Load(root, "release").Select(c => c.Title));
    }

    [Fact]
    public void Stop_remembers_every_project_and_allow_clears_it()
    {
        Assert.Null(Gate.Stop());
        Gate.SetStopped("A");
        Gate.SetStopped("B");
        Gate.SetPaused(true);
        Assert.Equal(["A", "B"], Gate.Stop()!.Pending);
        Assert.Contains("Tests have NOT been run yet for: A, B", Gate.StopMessage(Gate.Stop()!));
        Gate.Allow();
        Assert.Null(Gate.Stop());
        Assert.False(Gate.Paused);
    }

    [Fact]
    public void Stop_ends_by_itself_after_twelve_hours()
    {
        File.WriteAllText(Gate.StopFile, """{ "atUtc": "2020-01-01T00:00:00Z", "untilUtc": "2020-01-01T12:00:00Z", "pending": [] }""");
        Assert.Null(Gate.Stop());
        Assert.False(File.Exists(Gate.StopFile));
    }

    [Fact]
    public void An_agent_is_refused_while_stopped_but_the_user_can_start_tests()
    {
        var root = Path.Combine(_home, "proj");
        Gate.SetStopped("other");
        var started = 0;
        var o = new StringWriter();
        var agent = new Follower(root, o, TimeSpan.FromSeconds(5), false) { StartHost = (_, _) => ++started };
        Assert.Equal(Exit.Stopped, agent.Run("dev", human: false));
        Assert.Equal(0, started);
        Assert.Contains("STOPPED BY THE USER", o.ToString());
        Assert.Contains("proj", string.Join(",", Gate.Stop()!.Pending));

        var finished = new RunState { Project = "proj", Root = root, Pid = 4242, Phase = "passed", ExitCode = Exit.Passed, StartedUtc = DateTime.UtcNow };
        var user = new Follower(root, new StringWriter(), TimeSpan.FromSeconds(5), true) { StartHost = (_, _) => { Gate.Save(finished); return 4242; } };
        Assert.Equal(Exit.Passed, user.Run("dev", human: true));
        Assert.Null(Gate.Stop());
    }

    [Fact]
    public void Tests_are_built_with_the_same_settings_they_run_with()
    {
        var args = Host.BuildArgs(["App.Tests.csproj", "-c", "Release", "-r", "win-x64", "-p:VersionPrefix=0.0.0.1", "--filter", "Category!=Smoke", "--logger", "trx", "--blame-hang", "--no-build", "--", "RunConfiguration.X=1"]);
        Assert.Equal(["App.Tests.csproj", "-c", "Release", "-r", "win-x64", "-p:VersionPrefix=0.0.0.1"], args);
    }

    [Fact]
    public void A_check_that_prints_nothing_for_ten_minutes_counts_as_hung()
    {
        var saved = Environment.GetEnvironmentVariable("TESTGATE_HANG_MINUTES");
        try
        {
            Environment.SetEnvironmentVariable("TESTGATE_HANG_MINUTES", null);
            Assert.Equal(TimeSpan.FromMinutes(10), Host.HangLimit());
            Environment.SetEnvironmentVariable("TESTGATE_HANG_MINUTES", "3");
            Assert.Equal(TimeSpan.FromMinutes(3), Host.HangLimit());
        }
        finally { Environment.SetEnvironmentVariable("TESTGATE_HANG_MINUTES", saved); }
    }

    [Fact]
    public void Build_settings_of_the_calling_dotnet_are_not_passed_to_the_tests()
    {
        Assert.True(Host.InheritedBuildSetting("MSBuildExtensionsPath"));
        Assert.True(Host.InheritedBuildSetting("MSBUILD_EXE_PATH"));
        Assert.True(Host.InheritedBuildSetting("MSBuildSDKsPath"));
        Assert.True(Host.InheritedBuildSetting("DOTNET_HOST_PATH"));
        Assert.False(Host.InheritedBuildSetting("PATH"));
        Assert.False(Host.InheritedBuildSetting("DOTNET_ROOT"));
    }

    [Fact]
    public void Overlay_starts_wide_with_sound_at_half()
    {
        var s = OverlaySettings.Load();
        Assert.Equal(1035, s.Width);
        Assert.Null(s.Height);
        Assert.Equal(50, s.Volume);
        Assert.False(s.Muted);
        Assert.Null(s.X);
    }

    [Fact]
    public void Overlay_remembers_place_size_volume_and_mute()
    {
        new OverlaySettings { X = -1500, Y = 300, Width = 820, Height = 410, Volume = 35, Muted = true, Layout = OverlaySettings.CurrentLayout }.Save();
        var s = OverlaySettings.Load();
        Assert.Equal((-1500, 300, 820.0, 410.0, 35, true), (s.X!.Value, s.Y!.Value, s.Width, s.Height!.Value, s.Volume, s.Muted));
    }

    [Fact]
    public void Broken_or_extreme_overlay_settings_fall_back_to_safe_values()
    {
        File.WriteAllText(OverlaySettings.Path, "{ not json");
        Assert.Equal(1035, OverlaySettings.Load().Width);
        new OverlaySettings { Width = 10, Height = 5, Volume = 400, Layout = OverlaySettings.CurrentLayout }.Save();
        var s = OverlaySettings.Load();
        Assert.Equal((OverlaySettings.MinWidth, OverlaySettings.MinHeight, 100), (s.Width, s.Height!.Value, s.Volume));
    }

    [Fact]
    public void Size_saved_by_the_older_narrower_window_gives_way_to_the_new_default_once_but_place_and_sound_stay()
    {
        File.WriteAllText(OverlaySettings.Path, "{\"x\":-1500,\"y\":300,\"width\":690,\"height\":400,\"volume\":20,\"muted\":true}");
        var s = OverlaySettings.Load();
        Assert.Equal((-1500, 300, 1035.0, 20, true), (s.X!.Value, s.Y!.Value, s.Width, s.Volume, s.Muted));
        Assert.Null(s.Height);
        s.Width = 900;
        s.Save();
        Assert.Equal(900, OverlaySettings.Load().Width);
    }

    [Fact]
    public void Test_sound_control_touches_nothing_when_no_test_is_running()
    {
        Assert.Equal(0, TestAudio.Apply([], 50, false));
        Assert.Equal(0, TestAudio.Apply([uint.MaxValue - 7], 50, true));
    }
}
