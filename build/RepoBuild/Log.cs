namespace RepoBuild;

internal sealed class Log : IDisposable
{
    private readonly string _path;
    private readonly StreamWriter _writer;
    private readonly object _gate = new();
    private int _errors;
    private int _warnings;

    public Log(string path)
    {
        _path = path;
        _writer = new StreamWriter(path, append: false, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
    }

    public void Info(string line) => Write(line, null);
    public void Banner(string line) => Write(line, ConsoleColor.Cyan);
    public void Success(string line) => Write(line, ConsoleColor.Green);
    public void Warn(string line) { lock (_gate) _warnings++; Write(line, ConsoleColor.Yellow); }
    public void Error(string line) { lock (_gate) _errors++; Write(line, ConsoleColor.Red); }

    public void Section(string title)
    {
        Banner(string.Empty);
        Banner(new string('#', 59));
        Banner(title);
        Banner(new string('#', 59));
    }

    public void Blocked(string title, IEnumerable<string> reasons)
    {
        string bar = new('#', 75);
        Error(string.Empty);
        Error(bar);
        Error(" " + title);
        int number = 0;
        foreach (string reason in reasons)
        {
            number++;
            string[] lines = reason.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            Error($"   {number}. {lines[0]}");
            foreach (string more in lines.Skip(1)) Error("      " + more.Trim());
        }
        Error(" Fix the numbered item(s) above, then run the same command again.");
        Error(bar);
        Error(string.Empty);
    }

    private void Write(string line, ConsoleColor? color)
    {
        lock (_gate)
        {
            try
            {
                ConsoleColor previous = Console.ForegroundColor;
                if (color is { } c) Console.ForegroundColor = c;
                Console.WriteLine(line);
                Console.ForegroundColor = previous;
            }
            catch (IOException)
            {
                Console.WriteLine(line);
            }
            _writer.WriteLine(line);
        }
    }

    public void Close(int exitCode, TimeSpan took, string name)
    {
        string label = exitCode != 0 || _errors > 0 ? "FAIL" : _warnings > 0 ? "WARN" : "OK";
        string detail = label switch { "FAIL" => $"exit code {exitCode}", "WARN" => $"{_warnings} warning line(s)", _ => "clean success" };
        lock (_gate) _writer.Dispose();
        string body = File.ReadAllText(_path);
        File.WriteAllText(_path, $"{label} - {detail} - {name} build {DateTime.Now:yyyy-MM-dd HH:mm:ss} ({(int)took.TotalMinutes}m{took.Seconds:D2}s){Environment.NewLine}{Environment.NewLine}{body}");
    }

    public void Dispose()
    {
        lock (_gate)
        {
            try { _writer.Dispose(); } catch (ObjectDisposedException) { }
        }
    }
}

internal sealed class BlockedException(string title, IReadOnlyList<string> reasons, int exitCode = 1) : Exception(title)
{
    public IReadOnlyList<string> Reasons { get; } = reasons;
    public int ExitCode { get; } = exitCode;
}
