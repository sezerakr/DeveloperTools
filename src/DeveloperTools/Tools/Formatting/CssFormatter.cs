using System;
using System.Collections.Generic;
using System.Text;
using DeveloperTools.Localization;

namespace DeveloperTools.Tools.Formatting;

/// <summary>
/// Token-based CSS / SCSS / LESS layout: one declaration per line, <c>selector {</c> on one line, closing brace on its
/// own line, a blank line between rules, nested rules indented. Strings, comments and <c>url(...)</c> are never touched;
/// selector lists and the spacing inside a value stay as written. Whitespace only.
/// </summary>
public sealed class CssFormatter : IFormatter
{
    private enum PartKind { Text, Ws, Colon, Comment }

    private readonly record struct Part(PartKind Kind, string Text, bool Newline = false, int Nest = 0);

    private enum Prev { None, Rule, Comment, Other }

    public FormatResult Format(string text, FormatOptions options)
    {
        var raw = FormatUnnormalized(text, options, out var verbatim);
        return raw.IsOk ? FormatResult.Ok(FormatCore.Normalize(raw.Text!, text, options.NewLine, verbatim)) : raw;
    }

    /// <summary>The formatted text before <see cref="FormatCore.Normalize"/> (newlines are <c>\n</c>), with the 0-based lines that must be kept as they are.</summary>
    internal FormatResult FormatUnnormalized(string text, FormatOptions options, out HashSet<int> verbatim)
    {
        var s = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var sb = new StringBuilder();
        verbatim = [];
        var lines = verbatim;
        var line = 0;
        var any = false;

        var stack = new List<int>();            // offsets of open { ( [
        var prevStack = new List<Prev> { Prev.None };
        var seg = new List<Part>();
        var run = new StringBuilder();
        var nest = 0;
        var seenColon = false;
        var segFirst = -1;
        var lastEnd = -1;
        var braceDepth = 0;

        void Write(string t, bool isVerbatim)
        {
            foreach (var c in t)
            {
                if (c == '\n')
                {
                    if (isVerbatim)
                        lines.Add(line);
                    line++;
                }
                sb.Append(c);
            }
        }

        void Indent(int level)
        {
            for (var k = 0; k < level; k++)
                sb.Append(options.IndentUnit);
        }

        void StartLine(int level, bool blank)
        {
            if (any)
            {
                sb.Append('\n');
                line++;
                if (blank)
                {
                    sb.Append('\n');
                    line++;
                }
            }
            any = true;
            Indent(level);
        }

        void FlushRun()
        {
            if (run.Length == 0) return;
            seg.Add(new Part(PartKind.Text, run.ToString()));
            run.Clear();
        }

        void Mark(int offset)
        {
            if (segFirst < 0) segFirst = offset;
        }

        bool IsProperty(string t)
        {
            if (t.Length == 0) return false;
            foreach (var c in t)
                if (!(char.IsLetterOrDigit(c) || c is '-' or '_' or '$' or '@' or '*' or '#' or '{' or '}'))
                    return false;
            return true;
        }

        // Writes the segment's parts on the current line; continuation lines are re-indented.
        void RenderSegment(int depth, bool header, bool declaration)
        {
            var from = 0;
            var to = seg.Count;
            while (from < to && seg[from].Kind == PartKind.Ws) from++;
            while (to > from && seg[to - 1].Kind == PartKind.Ws) to--;

            var colon = -1;
            if (declaration)
            {
                var name = new StringBuilder();
                for (var k = from; k < to && colon < 0; k++)
                {
                    var p = seg[k];
                    if (p.Kind == PartKind.Colon) colon = k;
                    else if (p.Kind == PartKind.Text) name.Append(p.Text);
                    else if (p.Kind == PartKind.Comment) { name.Clear(); name.Append(' '); break; }
                }
                if (colon >= 0 && !IsProperty(name.ToString()))
                    colon = -1;
            }

            var baseExtra = header ? 0 : 1;
            for (var k = from; k < to; k++)
            {
                var p = seg[k];
                switch (p.Kind)
                {
                    case PartKind.Ws when p.Newline:
                    {
                        var nestLevel = p.Nest;
                        if (k + 1 < to && seg[k + 1].Kind == PartKind.Text && seg[k + 1].Text[0] is ')' or ']')
                            nestLevel--;
                        sb.Append('\n');
                        line++;
                        Indent(depth + baseExtra + Math.Max(nestLevel, 0));
                        break;
                    }
                    case PartKind.Ws:
                        Write(p.Text, false);
                        break;
                    case PartKind.Colon:
                        Write(":", false);
                        if (k == colon && k + 1 < to)
                        {
                            if (seg[k + 1].Kind == PartKind.Ws)
                            {
                                if (!seg[k + 1].Newline)
                                {
                                    Write(" ", false);
                                    k++;
                                }
                            }
                            else
                                Write(" ", false);
                        }
                        break;
                    default:
                        Write(p.Text, p.Kind == PartKind.Comment || p.Text.Contains('\n'));
                        break;
                }
            }

            if (to > from && seg[to - 1].Kind == PartKind.Comment && seg[to - 1].Text.StartsWith("//", StringComparison.Ordinal))
            {
                sb.Append('\n');
                line++;
                Indent(depth);
            }
            seg.Clear();
        }

        bool IsElse() => seg.Count > 0 && seg[0].Kind == PartKind.Text && seg[0].Text.StartsWith("@else", StringComparison.OrdinalIgnoreCase);

        bool UserBlank(int offset) =>
            lastEnd >= 0 && offset > lastEnd && CountNewlines(s, lastEnd, offset) >= 2;

        void EndSegment(char terminator, int terminatorOffset)
        {
            FlushRun();
            var nonEmpty = seg.Exists(p => p.Kind != PartKind.Ws);
            var depth = braceDepth;
            var prev = prevStack[^1];
            var userBlank = nonEmpty && prev != Prev.None && UserBlank(segFirst);

            if (terminator == '{')
            {
                var blank = userBlank || (!IsElse() && (prev == Prev.Rule || (prev == Prev.Other && depth == 0)));
                StartLine(depth, blank && prev != Prev.None);
                RenderSegment(depth, header: true, declaration: false);
                Write(nonEmpty ? " {" : "{", false);
                prevStack.Add(Prev.None);
                braceDepth++;
            }
            else if (terminator == ';')
            {
                StartLine(depth, userBlank || prev == Prev.Rule);
                RenderSegment(depth, header: false, declaration: true);
                Write(";", false);
                prevStack[^1] = Prev.Other;
            }
            else if (nonEmpty)
            {
                // Last declaration before `}` (or end of file) without a semicolon: none is added.
                StartLine(depth, userBlank || prev == Prev.Rule);
                RenderSegment(depth, header: false, declaration: true);
                prevStack[^1] = Prev.Other;
            }
            else
                seg.Clear();

            seenColon = false;
            nest = 0;
            segFirst = -1;
            lastEnd = terminatorOffset + 1;
        }

        FormatResult Fail(string message, int offset, string? bracket = null)
        {
            var (l, c) = FormatCore.LineColumn(s, offset);
            return FormatResult.Fail(bracket is null ? Loc.F(message, l) : Loc.F(message, bracket, l), l, c);
        }

        // End offset (exclusive) of a string starting at i, or -1.
        int StringEnd(int i)
        {
            var q = s[i];
            var j = i + 1;
            while (j < s.Length && s[j] != q)
            {
                if (s[j] == '\\' && j + 1 < s.Length) j += 2;
                else if (s[j] == '\n') return -1;
                else j++;
            }
            return j < s.Length ? j + 1 : -1;
        }

        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];

