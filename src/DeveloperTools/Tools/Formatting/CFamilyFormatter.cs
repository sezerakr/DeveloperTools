using System;
using System.Collections.Generic;
using System.Text;

namespace DeveloperTools.Tools.Formatting;

/// <summary>
/// Re-indents C-family code by bracket depth without moving braces or rewrapping lines: one level per line that leaves
/// brackets open, at most one continuation level, alignment inside parentheses kept. Strings, comments and
/// preprocessor lines keep their contents. See the spec section "C-family re-indenter".
/// </summary>
public sealed class CFamilyFormatter(CLanguage lang) : IFormatter
{
    public FormatResult Format(string text, FormatOptions options)
    {
        var raw = FormatUnnormalized(text, options.IndentUnit, out var verbatim);
        return raw.IsOk ? FormatResult.Ok(FormatCore.Normalize(raw.Text!, text, options.NewLine, verbatim)) : raw;
    }

    /// <summary>The re-indented text before <see cref="FormatCore.Normalize"/> (newlines are <c>\n</c>), with the 0-based lines that must be kept as they are.</summary>
    internal FormatResult FormatUnnormalized(string text, string indentUnit, out HashSet<int> verbatim)
    {
        verbatim = [];
        var src = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var tokens = CLexer.Tokenize(src, lang, out var error);
        if (error is { } failure)
            return failure;
        var (formatted, lines) = new Reindenter(src, tokens, lang, indentUnit).Run();
        verbatim = [.. lines];
        return FormatResult.Ok(formatted);
    }

    private enum LineKind { Blank, Copy, Star, Preprocessor, Comment, Code }

    private sealed class Frame
    {
        public char Kind;
        /// <summary>The line the bracket is on.</summary>
        public int Line;
        /// <summary>The line its indent derives from: <see cref="Line"/>, or where the multi-line string that line ends started.</summary>
        public int RefLine;
        public int Token;
        /// <summary>A brace starting an expression (initializer list, object literal): members one level in, or aligned (see Loose).</summary>
        public bool Tolerant;
        /// <summary>For a switch body: <c>case</c> labels sit at the switch's level (gofmt, Swift, clang-format's default).</summary>
        public bool CaseAtSwitchLevel;
        /// <summary>C/C++ <c>namespace</c> / <c>extern "C"</c> block whose first code line decides whether its contents are indented.</summary>
        public bool NoLevelPending;
        public int SavedStatement;
        public string OpenerIndent = "";
        public string Body = "";
        public bool IsSwitch;
        public bool SeenCase;
    }

    private sealed class Reindenter
    {
        private static readonly HashSet<string> BinaryStart =
        [
            "?", ":", "=>", "->", "?:", "??", "&&", "||", "+", "-", "*", "/", "%", "&", "|", "^", "==", "!=", "===",
            "!==", "<", ">", "<=", ">=", "<<", ">>", ">>>", "=", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=",
            "<<=", ">>=", "??="
        ];

        // No "<", ">", ">>" (generics), "*", "&" (pointer and reference types) or "?" (nullable types).
        private static readonly HashSet<string> BinaryEnd =
        [
            "+", "-", "/", "%", "|", "^", "&&", "||", "??", "?:", "==", "!=", "===", "!==", "<=", ">=", "<<", "=",
            "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "<<=", ">>=", "??=", ":=", "=>", "->", "."
        ];

        private readonly string _src;
        private readonly IReadOnlyList<CToken> _tokens;
        private readonly CLanguage _lang;
        private readonly string _unit;
        private readonly string[] _lines;
        private readonly int[] _lineStart;
        private readonly int[] _tokenLine;
        private readonly int[] _match;
        private readonly int[] _firstTok, _lastTok, _firstSig, _lastSig, _inside;
        private readonly LineKind[] _kind;
        private readonly string[] _old, _new, _fallback;
        private readonly bool[] _isCont, _contLineRelative, _parenContext, _opened, _label, _listItem;
        private readonly HashSet<int> _verbatim = [];
        private readonly Dictionary<int, bool> _starComments = [];
        private readonly List<Frame> _stack = [];
        private int _statement = -1;
        private int _subExpression = -1, _subExpressionOf = -2;
        private int _prevCode = -1;

        /// <summary>The code line before each code line (its header, for a brace or body that starts a line).</summary>
        private readonly int[] _prevOf;
        /// <summary>The braceless header line (<c>if (…)</c>, <c>else</c>, <c>for (…)</c>) each line is the body of, or -1.</summary>
        private readonly int[] _bodyOf;
        /// <summary>An <c>if</c> that an <c>else</c> already belongs to.</summary>
        private readonly bool[] _elseBound;

        public Reindenter(string src, IReadOnlyList<CToken> tokens, CLanguage lang, string unit)
        {
            _src = src;
            _tokens = tokens;
            _lang = lang;
            _unit = unit;
            _lines = src.Split('\n');
            var n = _lines.Length;
            _lineStart = new int[n];
            for (int k = 1, offset = 0; k < n; k++)
            {
                offset += _lines[k - 1].Length + 1;
                _lineStart[k] = offset;
            }
            _tokenLine = new int[tokens.Count];
            _match = new int[tokens.Count];
            _firstTok = Filled(n);
            _lastTok = Filled(n);
            _firstSig = Filled(n);
            _lastSig = Filled(n);
            _inside = Filled(n);
            _kind = new LineKind[n];
            _old = new string[n];
            _new = new string[n];
            _fallback = new string[n];
            _isCont = new bool[n];
            _contLineRelative = new bool[n];
            _parenContext = new bool[n];
            _opened = new bool[n];
            _label = new bool[n];
            _listItem = new bool[n];
            _prevOf = Filled(n);
            _bodyOf = Filled(n);
            _elseBound = new bool[n];
        }

