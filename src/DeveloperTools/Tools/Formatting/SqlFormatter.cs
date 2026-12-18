using System;
using System.Collections.Generic;
using System.Text;
using DeveloperTools.Localization;

namespace DeveloperTools.Tools.Formatting;

/// <summary>
/// SQL layout. The script is split into statements (at <c>;</c>, <c>GO</c> lines and <c>BEGIN … END</c> block edges).
/// Query statements (SELECT, WITH, INSERT, UPDATE, DELETE, MERGE, CREATE TABLE / VIEW) are re-flowed by
/// <see cref="SqlQueryWriter"/>; every other statement keeps its line breaks and only has its indentation fixed by
/// <see cref="SqlOtherWriter"/>. Keyword case, strings, quoted identifiers and comments never change. Whitespace only.
/// </summary>
public sealed class SqlFormatter : IFormatter
{
    public FormatResult Format(string text, FormatOptions options)
    {
        var s = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var tokens = SqlLexer.Lex(s, out var failure);
        if (tokens is null)
            return failure;
        var items = SqlSplitter.Split(s, tokens, out failure);
        if (items is null)
            return failure;

        var o = new SqlOut(options.IndentUnit);
        for (var k = 0; k < items.Count; k++)
        {
            var item = items[k];
            if (k > 0)
            {
                var previous = items[k - 1];
                o.NewLine();
                // One blank line after every `;` statement and GO line at the top level; elsewhere the user's blank line stays.
                if ((previous.DepthAfter == 0 && (previous.IsGo || previous.Terminated)) || item.Tokens[0].NewlinesBefore >= 2)
                    o.NewLine();
            }

            if (item.IsGo)
            {
                for (var n = 0; n < item.Tokens.Count; n++)
                {
                    if (n > 0 && item.Tokens[n].SpaceBefore)
                        o.Append(" ");
                    o.Append(item.Tokens[n].Text);
                }
                continue;
            }

            switch (SqlSplitter.Classify(item))
            {
                case SqlStatementKind.Query:
                    SqlQueryWriter.Write(item, o, false);
                    break;
                case SqlStatementKind.CreateTable:
                    SqlQueryWriter.Write(item, o, true);
                    break;
                default:
                    SqlOtherWriter.Write(item, s, o);
                    break;
            }
        }

        return FormatResult.Ok(FormatCore.Normalize(o.Text, text, options.NewLine, o.Verbatim));
    }
}

/// <summary>Output buffer that tracks the current line (for verbatim lines) and its indent level.</summary>
internal sealed class SqlOut
{
    private readonly StringBuilder _sb = new();
    private readonly string _unit;
    private int _line;

    public SqlOut(string indentUnit) => _unit = indentUnit;

    /// <summary>0-based indices of lines whose line end falls inside a string, comment or dollar body.</summary>
    public HashSet<int> Verbatim { get; } = [];
    public bool LineEmpty { get; private set; } = true;
    public int LineLevel { get; set; }
    public string Text => _sb.ToString();
    public string Unit => _unit;

    public void NewLine()
    {
        if (_sb.Length == 0 && _line == 0)
            return;
        _sb.Append('\n');
        _line++;
        LineEmpty = true;
    }

    public void StartLine(int level)
    {
        NewLine();
        Indent(level);
        LineLevel = level;
    }

    public void Indent(int level)
    {
        for (var k = 0; k < level; k++)
            _sb.Append(_unit);
    }

    public void Append(string text)
    {
        foreach (var c in text)
        {
            if (c == '\n')
                Verbatim.Add(_line++);
            _sb.Append(c);
        }
        LineEmpty = false;
    }

    /// <summary>Raw indentation of the given display width (tab = 4 columns).</summary>
    public void IndentWidth(int width)
    {
        if (_unit == "\t")
            _sb.Append('\t', width / 4).Append(' ', width % 4);
        else
            _sb.Append(' ', width);
    }
}

internal enum SqlStatementKind { Other, Query, CreateTable }

/// <summary>One unit of the script: a statement (with its block depth) or a GO line.</summary>
internal sealed class SqlItem
{
    public List<SqlToken> Tokens = [];
    public bool IsGo;
    public bool Terminated;
    public int Depth;
    public int DepthAfter;
}

