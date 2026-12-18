using System.Collections.Generic;
using DeveloperTools.Localization;

namespace DeveloperTools.Tools.Formatting;

public enum CLanguage { CSharp, C, Cpp, Java, JavaScript, TypeScript, Kotlin, Go, Rust, Swift, Dart }

public enum CTokenKind { Code, String, Char, LineComment, BlockComment, Preprocessor, Open, Close, NewLine }

/// <summary>A token of C-family source. Code tokens are identifier runs or punctuation runs; brackets are single characters.</summary>
public readonly record struct CToken(CTokenKind Kind, int Start, int Length)
{
    public int End => Start + Length;
}

/// <summary>
/// One table-driven tokenizer for the C-family languages: it knows each language's string, char and comment forms so
/// the re-indenter never looks inside them, and checks that brackets balance. Whitespace is skipped; newlines outside
/// strings and comments become <see cref="CTokenKind.NewLine"/> tokens.
/// </summary>
public static class CLexer
{
    public static IReadOnlyList<CToken> Tokenize(string text, CLanguage lang, out FormatResult? error)
    {
        var lexer = new Lexer(text, lang);
        var tokens = lexer.Run();
        error = lexer.Error;
        return tokens;
    }

    private enum Hole { None, Dollar, CSharp, Swift }

    private sealed class Lexer(string s, CLanguage lang)
    {
        private readonly List<CToken> _tokens = [];
        public FormatResult? Error;

        // The last significant token (also inside interpolation holes), for telling a JS regex literal from a division.
        private CTokenKind _lastKind = CTokenKind.NewLine;
        private string _lastText = "";
        private int _lastEnd;
        private bool _lastClosesHeader; // `)` of `if (…)`, `while (…)`, `for (…)`: a regex may follow
        private bool _lastNonNull;      // TS non-null `x!`: a division follows

        private bool IsJs => lang is CLanguage.JavaScript or CLanguage.TypeScript;
        private bool NestedComments => lang is CLanguage.Rust or CLanguage.Swift or CLanguage.Kotlin or CLanguage.Dart;
        private bool IsCOrCpp => lang is CLanguage.C or CLanguage.Cpp;

        public List<CToken> Run()
        {
            var stack = new List<int>();
            var lineStart = true;
            var i = 0;
            if (IsJs && s.StartsWith("#!"))
            {
                i = LineEnd(0);
                Add(CTokenKind.LineComment, 0, i);
            }

            while (i < s.Length && Error is null)
            {
                var c = s[i];
                if (c == '\n')
                {
                    Add(CTokenKind.NewLine, i, i + 1);
                    i++;
                    lineStart = true;
                    continue;
                }
                if (char.IsWhiteSpace(c))
                {
                    i++;
                    continue;
                }
                if (lineStart && c == '#' && IsDirective(i))
                {
                    var end = ScanPreprocessor(i);
                    Add(CTokenKind.Preprocessor, i, end);
                    i = end;
                    continue;
                }
                lineStart = false;

                var literalEnd = TryScanLiteral(i, out var kind);
                if (Error is not null)
                    break;
                if (literalEnd > i)
                {
                    Add(kind, i, literalEnd);
                    i = literalEnd;
                    continue;
                }

                if (c is '(' or '[' or '{')
                {
                    stack.Add(i);
                    Add(CTokenKind.Open, i, i + 1);
                    i++;
                    continue;
                }
                if (c is ')' or ']' or '}')
                {
                    if (stack.Count == 0)
                    {
                        Fail("Can't format: `{0}` on line {1} has no opening bracket", i, c.ToString());
                        break;
                    }
                    var open = stack[^1];
                    if (Closer(s[open]) != c)
                    {
                        Fail("Can't format: `{0}` opened on line {1} is never closed", open, s[open].ToString());
                        break;
                    }
                    stack.RemoveAt(stack.Count - 1);
                    Add(CTokenKind.Close, i, i + 1, open);
                    i++;
                    continue;
                }

                if (IsIdent(c))
                {
                    var j = i;
                    while (j < s.Length && IsIdent(s[j])) j++;
                    var prefixed = TryScanPrefixed(i, j);
                    if (Error is not null)
                        break;
                    if (prefixed > j)
                    {
                        Add(CTokenKind.String, i, prefixed);
                        i = prefixed;
                    }
                    else
                    {
                        Add(CTokenKind.Code, i, j);
                        i = j;
                    }
                    continue;
                }

                // Punctuation: extend the previous punctuation run when adjacent.
                if (_tokens.Count > 0 && _tokens[^1] is { Kind: CTokenKind.Code } last && last.End == i && !IsIdent(s[last.Start]))
                {
                    _tokens[^1] = last with { Length = last.Length + 1 };
                    Note(CTokenKind.Code, i, i + 1);
                }
                else
                    Add(CTokenKind.Code, i, i + 1);
                i++;
            }

            if (Error is null && stack.Count > 0)
                Fail("Can't format: `{0}` opened on line {1} is never closed", stack[^1], s[stack[^1]].ToString());
            return _tokens;
        }

