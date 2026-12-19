using System.Text;
using Sanitization.Comments;
using Xunit;

namespace Sanitization.Tests;

public class CommentCleanerTests
{
    private static string Clean(string file, string text) => Cleaner.Clean(text, Registry.For(file)!).Text;

    [Theory]
    [InlineData("a.cs", "var u = \"http://x\"; // gone\n", "var u = \"http://x\";\n")]
    [InlineData("a.cs", "var u = @\"c:\\\"; // gone\n", "var u = @\"c:\\\";\n")]
    [InlineData("a.cs", "var u = $\"{(a ? \"// in\" : \"b\")}\"; // gone\n", "var u = $\"{(a ? \"// in\" : \"b\")}\";\n")]
    [InlineData("a.cs", "var u = \"\"\"\n  // in \"x\"\n  \"\"\"; // gone\n", "var u = \"\"\"\n  // in \"x\"\n  \"\"\";\n")]
    [InlineData("a.cs", "var u = $$\"\"\"{ {{a}} // in \"\"\"; // gone\n", "var u = $$\"\"\"{ {{a}} // in \"\"\";\n")]
    [InlineData("a.cs", "var c = '\"'; /* gone */ var d = '\\'';\n", "var c = '\"';  var d = '\\'';\n")]
    [InlineData("a.cs", "#region It's // text\n#endif // gone\nx();\n", "#region It's // text\n#endif\nx();\n")]
    [InlineData("a.cs", "int a/*x*/b;\n", "int a b;\n")]
    [InlineData("a.js", "x = a / b; y = /[/*]\"/.test(s); // gone\n", "x = a / b; y = /[/*]\"/.test(s);\n")]
    [InlineData("a.js", "x = `// in ${f(`/* in */`)} //`; // gone\n", "x = `// in ${f(`/* in */`)} //`;\n")]
    [InlineData("a.js", "if (a) /\"/.test(b); // gone\n", "if (a) /\"/.test(b);\n")]
    [InlineData("a.tsx", "<p>Don't http://x</p>\n{/* gone */}\n", "<p>Don't http://x</p>\n")]
    [InlineData("a.py", "x = '#in' # gone\ny = f\"{x['a']:#x}\"\n", "x = '#in'\ny = f\"{x['a']:#x}\"\n")]
    [InlineData("a.py", "def f():\n    \"\"\"doc # in\"\"\"\n    # gone\n", "def f():\n    \"\"\"doc # in\"\"\"\n")]
    [InlineData("a.rs", "let c = 'a'; fn f<'a>() {} /* x /* y */ z */ let r = r#\"// \"in\"#; // gone\n", "let c = 'a'; fn f<'a>() {}  let r = r#\"// \"in\"#;\n")]
    [InlineData("a.cpp", "int n = 1'000; auto r = R\"x(// )\" )x\"; // gone\n", "int n = 1'000; auto r = R\"x(// )\" )x\";\n")]
    [InlineData("a.go", "//go:embed x\ns := `// in` // gone\n", "//go:embed x\ns := `// in`\n")]
    [InlineData("a.kt", "val s = \"${f(\"http://x\")}\" // gone\n", "val s = \"${f(\"http://x\")}\"\n")]
    [InlineData("a.sql", "select '--in', $$ -- in $$ -- gone\nfrom /*+ hint */ t;\n", "select '--in', $$ -- in $$\nfrom /*+ hint */ t;\n")]
    [InlineData("a.lua", "s = [[ --in ]] --[==[ gone\n ]] ]==]\nx = 1 -- gone\n", "s = [[ --in ]]\nx = 1\n")]
    [InlineData("a.hs", "f = a --> b\n{- x {- y -} -}\n{-# LANGUAGE X #-}\n-- gone\n", "f = a --> b\n{-# LANGUAGE X #-}\n")]
    [InlineData("a.vb", "s = \"it's\" ' gone\n", "s = \"it's\"\n")]
    [InlineData("a.css", "a{b:url(http://x/*y)} /* gone */\n", "a{b:url(http://x/*y)}\n")]
    [InlineData("a.toml", "a = '\\' # gone\nb = \"#in\"\n", "a = '\\'\nb = \"#in\"\n")]
    [InlineData("a.sh", "#!/bin/sh\n# gone\ncat <<EOF\n# in\nEOF\necho ${#x}\n", "#!/bin/sh\ncat <<EOF\n# in\nEOF\necho ${#x}\n")]
    [InlineData("a.yml", "# gone\nrun: |\n  # in\n  echo\nb: 'x # in' # gone\n", "run: |\n  # in\n  echo\nb: 'x # in'\n")]
    [InlineData("a.yml", "- uses: a/b@0123 # v4\n", "- uses: a/b@0123 # v4\n")]
    [InlineData("a.cmd", "REM gone\r\necho \"a & rem in\" & rem gone\r\nif 1==1 (\r\n  rem only\r\n)\r\n", "echo \"a & rem in\"\r\nif 1==1 (\r\n  rem only\r\n)\r\n")]
    [InlineData("a.xml", "<a b=\"--&gt;\"><!-- gone --><![CDATA[<!-- in -->]]></a>\n", "<a b=\"--&gt;\"><![CDATA[<!-- in -->]]></a>\n")]
    [InlineData("a.html", "<!-- gone --><!--[if IE]>x<![endif]-->\n<script>a = '//in'; // gone\n</script>\n", "<!--[if IE]>x<![endif]-->\n<script>a = '//in';\n</script>\n")]
    [InlineData("a.json", "{ // gone\n  \"u\": \"http://x\" /* gone */\n}\n", "{\n  \"u\": \"http://x\"\n}\n")]
    [InlineData("a.iss", "; gone\n[Run]\nA: \"; in\"\n[Code]\nx := '//in'; { gone } {$I y}\n", "[Run]\nA: \"; in\"\n[Code]\nx := '//in';  {$I y}\n")]
    [InlineData("a.ps1", "#requires -Version 5\n$a = 'x#in' <# gone #>\n$b = @'\n# in\n'@ # gone\n", "#requires -Version 5\n$a = 'x#in'\n$b = @'\n# in\n'@\n")]
    [InlineData("git-hooks/pre-commit", "#!/bin/sh\n# gone\nexit 0\n", "#!/bin/sh\nexit 0\n")]
    public void Comments_go_and_code_stays(string file, string before, string after) => Assert.Equal(after, Clean(file, before));