        private static int[] Filled(int n)
        {
            var a = new int[n];
            Array.Fill(a, -1);
            return a;
        }

        public (string Text, IReadOnlySet<int> Verbatim) Run()
        {
            IndexTokens();
            for (var k = 0; k < _lines.Length; k++)
            {
                _old[k] = LeadingWhitespace(_lines[k]);
                _new[k] = _old[k];
                ClassifyAndIndent(k);
            }

            // Comment lines take the indent of the code line they introduce, unless that line closes a block or is an
            // access or goto label (which may sit left of the code).
            for (var k = 0; k < _lines.Length; k++)
            {
                if (_kind[k] != LineKind.Comment)
                    continue;
                var next = k + 1;
                while (next < _lines.Length && _kind[next] != LineKind.Code) next++;
                _new[k] = next < _lines.Length && _tokens[_firstSig[next]].Kind != CTokenKind.Close && !_label[next] ? _new[next] : _fallback[k];
            }

            var sb = new StringBuilder(_src.Length + 64);
            for (var k = 0; k < _lines.Length; k++)
            {
                if (k > 0)
                    sb.Append('\n');
                var line = _lines[k];
                switch (_kind[k])
                {
                    case LineKind.Blank:
                        break;
                    case LineKind.Copy or LineKind.Preprocessor:
                        sb.Append(line);
                        break;
                    case LineKind.Star:
                        sb.Append(_new[_tokenLine[_inside[k]]]).Append(' ').Append(line, _old[k].Length, line.Length - _old[k].Length);
                        break;
                    default:
                        sb.Append(_new[k]).Append(line, _old[k].Length, line.Length - _old[k].Length);
                        break;
                }
            }
            return (sb.ToString(), _verbatim);
        }

        private void IndexTokens()
        {
            var open = new Stack<int>();
            var line = 0;
            for (var t = 0; t < _tokens.Count; t++)
            {
                var tok = _tokens[t];
                while (line + 1 < _lines.Length && _lineStart[line + 1] <= tok.Start) line++;
                _tokenLine[t] = line;
                _match[t] = -1;
                if (tok.Kind == CTokenKind.NewLine)
                    continue;
                if (_firstTok[line] < 0) _firstTok[line] = t;
                _lastTok[line] = t;
                if (tok.Kind is CTokenKind.Code or CTokenKind.String or CTokenKind.Char or CTokenKind.Open or CTokenKind.Close)
                {
                    if (_firstSig[line] < 0) _firstSig[line] = t;
                    _lastSig[line] = t;
                }
                if (tok.Kind == CTokenKind.Open)
                    open.Push(t);
                else if (tok.Kind == CTokenKind.Close)
                    _match[t] = open.Pop();
                else if (tok.Kind is CTokenKind.String or CTokenKind.BlockComment or CTokenKind.Preprocessor)
                {
                    var endLine = LineOf(tok.End - 1);
                    for (var l = line + 1; l <= endLine; l++) _inside[l] = t;
                    if (tok.Kind == CTokenKind.String)
                        for (var l = line; l < endLine; l++) _verbatim.Add(l);
                }
            }
        }

        private int LineOf(int offset)
        {
            var i = Array.BinarySearch(_lineStart, offset);
            return i >= 0 ? i : ~i - 1;
        }

        private void ClassifyAndIndent(int k)
        {
            var line = _lines[k];
            if (_inside[k] >= 0)
            {
                var tok = _tokens[_inside[k]];
                var startLine = _tokenLine[_inside[k]];
                _kind[k] = tok.Kind == CTokenKind.BlockComment && _firstTok[startLine] == _inside[k] && IsStarComment(tok, startLine)
                    ? LineKind.Star
                    : LineKind.Copy;
                ProcessBrackets(k);
                if (_firstSig[k] >= 0)
                    _prevCode = k;
                return;
            }
            if (_old[k].Length == line.Length)
            {
                _kind[k] = LineKind.Blank;
                return;
            }
            if (_firstTok[k] < 0)
            {
                // Only unusual whitespace (e.g. U+3000): leave it alone.
                _kind[k] = LineKind.Copy;
                return;
            }
            if (_tokens[_firstTok[k]].Kind == CTokenKind.Preprocessor)
            {
                _kind[k] = LineKind.Preprocessor;
                return;
            }
            if (_firstSig[k] < 0)
            {
                _kind[k] = LineKind.Comment;
                _fallback[k] = StatementIndent(k);
                return;
            }
            _kind[k] = LineKind.Code;
            _new[k] = CodeIndent(k);
            ProcessBrackets(k);
            _prevCode = k;
        }

        /// <summary>Every line after the first of the block comment begins with <c>*</c> (blank lines aside).</summary>
        private bool IsStarComment(CToken comment, int startLine)
        {
            if (_starComments.TryGetValue(comment.Start, out var known))
                return known;
            var result = ScanStarComment(comment, startLine);
            _starComments[comment.Start] = result;
            return result;
        }

