namespace Sanitization.Comments;

public sealed class CSharpLanguage : Language
{
    public override List<Span> Find(string text) => new Lexer(text).Run();

    public override List<Span> Literals(string text)
    {
        var lexer = new Lexer(text);
        lexer.Run();
        return lexer.Literals;
    }

    public static bool KeepDocComments { get; set; }

    public override bool IsFunctional(string text, Span c) => KeepDocComments && (At(text, c.Start, "///") || At(text, c.Start, "/**"));

    private sealed class Lexer(string t)
    {
        private readonly List<Span> _found = [];
        public List<Span> Literals { get; } = [];
        private int _p;

        public List<Span> Run()
        {
            var lineStart = true;
            while (_p < t.Length)
            {
                var c = t[_p];
                if (c is '\n' or '\r') { lineStart = true; _p++; continue; }
                if (char.IsWhiteSpace(c)) { _p++; continue; }
                if (lineStart && c == '#') { Directive(); continue; }
                lineStart = false;
                if (!Token(record: true)) _p++;
            }
            return _found;
        }

        private void Directive()
        {
            var end = LineEnd(t, _p);
            var i = _p + 1;
            while (i < end && t[i] is ' ' or '\t') i++;
            var name = i;
            while (i < end && char.IsLetter(t[i])) i++;
            if (t[name..i] is "if" or "elif" or "else" or "endif" or "define" or "undef" or "pragma" or "nullable" or "line")
            {
                var quoted = false;
                for (; i < end; i++)
                {
                    if (t[i] == '"') quoted = !quoted;
                    else if (!quoted && At(t, i, "//")) { _found.Add(new Span(i, end)); break; }
                }
            }
            _p = end;
        }

        private bool Token(bool record)
        {
            var c = t[_p];
            if (c == '/' && At(t, _p, "//"))
            {
                var end = LineEnd(t, _p);
                if (record) _found.Add(new Span(_p, end));
                _p = end;
                return true;
            }
            if (c == '/' && At(t, _p, "/*"))
            {
                var close = t.IndexOf("*/", _p + 2, StringComparison.Ordinal);
                if (close < 0) throw Unterminated(t, _p, "/* comment");
                if (record) _found.Add(new Span(_p, close + 2));
                _p = close + 2;
                return true;
            }
            if (c == '\'') { Char(); return true; }
            if (c is not ('"' or '$' or '@')) return false;
            var i = _p;
            var dollars = 0;
            var verbatim = false;
            for (; i < t.Length && t[i] is '$' or '@'; i++)
                if (t[i] == '$') dollars++;
                else verbatim = true;
            if (i >= t.Length || t[i] != '"') return false;
            var quotes = 0;
            while (i + quotes < t.Length && t[i + quotes] == '"') quotes++;
            var start = _p;
            if (verbatim) { _p = i + 1; Verbatim(start, dollars > 0); }
            else if (quotes >= 3) { _p = i + quotes; Raw(start, quotes, dollars); }
            else { _p = i + 1; Regular(start, dollars > 0); }
            if (record && Spans(t, new Span(start, _p))) Literals.Add(new Span(start, _p));
            return true;
        }

        private void Char()
        {
            var start = _p++;
            while (_p < t.Length && t[_p] != '\'')
            {
                if (t[_p] is '\n' or '\r') throw Unterminated(t, start, "character literal");
                _p += t[_p] == '\\' ? 2 : 1;
            }
            if (_p >= t.Length) throw Unterminated(t, start, "character literal");
            _p++;
        }

        private void Regular(int start, bool holes)
        {
            while (_p < t.Length)
            {
                var c = t[_p];
                if (c == '"') { _p++; return; }
                if (c is '\n' or '\r') break;
                if (c == '\\') _p += 2;
                else if (holes && c == '{') { if (At(t, _p, "{{")) _p += 2; else { _p++; Hole(1); } }
                else _p++;
            }
            throw Unterminated(t, start, "string");
        }

        private void Verbatim(int start, bool holes)
        {
            while (_p < t.Length)
            {
                var c = t[_p];
                if (c == '"') { if (At(t, _p, "\"\"")) { _p += 2; continue; } _p++; return; }
                if (holes && c == '{') { if (At(t, _p, "{{")) _p += 2; else { _p++; Hole(1); } }
                else _p++;
            }
            throw Unterminated(t, start, "verbatim string");
        }

        private void Raw(int start, int quotes, int dollars)
        {
            while (_p < t.Length)
            {
                var c = t[_p];
                if (c is not ('"' or '{')) { _p++; continue; }
                var run = 0;
                while (_p + run < t.Length && t[_p + run] == c) run++;
                _p += run;
                if (c == '"' && run >= quotes) return;
                if (c == '{' && dollars > 0 && run >= dollars) Hole(dollars);
            }
            throw Unterminated(t, start, "raw string");
        }

        private void Hole(int close)
        {
            var start = _p;
            var depth = 0;
            while (_p < t.Length)
            {
                var c = t[_p];
                if (c is '(' or '[' or '{') { depth++; _p++; }
                else if (c == '}' && depth == 0) { _p += close; return; }
                else if (c is ')' or ']' or '}') { depth--; _p++; }
                else if (c == ':' && depth == 0)
                {
                    if (At(t, _p, "::")) { _p += 2; continue; }
                    while (_p < t.Length && t[_p] != '}') _p++;
                }
                else if (!Token(record: false)) _p++;
            }
            throw Unterminated(t, start, "interpolation");
        }
    }
}