        private static char Closer(char open) => open switch { '(' => ')', '[' => ']', _ => '}' };

        private bool IsIdent(char c) => char.IsLetterOrDigit(c) || c == '_' || (c == '$' && lang != CLanguage.CSharp);

        private void Add(CTokenKind kind, int start, int end, int opener = -1)
        {
            _tokens.Add(new CToken(kind, start, end - start));
            Note(kind, start, end, opener);
        }

        /// <summary>Remembers the last significant token; adjacent punctuation joins one run (<c>!</c> then <c>=</c> is <c>!=</c>).</summary>
        private void Note(CTokenKind kind, int start, int end, int opener = -1)
        {
            if (kind is CTokenKind.LineComment or CTokenKind.BlockComment or CTokenKind.NewLine or CTokenKind.Preprocessor)
                return;
            var text = kind is CTokenKind.Code or CTokenKind.Open or CTokenKind.Close ? s.Substring(start, end - start) : "";
            var operandBefore = _lastEnd == start
                                && ((_lastKind == CTokenKind.Code && _lastText.Length > 0 && IsIdent(_lastText[0]))
                                    || (_lastKind == CTokenKind.Close && _lastText is ")" or "]"));
            var joins = kind == CTokenKind.Code && !IsIdent(s[start]) && _lastKind == CTokenKind.Code && _lastEnd == start
                        && _lastText.Length > 0 && !IsIdent(_lastText[0]);
            _lastNonNull = !joins && text == "!" && operandBefore;
            if (joins)
                text = _lastText + text;
            _lastClosesHeader = kind == CTokenKind.Close && text == ")" && opener >= 0 && WordBefore(opener) is "if" or "while" or "for" or "with";
            _lastKind = kind;
            _lastText = text;
            _lastEnd = end;
        }

        private string WordBefore(int i)
        {
            var end = i;
            while (end > 0 && char.IsWhiteSpace(s[end - 1])) end--;
            var start = end;
            while (start > 0 && IsIdent(s[start - 1])) start--;
            return s.Substring(start, end - start);
        }

        private void Fail(string message, int offset, string? bracket = null)
        {
            var (line, column) = FormatCore.LineColumn(s, offset);
            var text = bracket is null ? Loc.F(message, line) : Loc.F(message, bracket, line);
            Error = FormatResult.Fail(text, line, column);
        }

        private void FailString(int start) => Fail("Can't format: the string that starts on line {0} is never closed", start);

        private int LineEnd(int i)
        {
            while (i < s.Length && s[i] != '\n') i++;
            return i;
        }

        private bool At(int i, string what) => string.CompareOrdinal(s, i, what, 0, what.Length) == 0;

        private bool IsDirective(int i)
        {
            if (lang is CLanguage.CSharp or CLanguage.C or CLanguage.Cpp)
                return true;
            if (lang != CLanguage.Swift)
                return false;
            var j = i + 1;
            while (j < s.Length && char.IsLetter(s[j])) j++;
            return s.Substring(i + 1, j - i - 1) is "if" or "elseif" or "else" or "endif" or "warning" or "error" or "sourceLocation";
        }

