namespace Sanitization.Comments;

public sealed record Syntax
{
    public string[] Line { get; init; } = [];
    public (string Open, string Close)[] Block { get; init; } = [];
    public bool Nested { get; init; }
    public string Escaped { get; init; } = "";
    public string EscapedMultiLine { get; init; } = "";
    public string Literal { get; init; } = "";
    public string LiteralMultiLine { get; init; } = "";
    public string Doubled { get; init; } = "";
    public string Triple { get; init; } = "";
    public bool TripleNoEscape { get; init; }
    public string[] Hole { get; init; } = [];
    public string HoleIn { get; init; } = "";
    public bool PythonHoles { get; init; }
    public bool Tick { get; init; }
    public bool CppRaw { get; init; }
    public bool RustRaw { get; init; }
    public bool SwiftRaw { get; init; }
    public bool Slashes { get; init; }
    public bool Jsx { get; init; }
    public bool LongBrackets { get; init; }
    public bool DollarQuotes { get; init; }
    public bool CssUrl { get; init; }
    public bool CodeEscape { get; init; }
    public bool ContinuedLine { get; init; }
    public bool OwnLineOnly { get; init; }
    public Func<string, int, bool>? LineOk { get; init; }
    public Func<string, int, bool>? BlockOk { get; init; }
    public Func<string, string?>? Refuse { get; init; }
    public Func<string, Span, bool>? Functional { get; init; }
    public int TopLevelBlank { get; init; } = 1;
}

public sealed class CodeLanguage(Syntax s) : Language
{
    public override List<Span> Find(string text)
    {
        if (s.Refuse?.Invoke(text) is { } why) throw new LexException(why);
        return new Lexer(text, s).Run();
    }

    public override List<Span> Literals(string text)
    {
        if (s.Refuse?.Invoke(text) is { } why) throw new LexException(why);
        var lexer = new Lexer(text, s);
        lexer.Run();
        return lexer.Literals;
    }

    public override int MaxBlank(string next) => next.Length > 0 && !char.IsWhiteSpace(next[0]) ? s.TopLevelBlank : 1;

    public override bool IsFunctional(string text, Span c) => s.Functional?.Invoke(text, c) ?? false;

    private sealed class Lexer(string t, Syntax s)
    {
        private static readonly HashSet<string> RegexAfter = new(StringComparer.Ordinal)
        {
            "return", "typeof", "instanceof", "in", "of", "new", "delete", "void", "throw", "case", "do", "else", "yield", "await",
        };

        private readonly List<Span> _found = [];
        public List<Span> Literals { get; } = [];
        private readonly Stack<bool> _parens = new();
        private int _p;
        private int _last = -1;
        private bool _parenAllowsRegex;

        public List<Span> Run()
        {
            if (At(t, 0, "#!")) _p = LineEnd(t, 0);
            while (_p < t.Length) Step(true);
            return _found;
        }

        private void Step(bool record)
        {
            var c = t[_p];
            if (char.IsWhiteSpace(c)) { _p++; return; }
            if (s.CodeEscape && c == '\\') { _p += 2; return; }
            if (Comment(record)) return;
            var start = _p;
            if (Text())
            {
                if (record && Spans(t, new Span(start, _p))) Literals.Add(new Span(start, _p));
            }
            else
            {
                if (c == '(') _parens.Push(AfterWord("if", "while", "for", "with"));
                else if (c == ')') _parenAllowsRegex = _parens.Count > 0 && _parens.Pop();
                _p++;
            }
            _last = Math.Max(start, _p - 1);
        }

