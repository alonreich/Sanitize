using System.Text.RegularExpressions;

namespace Sanitization.Comments;

public static partial class Registry
{
    private static readonly (string, string)[] Star = [("/*", "*/")];

    public static readonly Syntax PascalSyntax = new()
    {
        Line = ["//"], Block = [("{", "}"), ("(*", "*)")], Doubled = "'",
        Functional = (t, c) => Language.At(t, c.Start, "{$") || Language.At(t, c.Start, "{#") || Language.At(t, c.Start, "(*$"),
    };

    private static readonly Syntax CLike = new() { Line = ["//"], Block = Star, Escaped = "\"'" };
    private static readonly Syntax Script = CLike with
    {
        EscapedMultiLine = "`", Hole = ["${"], HoleIn = "`", Slashes = true,
        Functional = (t, c) => Language.At(t, c.Start, "/*!") || Language.At(t, c.Start, "/**") && t.Contains("@ts-check", StringComparison.Ordinal),
    };
    private static readonly Syntax Hash = new() { Line = ["#"], Escaped = "\"'" };

    public static readonly Language JavaScript = new CodeLanguage(Script);
    public static readonly Language Css = new CodeLanguage(new Syntax { Block = Star, Escaped = "\"'", CssUrl = true, Functional = (t, c) => Language.At(t, c.Start, "/*!") });
    public static readonly Language Scss = new CodeLanguage(new Syntax { Line = ["//"], Block = Star, Escaped = "\"'", CssUrl = true, Functional = (t, c) => Language.At(t, c.Start, "/*!") });
    internal static readonly Language PhpCode = new CodeLanguage(new Syntax
    {
        Line = ["//", "#"], Block = Star, EscapedMultiLine = "\"'`", LineOk = (t, i) => !Language.At(t, i, "#["),
    });

    private static readonly Language CSharp = new CSharpLanguage();
    private static readonly Language Xml = new XmlLanguage();
    private static readonly Language Html = new HtmlLanguage();
    private static readonly Language Json = new JsonLanguage();
    private static readonly Language HashLines = new LineLanguage(new LineRules { Tidy = Tidy.BlankOnly });
    private static readonly Language IniLines = new LineLanguage(new LineRules { Marks = [";", "#"], Tidy = Tidy.BlankOnly });
    private static readonly Language Shell = new LineLanguage(new LineRules { ShellQuotes = true, Heredocs = true });