        /// <summary>A directive runs to the end of the line, plus lines joined by a trailing backslash (C/C++).</summary>
        private int ScanPreprocessor(int i)
        {
            while (i < s.Length)
            {
                var c = s[i];
                if (c == '\n')
                {
                    var k = i - 1;
                    if (k >= 0 && s[k] == '\r') k--;
                    if (IsCOrCpp && k >= 0 && s[k] == '\\')
                    {
                        i++;
                        continue;
                    }
                    return i;
                }
                if (IsCOrCpp && c == '/' && i + 1 < s.Length && s[i + 1] == '*')
                {
                    var close = s.IndexOf("*/", i + 2, System.StringComparison.Ordinal);
                    if (close < 0)
                    {
                        Fail("Can't format: the comment that starts on line {0} is never closed", i);
                        return s.Length;
                    }
                    i = close + 2;
                    continue;
                }
                if (IsCOrCpp && c == '/' && i + 1 < s.Length && s[i + 1] == '/')
                    return LineEnd(i);
                i++;
            }
            return i;
        }

        /// <summary>Strings, chars and comments that start at <paramref name="i"/> with punctuation; returns the end, or <paramref name="i"/> when none starts here.</summary>
        private int TryScanLiteral(int i, out CTokenKind kind)
        {
            kind = CTokenKind.String;
            var c = s[i];
            var next = i + 1 < s.Length ? s[i + 1] : '\0';
            switch (c)
            {
                case '/' when next == '/':
                    kind = CTokenKind.LineComment;
                    return LineEnd(i);
                case '/' when next == '*':
                    kind = CTokenKind.BlockComment;
                    return ScanBlockComment(i);
                case '/' when IsJs && RegexAllowed():
                    return ScanRegex(i);
                case '"':
                    return ScanDoubleQuote(i, i);
                case '\'':
                    return ScanSingleQuote(i, out kind);
                case '`' when lang is CLanguage.Go:
                    return ScanString(i, i + 1, "`", escapes: false, multiLine: true, Hole.None);
                case '`' when IsJs:
                    return ScanString(i, i + 1, "`", escapes: true, multiLine: true, Hole.Dollar);
                case '`' when lang is CLanguage.Kotlin or CLanguage.Swift:
                    return ScanString(i, i + 1, "`", escapes: false, multiLine: false, Hole.None);
                case '@' when lang == CLanguage.CSharp && next == '"':
                    return ScanVerbatim(i, i + 2, Hole.None);
                case '@' when lang == CLanguage.CSharp && next == '$' && i + 2 < s.Length && s[i + 2] == '"':
                    return ScanVerbatim(i, i + 3, Hole.CSharp);
                case '$' when lang == CLanguage.CSharp:
                    return ScanCSharpInterpolated(i);
                case '#' when lang == CLanguage.Swift:
                    return ScanSwiftRaw(i);
            }
            return i;
        }

        private int ScanBlockComment(int i)
        {
            var depth = 0;
            var k = i;
            while (k + 1 < s.Length)
            {
                if (s[k] == '/' && s[k + 1] == '*')
                {
                    depth++;
                    k += 2;
                    if (!NestedComments && depth > 1) depth = 1;
                    continue;
                }
                if (s[k] == '*' && s[k + 1] == '/')
                {
                    k += 2;
                    if (--depth == 0)
                        return k;
                    continue;
                }
                k++;
            }
            Fail("Can't format: the comment that starts on line {0} is never closed", i);
            return s.Length;
        }

