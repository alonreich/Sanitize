using System.Text;
using Sanitization.Comments;

Console.OutputEncoding = new UTF8Encoding(false);
var words = args.Select(a => a.ToLowerInvariant()).ToList();
if (words.Any(w => w is "help" or "--help" or "-h" or "/?") || words.Except(["preview", "--ai", "--all"]).Any())
{
    Console.WriteLine("""
        remove-comments: removes code comments AND tidies spacing (extra empty lines, spaces at line ends, the final line break), in one go.
        Run it inside a git project (or double-click developer_tools\Find_and_Remove_Comments.cmd).
        Scope: your uncommitted files; the whole project when nothing is uncommitted (or with --all).

          remove-comments                 list, open a preview page (when a person runs it), ask y/n, then change the files
          remove-comments preview         VIEW ONLY for people: opens the preview page in the browser, changes nothing
          remove-comments preview --ai    VIEW ONLY for AI agents: the full list as text, changes nothing, opens nothing
          add --all to any of them        look at the whole project, not only uncommitted files

        Docs are never touched. Comments that tools or licences need are kept. Strings and here-documents are never changed.
        A file it cannot prove safe is skipped and named. Pipe y into it to apply without a person at the keyboard.
        Exit codes: 0 = done, clean, or preview shown; 1 = something was skipped or failed; 2 = answered n.
        """);
    return words.Any(w => w is "help" or "--help" or "-h" or "/?") ? 0 : 1;
}
try
{
    var top = App.GitAt(Environment.CurrentDirectory, "rev-parse", "--show-toplevel") is [var line, ..] ? line.Trim() : null;
    if (top is null)
    {
        Console.Error.WriteLine("ERROR    this folder is not inside a git project");
        return 1;
    }
    var preview = words.Contains("preview");
    var ai = words.Contains("--ai") || Console.IsOutputRedirected && !preview;
    var options = new Options(Preview: preview, All: words.Contains("--all"), OpenPage: !ai && !Console.IsOutputRedirected);
    return new App(top, Console.In, Console.Out, Console.IsOutputRedirected, options).Run();
}
catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
{
    Console.Error.WriteLine("ERROR    " + e.Message);
    return 1;
}