    private static readonly Dictionary<string, Language> ByExtension = Build(
        ("cs csx cake", CSharp),
        ("js mjs cjs es6 ts mts cts", JavaScript),
        ("jsx tsx", new CodeLanguage(Script with { Jsx = true })),
        ("c h cc cpp cxx c++ hh hpp hxx inl ipp tpp ino cu cuh mm rc", new CodeLanguage(new Syntax
        {
            Line = ["//"], Block = Star, Escaped = "\"", Tick = true, CppRaw = true, ContinuedLine = true,
        })),
        ("java proto thrift fbs sol glsl vert frag geom comp hlsl fx metal wgsl vala as d prisma", new CodeLanguage(CLike with { Triple = "\"" })),
        ("kt kts scala sc", new CodeLanguage(CLike with { Nested = true, Escaped = "\"", Tick = true, Triple = "\"", TripleNoEscape = true, Hole = ["${"], HoleIn = "\"" })),
        ("swift", new CodeLanguage(CLike with { Nested = true, Escaped = "\"", Triple = "\"", SwiftRaw = true, Hole = ["\\("], HoleIn = "\"" })),
        ("dart", new CodeLanguage(CLike with { Nested = true, Triple = "\"'", Hole = ["${"], HoleIn = "\"'" })),
        ("groovy gradle", new CodeLanguage(CLike with { Triple = "\"'", Slashes = true, Hole = ["${"], HoleIn = "\"" })),
        ("go", new CodeLanguage(CLike with { LiteralMultiLine = "`", Functional = GoDirective })),
        ("rs", new CodeLanguage(new Syntax { Line = ["//"], Block = Star, Nested = true, EscapedMultiLine = "\"", Tick = true, RustRaw = true, Functional = RustDoc })),
        ("zig", new CodeLanguage(new Syntax { Line = ["//"], Escaped = "\"", Tick = true, LineOk = (t, i) => !Language.At(t, i, "///"), Refuse = t => t.Contains("\\\\", StringComparison.Ordinal) ? "Zig multi-line strings are not supported" : null })),
        ("yar yara", new CodeLanguage(CLike with { Escaped = "\"", Slashes = true })),
        ("fs fsi fsx", new CodeLanguage(new Syntax { Line = ["//"], Block = [("(*", "*)")], Nested = true, EscapedMultiLine = "\"", Triple = "\"", TripleNoEscape = true, Tick = true, BlockOk = (t, i) => !Language.At(t, i, "(*)"), Refuse = t => t.Contains("@\"", StringComparison.Ordinal) ? "F# verbatim strings are not supported" : null })),
        ("ml mli", new CodeLanguage(new Syntax { Block = [("(*", "*)")], Nested = true, EscapedMultiLine = "\"", Tick = true })),
        ("v sv svh", new CodeLanguage(new Syntax { Line = ["//"], Block = Star, Escaped = "\"", Tick = true })),
        ("bicep", new CodeLanguage(CLike with { Escaped = "'", Triple = "'", TripleNoEscape = true, Hole = ["${"], HoleIn = "'" })),
        ("pas dpr dpk lpr", new CodeLanguage(PascalSyntax)),
        ("py pyw pyi gyp bzl star", new CodeLanguage(Hash with { Triple = "\"'", PythonHoles = true, Functional = PythonDirective, TopLevelBlank = 2 })),
        ("r", new CodeLanguage(new Syntax { Line = ["#"], EscapedMultiLine = "\"'`" })),
        ("jl", new CodeLanguage(new Syntax { Line = ["#"], Block = [("#=", "=#")], Nested = true, EscapedMultiLine = "\"", Tick = true, Triple = "\"" })),
        ("nim", new CodeLanguage(new Syntax { Line = ["#"], Block = [("#[", "]#")], Nested = true, Escaped = "\"", Tick = true, Triple = "\"", TripleNoEscape = true, LineOk = (t, i) => !Language.At(t, i, "##") })),
        ("toml", new CodeLanguage(new Syntax { Line = ["#"], Escaped = "\"", Literal = "'", Triple = "\"'" })),
        ("tf tfvars hcl nomad", new CodeLanguage(new Syntax { Line = ["#", "//"], Block = Star, Escaped = "\"", Hole = ["${"], HoleIn = "\"", Refuse = t => t.Contains("<<", StringComparison.Ordinal) ? "HCL here-documents are not supported" : null })),
        ("graphql gql", new CodeLanguage(new Syntax { Line = ["#"], Escaped = "\"", Triple = "\"" })),
        ("css", Css),
        ("scss less", Scss),
        ("sql ddl pgsql psql tsql", new CodeLanguage(new Syntax
        {
            Line = ["--"], Block = Star, Nested = true, Doubled = "'\"`", DollarQuotes = true,
            Refuse = t => t.Contains("\\'", StringComparison.Ordinal) ? "backslash-quoted SQL strings read differently in each database" : null,
            Functional = (t, c) => Language.At(t, c.Start, "/*+") || Language.At(t, c.Start, "/*!") || Language.At(t, c.Start, "--+"),
        })),
        ("lua", new CodeLanguage(new Syntax { Line = ["--"], LongBrackets = true, Escaped = "\"'" })),
        ("hs elm purs", new CodeLanguage(new Syntax
        {
            Line = ["--"], Block = [("{-", "-}")], Nested = true, Escaped = "\"", Tick = true, LineOk = HaskellDashes,
            Functional = (t, c) => Language.At(t, c.Start, "{-#"),
        })),
        ("adb ads vhd vhdl", new CodeLanguage(new Syntax { Line = ["--"], Doubled = "\"", Tick = true })),
        ("lisp lsp el scm ss rkt clj cljs cljc edn", new CodeLanguage(new Syntax { Line = [";"], Block = [("#|", "|#")], Nested = true, EscapedMultiLine = "\"", CodeEscape = true })),
        ("asm nasm masm", new CodeLanguage(new Syntax { Line = [";"], Literal = "\"'" })),
        ("ahk", new CodeLanguage(new Syntax { Line = [";"], Block = Star, Doubled = "\"", LineOk = AfterSpace, BlockOk = Language.OwnLine })),
        ("vb vbs bas cls frm", new CodeLanguage(new Syntax { Line = ["'"], Doubled = "\"" })),
        ("f90 f95 f03 f08", new CodeLanguage(new Syntax { Line = ["!"], Doubled = "\"'", Functional = (t, c) => Language.At(t, c.Start, "!$") || Language.At(t, c.Start, "!DIR$") })),
        ("ps1 psm1 psd1", new PowerShellLanguage()),
        ("cmd bat", new BatchLanguage()),
        ("yml yaml", new YamlLanguage()),
        ("iss isl", new InnoLanguage()),
        ("php phtml", new PhpLanguage()),
        ("json jsonc json5 code-workspace webmanifest", Json),
        ("xml xaml axaml csproj vbproj fsproj vcxproj wixproj props targets manifest config resx nuspec ruleset slnx wxs wxi wxl xsl xslt xsd svg plist storyboard xib dotsettings filters", Xml),
        ("html htm vue svelte", Html),
        ("cshtml razor", new HtmlLanguage(razor: true)),
        ("sh bash zsh ksh fish", Shell),
        ("rb rake gemspec ru", new LineLanguage(new LineRules { ShellQuotes = true, Heredocs = true, CommentBlocks = [("=begin", "=end")], StopAt = "__END__" })),
        ("pl pm t", new LineLanguage(new LineRules { ShellQuotes = true, Heredocs = true, Regions = [("=", "=cut")], StopAt = "__END__" })),
        ("ex exs", new LineLanguage(new LineRules { Regions = [("@moduledoc \"\"\"", "\"\"\""), ("@doc \"\"\"", "\"\"\"")] })),
        ("mk mak", new LineLanguage(new LineRules { Indented = false, NotAfterContinuation = true, Regions = [("define ", "endef")], Tidy = Tidy.BlankOnly })),
        ("erl hrl tex sty cls matlab", new LineLanguage(new LineRules { Marks = ["%"], Regions = [("\\begin{verbatim}", "\\end{verbatim}"), ("\\begin{lstlisting}", "\\end{lstlisting}")] })),
        ("vim", new LineLanguage(new LineRules { Marks = ["\""] })),
        ("ini inf cfg reg nsi nsh", IniLines),
        ("properties", new LineLanguage(new LineRules { Marks = ["#", "!"], NotAfterContinuation = true, Tidy = Tidy.BlankOnly })),
        ("conf env service timer socket desktop cmake awk tcl coffee editorconfig", HashLines),
        ("sln", new LineLanguage(new LineRules { Functional = (line, n) => n <= 3, Tidy = Tidy.None })));