        private bool RegexAllowed()
        {
            if (_lastKind == CTokenKind.NewLine || _lastKind == CTokenKind.Open)
                return true;
            // After a block's `}` or an `if (…)` header a statement starts; after `)` / `]` of an expression it is a division.
            if (_lastKind == CTokenKind.Close)
                return _lastText == "}" || _lastClosesHeader;
            if (_lastKind != CTokenKind.Code || _lastText.Length == 0)
                return false;
            if (!IsIdent(_lastText[0]))
                return !_lastNonNull && !_lastText.EndsWith("++") && !_lastText.EndsWith("--");
            return _lastText is "return" or "typeof" or "case" or "do" or "else" or "in" or "of" or "new" or "delete"
                or "void" or "throw" or "instanceof" or "yield" or "await";
        }

        private int ScanRegex(int i)
        {
            var k = i + 1;
            var inClass = false;
            while (k < s.Length && s[k] != '\n')
            {
                var c = s[k];
                if (c == '\\') k++;
                else if (c == '[') inClass = true;
                else if (c == ']') inClass = false;
                else if (c == '/' && !inClass)
                {
                    k++;
                    while (k < s.Length && char.IsLetter(s[k])) k++;
                    return k;
                }
                k++;
            }
            FailString(i);
            return s.Length;
        }

        private int ScanDoubleQuote(int start, int q)
        {
            var triple = At(q, "\"\"\"");
            switch (lang)
            {
                case CLanguage.CSharp:
                {
                    var n = 0;
                    while (q + n < s.Length && s[q + n] == '"') n++;
                    if (n >= 3)
                        return ScanString(start, q + n, new string('"', n), escapes: false, multiLine: true, Hole.None);
                    return ScanString(start, q + 1, "\"", escapes: true, multiLine: false, Hole.None);
                }
                case CLanguage.Java when triple:
                    return ScanString(start, q + 3, "\"\"\"", escapes: true, multiLine: true, Hole.None);
                case CLanguage.Kotlin when triple:
                    return ScanString(start, q + 3, "\"\"\"", escapes: false, multiLine: true, Hole.Dollar);
                case CLanguage.Kotlin:
                    return ScanString(start, q + 1, "\"", escapes: true, multiLine: false, Hole.Dollar);
                case CLanguage.Swift:
                    return triple
                        ? ScanString(start, q + 3, "\"\"\"", escapes: true, multiLine: true, Hole.Swift)
                        : ScanString(start, q + 1, "\"", escapes: true, multiLine: false, Hole.Swift);
                case CLanguage.Dart:
                    return triple
                        ? ScanString(start, q + 3, "\"\"\"", escapes: true, multiLine: true, Hole.Dollar)
                        : ScanString(start, q + 1, "\"", escapes: true, multiLine: false, Hole.Dollar);
                case CLanguage.Rust:
                    return ScanString(start, q + 1, "\"", escapes: true, multiLine: true, Hole.None);
                default:
                    return ScanString(start, q + 1, "\"", escapes: true, multiLine: false, Hole.None);
            }
        }

        private int ScanSingleQuote(int i, out CTokenKind kind)
        {
            kind = CTokenKind.Char;
            switch (lang)
            {
                case CLanguage.JavaScript or CLanguage.TypeScript:
                    kind = CTokenKind.String;
                    return ScanString(i, i + 1, "'", escapes: true, multiLine: false, Hole.None);
                case CLanguage.Dart:
                    kind = CTokenKind.String;
                    return At(i, "'''")
                        ? ScanString(i, i + 3, "'''", escapes: true, multiLine: true, Hole.Dollar)
                        : ScanString(i, i + 1, "'", escapes: true, multiLine: false, Hole.Dollar);
                case CLanguage.Swift:
                    return i;
                case CLanguage.Rust:
                {
                    // 'x' and '\n' are chars; 'a (a lifetime or loop label) is code.
                    if (i + 1 < s.Length && s[i + 1] == '\\')
                        return ScanString(i, i + 1, "'", escapes: true, multiLine: false, Hole.None);
                    var width = i + 1 < s.Length && char.IsHighSurrogate(s[i + 1]) ? 2 : 1;
                    if (i + 1 + width < s.Length && s[i + 1] != '\n' && s[i + 1 + width] == '\'')
                        return i + 2 + width;
                    return i;
                }
                case CLanguage.C or CLanguage.Cpp:
                {
                    // A digit separator (1'000'000) follows a number.
                    var j = i;
                    while (j > 0 && IsIdent(s[j - 1])) j--;
                    if (j < i && char.IsDigit(s[j]))
                        return i;
                    return ScanString(i, i + 1, "'", escapes: true, multiLine: false, Hole.None);
                }
                default:
                    return ScanString(i, i + 1, "'", escapes: true, multiLine: false, Hole.None);
            }
        }

