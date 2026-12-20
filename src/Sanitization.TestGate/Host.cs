using System.Diagnostics;
using System.Text;

namespace Sanitization.TestGate;

public sealed class Host
{
    private readonly string _root;
    private readonly List<Check> _checks;
    private readonly object _gate = new();
    private readonly StreamWriter _log;
    private readonly StreamWriter _full;
    private nint _job;
    private volatile bool _frozen;
    private volatile bool _stopRequested;
    private int _done;
    private int _units;

    public RunState State { get; }

    public Host(string root, List<Check> checks)
    {
        _root = root;
        _checks = checks;
        Directory.CreateDirectory(Gate.RunFolder(root));
        _log = new StreamWriter(new FileStream(Gate.LogPath(root), FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), new UTF8Encoding(false)) { AutoFlush = true };
        _full = new StreamWriter(new FileStream(Gate.FullLogPath(root), FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), new UTF8Encoding(false)) { AutoFlush = true };
        State = new RunState
        {
            Project = Path.GetFileName(root.TrimEnd('\\', '/')), Root = root, Pid = Environment.ProcessId, CheckCount = checks.Count, StartedUtc = DateTime.UtcNow,
        };
        Save();
    }

    public void Log(string line)
    {
        lock (_gate) _log.WriteLine(line);
        lock (_gate) _full.WriteLine(line);
    }

    private void Save()
    {
        lock (_gate) Gate.Save(State);
    }

    public void RequestStop() => _stopRequested = true;

    public List<uint> TestProcesses() => Native.Members(_job);

    public int Run()
    {
        Log($"START    {State.Project}: {_checks.Count} check(s). Overlay on the second screen; tests run at low priority.");
        _units = Math.Max(1, _checks.Count);
        var watcher = new Thread(Watch) { IsBackground = true };
        watcher.Start();
        var exit = Exit.Passed;
        try
        {
            for (var i = 0; i < _checks.Count && !_stopRequested; i++)
            {
                State.CheckIndex = i + 1;
                State.Check = _checks[i].Title;
                State.Current = "";
                Save();
                Log($"CHECK    {i + 1}/{_checks.Count} {_checks[i].Title}");
                var code = _checks[i].IsDotnetTest ? DotnetTest(_checks[i]) : Generic(_checks[i]);
                if (_stopRequested) break;
                Log(code == 0 ? $"OK       {_checks[i].Title}" : $"FAILED   {_checks[i].Title} (exit {code})");
                if (code != 0) exit = Exit.Failed;
                _done = i + 1;
                Progress();
            }
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log("ERROR    " + e.Message);
            exit = Exit.Error;
        }
        if (_stopRequested)
        {
            Native.Kill(_job);
            Gate.SetStopped(State.Root);
            exit = Exit.Stopped;
        }
        State.Phase = exit switch { Exit.Passed => "passed", Exit.Failed => "failed", Exit.Stopped => "stopped", _ => "error" };
        State.ExitCode = exit;
        State.EndedUtc = DateTime.UtcNow;
        if (exit == Exit.Passed) State.Percent = 100;
        Log($"RESULT   {State.Phase.ToUpperInvariant()} | passed={State.Passed} | failed={State.Failed} | skipped={State.Skipped} | seconds={(int)(State.EndedUtc.Value - State.StartedUtc).TotalSeconds}");
        Save();
        return exit;
    }

    public static bool InheritedBuildSetting(string key) =>
        key.StartsWith("MSBuild", StringComparison.OrdinalIgnoreCase) || key.Equals("DOTNET_HOST_PATH", StringComparison.OrdinalIgnoreCase)
        || key.Equals("VSTEST_HOST_DEBUG", StringComparison.OrdinalIgnoreCase) || key.StartsWith("_MSBUILD", StringComparison.OrdinalIgnoreCase);

    public static TimeSpan HangLimit() =>
        int.TryParse(Environment.GetEnvironmentVariable("TESTGATE_HANG_MINUTES"), out var m) && m > 0 ? TimeSpan.FromMinutes(m) : TimeSpan.FromMinutes(10);

    private void Watch()
    {
        while (!State.Final)
        {
            if (Gate.Stop(State.Root) is not null && !_stopRequested) { _stopRequested = true; Log("STOP     the user pressed Stop"); }
            if (_stopRequested) Native.Kill(_job);
            var paused = Gate.IsPaused(State.Root);
            if (paused != _frozen)
            {
                _frozen = paused;
                Native.Freeze(_job, paused);
                State.Phase = paused ? "paused" : "running";
                Log(paused ? $"PAUSED   by the user at {DateTime.Now:HH:mm}. The tests are frozen until they press Play." : $"RESUMED  at {DateTime.Now:HH:mm}");
                Save();
            }
            Thread.Sleep(200);
        }
    }

    private void Progress()
    {
        var withinCheck = State.Total > 0 ? Math.Min(1.0, (State.Passed + State.Failed + State.Skipped - _before) / (double)State.Total) : 0;
        State.Percent = (int)Math.Clamp((_done + (_done < _checks.Count ? withinCheck : 0)) * 100.0 / _units, 0, 100);
        Save();
    }

    private int _before;

