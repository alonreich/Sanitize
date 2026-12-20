using System;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace Sanitization.Tests;

public sealed class WindowSettingsFileTests
{
    private static string Root()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "build", "RepoBuild", "Release.cs"))) return d.FullName;
        throw new InvalidOperationException("Repository root not found.");
    }

    [Fact]
    public void Every_clean_tree_check_of_the_release_ignores_the_test_window_file()
    {
        var release = File.ReadAllText(Path.Combine(Root(), "build", "RepoBuild", "Release.cs"));
        var checks = Regex.Matches(release, "\"status\", \"--porcelain\"[^)]*\\)").Count;
        var excluded = Regex.Matches(release, "\"status\", \"--porcelain\"[^)]*:\\(exclude\\)developer_tools/test-window\\.json").Count;
        Assert.True(checks >= 2);
        Assert.Equal(checks, excluded);
        Assert.Contains("string? kept = File.Exists(window)", release);
    }

    [Fact]
    public void Agents_are_told_to_commit_the_test_window_file_and_never_revert_it()
    {
        var shared = File.ReadAllText(Path.Combine(Root(), "docs", "agents", "AGENTS.shared.md"));
        Assert.Contains("`developer_tools/test-window.json`", shared);
        Assert.Contains("commit it with your work, never revert it", shared);
    }
}