        /// <summary>Strings introduced by an identifier prefix: C++ <c>R"x(…)x"</c>, Rust <c>r#"…"#</c>, Dart <c>r'…'</c>.</summary>
        private int TryScanPrefixed(int start, int wordEnd)
        {
            if (wordEnd >= s.Length)
                return wordEnd;
            var word = s.Substring(start, wordEnd - start);
            var c = s[wordEnd];
            if (IsCOrCpp && c == '"' && word is "R" or "u8R" or "uR" or "UR" or "LR")
            {
                var open = wordEnd + 1;
                while (open < s.Length && open - wordEnd <= 17 && s[open] is not ('(' or ')' or '\\' or '"') && !char.IsWhiteSpace(s[open]))
                    open++;
                if (open < s.Length && s[open] == '(')
                {
                    var delimiter = s.Substring(wordEnd + 1, open - wordEnd - 1);
                    return ScanString(start, open + 1, ")" + delimiter + "\"", escapes: false, multiLine: true, Hole.None);
                }
                return wordEnd;
            }
            if (lang == CLanguage.Rust && word is "r" or "br" or "cr" && c is '"' or '#')
            {
                var q = wordEnd;
                while (q < s.Length && s[q] == '#') q++;
                if (q < s.Length && s[q] == '"')
                    return ScanString(start, q + 1, "\"" + new string('#', q - wordEnd), escapes: false, multiLine: true, Hole.None);
                return wordEnd;
            }
            if (lang == CLanguage.Dart && word == "r" && c is '"' or '\'')
            {
                var triple = new string(c, 3);
                return At(wordEnd, triple)
                    ? ScanString(start, wordEnd + 3, triple, escapes: false, multiLine: true, Hole.None)
                    : ScanString(start, wordEnd + 1, c.ToString(), escapes: false, multiLine: false, Hole.None);
            }
            return wordEnd;
        }

        private int ScanCSharpInterpolated(int i)
        {
            var k = i;
            while (k < s.Length && s[k] == '$') k++;
            if (k < s.Length && s[k] == '@' && k + 1 < s.Length && s[k + 1] == '"')
                return ScanVerbatim(i, k + 2, Hole.CSharp);
            if (k >= s.Length || s[k] != '"')
                return i;
            var n = 0;
            while (k + n < s.Length && s[k + n] == '"') n++;
            if (n >= 3)
                return ScanString(i, k + n, new string('"', n), escapes: false, multiLine: true, Hole.None);
            return ScanString(i, k + 1, "\"", escapes: true, multiLine: false, Hole.CSharp);
        }

        /// <summary>C# <c>@"…"</c>: spans lines, <c>""</c> is a quote, no backslash escapes.</summary>
        private int ScanVerbatim(int start, int k, Hole hole)
        {
            while (k < s.Length)
            {
                var c = s[k];
                if (c == '"')
                {
                    if (k + 1 < s.Length && s[k + 1] == '"')
                    {
                        k += 2;
                        continue;
                    }
                    return k + 1;
                }
                if (hole == Hole.CSharp && (c == '{' || c == '}'))
                {
                    if (k + 1 < s.Length && s[k + 1] == c)
                    {
                        k += 2;
                        continue;
                    }
                    if (c == '{')
                    {
                        k = ScanHole(start, k + 1, '}');
                        if (Error is not null) return s.Length;
                        continue;
                    }
                }
                k++;
            }
            FailString(start);
            return s.Length;
        }

