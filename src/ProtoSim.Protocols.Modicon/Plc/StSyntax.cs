using System.Globalization;
using System.Text;

namespace ProtoSim.Protocols.Modicon.Plc;

/// <summary>A syntax or binding error in a program, with its line in the section.</summary>
public sealed class PlcCompileException(string message, int line = 0) : Exception(line > 0 ? $"Line {line}: {message}" : message)
{
    public int Line { get; } = line;
}

internal enum Tk
{
    Eof, Ident, Integer, Real, String, Time, Typed, Direct,
    Assign, OutAssign, LParen, RParen, LBracket, RBracket, Comma, Semicolon, Colon, Dot, DotDot,
    Plus, Minus, Star, Slash, Power, Eq, Ne, Lt, Le, Gt, Ge, Amp,
}

internal readonly record struct Token(Tk Kind, string Text, int Line, Val Value = default, ElemKind? Type = null);

/// <summary>Tokenizer for Structured Text as Control Expert writes it.</summary>
internal static class StLexer
{
    public static List<Token> Tokenize(string source)
    {
        var tokens = new List<Token>();
        int i = 0, line = 1, n = source.Length;
        while (i < n)
        {
            char c = source[i];
            if (c == '\n') { line++; i++; continue; }
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '(' && i + 1 < n && source[i + 1] == '*')
            {
                int depth = 1;
                i += 2;
                while (i < n && depth > 0)
                {
                    if (source[i] == '\n') line++;
                    if (source[i] == '(' && i + 1 < n && source[i + 1] == '*') { depth++; i += 2; continue; }
                    if (source[i] == '*' && i + 1 < n && source[i + 1] == ')') { depth--; i += 2; continue; }
                    i++;
                }
                continue;
            }
            if (c == '/' && i + 1 < n && source[i + 1] == '/')
            {
                while (i < n && source[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 1 < n && source[i + 1] == '*')
            {
                i += 2;
                while (i < n && !(source[i] == '*' && i + 1 < n && source[i + 1] == '/')) { if (source[i] == '\n') line++; i++; }
                i += 2;
                continue;
            }

            int start = i;
            if (char.IsLetter(c) || c == '_')
            {
                while (i < n && (char.IsLetterOrDigit(source[i]) || source[i] == '_')) i++;
                string word = source[start..i];
                if (i < n && source[i] == '#')
                {
                    i++;
                    tokens.Add(TypedLiteral(word, source, ref i, line));
                    continue;
                }
                tokens.Add(new Token(Tk.Ident, word, line));
                continue;
            }
            if (char.IsDigit(c))
            {
                tokens.Add(Number(source, ref i, line, null));
                continue;
            }
            if (c == '%')
            {
                i++;
                while (i < n && (char.IsLetterOrDigit(source[i]) || (source[i] == '.' && i + 1 < n && char.IsDigit(source[i + 1])))) i++;
                tokens.Add(new Token(Tk.Direct, source[start..i].ToUpperInvariant(), line));
                continue;
            }
            if (c == '\'' || c == '"')
            {
                var text = ReadString(source, ref i, line);
                tokens.Add(new Token(Tk.String, text, line, Val.Str(text), ElemKind.String));
                continue;
            }

            string two = i + 1 < n ? source.Substring(i, 2) : string.Empty;
            switch (two)
            {
                case ":=": tokens.Add(new Token(Tk.Assign, two, line)); i += 2; continue;
                case "=>": tokens.Add(new Token(Tk.OutAssign, two, line)); i += 2; continue;
                case "<>": tokens.Add(new Token(Tk.Ne, two, line)); i += 2; continue;
                case "<=": tokens.Add(new Token(Tk.Le, two, line)); i += 2; continue;
                case ">=": tokens.Add(new Token(Tk.Ge, two, line)); i += 2; continue;
                case "**": tokens.Add(new Token(Tk.Power, two, line)); i += 2; continue;
                case "..": tokens.Add(new Token(Tk.DotDot, two, line)); i += 2; continue;
            }
            Tk kind = c switch
            {
                '(' => Tk.LParen, ')' => Tk.RParen, '[' => Tk.LBracket, ']' => Tk.RBracket, ',' => Tk.Comma,
                ';' => Tk.Semicolon, ':' => Tk.Colon, '.' => Tk.Dot, '+' => Tk.Plus, '-' => Tk.Minus, '*' => Tk.Star,
                '/' => Tk.Slash, '=' => Tk.Eq, '<' => Tk.Lt, '>' => Tk.Gt, '&' => Tk.Amp,
                _ => throw new PlcCompileException($"Unexpected character '{c}'.", line),
            };
            tokens.Add(new Token(kind, c.ToString(), line));
            i++;
        }
        tokens.Add(new Token(Tk.Eof, string.Empty, line));
        return tokens;
    }

    private static string ReadString(string s, ref int i, int line)
    {
        char quote = s[i++];
        var sb = new StringBuilder();
        while (true)
        {
            if (i >= s.Length) throw new PlcCompileException("Unterminated string.", line);
            char c = s[i++];
            if (c == quote) break;
            if (c == '$' && i < s.Length)
            {
                char e = s[i++];
                switch (char.ToUpperInvariant(e))
                {
                    case 'N': case 'L': sb.Append('\n'); break;
                    case 'R': sb.Append('\r'); break;
                    case 'T': sb.Append('\t'); break;
                    case 'P': sb.Append('\f'); break;
                    case '$': sb.Append('$'); break;
                    case '\'': sb.Append('\''); break;
                    case '"': sb.Append('"'); break;
                    default:
                        if (Uri.IsHexDigit(e) && i < s.Length && Uri.IsHexDigit(s[i]))
                        {
                            sb.Append((char)Convert.ToInt32(s.Substring(i - 1, 2), 16));
                            i++;
                        }
                        else sb.Append(e);
                        break;
                }
                continue;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static Token Number(string s, ref int i, int line, ElemKind? type)
    {
        int start = i;
        while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '_')) i++;
        if (i < s.Length && s[i] == '#')
        {
            // Based integer: 2#1010, 8#17, 16#FF
            int radix = int.Parse(s[start..i].Replace("_", ""), CultureInfo.InvariantCulture);
            i++;
            int ds = i;
            while (i < s.Length && (Uri.IsHexDigit(s[i]) || s[i] == '_')) i++;
            var digits = s[ds..i].Replace("_", "");
            if (radix is not (2 or 8 or 16) || digits.Length == 0) throw new PlcCompileException($"Bad number '{s[start..i]}'.", line);
            ulong v = Convert.ToUInt64(digits, radix);
            return new Token(Tk.Integer, s[start..i], line, Val.Int(unchecked((long)v)), type);
        }
        bool real = false;
        if (i + 1 < s.Length && s[i] == '.' && char.IsDigit(s[i + 1]))
        {
            real = true;
            i++;
            while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '_')) i++;
        }
        if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
        {
            int save = i;
            i++;
            if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
            if (i < s.Length && char.IsDigit(s[i]))
            {
                real = true;
                while (i < s.Length && char.IsDigit(s[i])) i++;
            }
            else i = save;
        }
        var text = s[start..i].Replace("_", "");
        if (real) return new Token(Tk.Real, text, line, Val.Real(double.Parse(text, CultureInfo.InvariantCulture)), type);
        return new Token(Tk.Integer, text, line, Val.Int(long.Parse(text, CultureInfo.InvariantCulture)), type);
    }