    private static readonly HashSet<string> TestOnlyWithValue = new(StringComparer.OrdinalIgnoreCase) { "--filter", "--logger", "-l", "--settings", "-s", "--collect", "--results-directory", "-d", "--diag", "--blame-hang-timeout", "--blame-crash-dump-type", "--blame-hang-dump-type", "--test-adapter-path", "-a" };

    public static List<string> BuildArgs(IReadOnlyList<string> testArgs)
    {
        var result = new List<string>();
        for (var i = 0; i < testArgs.Count; i++)
        {
            var a = testArgs[i];
            if (a == "--") break;
            if (TestOnlyWithValue.Contains(a)) { i++; continue; }
            if (a.StartsWith("--blame", StringComparison.OrdinalIgnoreCase) || a.Equals("--no-build", StringComparison.OrdinalIgnoreCase) || a.Equals("--list-tests", StringComparison.OrdinalIgnoreCase)) continue;
            result.Add(a);
        }
        return result;
    }

    private int DotnetTest(Check check)
    {
        var common = BuildArgs(check.Run.Skip(2).ToList());
        State.Current = "building";
        Save();
        var build = new List<string> { "dotnet", "build" };
        build.AddRange(common);
        if (!common.Contains("--nologo")) build.Add("--nologo");
        var code = Execute(build, null);
        if (code != 0 || _stopRequested) return code;
        var list = new List<string> { "dotnet", "test" };
        list.AddRange(common);
        list.AddRange(["--no-build", "--list-tests"]);
        var lines = new List<string>();
        State.Current = "counting tests";
        Save();
        Execute(list, lines.Add);
        _before = State.Passed + State.Failed + State.Skipped;
        State.Total = OutputParser.CountListed(lines);
        Log($"TOTAL    {State.Total} test(s) in this check");
        var run = new List<string>(check.Run);
        if (!run.Contains("--no-build")) run.Add("--no-build");
        run.AddRange(["--logger", "console;verbosity=normal"]);
        return Execute(run, null, parse: true);
    }

    private int Generic(Check check)
    {
        _before = State.Passed + State.Failed + State.Skipped;
        State.Total = 0;
        return Execute(check.Run, null, parse: true);
    }

    private int Execute(List<string> command, Action<string>? collect, bool parse = false)
    {
        var info = new ProcessStartInfo(command[0])
        {
            WorkingDirectory = _root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in command.Skip(1)) info.ArgumentList.Add(a);
        foreach (var key in info.Environment.Keys.Where(InheritedBuildSetting).ToList()) info.Environment.Remove(key);
        info.Environment["TESTGATE"] = "1";
        info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        info.Environment["DOTNET_NOLOGO"] = "1";
        info.Environment["PYTHONUNBUFFERED"] = "1";
        info.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        _job = _job == 0 ? Native.NewJob() : _job;
        using var p = Process.Start(info) ?? throw new InvalidOperationException("could not start " + command[0]);
        Native.Assign(_job, p.Handle);
        p.StandardInput.Close();
        var parser = new OutputParser();
        var basePassed = State.Passed;
        var baseFailed = State.Failed;
        var baseSkipped = State.Skipped;
        var tail = new Queue<string>();
        var lastOutput = DateTime.UtcNow;
        void Line(string? line)
        {
            if (line is null) return;
            lastOutput = DateTime.UtcNow;
            lock (_gate)
            {
                _full.WriteLine(line);
                tail.Enqueue(line);
                if (tail.Count > 30) tail.Dequeue();
            }
            collect?.Invoke(line);
            if (!parse) return;
            bool counted;
            string? important;
            lock (parser) counted = parser.Feed(line, out important);
            if (important is not null) lock (_gate) _log.WriteLine(important);
            if (!counted) return;
            State.Passed = basePassed + parser.Passed;
            State.Failed = baseFailed + parser.Failed;
            State.Skipped = baseSkipped + parser.Skipped;
            State.Current = parser.Current;
            if (parser.Failures.Count > 0) State.Failures = [.. State.Failures.Union(parser.Failures).Take(50)];
            Progress();
        }
        p.OutputDataReceived += (_, e) => Line(e.Data);
        p.ErrorDataReceived += (_, e) => Line(e.Data);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        var limit = HangLimit();
        while (!p.WaitForExit(1000))
        {
            if (_frozen) { lastOutput = DateTime.UtcNow; continue; }
            if (DateTime.UtcNow - lastOutput < limit) continue;
            var last = string.IsNullOrEmpty(State.Current) ? "(no test name seen)" : State.Current;
            var message = $"HUNG     no output for {(int)limit.TotalMinutes} minutes; stopped. Last test seen: {last}";
            Log(message);
            State.Failures = [.. State.Failures.Append($"HUNG after {last}: no output for {(int)limit.TotalMinutes} minutes").Take(50)];
            State.Failed++;
            Native.Kill(_job);
            p.WaitForExit();
            return 1;
        }
        p.WaitForExit();
        if (_stopRequested) return -1;
        if (p.ExitCode != 0 && parser.Failed == 0)
            lock (_gate)
            {
                _log.WriteLine($"  OUTPUT   last lines of \"{string.Join(' ', command)}\" (full log: {Gate.FullLogPath(_root)}):");
                foreach (var t in tail) _log.WriteLine("      " + t);
            }
        return p.ExitCode;
    }
}