        private bool ScanStarComment(CToken comment, int startLine)
        {
            var endLine = LineOf(comment.End - 1);
            for (var l = startLine + 1; l <= endLine; l++)
            {
                var text = _lines[l].AsSpan().TrimStart();
                if (text.Length > 0 && text[0] != '*')
                    return false;
            }
            return true;
        }

        private Frame? Context => _stack.Count > 0 ? _stack[^1] : null;

        private bool InParens => Context is { Kind: '(' or '[' or '<' };

        /// <summary>
        /// The widest continuation indent kept as written: one level; two in Java and Kotlin (IntelliJ's default);
        /// in C/C++ also clang-format's ContinuationIndentWidth of 4 columns (two levels in a 2-space file).
        /// </summary>
        private int ContinuationWidth =>
            _lang is CLanguage.Java or CLanguage.Kotlin ? 2 * Width(_unit)
            : IsCOrCpp ? Math.Max(Width(_unit), 4)
            : Width(_unit);

        /// <summary>For a line that starts inside a multi-line string or comment, the line where that token started.</summary>
        private int Anchor(int line)
        {
            while (line >= 0 && _inside[line] >= 0 && _tokens[_inside[line]].Kind is CTokenKind.String or CTokenKind.BlockComment)
                line = _tokenLine[_inside[line]];
            return line;
        }

        /// <summary>What a plain statement line would get here (used for comment lines).</summary>
        private string StatementIndent(int k)
        {
            var ctx = Context;
            if (InParens)
                return AtLeast(k, ctx!.RefLine, ctx.Body);
            if (ctx is { Tolerant: true })
                return Loose(k, ctx);
            var indent = ctx?.Body ?? "";
            if (ctx is { IsSwitch: true, SeenCase: true, CaseAtSwitchLevel: false })
                indent += _unit;
            return indent;
        }

        /// <summary>
        /// Inside an initializer list or object literal: one level in (or the language's continuation width, see
        /// <see cref="ContinuationWidth"/>), or aligned after an opener or operator of the line above.
        /// </summary>
        private string Loose(int k, Frame ctx)
        {
            var candidate = Shift(_old[k], _old[ctx.RefLine], _new[ctx.RefLine]);
            if (candidate is not null && Width(candidate) >= Width(ctx.Body)
                && (Width(candidate) <= Width(ctx.OpenerIndent) + ContinuationWidth
                    || AlignsWith(_prevCode, Width(candidate), false)))
                return candidate;
            return ctx.Body;
        }

        /// <summary>Statements end with a semicolon, so a line after one that did not end a statement continues it.</summary>
        private bool SemicolonLanguage => _lang is CLanguage.C or CLanguage.Cpp or CLanguage.CSharp or CLanguage.Java or CLanguage.Dart;

        /// <summary>Languages where an extra indent after a line that did not end a statement is kept as the author's continuation.</summary>
        private bool AuthorContinuationLanguage => SemicolonLanguage || _lang == CLanguage.Rust;

        private bool IsCOrCpp => _lang is CLanguage.C or CLanguage.Cpp;