    private static Token TypedLiteral(string prefix, string s, ref int i, int line)
    {
        string p = prefix.ToUpperInvariant();
        switch (p)
        {
            case "T":
            case "TIME":
                return new Token(Tk.Time, prefix, line, Val.Int(ParseDuration(ReadWord(s, ref i, allowColon: false), line)), ElemKind.Time);
            case "D":
            case "DATE":
                return new Token(Tk.Typed, prefix, line, Val.Int(ParseDate(ReadWord(s, ref i, false), line)), ElemKind.Date);
            case "TOD":
            case "TIME_OF_DAY":
                return new Token(Tk.Typed, prefix, line, Val.Int(ParseTod(ReadWord(s, ref i, true), line)), ElemKind.Tod);
            case "DT":
            case "DATE_AND_TIME":
            {
                var w = ReadWord(s, ref i, true);
                int cut = w.IndexOf('-', w.IndexOf('-', w.IndexOf('-') + 1) + 1);
                if (cut < 0) throw new PlcCompileException($"Bad date and time '{w}'.", line);
                long date = ParseDate(w[..cut], line), tod = ParseTod(w[(cut + 1)..], line);
                // DT: BCD bytes 00 ss mm hh DD MM YYYY (little-endian), as Control Expert stores it.
                long dt = (tod & 0xFFFFFF00L) | (date << 32);
                return new Token(Tk.Typed, prefix, line, Val.Int(dt), ElemKind.Dt);
            }
        }
        if (!ElementaryType.TryParse(p, out var et)) throw new PlcCompileException($"Unknown literal type '{prefix}#'.", line);
        if (i < s.Length && char.IsDigit(s[i])) return Number(s, ref i, line, et.Kind);
        if (i < s.Length && (s[i] == '-' || s[i] == '+'))
        {
            bool neg = s[i] == '-';
            i++;
            var t = Number(s, ref i, line, et.Kind);
            return t with { Value = t.Kind == Tk.Real ? Val.Real(neg ? -t.Value.R : t.Value.R) : Val.Int(neg ? -t.Value.I : t.Value.I) };
        }
        var word = ReadWord(s, ref i, false);
        if (word.Equals("TRUE", StringComparison.OrdinalIgnoreCase)) return new Token(Tk.Integer, word, line, Val.B(true), et.Kind);
        if (word.Equals("FALSE", StringComparison.OrdinalIgnoreCase)) return new Token(Tk.Integer, word, line, Val.B(false), et.Kind);
        throw new PlcCompileException($"Bad literal '{prefix}#{word}'.", line);
    }