        private bool Comment(bool record)
        {
            foreach (var (open, close) in s.Block)
            {
                if (!At(t, _p, open) || s.BlockOk is not null && !s.BlockOk(t, _p)) continue;
                var start = _p;
                var i = _p + open.Length;
                for (var depth = 1; depth > 0;)
                {
                    if (i >= t.Length) throw Unterminated(t, start, open + " comment");
                    if (At(t, i, close)) { depth--; i += close.Length; }
                    else if (s.Nested && At(t, i, open)) { depth++; i += open.Length; }
                    else i++;
                }
                _p = i;
                var span = new Span(start, i);
                if (s.Jsx && start > 0 && i < t.Length && t[start - 1] == '{' && t[i] == '}') { span = new Span(start - 1, i + 1); _p++; }
                if (record && (!s.OwnLineOnly || OwnLine(t, start))) _found.Add(span);
                return true;
            }
            if (s.LongBrackets && At(t, _p, "--[") && LongOpen(_p + 2) is var level and >= 0)
            {
                var start = _p;
                _p = LongClose(_p + 2, level);
                if (record) _found.Add(new Span(start, _p));
                return true;
            }
            foreach (var mark in s.Line)
            {
                if (!At(t, _p, mark) || s.LineOk is not null && !s.LineOk(t, _p)) continue;
                var own = OwnLine(t, _p);
                if (s.Jsx && !own) return false;
                var end = LineEnd(t, _p);
                while (s.ContinuedLine && end < t.Length && end > 0 && t[end - 1] == '\\')
                    end = LineEnd(t, end + (t[end] == '\r' && end + 1 < t.Length && t[end + 1] == '\n' ? 2 : 1));
                if (record && (!s.OwnLineOnly || own)) _found.Add(new Span(_p, end));
                _p = end;
                return true;
            }
            return false;
        }

        private bool Text()
        {
            var c = t[_p];
            if (s.CppRaw && c == '"' && CppRaw()) return true;
            if (s.RustRaw && c is 'r' or 'b' or 'c' && !WordBefore(_p) && RustRaw()) return true;
            if (s.SwiftRaw && c == '#' && SwiftRaw()) return true;
            if (s.LongBrackets && c == '[' && LongOpen(_p) is var level and >= 0) { _p = LongClose(_p, level); return true; }
            if (s.DollarQuotes && c == '$' && DollarQuote()) return true;
            if (s.CssUrl && At(t, _p, "url(")) { CssUrl(); return true; }
            if (s.Slashes && c == '/' && RegexAllowed()) { Regex(); return true; }
            if (s.Triple.Contains(c) && At(t, _p, new string(c, 3))) { Triple(c); return true; }
            if (s.Tick && c == '\'') { Tick(); return true; }
            if (s.Escaped.Contains(c)) { Quoted(c, false); return true; }
            if (s.EscapedMultiLine.Contains(c)) { Quoted(c, true); return true; }
            if (s.Literal.Contains(c)) { Literal(c, false); return true; }
            if (s.LiteralMultiLine.Contains(c)) { Literal(c, true); return true; }
            if (s.Doubled.Contains(c)) { Doubled(c); return true; }
            return false;
        }

        private bool WordBefore(int i) => i > 0 && IsWord(t[i - 1]);

        private bool AfterWord(params ReadOnlySpan<string> words)
        {
            if (_last < 0 || !IsWord(t[_last])) return false;
            var i = _last;
            while (i > 0 && IsWord(t[i - 1])) i--;
            return (i == 0 || t[i - 1] != '.') && words.Contains(t[i..(_last + 1)]);
        }

        private bool RegexAllowed()
        {
            if (_last < 0) return true;
            var c = t[_last];
            if (s.Jsx && c == '<') return false;
            if (c == ')') return _parenAllowsRegex;
            if (c == '}') return OwnLine(t, _p);
            if (c is ']' or '"' or '\'' or '`') return false;
            if (c is '+' or '-' && _last > 0 && t[_last - 1] == c) return false;
            if (!IsWord(c) && c != '$') return true;
            var i = _last;
            while (i > 0 && IsWord(t[i - 1])) i--;
            return (i == 0 || t[i - 1] is not ('.' or '$')) && RegexAfter.Contains(t[i..(_last + 1)]);
        }