        private string CodeIndent(int k)
        {
            var ctx = Context;
            _parenContext[k] = InParens;
            var first = _firstSig[k];
            var p = _prevCode;
            _prevOf[k] = p >= 0 ? Anchor(p) : -1;

            // A line starting with a closer takes the level of the line that opened it.
            if (_tokens[first].Kind == CTokenKind.Close || ClosesGeneric(first))
            {
                if (IsClose(first, '}') && Word(NextSig(first)) == "else")
                    BindElse(k, ElseTargetOfBlock(first));
                return ctx!.OpenerIndent;
            }

            // `else` belongs to the innermost braceless `if` still waiting for one (C semantics), whatever the indent above it.
            if (Word(first) == "else" && p >= 0 && !InParens && ctx is not { Tolerant: true })
            {
                var target = ElseTarget(p);
                if (target >= 0)
                {
                    BindElse(k, target);
                    _statement = k;
                    return _new[target];
                }
            }

            // A brace starting a line belongs to the line before it (Allman style, lambda bodies, `= [` collections).
            if ((IsOpen(first, '{') || IsOpen(first, '[')) && p >= 0 && !EndsAStatementOrList(p))
            {
                if (InParens)
                {
                    // `Task.Run(() =>\n{`: the brace sits at the call's level, unless the author aligned it deeper.
                    var aligned = Shift(_old[k], _old[ctx!.RefLine], _new[ctx.RefLine]);
                    return aligned is not null && Width(aligned) >= Width(ctx.Body) ? aligned : _new[Anchor(p)];
                }
                if (_isCont[p] && _contLineRelative[p])
                    return _new[Anchor(p)];
                var statementIndent = _statement >= 0 ? _new[_statement] : ctx?.Body ?? "";
                var candidate = _statement >= 0 ? Shift(_old[k], _old[_statement], statementIndent) : _old[k];
                // A block after `case x:` is the case body (one level in); the brace at the label's level is kept too.
                if (ctx is { IsSwitch: true, CaseAtSwitchLevel: false } && _statement == p && IsCaseLabel(_firstSig[p]))
                    return candidate == statementIndent ? statementIndent : statementIndent + _unit;
                // `new X(…)\n    { a, b };`: a one-line initializer may sit one level in, like a continuation.
                if (!LeavesOpen(k) && candidate == statementIndent + _unit)
                    return candidate;
                return statementIndent;
            }

            // Inside an unclosed ( or [ from an earlier line: at least one level deeper, alignment kept.
            if (InParens)
                return AtLeast(k, ctx!.RefLine, ctx.Body);
            if (ctx is { Tolerant: true })
                return Loose(k, ctx);

            var indent = ctx?.Body ?? "";
            if (ctx is { IsSwitch: true } && IsCaseLabel(first))
            {
                if (!ctx.SeenCase)
                {
                    // gofmt and Swift put case labels at the switch's level. C and C++ follow the file: clang-format's
                    // default (LLVM) does the same, other presets indent them; a label not indented past the switch decides.
                    ctx.CaseAtSwitchLevel = _lang is CLanguage.Go or CLanguage.Swift
                                            || (IsCOrCpp && Width(_old[k]) <= Width(_old[ctx.Line]));
                    ctx.SeenCase = true;
                }
                _statement = k;
                return ctx.CaseAtSwitchLevel ? ctx.OpenerIndent : indent;
            }
            if (ctx is { IsSwitch: true, SeenCase: true, CaseAtSwitchLevel: false })
                indent += _unit;
            if (ctx is { Kind: '{' } && IsCOrCpp && Word(first) is "public" or "private" or "protected" && Text(NextSig(first)) == ":")
            {
                _statement = k;
                _label[k] = true;
                // At the class's level; an offset between that and the members (Google: one space) is kept.
                var label = Shift(_old[k], _old[ctx.RefLine], _new[ctx.RefLine]);
                return label is not null && Width(label) >= Width(ctx.OpenerIndent) && Width(label) < Width(ctx.Body) ? label : ctx.OpenerIndent;
            }
            if (_lang == CLanguage.Go && ctx is { Kind: '{', IsSwitch: false } && Word(first) is not null
                && Text(NextSig(first)) == ":" && NextSig(first) == _lastSig[k])
            {
                // gofmt: a label sits one level left of the statement it labels.
                _statement = k;
                _label[k] = true;
                return ctx.OpenerIndent;
            }
            if (Word(first) is { } name && name is not ("case" or "default") && Text(NextSig(first)) == ":" && NextSig(first) == _lastSig[k]
                && SemicolonLanguage && ctx is not { IsSwitch: true })
            {
                // A goto label may sit left of the code (flush left in kernel/musl style).
                _statement = k;
                _label[k] = true;
                return Width(_old[k]) < Width(indent) ? _old[k] : indent;
            }
            if (ctx is { NoLevelPending: true })
            {
                // `namespace a {` / `extern "C" {`: contents not indented (clang-format default) unless the file indents them.
                ctx.NoLevelPending = false;
                if (Width(_old[k]) > Width(_old[ctx.Line]))
                {
                    ctx.Body = ctx.OpenerIndent + _unit;
                    indent = ctx.Body;
                }
            }

            if (p >= 0 && IsBracelessHeader(p, out var header, out var headerKeyword))
            {
                _statement = k;
                // Stacked C# usings share one level.
                header = Anchor(header);
                _bodyOf[k] = header;
                return headerKeyword == "using" && Keyword(first) == "using" ? _new[header] : _new[header] + _unit;
            }

            if (p >= 0 && ContinuesStatement(p, first, out var lineRelative))
            {
                _isCont[k] = true;
                _contLineRelative[k] = lineRelative;
                var statementIndent = _statement >= 0 ? _new[_statement] : indent;
                var min = statementIndent + _unit;
                var candidate = _statement >= 0 ? Shift(_old[k], _old[_statement], statementIndent) : null;
                // One level (two in Java and Kotlin, IntelliJ's default; clang-format's 4 columns in C/C++); a nested
                // ternary or pattern one level past the continuation line above; or aligned after an opener or operator of the line
                // above or of the statement's first line. Anything else gets one level.
                var startsWithOperator = _tokens[first].Kind == CTokenKind.Code && !IsIdentChar(Text(first)[0]);
                // A continuation may also nest one level under the sub-expression it continues: a line starting with
                // `?`, `:` or `=>` (ternary branch, expression body), or the line after a trailing `=` / `=>` / `->`.
                var subExpression = _subExpressionOf == _statement ? _subExpression : -1;
                var max = Math.Max(Width(statementIndent) + ContinuationWidth, subExpression >= 0 ? Width(_new[subExpression]) + ContinuationWidth : 0);
                // C# patterns: `or` / `and` continuing a continuation line.
                if (_lang == CLanguage.CSharp && Word(first) is "or" or "and" && _isCont[p])
                    max = Math.Max(max, Width(_new[p]) + ContinuationWidth);
                var result = candidate is not null && Width(candidate) >= Width(min)
                             && (Width(candidate) <= max || AlignsWithStatement(p, Width(candidate), startsWithOperator))
                    ? candidate
                    : min;
                if (Text(first) is "?" or ":" or "=>" || (lineRelative && !IsChainStart(first)))
                {
                    _subExpression = k;
                    _subExpressionOf = _statement;
                }
                return result;
            }

            // `constinit T\n    name(…);`, `int a = 1,\n    b = 2;`: kept as the author continued it.
            if (p >= 0 && AuthorContinuationLanguage && _statement >= 0 && !_opened[p] && _tokens[first].Kind != CTokenKind.Open && !EndsStatement(p))
            {
                var statementIndent = _new[_statement];
                var candidate = Shift(_old[k], _old[_statement], statementIndent);
                // A C/C++/Dart initializer list (`: a_(a),\n  b_(b),`): its items line up after the leading `:` / `,`
                // of the line that started it, and never fall left of the declaration's continuation level.
                var head = HeadLine(p);
                var listIndent = (IsCOrCpp || _lang == CLanguage.Dart) && _isCont[head] && (_listItem[head] || Text(_firstSig[head]) is ":" or ",")
                    ? ListItemIndent(head)
                    : null;
                if (candidate is not null && Width(candidate) >= Width(statementIndent) + Width(_unit)
                    && (Width(candidate) <= Width(statementIndent) + ContinuationWidth
                        || AlignsWithStatement(p, Width(candidate), false)
                        || (head != p && AlignsWith(head, Width(candidate), false))
                        || (listIndent is not null && Width(candidate) == Width(listIndent))))
                {
                    _isCont[k] = true;
                    _listItem[k] = listIndent is not null;
                    return candidate;
                }
                if (listIndent is not null)
                {
                    _isCont[k] = true;
                    _listItem[k] = true;
                    return listIndent;
                }
            }

            _statement = k;
            return indent;
        }