            if (char.IsWhiteSpace(c))
            {
                var j = i;
                var nl = false;
                while (j < s.Length && char.IsWhiteSpace(s[j]))
                    nl |= s[j++] == '\n';
                if (seg.Count > 0 || run.Length > 0)
                {
                    FlushRun();
                    seg.Add(new Part(PartKind.Ws, s.Substring(i, j - i), nl, nest));
                }
                i = j;
                continue;
            }

            if (c == '/' && i + 1 < s.Length && s[i + 1] is '*' or '/')
            {
                int end;
                if (s[i + 1] == '/')
                {
                    end = s.IndexOf('\n', i);
                    if (end < 0) end = s.Length;
                }
                else
                {
                    var close = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (close < 0)
                        return Fail("Can't format: the comment that starts on line {0} is never closed", i);
                    end = close + 2;
                }
                var comment = s.Substring(i, end - i);

                if (seg.Count == 0 && run.Length == 0)
                {
                    var trailing = any && lastEnd >= 0 && s.IndexOf('\n', lastEnd, i - lastEnd) < 0;
                    if (trailing)
                        Write(" " + comment, !comment.StartsWith("//", StringComparison.Ordinal));
                    else
                    {
                        var prev = prevStack[^1];
                        var blank = prev != Prev.None && (prev == Prev.Rule || UserBlank(i));
                        StartLine(braceDepth, blank);
                        Write(comment, true);
                        prevStack[^1] = Prev.Comment;
                    }
                    lastEnd = end;
                }
                else
                {
                    FlushRun();
                    seg.Add(new Part(PartKind.Comment, comment));
                }
                i = end;
                continue;
            }