    private static string ReadWord(string s, ref int i, bool allowColon)
    {
        int start = i;
        while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_' || s[i] == '.' || s[i] == '-' || (allowColon && s[i] == ':'))) i++;
        return s[start..i];
    }

    /// <summary>Parses the part after T#: 1d2h3m4s5ms, 1.5s, -2s.</summary>
    public static long ParseDuration(string text, int line)
    {
        var t = text.Replace("_", "").ToLowerInvariant();
        bool neg = t.StartsWith('-');
        if (neg) t = t[1..];
        double total = 0;
        int i = 0;
        if (t.Length == 0) throw new PlcCompileException("Empty time literal.", line);
        while (i < t.Length)
        {
            int ns = i;
            while (i < t.Length && (char.IsDigit(t[i]) || t[i] == '.')) i++;
            if (ns == i) throw new PlcCompileException($"Bad time literal 'T#{text}'.", line);
            double num = double.Parse(t[ns..i], CultureInfo.InvariantCulture);
            int us = i;
            while (i < t.Length && char.IsLetter(t[i])) i++;
            string unit = t[us..i];
            total += unit switch
            {
                "d" => num * 86_400_000,
                "h" => num * 3_600_000,
                "m" => num * 60_000,
                "s" or "" => num * 1000,
                "ms" => num,
                _ => throw new PlcCompileException($"Bad time unit '{unit}' in 'T#{text}'.", line),
            };
        }
        long ms = (long)Math.Round(total);
        return neg ? -ms : ms;
    }

    private static int Bcd(int v) => (v / 1000 % 10) << 12 | (v / 100 % 10) << 8 | (v / 10 % 10) << 4 | (v % 10);

    /// <summary>DATE as Control Expert stores it: BCD day, month, then year (YYYY) in the high word.</summary>
    public static long ParseDate(string text, int line)
    {
        var parts = text.Split('-');
        if (parts.Length != 3 || !int.TryParse(parts[0], out int y) || !int.TryParse(parts[1], out int m) || !int.TryParse(parts[2], out int d))
            throw new PlcCompileException($"Bad date '{text}'.", line);
        return (long)(uint)(Bcd(d) & 0xFF | (Bcd(m) & 0xFF) << 8 | Bcd(y) << 16);
    }