        /// <summary>The line that opened the bracket closed last on <paramref name="line"/>, if that was an earlier line; else the line itself.</summary>
        private int HeadLine(int line)
        {
            for (var t = _lastSig[line]; t >= 0 && t >= _firstSig[line]; t--)
            {
                if (_tokens[t].Kind != CTokenKind.Close)
                    continue;
                var openLine = _tokenLine[_match[t]];
                return openLine < line ? Anchor(openLine) : line;
            }
            return line;
        }

        /// <summary>Where an item of a list started by a leading <c>:</c> / <c>,</c> (constructor initializers) and continued from <paramref name="line"/> goes: after its leading <c>:</c> / <c>,</c> / operator, else at its indent.</summary>
        private string ListItemIndent(int line)
        {
            var first = _firstSig[line];
            var next = NextSig(first);
            if (next < 0 || _tokens[first].Kind != CTokenKind.Code || IsIdentChar(Text(first)[0]))
                return _new[line];
            var text = _lines[line];
            var from = _tokens[first].Start - _lineStart[line];
            var to = Math.Min(_tokens[next].Start - _lineStart[line], text.Length);
            return _new[line] + new string(' ', Width(text.AsSpan(from, to - from)));
        }

        /// <summary>The line ends with <c>;</c>, <c>{</c>, <c>}</c> or a label colon.</summary>
        private bool EndsStatement(int line)
        {
            var last = _lastSig[line];
            if (IsOpen(last, '{') || IsClose(last, '}'))
                return true;
            var text = Text(last);
            return _tokens[last].Kind == CTokenKind.Code && (text.EndsWith(';') || (text == ":" && IsLabel(line)));
        }

        /// <summary>The line's indent moved along with <paramref name="refLine"/>, if that keeps it at least <paramref name="min"/>; else <paramref name="min"/>.</summary>
        private string AtLeast(int k, int refLine, string min)
        {
            var candidate = Shift(_old[k], _old[refLine], _new[refLine]);
            return candidate is not null && Width(candidate) >= Width(min) ? candidate : min;
        }

        private static string? Shift(string oldLine, string oldRef, string newRef)
        {
            var diff = Width(oldLine) - Width(oldRef);
            if (diff < 0)
                return null;
            return oldLine.StartsWith(oldRef, StringComparison.Ordinal)
                ? newRef + oldLine[oldRef.Length..]
                : newRef + new string(' ', diff);
        }

        private static int Width(ReadOnlySpan<char> indent)
        {
            var w = 0;
            foreach (var c in indent)
                w += c == '\t' ? 4 : 1;
            return w;
        }

        /// <summary>
        /// Once <paramref name="line"/> has its new indent, an alignment target of it starts at <paramref name="column"/>:
        /// a token right after an opening bracket, after a binary operator, <c>=</c> or <c>=&gt;</c>, or after
        /// <c>return</c>; with <paramref name="operators"/>, also an operator (<c>??</c> under <c>??</c>, <c>:</c> under <c>?</c>).
        /// </summary>
        private bool AlignsWith(int line, int column, bool operators)
        {
            if (line < 0 || _firstSig[line] < 0 || _kind[line] != LineKind.Code)
                return false;
            var text = _lines[line];
            var col = Width(_new[line]) - Width(_old[line]);
            var pos = 0;
            var previous = -1;
            for (var t = _firstSig[line]; t <= _lastSig[line] && t < _tokens.Count; t++)
            {
                if (_tokens[t].Kind is CTokenKind.LineComment or CTokenKind.BlockComment)
                    continue;
                var offset = Math.Min(_tokens[t].Start - _lineStart[line], text.Length);
                for (; pos < offset; pos++)
                    col += text[pos] == '\t' ? 4 : 1;
                if (col > column)
                    return false;
                if (col == column && (previous >= 0 ? IsAlignTarget(t, previous, operators) : operators && _tokens[t].Kind == CTokenKind.Code && IsOperator(t)))
                    return true;
                previous = t;
            }
            return false;
        }