            if (c is '"' or '\'')
            {
                var end = StringEnd(i);
                if (end < 0)
                    return Fail("Can't format: the string that starts on line {0} is never closed", i);
                Mark(i);
                run.Append(s, i, end - i);
                i = end;
                continue;
            }

            // Interpolation `#{...}` (SCSS) and `@{...}` (LESS) is plain text, braces and all.
            if (c is '#' or '@' && i + 1 < s.Length && s[i + 1] == '{')
            {
                var j = i + 2;
                var d = 1;
                while (j < s.Length && d > 0)
                {
                    if (s[j] is '"' or '\'')
                    {
                        var e = StringEnd(j);
                        if (e < 0) return Fail("Can't format: the string that starts on line {0} is never closed", j);
                        j = e;
                        continue;
                    }
                    if (s[j] == '{') d++;
                    else if (s[j] == '}') d--;
                    j++;
                }
                if (d > 0)
                    return Fail("Can't format: `{0}` opened on line {1} is never closed", i + 1, "{");
                Mark(i);
                run.Append(s, i, j - i);
                i = j;
                continue;
            }

            // url( ... ) is copied as one piece.
            if ((c is 'u' or 'U') && i + 3 < s.Length && string.Compare(s, i, "url(", 0, 4, StringComparison.OrdinalIgnoreCase) == 0
                && (i == 0 || !(char.IsLetterOrDigit(s[i - 1]) || s[i - 1] is '-' or '_')))
            {
                var j = i + 4;
                while (j < s.Length && s[j] != ')')
                {
                    if (s[j] is '"' or '\'')
                    {
                        var e = StringEnd(j);
                        if (e < 0) return Fail("Can't format: the string that starts on line {0} is never closed", j);
                        j = e;
                    }
                    else if (s[j] == '\\' && j + 1 < s.Length) j += 2;
                    else j++;
                }
                if (j >= s.Length)
                    return Fail("Can't format: `{0}` opened on line {1} is never closed", i + 3, "(");
                Mark(i);
                run.Append(s, i, j + 1 - i);
                i = j + 1;
                continue;
            }

            switch (c)
            {
                case '{':
                    stack.Add(i);
                    EndSegment('{', i);
                    i++;
                    continue;
                case '}':
                {
                    if (stack.Count == 0 || s[stack[^1]] != '{')
                    {
                        if (stack.Count == 0)
                            return Fail("Can't format: `{0}` on line {1} has no opening bracket", i, "}");
                        return Fail("Can't format: `{0}` opened on line {1} is never closed", stack[^1], s[stack[^1]].ToString());
                    }
                    EndSegment('}', i);
                    stack.RemoveAt(stack.Count - 1);
                    braceDepth--;
                    prevStack.RemoveAt(prevStack.Count - 1);
                    StartLine(braceDepth, false);
                    Write("}", false);
                    prevStack[^1] = Prev.Rule;
                    i++;
                    continue;
                }
                case ';' when nest == 0:
                    EndSegment(';', i);
                    i++;
                    continue;
                case '(' or '[':
                    Mark(i);
                    stack.Add(i);
                    nest++;
                    run.Append(c);
                    i++;
                    continue;
                case ')' or ']':
                {
                    if (stack.Count == 0)
                        return Fail("Can't format: `{0}` on line {1} has no opening bracket", i, c.ToString());
                    var open = stack[^1];
                    if ((s[open] == '(' ? ')' : s[open] == '[' ? ']' : '}') != c)
                        return Fail("Can't format: `{0}` opened on line {1} is never closed", open, s[open].ToString());
                    stack.RemoveAt(stack.Count - 1);
                    nest--;
                    run.Append(c);
                    i++;
                    continue;
                }
                case ':' when nest == 0 && !seenColon && (run.Length > 0 || seg.Count > 0):
                    FlushRun();
                    seg.Add(new Part(PartKind.Colon, ":"));
                    seenColon = true;
                    i++;
                    continue;
                default:
                    Mark(i);
                    run.Append(c);
                    i++;
                    continue;
            }
        }

        if (stack.Count > 0)
            return Fail("Can't format: `{0}` opened on line {1} is never closed", stack[^1], s[stack[^1]].ToString());

        EndSegment('\0', s.Length - 1);
        return FormatResult.Ok(sb.ToString());
    }

    private static int CountNewlines(string s, int from, int to)
    {
        var n = 0;
        for (var k = from; k < to && k < s.Length; k++)
            if (s[k] == '\n') n++;
        return n;
    }
}
