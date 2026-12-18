using System.Runtime.InteropServices;
using System.Text;
using Sanitization.Core;
using Xunit;

namespace Sanitization.Tests;

public class GeneratedOutputTests
{
    private const string Bundle = "\"use strict\";\n(() => {\n  var __defProp = Object.defineProperty;\n  const s = { Subscription: S3.accounts.length ? \"Work\" : \"Personal\" };\n})();\n";
    private const string Plain = "const s = { Subscription: S7.accounts.length ? \"Work\" : \"Personal\" };\n";

    private static Task<ProjectScanResult> Scan(ProjectInfo p) => Scanner.ScanAsync(p, Fakes.Id, [], [], null, CancellationToken.None);

    private static string Hosts(int n) =>
        string.Join(",\n", Enumerable.Range(1, n).Select(i => $"\"n{i}.type.id\""));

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

    [Fact]
    public void Bundles_and_source_maps_are_recognised_but_plain_scripts_are_not()
    {
        Assert.True(Heuristics.IsGeneratedBundle("wwwroot/app.js", Bundle));
        Assert.True(Heuristics.IsGeneratedBundle("wwwroot/app.js", Plain + "//# sourceMappingURL=app.js.map\n"));
        Assert.True(Heuristics.IsGeneratedBundle("wwwroot/app.js.map", "{\"version\": 3, \"sources\": [], \"mappings\": \"AAAA\"}"));
        Assert.True(Heuristics.IsGeneratedBundle("dist/app.js", new string('a', 30000)));
        Assert.False(Heuristics.IsGeneratedBundle("src/app.js", Plain));
        Assert.False(Heuristics.IsGeneratedBundle("notes.md", Bundle));
        Assert.False(Heuristics.IsGeneratedBundle("data.map", "{\"version\": 3}"));
    }

    [Fact]
    public async Task Library_code_in_an_ignored_bundle_is_probably_fine_and_gets_deleted_not_moved_to_the_vault()
    {
        using var repo = new TestRepo();
        repo.Write(".gitignore", "wwwroot/\ndata.json\n");
        repo.Write("src/plain.js", Plain);
        repo.Commit("init");
        repo.Write("wwwroot/app.js", Bundle);
        repo.Write("wwwroot/app.js.map", "{\"version\": 3, \"sources\": [\n" + Hosts(20) + "\n], \"mappings\": \"AAAA\"}");
        repo.Write("data.json", "{\"servers\": [\n" + Hosts(20) + "\n]}");

        var r = await Scan(repo.Info);
        Assert.DoesNotContain(r.Findings, f => f.RelativePath.StartsWith("wwwroot/", StringComparison.Ordinal) && f.Category != Scanner.GeneratedBundleCategory);
        var row = Assert.Single(r.Findings, f => f.Category == Scanner.GeneratedBundleCategory);
        Assert.True(row.Severity == Severity.Low, row.Snippet);
        Assert.Equal(FixActions.DeleteFiles, row.Actions);
        Assert.Contains("wwwroot/app.js", row.Files);
        Assert.Contains(r.Findings, f => f.Category == "Captured network / customer data" && f.RelativePath == "data.json");
        Assert.Equal(Severity.Medium, Assert.Single(r.Findings, f => f.RelativePath == "src/plain.js").Severity);
    }

    [Fact]
    public async Task Your_user_path_in_a_bundle_still_counts()
    {
        using var repo = new TestRepo();
        repo.Write(".gitignore", "wwwroot/\n");
        repo.Commit("init");
        repo.Write("wwwroot/app.js", Bundle + "// built in " + Fakes.UserPath + "\n");

        var row = Assert.Single((await Scan(repo.Info)).Findings, f => f.Category == Scanner.GeneratedBundleCategory);
        Assert.True(row.Severity <= Severity.High);
    }

    [Fact]
    public async Task Saved_logs_in_an_ignored_logs_folder_are_folded_and_deleted()
    {
        using var repo = new TestRepo();
        repo.Write(".gitignore", "logs/\n");
        repo.Commit("init");
        repo.Write("logs/official-build.txt", "UI written to " + Fakes.UserPath);

        var r = await Scan(repo.Info);
        var row = Assert.Single(r.Findings, f => f.Category == Scanner.GeneratedLogsCategory);
        Assert.Equal(FixActions.DeleteFiles, row.Actions);
        var outcome = await Fixer.ApplyAsync(r.Project, [row], allowHistory: false, new UndoBatch(), null, CancellationToken.None);
        Assert.Empty(outcome.Errors);
        Assert.False(File.Exists(Path.Combine(repo.Path, "logs", "official-build.txt")));
    }

    [Fact]
    public async Task Untracked_notes_in_a_logs_folder_are_not_folded()
    {
        using var repo = new TestRepo();
        repo.Write("a.md", "x");
        repo.Commit("init");
        repo.Write("logs/notes.txt", "see " + Fakes.UserPath);

        Assert.DoesNotContain((await Scan(repo.Info)).Findings, f => f.Category == Scanner.GeneratedLogsCategory);
    }