        private bool IsAlignTarget(int t, int previous, bool operators)
        {
            var prev = _tokens[previous];
            if (prev.Kind == CTokenKind.Open || Word(previous) == "return")
                return true;
            if (prev.Kind == CTokenKind.Code && IsOperator(previous))
                return true;
            return operators && _tokens[t].Kind == CTokenKind.Code && IsOperator(t);
        }

        private bool IsChainStart(int t) => Text(t) is var text && (text.StartsWith('.') || text.StartsWith("?."));

        private bool IsOperator(int t)
        {
            var text = Text(t);
            return !IsIdentChar(text[0]) && (BinaryStart.Contains(text) || text is ":=");
        }

        /// <summary>An alignment target on the line above or on the statement's first line starts at <paramref name="column"/>.</summary>
        private bool AlignsWithStatement(int p, int column, bool operators) =>
            AlignsWith(p, column, operators) || (_statement >= 0 && _statement < p && AlignsWith(_statement, column, operators));

        /// <summary>The line leaves a bracket open that it opened itself.</summary>
        private bool LeavesOpen(int k)
        {
            var depth = 0;
            for (var t = _firstTok[k]; t >= 0 && t <= _lastTok[k]; t++)
            {
                if (_tokens[t].Kind == CTokenKind.Open) depth++;
                else if (_tokens[t].Kind == CTokenKind.Close && depth > 0) depth--;
            }
            return depth > 0;
        }

        private void ProcessBrackets(int k)
        {
            if (_firstTok[k] < 0)
                return;
            var anchor = Anchor(k);
            var firstNew = _stack.Count;
            var closedHeader = -1;
            for (var t = _firstTok[k]; t <= _lastTok[k]; t++)
            {
                var tok = _tokens[t];
                if (tok.Kind == CTokenKind.Open)
                    _stack.Add(new Frame { Kind = _src[tok.Start], Line = k, RefLine = anchor, Token = t, SavedStatement = _statement });
                else if (tok.Kind == CTokenKind.Close || (t == _firstSig[k] && ClosesGeneric(t)))
                {
                    // A real closer also ends a multi-line generic list left open by mistake.
                    while (tok.Kind == CTokenKind.Close && _stack[^1].Kind == '<')
                        _stack.RemoveAt(_stack.Count - 1);
                    var closed = _stack[^1];
                    if (closed.Line < k)
                        closedHeader = closed.RefLine;
                    _statement = closed.SavedStatement;
                    _stack.RemoveAt(_stack.Count - 1);
                    firstNew = Math.Min(firstNew, _stack.Count);
                }
            }
            var genericOpen = OpensGeneric(k);
            if (_stack.Count <= firstNew && !genericOpen)
            {
                if (_stack.Count > 0 && _stack[^1].Kind == '<' && Text(_lastSig[k]).EndsWith(';'))
                    _stack.RemoveAt(_stack.Count - 1);
                return;
            }

            // The brackets this line leaves open share one new level.
            _opened[k] = true;
            if (_stack.Count <= firstNew)
            {
                // `function f<` (TS, Java, C#, Kotlin, Rust, Swift, Dart): the type list is indented like parentheses.
                _stack.Add(new Frame
                {
                    Kind = '<', Line = k, RefLine = anchor, Token = _lastSig[k], SavedStatement = _statement,
                    OpenerIndent = _new[anchor], Body = _new[anchor] + _unit
                });
                return;
            }
            var f0 = _stack[firstNew];
            var owner = _new[anchor];
            var enclosedByBrace = firstNew == 0 || _stack[firstNew - 1].Kind == '{';
            // A block brace ending a continued header indents from the header's first line:
            // `if (a &&\n    b) {` from the line that opened the parentheses, `if a &&\n\tb {` from the statement.
            if (f0.Kind == '{')
            {
                if (_parenContext[k] && closedHeader >= 0)
                    owner = _isCont[closedHeader] && !_contLineRelative[closedHeader] && _statement >= 0 ? _new[_statement] : _new[closedHeader];
                else if (enclosedByBrace && _isCont[k] && !_contLineRelative[k] && _statement >= 0)
                    owner = _new[_statement];
            }
            var ownerLine = IsOpen(_firstSig[k], '{') && _prevCode >= 0 ? _prevCode : k;
            var noLevel = f0.Kind == '{' && IsCOrCpp && IsNamespaceLike(ownerLine);
            var body = noLevel ? owner : owner + _unit;
            for (var i = firstNew; i < _stack.Count; i++)
            {
                _stack[i].OpenerIndent = owner;
                _stack[i].Body = body;
                _stack[i].NoLevelPending = noLevel && i == firstNew;
                _stack[i].Tolerant = _stack[i].Kind == '{' && StartsExpression(_stack[i].Token);
            }
            foreach (var frame in _stack.GetRange(firstNew, _stack.Count - firstNew))
            {
                if (frame.Kind != '{')
                    continue;
                frame.IsSwitch = HasWord(ownerLine, "switch") || (_lang == CLanguage.Go && HasWord(ownerLine, "select"));
                break;
            }
        }

        /// <summary>The brace follows <c>(</c>, <c>[</c>, <c>,</c>, <c>:</c>, <c>=</c> or <c>?</c>: an object literal, not a block.</summary>
        private bool StartsExpression(int brace)
        {
            var t = brace - 1;
            while (t >= 0 && _tokens[t].Kind is CTokenKind.BlockComment) t--;
            if (t < 0 || _tokenLine[t] != _tokenLine[brace])
                return false;
            if (_tokens[t].Kind == CTokenKind.Open)
                return true;
            var text = Text(t);
            // `case 1: {` is a block.
            if (text == ":" && Word(_firstSig[_tokenLine[brace]]) is "case" or "default")
                return false;
            return _tokens[t].Kind == CTokenKind.Code && text[^1] is ',' or ':' or '?' or '=' && !text.EndsWith("=>");
        }