    private static Dictionary<string, Language> Build(params (string Extensions, Language Language)[] rows)
    {
        var map = new Dictionary<string, Language>(StringComparer.OrdinalIgnoreCase);
        foreach (var (extensions, language) in rows)
            foreach (var e in extensions.Split(' ')) map.TryAdd("." + e, language);
        return map;
    }

    [GeneratedRegex(@"(^|/)(docs?|node_modules|vendor|third[_-]?party|bin|obj|dist|compiled|\.git|\.claude|\.dev-run)/|\.min\.(js|css)$|\.(designer|g|g\.i|generated)\.cs$|(^|/)(package-lock\.json|packages\.lock\.json|pnpm-lock\.yaml|CODEOWNERS)$", RegexOptions.IgnoreCase)]
    private static partial Regex NotOurs();

    [GeneratedRegex(@"\.(md|markdown|txt|rst|adoc|log|csv|tsv|jsonl|ndjson|lock|patch|diff|png|jpe?g|gif|ico|bmp|webp|wav|mp3|ogg|mp4|ttf|otf|woff2?|pdf|docx?|xlsx?|zip|gz|7z|exe|dll|so|lib|pdb|bin|bundle|cer|pfx|pem|keystore|traineddata|pdiparams|pdmodel|onnx|pub|asc|sig|sha256)$", RegexOptions.IgnoreCase)]
    private static partial Regex NotCode();

    public static bool IsSkipped(string path) => NotOurs().IsMatch(path) || NotCode().IsMatch(path);

    public static Language? For(string path)
    {
        var name = path[(path.LastIndexOf('/') + 1)..].ToLowerInvariant();
        if (name is ".gitignore" or ".gitattributes" or ".dockerignore" or ".npmignore" or ".agignore" or ".geminiignore" or ".cursorignore" or ".clineignore" or ".codexignore")
            return new LineLanguage(new LineRules { Indented = false, Tidy = Tidy.BlankOnly });
        if (name is ".editorconfig" or ".npmrc" or ".gitconfig" or ".gitmodules") return IniLines;
        if (name is "makefile" or "gnumakefile") return ByExtension[".mk"];
        if (name is "cmakelists.txt" || name.StartsWith(".env", StringComparison.Ordinal)) return HashLines;
        if (name is "dockerfile" or "containerfile" || name.StartsWith("dockerfile.", StringComparison.Ordinal) || name.EndsWith(".dockerfile", StringComparison.Ordinal))
            return new LineLanguage(new LineRules { Heredocs = true });
        if (name is "gemfile" or "rakefile" or "vagrantfile" or "podfile" or "fastfile") return ByExtension[".rb"];
        if (name is "jenkinsfile") return ByExtension[".groovy"];
        if (name is "build" or "workspace" or "sconstruct") return ByExtension[".py"];
        if (!name.Contains('.') && (path.StartsWith(".githooks/", StringComparison.Ordinal) || path.StartsWith("git-hooks/", StringComparison.Ordinal))) return Shell;
        return ByExtension.GetValueOrDefault(Path.GetExtension(name));
    }