    /// <summary>TOD as BCD bytes: hundredths, seconds, minutes, hours.</summary>
    public static long ParseTod(string text, int line)
    {
        var parts = text.Split(':');
        if (parts.Length < 2) throw new PlcCompileException($"Bad time of day '{text}'.", line);
        int h = int.Parse(parts[0], CultureInfo.InvariantCulture), mi = int.Parse(parts[1], CultureInfo.InvariantCulture);
        double sec = parts.Length > 2 ? double.Parse(parts[2], CultureInfo.InvariantCulture) : 0;
        int s = (int)sec, cs = (int)Math.Round((sec - s) * 100);
        return (long)(uint)(Bcd(cs) & 0xFF | (Bcd(s) & 0xFF) << 8 | (Bcd(mi) & 0xFF) << 16 | (Bcd(h) & 0xFF) << 24);
    }
}

// ---- Syntax tree ----

internal abstract record Ex(int Line);
internal sealed record LitEx(int Line, Val Value, ElemKind? Type) : Ex(Line);
internal sealed record NameEx(int Line, string Name) : Ex(Line);
internal sealed record DirectEx(int Line, string Address) : Ex(Line);
internal sealed record MemberEx(int Line, Ex Target, string Member) : Ex(Line);
internal sealed record IndexEx(int Line, Ex Target, List<Ex> Indexes) : Ex(Line);
internal sealed record UnaryEx(int Line, Tk Op, Ex Operand) : Ex(Line);
internal sealed record BinaryEx(int Line, string Op, Ex Left, Ex Right) : Ex(Line);
internal sealed record CallArg(string? Name, Ex Value, bool IsOutput, bool Negated = false);
internal sealed record CallEx(int Line, Ex Target, List<CallArg> Args) : Ex(Line);

internal abstract record St(int Line);
internal sealed record AssignSt(int Line, Ex Target, Ex Value) : St(Line);
internal sealed record CallSt(int Line, CallEx Call) : St(Line);
internal sealed record IfSt(int Line, List<(Ex Cond, List<St> Body)> Branches, List<St>? Else) : St(Line);
internal sealed record CaseLabel(Ex From, Ex? To);
internal sealed record CaseSt(int Line, Ex Selector, List<(List<CaseLabel> Labels, List<St> Body)> Branches, List<St>? Else) : St(Line);
internal sealed record ForSt(int Line, Ex Var, Ex From, Ex To, Ex? By, List<St> Body) : St(Line);
internal sealed record WhileSt(int Line, Ex Cond, List<St> Body) : St(Line);
internal sealed record RepeatSt(int Line, List<St> Body, Ex Until) : St(Line);
internal sealed record ExitSt(int Line) : St(Line);
internal sealed record ReturnSt(int Line) : St(Line);
internal sealed record LabelSt(int Line, string Label) : St(Line);
internal sealed record JumpSt(int Line, string Label) : St(Line);

/// <summary>Recursive-descent parser for Structured Text statements.</summary>
internal sealed class StParser
{
    private readonly List<Token> _t;
    private int _p;

    private StParser(List<Token> tokens) => _t = tokens;

    public static List<St> ParseStatements(string source)
    {
        var p = new StParser(StLexer.Tokenize(source));
        var list = p.StatementList(_ => p.Peek.Kind == Tk.Eof);
        p.Expect(Tk.Eof);
        return list;
    }

    public static Ex ParseExpression(string source)
    {
        var p = new StParser(StLexer.Tokenize(source));
        var e = p.Expression();
        p.Expect(Tk.Eof);
        return e;
    }

    private Token Peek => _t[_p];
    private Token PeekAt(int k) => _t[Math.Min(_p + k, _t.Count - 1)];
    private Token Next() => _t[_p++];

    private bool IsWord(string w, int k = 0) => PeekAt(k).Kind == Tk.Ident && PeekAt(k).Text.Equals(w, StringComparison.OrdinalIgnoreCase);

    private bool AcceptWord(string w)
    {
        if (!IsWord(w)) return false;
        _p++;
        return true;
    }

    private void ExpectWord(string w)
    {
        if (!AcceptWord(w)) throw new PlcCompileException($"Expected {w} but found '{Describe(Peek)}'.", Peek.Line);
    }