        private bool GenericLanguage => _lang is CLanguage.TypeScript or CLanguage.Java or CLanguage.CSharp or CLanguage.Kotlin
            or CLanguage.Rust or CLanguage.Swift or CLanguage.Dart;

        /// <summary>The line ends with <c>name&lt;</c> (no space): a type parameter or argument list continues on the next lines.</summary>
        private bool OpensGeneric(int k)
        {
            var last = _lastSig[k];
            if (!GenericLanguage || last <= 0 || _tokens[last].Kind != CTokenKind.Code || Text(last) != "<")
                return false;
            var before = _tokens[last - 1];
            return before.End == _tokens[last].Start && before.Kind == CTokenKind.Code && IsIdentChar(_src[before.Start]);
        }

        /// <summary>The token is a <c>&gt;</c> starting a line inside a multi-line generic list.</summary>
        private bool ClosesGeneric(int t) =>
            _stack.Count > 0 && _stack[^1].Kind == '<' && _tokens[t].Kind == CTokenKind.Code && _src[_tokens[t].Start] == '>';

        private bool IsNamespaceLike(int line)
        {
            var t = _firstSig[line];
            if (Word(t) is "inline" or "export")
                t = NextSig(t);
            if (Word(t) == "namespace")
                return true;
            if (Word(t) != "extern")
                return false;
            var next = NextSig(t);
            return next >= 0 && _tokens[next].Kind == CTokenKind.String;
        }

        private bool IsCaseLabel(int first)
        {
            var word = Word(first);
            if (word == "case")
                return true;
            if (word != "default")
                return false;
            var next = Text(NextSig(first));
            return (next.StartsWith(':') && !next.StartsWith("::")) || next.StartsWith("->");
        }

        /// <summary>
        /// The <c>if</c> line an <c>else</c> after code line <paramref name="p"/> belongs to: walking out from the statement that
        /// just ended through the braceless headers around it, the first <c>if</c> that has no <c>else</c> yet. -1 when the
        /// structure is not one of those (the line then keeps the level the other rules give it).
        /// </summary>
        private int ElseTarget(int p)
        {
            for (var cur = p; cur >= 0;)
            {
                var head = HeadOf(cur);
                if (head < 0)
                    return -1;
                if (HeadKeyword(head) == "if" && !_elseBound[head])
                    return head;
                cur = _bodyOf[head];
            }
            return -1;
        }

        /// <summary>The line a statement that ended on <paramref name="line"/> started on (a block's opener, or the header before a brace that starts a line), or -1.</summary>
        private int HeadOf(int line)
        {
            var last = _lastSig[line];
            if (!IsClose(last, '}'))
                return line;
            return ElseTargetOfBlock(last);
        }

        /// <summary>For the <c>}</c> token: the line whose construct the block belongs to (its header when the brace starts a line).</summary>
        private int ElseTargetOfBlock(int close)
        {
            var open = _match[close];
            if (open < 0)
                return -1;
            var line = _tokenLine[open];
            return _firstSig[line] == open ? _prevOf[line] : line;
        }

        /// <summary>The first word of the line's statement, past a leading <c>} else</c> or <c>else</c> (<c>"if"</c> for <c>else if (…)</c>).</summary>
        private string? HeadKeyword(int line)
        {
            var t = _firstSig[line];
            if (IsClose(t, '}'))
                t = NextSig(t);
            if (Word(t) == "else")
                t = NextSig(t);
            return Word(t);
        }

        private void BindElse(int elseLine, int target)
        {
            if (target < 0 || HeadKeyword(target) != "if" || _elseBound[target])
                return;
            _elseBound[target] = true;
            _bodyOf[elseLine] = _bodyOf[target];
        }

        /// <summary>The previous code line is <c>if (…)</c>, <c>else</c>, <c>for (…)</c> … without a brace: the current line is its single statement.</summary>
        private bool IsBracelessHeader(int p, out int header, out string? keyword)
        {
            header = p;
            keyword = null;
            if (_opened[p])
                return false;
            var last = _lastSig[p];
            if (Word(last) is "else" or "do")
                return true;
            if (!IsClose(last, ')'))
                return false;
            var open = _match[last];
            header = _tokenLine[open];
            // The keyword right before the parentheses, at the start of its line, after `else` / `} else`, or starting
            // an expression (Kotlin `val x = if (a)`, `return if (a)`, `-> if (a)`).
            var t = PrevSig(open);
            if (Word(t) is "await" or "constexpr")
                t = PrevSig(t);
            keyword = Word(t);
            if (keyword is not ("if" or "for" or "foreach" or "while" or "using" or "lock" or "fixed"))
                return false;
            var before = PrevSig(t);
            if (Word(before) == "await")
                before = PrevSig(before);
            // `} while (x)` ends a do-while.
            if (keyword == "while" && IsClose(before, '}'))
                return false;
            return before < 0 || Word(before) is "else" or "return" || Text(before) is "=" or "->";
        }