internal static class SqlSplitter
{
    private static readonly HashSet<string> NotBlock = ["TRAN", "TRANSACTION", "DISTRIBUTED", "WORK"];

    public static SqlStatementKind Classify(SqlItem item)
    {
        var t = item.Tokens;
        var i = 0;
        while (i < t.Count && t[i].IsComment) i++;
        if (i >= t.Count || t[i].Kind != SqlKind.Word)
            return SqlStatementKind.Other;
        switch (t[i].Upper)
        {
            case "SELECT" or "WITH" or "INSERT" or "UPDATE" or "DELETE" or "MERGE":
                return SqlStatementKind.Query;
            case "CREATE":
                // CREATE [OR REPLACE] [TEMP|GLOBAL|…] TABLE | VIEW
                for (var j = i + 1; j < t.Count && j <= i + 6; j++)
                {
                    if (t[j].IsComment) continue;
                    if (t[j].IsWord("TABLE")) return SqlStatementKind.CreateTable;
                    if (t[j].IsWord("VIEW")) return SqlStatementKind.Query;
                    if (t[j].Kind != SqlKind.Word || t[j].Upper is not ("OR" or "REPLACE" or "TEMP" or "TEMPORARY" or "GLOBAL"
                            or "LOCAL" or "UNLOGGED" or "MATERIALIZED" or "RECURSIVE"))
                        break;
                }
                return SqlStatementKind.Other;
            default:
                return SqlStatementKind.Other;
        }
    }

    public static List<SqlItem>? Split(string s, List<SqlToken> t, out FormatResult failure)
    {
        failure = default;
        var items = new List<SqlItem>();
        var blocks = new Stack<int>();
        var parens = new Stack<int>();
        var cur = new SqlItem();
        var caseDepth = 0;

        void Flush(bool terminated)
        {
            if (cur.Tokens.Count > 0)
            {
                cur.Terminated = terminated;
                cur.DepthAfter = blocks.Count;
                items.Add(cur);
            }
            cur = new SqlItem { Depth = blocks.Count };
        }

        FormatResult Error(string message, int offset, string? arg = null)
        {
            var (l, c) = FormatCore.LineColumn(s, offset);
            return FormatResult.Fail(arg is null ? Loc.F(message, l) : Loc.F(message, arg, l), l, c);
        }

        // Trailing comments on the statement's last line belong to that statement.
        void AttachTrailing(ref int i)
        {
            while (i + 1 < t.Count && t[i + 1].IsComment && t[i + 1].NewlinesBefore == 0
                   && (t[i + 1].Kind == SqlKind.LineComment || i + 2 >= t.Count || t[i + 2].NewlinesBefore > 0))
                cur.Tokens.Add(t[++i]);
        }

        for (var i = 0; i < t.Count; i++)
        {
            var tok = t[i];
            if (tok.Kind == SqlKind.Punct)
            {
                var c = tok.Text[0];
                if (c == '(')
                    parens.Push(i);
                else if (c == ')')
                {
                    if (parens.Count == 0)
                    {
                        failure = Error("Can't format: `{0}` on line {1} has no opening bracket", tok.Start, ")");
                        return null;
                    }
                    parens.Pop();
                }
                cur.Tokens.Add(tok);
                if (c == ';' && parens.Count == 0)
                {
                    AttachTrailing(ref i);
                    Flush(true);
                }
                continue;
            }

            if (tok.Kind != SqlKind.Word || parens.Count > 0)
            {
                cur.Tokens.Add(tok);
                continue;
            }

            switch (tok.Upper)
            {
                case "CASE":
                    caseDepth++;
                    cur.Tokens.Add(tok);
                    break;
                case "END" when ClosesConstruct(t, i):
                    // END IF / LOOP / WHILE / REPEAT / CASE close MySQL and PL/SQL constructs that have no BEGIN: no depth effect.
                    cur.Tokens.Add(tok);
                    cur.Tokens.Add(t[++i]);
                    if (t[i].Upper == "CASE" && caseDepth > 0)
                        caseDepth--;
                    break;
                case "END" when caseDepth > 0:
                    caseDepth--;
                    cur.Tokens.Add(tok);
                    break;
                case "END":
                    if (blocks.Count == 0)
                    {
                        failure = Error("Can't format: `{0}` on line {1} has no matching `BEGIN`", tok.Start, "END");
                        return null;
                    }
                    Flush(false);
                    cur.Tokens.Add(tok);
                    if (i + 1 < t.Count && t[i + 1].Kind == SqlKind.Word && t[i + 1].Upper is "TRY" or "CATCH")
                        cur.Tokens.Add(t[++i]);
                    blocks.Pop();
                    cur.Depth = blocks.Count;
                    if (i + 1 < t.Count && t[i + 1].IsPunct(';'))
                    {
                        cur.Tokens.Add(t[++i]);
                        AttachTrailing(ref i);
                        Flush(true);
                    }
                    else
                    {
                        AttachTrailing(ref i);
                        Flush(false);
                    }
                    break;
                case "BEGIN" when IsBlockBegin(t, i):
                    cur.Tokens.Add(tok);
                    if (i + 1 < t.Count && t[i + 1].Kind == SqlKind.Word && t[i + 1].Upper is "TRY" or "CATCH" or "ATOMIC")
                        cur.Tokens.Add(t[++i]);
                    blocks.Push(i);
                    AttachTrailing(ref i);
                    Flush(false);
                    break;
                case "GO" when caseDepth == 0 && GoLineEnd(t, i) >= 0:
                    Flush(false);
                    cur.IsGo = true;
                    cur.Tokens.Add(tok);
                    for (var end = GoLineEnd(t, i); i < end;)
                        cur.Tokens.Add(t[++i]);
                    Flush(false);
                    break;
                default:
                    cur.Tokens.Add(tok);
                    break;
            }
        }

        if (parens.Count > 0)
        {
            failure = Error("Can't format: `{0}` opened on line {1} is never closed", t[parens.Peek()].Start, "(");
            return null;
        }
        if (blocks.Count > 0)
        {
            failure = Error("Can't format: `{0}` opened on line {1} is never closed", t[blocks.Peek()].Start, "BEGIN");
            return null;
        }
        Flush(false);
        return items;
    }

