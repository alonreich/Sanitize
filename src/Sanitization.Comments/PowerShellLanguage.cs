using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Sanitization.Comments;

public sealed partial class PowerShellLanguage : Language, IDisposable
{
    private const string Script =
        "$ErrorActionPreference='Stop';$o=[Console]::Out;while($null -ne ($l=[Console]::In.ReadLine())){$t=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($l));" +
        "$k=$null;$e=$null;[void][Management.Automation.Language.Parser]::ParseInput($t,[ref]$k,[ref]$e);$b=New-Object Text.StringBuilder;" +
        "if($e.Count){[void]$b.Append('E').Append($e[0].Extent.StartLineNumber)}else{foreach($x in $k){[void]$b.Append($x.Kind).Append(',').Append($x.Extent.StartOffset).Append(',').Append($x.Extent.EndOffset).Append(';')}};" +
        "$o.WriteLine($b.ToString());$o.Flush()}";

    [GeneratedRegex(@"^#(?:requires\b|\s*SIG\s*#|\s*End signature block)", RegexOptions.IgnoreCase)]
    private static partial Regex Signature();

    private Process? _process;

    public override List<Span> Find(string text) => Tokens(text).Where(x => x.Kind == "Comment").Select(x => new Span(x.Start, x.End)).ToList();

    public override List<Span> Literals(string text) =>
        Tokens(text).Where(x => x.Kind.Contains("String", StringComparison.Ordinal)).Select(x => new Span(x.Start, x.End)).Where(x => Spans(text, x)).ToList();

    public override bool IsFunctional(string text, Span c) => Signature().IsMatch(text.AsSpan(c.Start, c.End - c.Start));

    public override void Verify(string before, string after)
    {
        if (!Code(before).SequenceEqual(Code(after))) throw new LexException("removing comments would change the PowerShell code");
    }

    private List<string> Code(string text)
    {
        var result = new List<string>();
        foreach (var (kind, start, end) in Tokens(text))
        {
            if (kind is "Comment" or "EndOfInput" || kind is "NewLine" or "LineContinuation" && (result.Count == 0 || result[^1] == "NewLine")) continue;
            result.Add(kind is "NewLine" or "LineContinuation" ? "NewLine" : kind + "|" + text[start..end]);
        }
        while (result.Count > 0 && result[^1] == "NewLine") result.RemoveAt(result.Count - 1);
        return result;
    }

    private List<(string Kind, int Start, int End)> Tokens(string text)
    {
        _process ??= Start("pwsh") ?? Start("powershell") ?? throw new LexException("PowerShell was not found");
        _process.StandardInput.WriteLine(Convert.ToBase64String(Encoding.UTF8.GetBytes(text)));
        _process.StandardInput.Flush();
        var line = _process.StandardOutput.ReadLine() ?? throw new LexException("the PowerShell parser stopped");
        if (line.StartsWith('E') && int.TryParse(line.AsSpan(1), out var bad)) throw new LexException($"line {bad}: PowerShell does not parse");
        return line.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split(',')).Select(f => (f[0], int.Parse(f[1]), int.Parse(f[2]))).ToList();
    }

    private static Process? Start(string exe)
    {
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true };
        foreach (var a in (string[])["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", Script]) info.ArgumentList.Add(a);
        try { return Process.Start(info); }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    public void Dispose()
    {
        if (_process is null) return;
        _process.StandardInput.Close();
        if (!_process.WaitForExit(3000)) _process.Kill(true);
        _process.Dispose();
        _process = null;
    }
}