        /// <summary>The line's first word, skipping <c>await</c> (<c>await using</c>).</summary>
        private string? Keyword(int first) => Word(first) == "await" ? Word(NextSig(first)) : Word(first);

        /// <summary><c>case x:</c>, <c>default:</c>, <c>public:</c>, <c>label:</c>: a line ending in a colon that is not a ternary or base list.</summary>
        private bool IsLabel(int line)
        {
            var first = _firstSig[line];
            return Word(first) is "case" or "default" or "public" or "private" or "protected" or "internal"
                   || (Word(first) is not null && NextSig(first) == _lastSig[line]);
        }

        /// <summary>The current line continues the statement of the previous code line (spec: continuation rules).</summary>
        private bool ContinuesStatement(int p, int first, out bool lineRelative)
        {
            lineRelative = false;
            var firstText = Text(first);
            var isPunct = _tokens[first].Kind == CTokenKind.Code && !IsIdentChar(firstText[0]);
            var chain = isPunct && ((firstText.StartsWith('.') && !firstText.StartsWith("..")) || firstText.StartsWith("?."));

            var leadingOperator = isPunct && _lang != CLanguage.Go && BinaryStart.Contains(firstText) && FollowedBySpace(first);

            var last = _lastSig[p];
            var lastText = Text(last);
            // A chain or an operator line may follow a closing brace (trailing lambdas `.filter { … }\n.map { … }`,
            // `? new[] { … }\n: other`).
            if (_opened[p] || (lastText == ":" && IsLabel(p)) || (EndsAStatementOrList(p) && !((chain || leadingOperator) && IsClose(last, '}'))))
                return false;

            var keyword = Word(first) is "extends" or "implements" or "throws"
                          || (Word(first) == "where" && _lang != CLanguage.Rust)
                          || (Word(first) is "or" or "and" && _lang == CLanguage.CSharp);
            var lastIsPunct = _tokens[last].Kind == CTokenKind.Code && !IsIdentChar(lastText[0]);
            var trailingOperator = lastIsPunct && (BinaryEnd.Contains(lastText) || lastText == ":"
                                                   || (lastText == "?" && _lang is not (CLanguage.Kotlin or CLanguage.Swift)));
            // rustfmt: `where` on its own line, bounds one level in.
            var rustWhere = _lang == CLanguage.Rust && Word(last) == "where" && _firstSig[p] == last;

            var assignment = trailingOperator && (lastText is "=>" or "->" or ":="
                || (lastText.EndsWith('=') && lastText is not ("==" or "!=" or "<=" or ">=" or "===" or "!==")));
            lineRelative = chain || assignment;
            return chain || leadingOperator || keyword || trailingOperator || rustWhere;
        }

        /// <summary>The line ends with <c>;</c>, <c>,</c>, an opening bracket or <c>}</c>.</summary>
        private bool EndsAStatementOrList(int line)
        {
            var last = _lastSig[line];
            var tok = _tokens[last];
            if (tok.Kind == CTokenKind.Open || IsClose(last, '}'))
                return true;
            if (tok.Kind != CTokenKind.Code)
                return false;
            var text = Text(last);
            return !IsIdentChar(text[0]) && (text.EndsWith(';') || text.EndsWith(','));
        }

        private bool FollowedBySpace(int t)
        {
            var end = _tokens[t].End;
            return end >= _src.Length || char.IsWhiteSpace(_src[end]);
        }

        private bool HasWord(int line, string word)
        {
            if (line < 0 || _firstTok[line] < 0)
                return false;
            for (var t = _firstTok[line]; t <= _lastTok[line]; t++)
                if (Word(t) == word)
                    return true;
            return false;
        }

        /// <summary>The previous significant token on the same line, or -1.</summary>
        private int PrevSig(int t)
        {
            if (t < 0)
                return -1;
            var line = _tokenLine[t];
            for (var i = t - 1; i >= 0 && i >= _firstTok[line]; i--)
                if (_tokens[i].Kind is CTokenKind.Code or CTokenKind.String or CTokenKind.Char or CTokenKind.Open or CTokenKind.Close)
                    return i;
            return -1;
        }

        /// <summary>The next significant token on the same line, or -1.</summary>
        private int NextSig(int t)
        {
            if (t < 0)
                return -1;
            var line = _tokenLine[t];
            for (var i = t + 1; i <= _lastTok[line]; i++)
                if (_tokens[i].Kind is CTokenKind.Code or CTokenKind.String or CTokenKind.Char or CTokenKind.Open or CTokenKind.Close)
                    return i;
            return -1;
        }

        private string Text(int t) => t < 0 ? "" : _src.Substring(_tokens[t].Start, _tokens[t].Length);

        private string? Word(int t) =>
            t >= 0 && _tokens[t].Kind == CTokenKind.Code && IsIdentChar(_src[_tokens[t].Start]) ? Text(t) : null;

        private bool IsOpen(int t, char c) => t >= 0 && _tokens[t].Kind == CTokenKind.Open && _src[_tokens[t].Start] == c;

        private bool IsClose(int t, char c) => t >= 0 && _tokens[t].Kind == CTokenKind.Close && _src[_tokens[t].Start] == c;

        private static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

        private static string LeadingWhitespace(string line)
        {
            var i = 0;
            while (i < line.Length && line[i] is ' ' or '\t' or '\f' or '\v') i++;
            return line[..i];
        }
    }
}