    private static bool ClosesConstruct(List<SqlToken> t, int i) =>
        i + 1 < t.Count && t[i + 1].NewlinesBefore == 0 && t[i + 1].Kind == SqlKind.Word
        && t[i + 1].Upper is "IF" or "LOOP" or "WHILE" or "REPEAT" or "CASE";

    private static bool IsBlockBegin(List<SqlToken> t, int i)
    {
        var j = i + 1;
        while (j < t.Count && t[j].IsComment) j++;
        if (j >= t.Count)
            return true;
        return !t[j].IsPunct(';') && !(t[j].Kind == SqlKind.Word && NotBlock.Contains(t[j].Upper));
    }

    /// <summary>
    /// Index of the last token of a line holding only <c>GO</c>, an optional repeat count and comments (a block comment
    /// may run over several lines); -1 when <c>GO</c> is not such a line.
    /// </summary>
    private static int GoLineEnd(List<SqlToken> t, int i)
    {
        if (i > 0 && t[i].NewlinesBefore == 0)
            return -1;
        var j = i + 1;
        if (j < t.Count && t[j].NewlinesBefore == 0 && t[j].Kind == SqlKind.Word && char.IsAsciiDigit(t[j].Text[0]))
            j++;
        while (j < t.Count && t[j].NewlinesBefore == 0 && t[j].IsComment)
            j++;
        return j < t.Count && t[j].NewlinesBefore == 0 ? -1 : j - 1;
    }
}

/// <summary>
/// Layout for statements the formatter does not understand: line breaks stay, the first line of each statement moves to
/// the block / parenthesis depth, and continuation lines move by the same amount (but never above their own depth).
/// A single-statement body under a braceless <c>IF</c> / <c>ELSE</c> / <c>WHILE</c> header is indented one more level.
/// </summary>
internal static class SqlOtherWriter
{
    private static readonly HashSet<string> BodyKeywords =
    [
        "SELECT", "INSERT", "UPDATE", "DELETE", "EXEC", "EXECUTE", "PRINT", "SET", "RETURN", "RAISERROR", "THROW",
        "BREAK", "CONTINUE", "GOTO", "MERGE", "TRUNCATE", "DROP", "CREATE", "ALTER", "BEGIN", "WAITFOR", "DECLARE"
    ];