    [Theory]
    [InlineData("a.cs", "// Copyright 2026 Someone\n")]
    [InlineData("a.cs", "// SPDX-License-Identifier: MIT\n")]
    [InlineData("a.js", "/* eslint-disable no-x */\n")]
    [InlineData("a.py", "x = 1  # type: ignore\n")]
    [InlineData("a.sh", "# shellcheck disable=SC1090\n")]
    public void Comments_that_tools_or_licences_need_stay(string file, string text) => Assert.Equal(text, Clean(file, text));

    [Theory]
    [InlineData("a.cs", "var x = \"open\n// c\n")]
    [InlineData("a.js", "/* open\n")]
    [InlineData("a.xml", "<a><b></a><!-- c -->\n")]
    [InlineData("a.ps1", "if ( { # c\n")]
    public void A_file_that_does_not_parse_is_refused(string file, string text) => Assert.Throws<LexException>(() => Clean(file, text));

    [Fact]
    public void Blank_lines_collapse_to_one_everywhere() =>
        Assert.Equal("a();\n\nb();\n\nc();\n", Clean("a.cs", "a();\n\n\nb();\n\n// gone\n\nc();\n"));

    [Theory]
    [InlineData("a.cs", "\n\nx();   \n\n\n\ny();\t\n\n\n", "x();\n\ny();\n")]
    [InlineData("a.cs", "x();", "x();\n")]
    [InlineData("a.cs", "var s = @\"a  \n\n\n  b\";  \n", "var s = @\"a  \n\n\n  b\";\n")]
    [InlineData("a.cs", "var s = \"\"\"\n  a  \n\n\n  \"\"\";\n", "var s = \"\"\"\n  a  \n\n\n  \"\"\";\n")]
    [InlineData("a.js", "x = `a  \n\n\nb`;  \n", "x = `a  \n\n\nb`;\n")]
    [InlineData("a.py", "s = \"\"\"a  \n\n\n\"\"\"\n\n\n\n\ndef f():\n    x = 1\n\n\n    y = 2\n", "s = \"\"\"a  \n\n\n\"\"\"\n\n\ndef f():\n    x = 1\n\n    y = 2\n")]
    [InlineData("a.sh", "cat <<EOF\na  \n\n\nEOF\n\n\necho  \n", "cat <<EOF\na  \n\n\nEOF\n\necho\n")]
    [InlineData("a.sh", "echo a \\\n\n\necho b\n", "echo a \\\n\n\necho b\n")]
    [InlineData("a.yml", "run: |\n  a  \n\n\n  b\nc: 1  \n", "run: |\n  a  \n\n\n  b\nc: 1\n")]
    [InlineData("a.cmd", "set X=a  \r\n\r\n\r\necho %X%\r\n", "set X=a  \r\n\r\necho %X%\r\n")]
    [InlineData("a.ini", "[a]\nb = c  \n\n\nd = e\n", "[a]\nb = c  \n\nd = e\n")]
    [InlineData("a.xml", "<a>\n  <b>t  \n\n\n  u</b>  \n\n\n</a>\n", "<a>\n  <b>t  \n\n\n  u</b>\n\n</a>\n")]
    [InlineData("a.html", "<pre>a  \n\n\nb</pre>  \n", "<pre>a  \n\n\nb</pre>\n")]
    [InlineData("a.ps1", "$s = @\"\na  \n\n\n\"@  \n\n\n$t = 1\n", "$s = @\"\na  \n\n\n\"@\n\n$t = 1\n")]
    [InlineData("a.xml", "<a xml:space=\"preserve\">\n\n\n\t<b>x</b>  \n</a>", "<a xml:space=\"preserve\">\n\n\n\t<b>x</b>  \n</a>")]
    [InlineData("a.cs", "var s = \"# SIG # Begin signature block\";  \n", "var s = \"# SIG # Begin signature block\";\n")]
    public void Spacing_is_tidied_but_strings_stay_exact(string file, string before, string after) => Assert.Equal(after, Clean(file, before));