        private void Regex()
        {
            var start = _p++;
            for (var inClass = false; _p < t.Length; _p++)
            {
                var c = t[_p];
                if (c is '\n' or '\r') break;
                if (c == '\\') _p++;
                else if (c == '[') inClass = true;
                else if (c == ']') inClass = false;
                else if (c == '/' && !inClass) { _p++; return; }
            }
            if (s.Jsx) { _p = start + 1; return; }
            throw Unterminated(t, start, "regular expression");
        }

        private bool PythonPrefix(int quote)
        {
            if (!s.PythonHoles) return false;
            for (var i = quote - 1; i >= 0 && i >= quote - 2 && char.IsLetter(t[i]); i--)
                if (t[i] is 'f' or 'F' or 't' or 'T') return true;
            return false;
        }

        private bool OpenHole(char quote, bool python)
        {
            if (python)
            {
                if (t[_p] != '{') return false;
                if (At(t, _p, "{{")) { _p += 2; return true; }
                _p++;
                PythonHole();
                return true;
            }
            if (!s.HoleIn.Contains(quote)) return false;
            foreach (var h in s.Hole)
            {
                if (!At(t, _p, h)) continue;
                var start = _p;
                _p += h.Length;
                var (open, close) = h[^1] == '(' ? ('(', ')') : ('{', '}');
                for (var depth = 1; _p < t.Length;)
                {
                    if (t[_p] == open) depth++;
                    else if (t[_p] == close && --depth == 0) { _p++; return true; }
                    Step(false);
                }
                throw Unterminated(t, start, "interpolation");
            }
            return false;
        }

        private void PythonHole()
        {
            var start = _p;
            for (var depth = 1; _p < t.Length;)
            {
                var c = t[_p];
                if (c == '{') { depth++; _p++; }
                else if (c == '}') { _p++; if (--depth == 0) return; }
                else if (c is '"' or '\'') { if (At(t, _p, new string(c, 3))) Triple(c); else Quoted(c, false); }
                else _p++;
            }
            throw Unterminated(t, start, "f-string expression");
        }

        private void Quoted(char q, bool multiLine)
        {
            var start = _p;
            var python = PythonPrefix(_p);
            _p++;
            while (_p < t.Length)
            {
                var c = t[_p];
                if (c == q) { _p++; return; }
                if (OpenHole(q, python)) continue;
                if (c == '\\')
                {
                    _p += At(t, _p + 1, "\r\n") ? 3 : 2;
                    continue;
                }
                if (!multiLine && c is '\n' or '\r')
                {
                    if (!s.Jsx) break;
                    _p = start + 1;
                    return;
                }
                _p++;
            }
            if (s.Jsx) { _p = start + 1; return; }
            throw Unterminated(t, start, "string");
        }

        private void Triple(char q)
        {
            var start = _p;
            var python = PythonPrefix(_p);
            var close = new string(q, 3);
            _p += 3;
            while (_p < t.Length)
            {
                if (At(t, _p, close))
                {
                    _p += 3;
                    while (!s.PythonHoles && _p < t.Length && t[_p] == q) _p++;
                    return;
                }
                if (OpenHole(q, python)) continue;
                _p += t[_p] == '\\' && !s.TripleNoEscape ? 2 : 1;
            }
            throw Unterminated(t, start, "triple-quoted string");
        }

        private void Literal(char q, bool multiLine)
        {
            var close = t.IndexOf(q, _p + 1);
            if (close < 0 || !multiLine && close > LineEnd(t, _p)) throw Unterminated(t, _p, "string");
            _p = close + 1;
        }

        private void Doubled(char q)
        {
            var start = _p++;
            while (_p < t.Length)
            {
                if (t[_p] != q) { _p++; continue; }
                if (_p + 1 < t.Length && t[_p + 1] == q) { _p += 2; continue; }
                _p++;
                return;
            }
            throw Unterminated(t, start, "string");
        }