    public static void Write(SqlItem item, string s, SqlOut o)
    {
        var t = item.Tokens;
        var unitWidth = Math.Max(1, Width(o.Unit));
        var starts = new List<int> { 0 };
        for (var i = 1; i < t.Count; i++)
            if (t[i].NewlinesBefore > 0)
                starts.Add(i);
        var count = starts.Count;
        int End(int line) => line + 1 < count ? starts[line + 1] : t.Count;

        // Parenthesis depth at the start of each line (a leading `)` counts as already closed).
        var parenAt = new int[count];
        var depth = 0;
        for (var line = 0; line < count; line++)
        {
            parenAt[line] = t[starts[line]].IsPunct(')') ? Math.Max(0, depth - 1) : depth;
            for (var k = starts[line]; k < End(line); k++)
                if (t[k].IsPunct('('))
                    depth++;
                else if (t[k].IsPunct(')'))
                    depth = Math.Max(0, depth - 1);
        }

        var anchor = new bool[count];
        var bonus = new bool[count];
        anchor[0] = true;
        for (var line = 0; line < count; line++)
        {
            var first = t[starts[line]];
            if (parenAt[line] != 0 || first.Kind != SqlKind.Word || first.Upper is not ("IF" or "WHILE" or "ELSE"))
                continue;
            anchor[line] = true;
            var headerLine = line;
            var from = starts[line];
            if (first.Upper == "ELSE")
            {
                if (from + 1 < End(line))
                {
                    // `ELSE IF …` is a header again; anything else after ELSE is an inline body.
                    if (t[from + 1].Kind != SqlKind.Word || t[from + 1].Upper is not ("IF" or "WHILE"))
                        continue;
                    from++;
                }
                else
                {
                    GiveBody(line + 1);
                    continue;
                }
            }

            var level = 0;
            var inline = false;
            for (var k = from + 1; k < t.Count; k++)
            {
                if (level == 0 && t[k].NewlinesBefore > 0)
                    break;
                if (t[k].IsPunct('(')) level++;
                else if (t[k].IsPunct(')')) level = Math.Max(0, level - 1);
                else if (level == 0 && t[k].Kind == SqlKind.Word && BodyKeywords.Contains(t[k].Upper)) { inline = true; break; }
                while (headerLine + 1 < count && starts[headerLine + 1] <= k) headerLine++;
            }
            if (!inline)
                GiveBody(headerLine + 1);
        }

        void GiveBody(int line)
        {
            if (line < count && !t[starts[line]].IsWord("BEGIN"))
                bonus[line] = anchor[line] = true;
        }

        var delta = 0;
        for (var line = 0; line < count; line++)
        {
            var a = starts[line];
            var last = End(line) - 1;
            var depthWidth = (item.Depth + parenAt[line]) * unitWidth;
            var old = OldIndent(s, t[a].Start);
            int width;
            if (anchor[line])
            {
                width = (item.Depth + parenAt[line] + (bonus[line] ? 1 : 0)) * unitWidth;
                delta = old < 0 ? 0 : width - old;
            }
            else
                width = Math.Max(old + delta, depthWidth);

            if (line > 0)
            {
                o.NewLine();
                if (t[a].NewlinesBefore >= 2)
                    o.NewLine();
            }
            o.IndentWidth(width);
            o.Append(s.Substring(t[a].Start, t[last].End - t[a].Start));
        }
    }

    private static int Width(string unit)
    {
        var w = 0;
        foreach (var c in unit)
            w = c == '\t' ? (w / 4 + 1) * 4 : w + 1;
        return w;
    }

    /// <summary>Display width of the whitespace before <paramref name="pos"/> on its line, or -1 when other text precedes it.</summary>
    private static int OldIndent(string s, int pos)
    {
        var start = pos == 0 ? 0 : s.LastIndexOf('\n', pos - 1) + 1;
        var w = 0;
        for (var k = start; k < pos; k++)
        {
            if (!char.IsWhiteSpace(s[k]))
                return -1;
            w = s[k] == '\t' ? (w / 4 + 1) * 4 : w + 1;
        }
        return w;
    }
}