    [Fact]
    public void A_signed_script_is_never_touched() =>
        Assert.Throws<LexException>(() => Clean("a.ps1", "# gone\nx\n# SIG # Begin signature block\n# abc\n# SIG # End signature block\n"));

    [Fact]
    public void Every_change_is_listed_for_the_preview()
    {
        var result = Cleaner.Clean("x();  // gone\n\n\n// gone too\ny();  \n", Registry.For("a.cs")!);
        Assert.Equal("x();\n\ny();\n", result.Text);
        Assert.Equal(2, result.Comments);
        Assert.Contains(result.Edits, e => e is { Line: 1, Kind: EditKind.Comment, After: "x();" });
        Assert.Contains(result.Edits, e => e is { Line: 3, Kind: EditKind.BlankLine });
        Assert.Contains(result.Edits, e => e is { Line: 4, Kind: EditKind.CommentLine, Before: "// gone too" });
        Assert.Contains(result.Edits, e => e is { Line: 5, Kind: EditKind.Spaces, After: "y();" });
    }

    [Fact]
    public void A_build_sentinel_tag_keeps_its_comment() =>
        Assert.Equal("// TAG_01 why\nx();\n", Cleaner.Clean("// TAG_01 why\n// other\nx();\n", Registry.For("a.cs")!, ["TAG_01"]).Text);

    [Theory]
    [InlineData("docs/a.cs")]
    [InlineData("README.md")]
    [InlineData("lib/x.min.js")]
    [InlineData("node_modules/a/b.js")]
    public void Docs_and_vendored_files_are_skipped(string path) => Assert.True(Registry.IsSkipped(path));

    private static (int Exit, string Output) Run(string root, string input)
    {
        var o = new StringWriter();
        return (new App(root, new StringReader(input), o, true).Run(), o.ToString());
    }

    [Fact]
    public void Lists_first_then_asks_and_only_yes_changes_files()
    {
        using var repo = new TestRepo();
        repo.Write("old.cs", "// committed\nx();\n");
        repo.Commit("first");
        repo.Write("new.cs", "// fresh\ny();\n");

        var no = Run(repo.Path, "n\n");
        Assert.Equal(2, no.Exit);
        Assert.Contains("1: // fresh", no.Output);
        Assert.DoesNotContain("// committed", no.Output);
        Assert.Equal(2, Run(repo.Path, "").Exit);
        Assert.Contains("// fresh", File.ReadAllText(Path.Combine(repo.Path, "new.cs")));

        var yes = Run(repo.Path, "maybe\ny\n");
        Assert.Equal(0, yes.Exit);
        Assert.Contains("re-read", yes.Output);
        Assert.Equal("y();\n", File.ReadAllText(Path.Combine(repo.Path, "new.cs")));
        Assert.Contains("// committed", File.ReadAllText(Path.Combine(repo.Path, "old.cs")));

        repo.Commit("second");
        Assert.Equal(0, Run(repo.Path, "y\n").Exit);
        Assert.Equal("x();\n", File.ReadAllText(Path.Combine(repo.Path, "old.cs")));
    }

    [Fact]
    public void Preview_shows_everything_and_changes_nothing()
    {
        using var repo = new TestRepo();
        repo.Write("a.cs", "x();  // gone\n\n\n\ny();   \n");
        var page = Path.Combine(repo.Path, "..", Path.GetFileName(repo.Path) + "-page");
        var o = new StringWriter();
        var app = new App(repo.Path, new StringReader("y\n"), o, true, new Options(Preview: true, PageFolder: page));
        Assert.Equal(0, app.Run());
        Assert.Equal("x();  // gone\n\n\n\ny();   \n", File.ReadAllText(Path.Combine(repo.Path, "a.cs")));
        Assert.Contains("1: // gone", o.ToString());
        Assert.Contains("BLANK    empty line(s) removed: 3-4", o.ToString());
        Assert.Contains("SPACES   spaces removed at the end of line(s): 5", o.ToString());
        Assert.Contains("nothing was changed", o.ToString());
        var html = File.ReadAllText(app.PagePath!);
        Assert.Contains("PREVIEW ONLY", html);
        Assert.Contains("// gone", html);
        Directory.Delete(page, true);
    }

    [Fact]
    public void Keeps_the_byte_order_mark_and_line_endings()
    {
        using var repo = new TestRepo();
        repo.WriteBytes("a.cs", [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("// c\r\nx();\r\n")]);
        Assert.Equal(0, Run(repo.Path, "y").Exit);
        Assert.Equal([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("x();\r\n")], File.ReadAllBytes(Path.Combine(repo.Path, "a.cs")));
    }
}