        private void Tick()
        {
            if (WordBefore(_p))
            {
                var i = _p;
                while (i > 0 && IsWord(t[i - 1])) i--;
                if (t[i.._p] is not ("b" or "u" or "U" or "L" or "u8")) { _p++; return; }
            }
            var j = _p + 1;
            if (j >= t.Length) { _p++; return; }
            if (t[j] == '\\')
            {
                var end = t.IndexOf('\'', Math.Min(j + 2, t.Length));
                _p = end >= 0 && end < LineEnd(t, _p) ? end + 1 : _p + 1;
                return;
            }
            j += char.IsHighSurrogate(t[j]) ? 2 : 1;
            _p = j < t.Length && t[j] == '\'' ? j + 1 : _p + 1;
        }

        private bool CppRaw()
        {
            if (_p == 0 || t[_p - 1] != 'R') return false;
            var i = _p - 1;
            while (i > 0 && IsWord(t[i - 1])) i--;
            if (t[i.._p] is not ("R" or "LR" or "uR" or "UR" or "u8R")) return false;
            var paren = t.IndexOf('(', _p);
            if (paren < 0 || paren - _p > 17) return false;
            var close = ")" + t[(_p + 1)..paren] + "\"";
            var end = t.IndexOf(close, paren, StringComparison.Ordinal);
            if (end < 0) throw Unterminated(t, _p, "raw string");
            _p = end + close.Length;
            return true;
        }

        private bool RustRaw()
        {
            var i = _p;
            if (t[i] is 'b' or 'c') i++;
            if (i >= t.Length || t[i] != 'r') return false;
            var hashes = 0;
            for (i++; i < t.Length && t[i] == '#'; i++) hashes++;
            if (i >= t.Length || t[i] != '"') return false;
            var close = "\"" + new string('#', hashes);
            var end = t.IndexOf(close, i + 1, StringComparison.Ordinal);
            if (end < 0) throw Unterminated(t, _p, "raw string");
            _p = end + close.Length;
            return true;
        }

        private bool SwiftRaw()
        {
            var hashes = 0;
            while (_p + hashes < t.Length && t[_p + hashes] == '#') hashes++;
            var i = _p + hashes;
            if (i >= t.Length || t[i] != '"') return false;
            var close = (At(t, i, "\"\"\"") ? "\"\"\"" : "\"") + new string('#', hashes);
            var end = t.IndexOf(close, i + close.Length - hashes, StringComparison.Ordinal);
            if (end < 0) throw Unterminated(t, _p, "raw string");
            _p = end + close.Length;
            return true;
        }

        private int LongOpen(int i)
        {
            if (i >= t.Length || t[i] != '[') return -1;
            var level = 0;
            while (i + 1 + level < t.Length && t[i + 1 + level] == '=') level++;
            return i + 1 + level < t.Length && t[i + 1 + level] == '[' ? level : -1;
        }

        private int LongClose(int i, int level)
        {
            var close = "]" + new string('=', level) + "]";
            var end = t.IndexOf(close, i, StringComparison.Ordinal);
            if (end < 0) throw Unterminated(t, i, "long bracket");
            return end + close.Length;
        }

        private bool DollarQuote()
        {
            var i = _p + 1;
            while (i < t.Length && IsWord(t[i])) i++;
            if (i >= t.Length || t[i] != '$' || i > _p + 1 && char.IsDigit(t[_p + 1])) return false;
            var tag = t[_p..(i + 1)];
            var end = t.IndexOf(tag, i + 1, StringComparison.Ordinal);
            if (end < 0) throw Unterminated(t, _p, tag + " string");
            _p = end + tag.Length;
            return true;
        }

        private void CssUrl()
        {
            _p += 4;
            while (_p < t.Length && char.IsWhiteSpace(t[_p])) _p++;
            if (_p < t.Length && t[_p] is '"' or '\'') return;
            while (_p < t.Length && t[_p] != ')') _p++;
        }
    }
}