    [Fact]
    public async Task Stale_program_in_a_build_output_folder_can_be_deleted()
    {
        using var repo = new TestRepo();
        repo.Write(".gitignore", "artifacts/\ncompiled/\n");
        repo.Commit("init");
        repo.WriteBytes("artifacts/publish/app.dll", FakeProgram(Path.Combine(repo.Path, @"src\obj\Release\app.pdb")));
        repo.WriteBytes("compiled/app.exe", FakeProgram(Path.Combine(repo.Path, @"src\obj\Release\app.pdb")));

        var r = await Scan(repo.Info);
        var stale = Assert.Single(r.Findings, f => f.Category == Scanner.ShippedPdbCategory && f.RelativePath == "artifacts/publish/app.dll");
        Assert.Equal(FixActions.DeleteFiles, stale.Actions);
        var kept = Assert.Single(r.Findings, f => f.Category == Scanner.ShippedPdbCategory && f.RelativePath == "compiled/app.exe");
        Assert.Equal(FixActions.None, kept.Actions);
        Assert.Contains("/PDBALTPATH", kept.NoFixReason);

        var outcome = await Fixer.ApplyAsync(r.Project, [stale], allowHistory: false, new UndoBatch(), null, CancellationToken.None);
        Assert.Empty(outcome.Errors);
        Assert.False(File.Exists(Path.Combine(repo.Path, "artifacts", "publish", "app.dll")));
        Assert.True(File.Exists(Path.Combine(repo.Path, "compiled", "app.exe")));
    }

    [Fact]
    public async Task Program_built_here_inside_an_installer_cabinet_is_found()
    {
        using var repo = new TestRepo();
        repo.Write(".gitignore", "compiled/\nartifacts/\n");
        repo.Commit("init");
        var work = Directory.CreateTempSubdirectory("msi-test").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(work, "app.exe"), FakeProgram(Path.Combine(repo.Path, @"src\obj\Release\app.pdb")));
            File.WriteAllBytes(Path.Combine(work, "clean.exe"), FakeProgram("app.pdb"));
            Directory.CreateDirectory(Path.Combine(repo.Path, "compiled"));
            Directory.CreateDirectory(Path.Combine(repo.Path, "artifacts"));
            MakeMsi(Path.Combine(repo.Path, "compiled", "Setup.msi"), MakeCab(work, "app.exe"));
            MakeMsi(Path.Combine(repo.Path, "artifacts", "Clean.msi"), MakeCab(work, "clean.exe"));
        }
        finally { Directory.Delete(work, recursive: true); }

        var r = await Scan(repo.Info);
        var row = Assert.Single(r.Findings, f => f.Category == Scanner.ShippedInstallerCategory);
        Assert.Equal("compiled/Setup.msi", row.RelativePath);
        Assert.Equal(Severity.Medium, row.Severity);
        Assert.Contains("app.exe debug record", row.Snippet);
        Assert.Equal(FixActions.None, row.Actions);
        Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "sanitize-msi-*"));
    }

    private static string MakeCab(string dir, string file)
    {
        var cab = Path.Combine(dir, file + ".cab");
        var r = Proc.RunAsync(Path.Combine(Environment.SystemDirectory, "makecab.exe"), dir, [Path.Combine(dir, file), cab]).GetAwaiter().GetResult();
        Assert.True(r.Ok, r.StdErr + r.StdOut);
        return cab;
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiOpenDatabaseW(string path, nint persist, out nint db);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiDatabaseOpenViewW(nint db, string query, out nint view);
    [DllImport("msi.dll")] private static extern uint MsiViewExecute(nint view, nint record);
    [DllImport("msi.dll")] private static extern nint MsiCreateRecord(uint fields);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiRecordSetStringW(nint record, uint field, string value);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiRecordSetStreamW(nint record, uint field, string path);
    [DllImport("msi.dll")] private static extern uint MsiViewModify(nint view, int mode, nint record);
    [DllImport("msi.dll")] private static extern uint MsiDatabaseCommit(nint db);
    [DllImport("msi.dll")] private static extern uint MsiCloseHandle(nint handle);

    private static void MakeMsi(string path, string cab)
    {
        Assert.Equal(0u, MsiOpenDatabaseW(path, 3, out var db));
        try
        {
            Assert.Equal(0u, MsiDatabaseOpenViewW(db, "SELECT `Name`, `Data` FROM `_Streams`", out var view));
            Assert.Equal(0u, MsiViewExecute(view, 0));
            var rec = MsiCreateRecord(2);
            Assert.Equal(0u, MsiRecordSetStringW(rec, 1, "media1.cab"));
            Assert.Equal(0u, MsiRecordSetStreamW(rec, 2, cab));
            Assert.Equal(0u, MsiViewModify(view, 1, rec));
            MsiCloseHandle(rec);
            MsiCloseHandle(view);
            Assert.Equal(0u, MsiDatabaseCommit(db));
        }
        finally { MsiCloseHandle(db); }
    }
}