    private bool Accept(Tk k)
    {
        if (Peek.Kind != k) return false;
        _p++;
        return true;
    }

    private Token Expect(Tk k)
    {
        if (Peek.Kind != k) throw new PlcCompileException($"Expected {Name(k)} but found '{Describe(Peek)}'.", Peek.Line);
        return Next();
    }

    private static string Describe(Token t) => t.Kind == Tk.Eof ? "end of section" : t.Text;

    private static string Name(Tk k) => k switch
    {
        Tk.Semicolon => "';'", Tk.Assign => "':='", Tk.RParen => "')'", Tk.LParen => "'('", Tk.RBracket => "']'",
        Tk.Colon => "':'", Tk.Ident => "a name", Tk.Eof => "end of section", _ => k.ToString(),
    };

    private static readonly HashSet<string> EndWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "END_IF", "ELSIF", "ELSE", "END_CASE", "END_FOR", "END_WHILE", "UNTIL", "END_REPEAT",
    };

    private List<St> StatementList(Func<Token, bool> stop)
    {
        var list = new List<St>();
        while (!stop(Peek))
        {
            if (Peek.Kind == Tk.Eof) throw new PlcCompileException("Unexpected end of section.", Peek.Line);
            if (Accept(Tk.Semicolon)) continue;
            list.Add(Statement());
        }
        return list;
    }

    private bool AtEndWord() => Peek.Kind == Tk.Ident && EndWords.Contains(Peek.Text);

    private St Statement()
    {
        var tok = Peek;
        int line = tok.Line;
        if (tok.Kind == Tk.Ident)
        {
            switch (tok.Text.ToUpperInvariant())
            {
                case "IF": return If();
                case "CASE": return Case();
                case "FOR": return For();
                case "WHILE":
                {
                    _p++;
                    var cond = Expression();
                    ExpectWord("DO");
                    var body = StatementList(_ => IsWord("END_WHILE"));
                    ExpectWord("END_WHILE");
                    Accept(Tk.Semicolon);
                    return new WhileSt(line, cond, body);
                }
                case "REPEAT":
                {
                    _p++;
                    var body = StatementList(_ => IsWord("UNTIL"));
                    ExpectWord("UNTIL");
                    var cond = Expression();
                    ExpectWord("END_REPEAT");
                    Accept(Tk.Semicolon);
                    return new RepeatSt(line, body, cond);
                }
                case "EXIT": _p++; Expect(Tk.Semicolon); return new ExitSt(line);
                case "RETURN": _p++; Expect(Tk.Semicolon); return new ReturnSt(line);
                case "JUMP":
                {
                    _p++;
                    var label = Expect(Tk.Ident).Text;
                    Expect(Tk.Semicolon);
                    return new JumpSt(line, label);
                }
            }
            // label:
            if (PeekAt(1).Kind == Tk.Colon && PeekAt(2).Kind != Tk.Assign)
            {
                var label = Next().Text;
                Next();
                return new LabelSt(line, label);
            }
        }

        var target = Postfix();
        if (Accept(Tk.Assign))
        {
            var value = Expression();
            Expect(Tk.Semicolon);
            return new AssignSt(line, target, value);
        }
        if (target is CallEx call)
        {
            Expect(Tk.Semicolon);
            return new CallSt(line, call);
        }
        throw new PlcCompileException($"Expected ':=' or a call after '{tok.Text}'.", line);
    }

    private St If()
    {
        int line = Next().Line;
        var branches = new List<(Ex, List<St>)>();
        var cond = Expression();
        ExpectWord("THEN");
        var body = StatementList(_ => IsWord("ELSIF") || IsWord("ELSE") || IsWord("END_IF"));
        branches.Add((cond, body));
        List<St>? els = null;
        while (true)
        {
            if (AcceptWord("ELSIF"))
            {
                var c = Expression();
                ExpectWord("THEN");
                branches.Add((c, StatementList(_ => IsWord("ELSIF") || IsWord("ELSE") || IsWord("END_IF"))));
                continue;
            }
            if (AcceptWord("ELSE")) els = StatementList(_ => IsWord("END_IF"));
            ExpectWord("END_IF");
            Accept(Tk.Semicolon);
            return new IfSt(line, branches, els);
        }
    }

    private St Case()
    {
        int line = Next().Line;
        var selector = Expression();
        ExpectWord("OF");
        var branches = new List<(List<CaseLabel>, List<St>)>();
        List<St>? els = null;
        while (true)
        {
            if (AcceptWord("ELSE"))
            {
                els = StatementList(_ => IsWord("END_CASE"));
                break;
            }
            if (IsWord("END_CASE")) break;
            var labels = new List<CaseLabel>();
            do
            {
                var from = Expression();
                Ex? to = Accept(Tk.DotDot) ? Expression() : null;
                labels.Add(new CaseLabel(from, to));
            } while (Accept(Tk.Comma));
            Expect(Tk.Colon);
            var body = StatementList(_ => IsWord("ELSE") || IsWord("END_CASE") || IsCaseLabelStart());
            branches.Add((labels, body));
        }
        ExpectWord("END_CASE");
        Accept(Tk.Semicolon);
        return new CaseSt(line, selector, branches, els);
    }

    /// <summary>True when the tokens ahead look like "label:" or "label, label:" or "a..b:" of a CASE branch.</summary>
    private bool IsCaseLabelStart()
    {
        int k = 0;
        while (true)
        {
            var t = PeekAt(k);
            if (t.Kind == Tk.Minus) { k++; t = PeekAt(k); }
            if (t.Kind is not (Tk.Integer or Tk.Ident or Tk.Typed)) return false;
            if (t.Kind == Tk.Ident && EndWords.Contains(t.Text)) return false;
            k++;
            // An enumerated or named constant label may be qualified: Name.Value
            while (PeekAt(k).Kind == Tk.Dot && PeekAt(k + 1).Kind == Tk.Ident) k += 2;
            var nx = PeekAt(k);
            if (nx.Kind == Tk.Colon && PeekAt(k + 1).Kind != Tk.Assign) return true;
            if (nx.Kind == Tk.DotDot || nx.Kind == Tk.Comma) { k++; continue; }
            return false;
        }
    }

    private St For()
    {
        int line = Next().Line;
        var v = Postfix();
        Expect(Tk.Assign);
        var from = Expression();
        ExpectWord("TO");
        var to = Expression();
        Ex? by = AcceptWord("BY") ? Expression() : null;
        ExpectWord("DO");
        var body = StatementList(_ => IsWord("END_FOR"));
        ExpectWord("END_FOR");
        Accept(Tk.Semicolon);
        return new ForSt(line, v, from, to, by, body);
    }

    // ---- Expressions, lowest precedence first ----

    private Ex Expression() => Or();

    private Ex Or()
    {
        var e = Xor();
        while (IsWord("OR")) { int l = Next().Line; e = new BinaryEx(l, "OR", e, Xor()); }
        return e;
    }

    private Ex Xor()
    {
        var e = And();
        while (IsWord("XOR")) { int l = Next().Line; e = new BinaryEx(l, "XOR", e, And()); }
        return e;
    }

    private Ex And()
    {
        var e = Comparison();
        while (IsWord("AND") || Peek.Kind == Tk.Amp) { int l = Next().Line; e = new BinaryEx(l, "AND", e, Comparison()); }
        return e;
    }

    private Ex Comparison()
    {
        var e = Equality();
        return e;
    }

    private Ex Equality()
    {
        var e = Relational();
        while (Peek.Kind is Tk.Eq or Tk.Ne)
        {
            var t = Next();
            e = new BinaryEx(t.Line, t.Kind == Tk.Eq ? "=" : "<>", e, Relational());
        }
        return e;
    }

    private Ex Relational()
    {
        var e = Additive();
        while (Peek.Kind is Tk.Lt or Tk.Le or Tk.Gt or Tk.Ge)
        {
            var t = Next();
            e = new BinaryEx(t.Line, t.Text, e, Additive());
        }
        return e;
    }

    private Ex Additive()
    {
        var e = Term();
        while (Peek.Kind is Tk.Plus or Tk.Minus)
        {
            var t = Next();
            e = new BinaryEx(t.Line, t.Text, e, Term());
        }
        return e;
    }

    private Ex Term()
    {
        var e = PowerExpr();
        while (Peek.Kind is Tk.Star or Tk.Slash || IsWord("MOD"))
        {
            var t = Next();
            e = new BinaryEx(t.Line, t.Kind == Tk.Ident ? "MOD" : t.Text, e, PowerExpr());
        }
        return e;
    }

    private Ex PowerExpr()
    {
        var e = Unary();
        if (Peek.Kind == Tk.Power)
        {
            var t = Next();
            return new BinaryEx(t.Line, "**", e, PowerExpr());
        }
        return e;
    }

    private Ex Unary()
    {
        if (Peek.Kind == Tk.Minus)
        {
            var t = Next();
            var operand = Unary();
            if (operand is LitEx lit && lit.Value.K is VK.Int or VK.Real)
                return lit with { Value = lit.Value.K == VK.Int ? Val.Int(-lit.Value.I) : Val.Real(-lit.Value.R) };
            return new UnaryEx(t.Line, Tk.Minus, operand);
        }
        if (Peek.Kind == Tk.Plus) { Next(); return Unary(); }
        if (IsWord("NOT")) { var t = Next(); return new UnaryEx(t.Line, Tk.Ident, Unary()); }
        return Postfix();
    }

    private Ex Postfix()
    {
        var e = Primary();
        while (true)
        {
            if (Peek.Kind == Tk.Dot)
            {
                int line = Next().Line;
                var m = Next();
                if (m.Kind is not (Tk.Ident or Tk.Integer)) throw new PlcCompileException($"Expected a member name after '.' but found '{m.Text}'.", line);
                e = new MemberEx(line, e, m.Text);
                continue;
            }
            if (Peek.Kind == Tk.LBracket)
            {
                int line = Next().Line;
                var idx = new List<Ex> { Expression() };
                while (Accept(Tk.Comma)) idx.Add(Expression());
                Expect(Tk.RBracket);
                e = new IndexEx(line, e, idx);
                continue;
            }
            if (Peek.Kind == Tk.LParen && e is NameEx or MemberEx or IndexEx)
            {
                int line = Next().Line;
                var args = new List<CallArg>();
                if (!Accept(Tk.RParen))
                {
                    do args.Add(Argument()); while (Accept(Tk.Comma));
                    Expect(Tk.RParen);
                }
                e = new CallEx(line, e, args);
                continue;
            }
            return e;
        }
    }

    private CallArg Argument()
    {
        bool negated = false;
        if (IsWord("NOT") && PeekAt(1).Kind == Tk.Ident && PeekAt(2).Kind == Tk.OutAssign) { Next(); negated = true; }
        if (Peek.Kind == Tk.Ident && PeekAt(1).Kind is Tk.Assign or Tk.OutAssign)
        {
            var name = Next().Text;
            bool output = Next().Kind == Tk.OutAssign;
            if (output && Peek.Kind == Tk.RParen) return new CallArg(name, new LitEx(Peek.Line, Val.Zero, null), true, negated);
            return new CallArg(name, output ? Postfix() : Expression(), output, negated);
        }
        return new CallArg(null, Expression(), false);
    }

    private Ex Primary()
    {
        var t = Next();
        switch (t.Kind)
        {
            case Tk.Integer:
            case Tk.Real:
            case Tk.Time:
            case Tk.Typed:
            case Tk.String:
                return new LitEx(t.Line, t.Value, t.Type);
            case Tk.Direct:
                return new DirectEx(t.Line, t.Text);
            case Tk.LParen:
            {
                var e = Expression();
                Expect(Tk.RParen);
                return e;
            }
            case Tk.Ident:
                if (t.Text.Equals("TRUE", StringComparison.OrdinalIgnoreCase)) return new LitEx(t.Line, Val.True, ElemKind.Bool);
                if (t.Text.Equals("FALSE", StringComparison.OrdinalIgnoreCase)) return new LitEx(t.Line, Val.False, ElemKind.Bool);
                return new NameEx(t.Line, t.Text);
        }
        throw new PlcCompileException($"Unexpected '{Describe(t)}'.", t.Line);
    }
}