        /// <summary>Swift <c>#"…"#</c> (any number of #, optionally triple-quoted).</summary>
        private int ScanSwiftRaw(int i)
        {
            var q = i;
            while (q < s.Length && s[q] == '#') q++;
            if (q >= s.Length || s[q] != '"')
                return i;
            var hashes = new string('#', q - i);
            return At(q, "\"\"\"")
                ? ScanString(i, q + 3, "\"\"\"" + hashes, escapes: false, multiLine: true, Hole.None)
                : ScanString(i, q + 1, "\"" + hashes, escapes: false, multiLine: false, Hole.None);
        }

        private int ScanString(int start, int k, string closer, bool escapes, bool multiLine, Hole hole)
        {
            while (k < s.Length)
            {
                var c = s[k];
                if (At(k, closer))
                {
                    k += closer.Length;
                    // Kotlin: """a"""" ends with the last three quotes of the run.
                    if (closer == "\"\"\"" && lang == CLanguage.Kotlin)
                        while (k < s.Length && s[k] == '"') k++;
                    return k;
                }
                if (hole == Hole.Swift && c == '\\' && k + 1 < s.Length && s[k + 1] == '(')
                {
                    k = ScanHole(start, k + 2, ')');
                    if (Error is not null) return s.Length;
                    continue;
                }
                if (escapes && c == '\\')
                {
                    k += 2;
                    if (k < s.Length && s[k - 1] == '\r' && s[k] == '\n') k++;
                    continue;
                }
                if (c == '\n' && !multiLine)
                    break;
                if (hole == Hole.Dollar && c == '$' && k + 1 < s.Length && s[k + 1] == '{')
                {
                    k = ScanHole(start, k + 2, '}');
                    if (Error is not null) return s.Length;
                    continue;
                }
                if (hole == Hole.CSharp && (c == '{' || c == '}'))
                {
                    if (k + 1 < s.Length && s[k + 1] == c)
                    {
                        k += 2;
                        continue;
                    }
                    if (c == '{')
                    {
                        k = ScanHole(start, k + 1, '}');
                        if (Error is not null) return s.Length;
                        continue;
                    }
                }
                k++;
            }
            FailString(start);
            return s.Length;
        }

        /// <summary>An interpolation hole: code up to the matching <paramref name="close"/>, which may contain strings and brackets.</summary>
        private int ScanHole(int stringStart, int k, char close)
        {
            // The hole is code: track its tokens (for regex detection) and restore the outer state afterwards.
            var saved = (_lastKind, _lastText, _lastEnd, _lastClosesHeader, _lastNonNull);
            (_lastKind, _lastText, _lastEnd, _lastClosesHeader, _lastNonNull) = (CTokenKind.Open, "(", k, false, false);
            var opens = new List<int>();
            while (k < s.Length)
            {
                var c = s[k];
                if (c == close && opens.Count == 0)
                {
                    (_lastKind, _lastText, _lastEnd, _lastClosesHeader, _lastNonNull) = saved;
                    return k + 1;
                }
                if (char.IsWhiteSpace(c))
                {
                    k++;
                    continue;
                }
                if (c is '(' or '[' or '{')
                {
                    opens.Add(k);
                    Note(CTokenKind.Open, k, k + 1);
                    k++;
                    continue;
                }
                if (c is ')' or ']' or '}')
                {
                    var opener = opens.Count > 0 ? opens[^1] : -1;
                    if (opens.Count > 0)
                        opens.RemoveAt(opens.Count - 1);
                    Note(CTokenKind.Close, k, k + 1, opener);
                    k++;
                    continue;
                }
                if (IsIdent(c))
                {
                    var j = k;
                    while (j < s.Length && IsIdent(s[j])) j++;
                    Note(CTokenKind.Code, k, j);
                    k = j;
                    continue;
                }
                var end = TryScanLiteral(k, out var kind);
                if (Error is not null)
                    return s.Length;
                if (end > k)
                {
                    Note(kind, k, end);
                    k = end;
                    continue;
                }
                Note(CTokenKind.Code, k, k + 1);
                k++;
            }
            FailString(stringStart);
            return s.Length;
        }
    }
}
