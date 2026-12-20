using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sanitization.TestGate;

public static class Exit
{
    public const int Passed = 0;
    public const int Failed = 1;
    public const int Error = 2;
    public const int Missing = 3;
    public const int Stopped = 4;
    public const int Waiting = 5;
}

public sealed class RunState
{
    public string Project { get; set; } = "";
    public string Root { get; set; } = "";
    public int Pid { get; set; }
    public string Phase { get; set; } = "starting";
    public string Check { get; set; } = "";
    public int CheckIndex { get; set; }
    public int CheckCount { get; set; }
    public string Current { get; set; } = "";
    public int Passed { get; set; }
    public int Failed { get; set; }
    public int Skipped { get; set; }
    public int Total { get; set; }
    public int Percent { get; set; }
    public List<string> Failures { get; set; } = [];
    public DateTime StartedUtc { get; set; }
    public DateTime? EndedUtc { get; set; }
    public int ExitCode { get; set; } = -1;

    [JsonIgnore]
    public bool Final => Phase is "passed" or "failed" or "stopped" or "error";
}

public sealed class StopNote
{
    public DateTime AtUtc { get; set; }
    public DateTime UntilUtc { get; set; }
    public List<string> Pending { get; set; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(RunState))]
[JsonSerializable(typeof(StopNote))]
[JsonSerializable(typeof(OverlaySettings))]
internal sealed partial class GateJson : JsonSerializerContext;

public static class Gate
{
    public static readonly TimeSpan StopLasts = TimeSpan.FromHours(12);

    public static string Home => Environment.GetEnvironmentVariable("TESTGATE_HOME") is { Length: > 0 } h
        ? h
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TestGate");

    public static string PauseFile(string root) => Path.Combine(RunFolder(root), "paused");

    public static string StopFile(string root) => Path.Combine(RunFolder(root), "stopped.json");

    public static string ProjectName(string root) => Path.GetFileName(Path.GetFullPath(root).TrimEnd('\\', '/'));

    public static string RunFolder(string root)
    {
        var full = Path.GetFullPath(root).TrimEnd('\\', '/');
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full.ToLowerInvariant())))[..8];
        return Path.Combine(Home, "runs", Path.GetFileName(full) + "-" + hash);
    }

    public static string StatePath(string root) => Path.Combine(RunFolder(root), "state.json");

    public static string LogPath(string root) => Path.Combine(RunFolder(root), "run.log");

    public static string FullLogPath(string root) => Path.Combine(RunFolder(root), "full.log");

    public static bool IsPaused(string root) => File.Exists(PauseFile(root));

    public static void SetPaused(string root, bool paused)
    {
        Directory.CreateDirectory(RunFolder(root));
        if (paused) File.WriteAllText(PauseFile(root), DateTime.UtcNow.ToString("O"));
        else if (File.Exists(PauseFile(root))) File.Delete(PauseFile(root));
    }

    public static StopNote? Stop(string root)
    {
        if (!File.Exists(StopFile(root))) return null;
        try
        {
            var note = JsonSerializer.Deserialize(File.ReadAllText(StopFile(root)), GateJson.Default.StopNote);
            if (note is null || note.UntilUtc <= DateTime.UtcNow) { Allow(root); return null; }
            return note;
        }
        catch (Exception e) when (e is JsonException or IOException) { return null; }
    }

    public static void SetStopped(string root)
    {
        var note = Stop(root) ?? new StopNote { AtUtc = DateTime.UtcNow, UntilUtc = DateTime.UtcNow + StopLasts };
        var project = ProjectName(root);
        if (!note.Pending.Contains(project, StringComparer.OrdinalIgnoreCase)) note.Pending.Add(project);
        Write(StopFile(root), JsonSerializer.Serialize(note, GateJson.Default.StopNote));
    }

    public static void Allow(string root)
    {
        if (File.Exists(StopFile(root))) File.Delete(StopFile(root));
        SetPaused(root, false);
    }

    public static RunState? Read(string root)
    {
        var path = StatePath(root);
        for (var i = 0; i < 5; i++)
        {
            try { return File.Exists(path) ? JsonSerializer.Deserialize(File.ReadAllText(path), GateJson.Default.RunState) : null; }
            catch (Exception e) when (e is IOException or JsonException) { Thread.Sleep(50); }
        }
        return null;
    }

    public static void Save(RunState state) => Write(StatePath(state.Root), JsonSerializer.Serialize(state, GateJson.Default.RunState));

    public static bool Alive(RunState? s)
    {
        if (s is null || s.Final || s.Pid <= 0) return false;
        try
        {
            using var p = Process.GetProcessById(s.Pid);
            return !p.HasExited && p.ProcessName.StartsWith("test-gate", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    public static List<RunState> Running()
    {
        var folder = Path.Combine(Home, "runs");
        if (!Directory.Exists(folder)) return [];
        var list = new List<RunState>();
        foreach (var dir in Directory.GetDirectories(folder))
        {
            var file = Path.Combine(dir, "state.json");
            if (!File.Exists(file)) continue;
            try
            {
                var s = JsonSerializer.Deserialize(File.ReadAllText(file), GateJson.Default.RunState);
                if (Alive(s)) list.Add(s!);
            }
            catch (Exception e) when (e is IOException or JsonException) { }
        }
        return list;
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Environment.ProcessId + ".tmp";
        File.WriteAllText(temp, text);
        for (var i = 0; ; i++)
        {
            try { File.Move(temp, path, true); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < 20) { Thread.Sleep(25); }
        }
    }

    public static string StopMessage(StopNote note)
    {
        var at = note.AtUtc.ToLocalTime().ToString("HH:mm");
        var pending = note.Pending.Count > 0 ? string.Join(", ", note.Pending) : "this project";
        return $"""
            STOPPED BY THE USER at {at}. They pressed Stop on this project's test overlay (they are probably playing a game). Other projects are not affected.
            FOR AI AGENTS:
              - Do NOT run tests, dev_build.cmd, build.cmd or any check again until the user says so.
              - Keep working on the task without tests.
              - Before you finish, tell the user in plain words: "Tests have NOT been run yet for: {pending}. Say 'run the tests' when you are ready."
              - When the user says so: run "developer_tools\Run_Tests.cmd allow", then "developer_tools\Run_Tests.cmd".
            (This block clears itself at {note.UntilUtc.ToLocalTime():HH:mm} on {note.UntilUtc.ToLocalTime():ddd}, 12 hours after Stop.)
            """;
    }
}
