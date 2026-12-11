using System.Text;
using Sanitization.Comments;

Console.OutputEncoding = new UTF8Encoding(false);
if (args.Length > 0)
{
    Console.WriteLine("""
        remove-comments takes no arguments. Run it inside a git project (or double-click developer_tools\Find_and_Remove_Comments.cmd):
        it lists every code comment in your uncommitted files (the whole project when nothing is uncommitted), asks y/n, then removes them.
        Docs are never touched. Comments that tools or licences need are kept. A file it cannot read safely is skipped and named.
        Without a person at the keyboard it lists and stops; pipe y into it to remove.
        Exit codes: 0 = done or already clean, 1 = something was skipped or failed, 2 = answered n.
        """);
    return args[0] is "help" or "--help" or "-h" or "/?" ? 0 : 1;
}
try
{
    var top = App.GitAt(Environment.CurrentDirectory, "rev-parse", "--show-toplevel") is [var line, ..] ? line.Trim() : null;
    if (top is null)
    {
        Console.Error.WriteLine("ERROR    this folder is not inside a git project");
        return 1;
    }
    return new App(top, Console.In, Console.Out, Console.IsOutputRedirected).Run();
}
catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
{
    Console.Error.WriteLine("ERROR    " + e.Message);
    return 1;
}