    private static bool AfterSpace(string t, int i) => i == 0 || char.IsWhiteSpace(t[i - 1]);

    private static bool HaskellDashes(string t, int i)
    {
        const string Symbols = "!#$%&*+./<=>?@\\^|~:";
        if (i > 0 && Symbols.Contains(t[i - 1])) return false;
        while (i < t.Length && t[i] == '-') i++;
        return i >= t.Length || !Symbols.Contains(t[i]);
    }

    private static bool RustDoc(string t, Span c) =>
        Language.At(t, c.Start, "///") && !Language.At(t, c.Start, "////") || Language.At(t, c.Start, "//!") || Language.At(t, c.Start, "/*!")
        || Language.At(t, c.Start, "/**") && !Language.At(t, c.Start, "/**/") || t.IndexOf("SAFETY:", c.Start, c.End - c.Start, StringComparison.Ordinal) >= 0;

    [GeneratedRegex(@"^//(go:|export |line |extern |\s*\+build|\s*(Unordered )?Output:|nolint)|^/\*line ")]
    private static partial Regex GoDirectives();

    [GeneratedRegex(@"^\s*import\s+(\(\s*)?""C""")]
    private static partial Regex ImportC();

    private static bool GoDirective(string t, Span c)
    {
        if (GoDirectives().IsMatch(t.AsSpan(c.Start, c.End - c.Start))) return true;
        var i = c.End;
        while (true)
        {
            while (i < t.Length && char.IsWhiteSpace(t[i])) i++;
            if (!Language.At(t, i, "//")) break;
            i = Language.LineEnd(t, i);
        }
        return i < t.Length && ImportC().IsMatch(t[i..Math.Min(t.Length, i + 40)]);
    }

    [GeneratedRegex(@"^#\s*(-\*-|.*?coding[:=]|type:|noqa|pragma:|pylint:|fmt:|isort:|ruff:|mypy:|pyright:|nosec|cython:|distutils:|%%)|^# /// ")]
    private static partial Regex PythonDirectives();

    private static bool PythonDirective(string t, Span c)
    {
        if (PythonDirectives().IsMatch(t.AsSpan(c.Start, c.End - c.Start))) return true;
        var script = t.IndexOf("# /// script", StringComparison.Ordinal);
        if (script < 0 || c.Start < script) return false;
        var close = t.IndexOf("\n# ///", script + 8, StringComparison.Ordinal);
        return close >= 0 && c.Start <= close + 1;
    }

    [GeneratedRegex(@"SPDX-License-Identifier|\bcopyright\b|©|@licen[sc]e\b|@preserve\b|<auto-?generated|\bDO NOT EDIT\b|@ts-(?:ignore|expect-error|nocheck|check)|^//\s*tslint:|eslint-(?:disable|enable|env)|^/\*\s*(?:eslint|globals?|exported)\s|(?:prettier|biome|csharpier|dprint|stylua|clang-format|markdownlint|yamllint|cppcheck|shellcheck|rubocop|hadolint|tflint|tfsec|checkov|stylelint|swiftlint|ktlint|luacheck)[-: ](?:ignore|disable|enable|suppress|off|on|skip|source|shell)|NOLINT|\bnoinspection\b|@formatter:|ReSharper\s+(?:disable|restore|enable)|(?:istanbul|c8|v8) ignore|source(?:Mapping)?URL=|webpack[A-Z]\w+:|[#@]__(?:PURE|NO_SIDE_EFFECTS|INLINE|NOINLINE)__|@vite-ignore|^/\*\*?\s*@jsx|^///\s*<reference|\bfall-?\s?through\b|IWYU pragma|LCOV_EXCL|frozen_string_literal:|^#\s*(?:-\*-\s*)?(?:en)?coding:|^#\s*typed:|^#\s*(?:syntax|escape|check)\s*=|yaml-language-server:|^#\s*renovate:|\$NON-NLS", RegexOptions.IgnoreCase)]
    private static partial Regex Directives();

    public static bool IsDirective(ReadOnlySpan<char> comment) => Directives().IsMatch(comment);
}
