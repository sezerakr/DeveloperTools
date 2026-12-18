using System;
using System.Collections.Generic;
using DeveloperTools.Localization;

namespace DeveloperTools.Tools.Formatting;

internal enum SqlKind { Word, Quoted, String, LineComment, BlockComment, Dollar, Punct }

/// <summary>One SQL token. <see cref="NewlinesBefore"/> and <see cref="SpaceBefore"/> describe the whitespace gap before it in the source.</summary>
internal sealed class SqlToken
{
    public SqlKind Kind;
    public int Start, End;
    public string Text = "";
    public string Upper = "";
    public int NewlinesBefore;
    public bool SpaceBefore;

    public bool IsComment => Kind is SqlKind.LineComment or SqlKind.BlockComment;
    public bool IsWord(string upper) => Kind == SqlKind.Word && Upper == upper;
    public bool IsPunct(char c) => Kind == SqlKind.Punct && Text[0] == c;
}

/// <summary>
/// Hand-written SQL tokenizer: strings (<c>''</c> escape, <c>N''</c>, <c>E''</c> with backslashes), quoted identifiers
/// (<c>"x"</c>, <c>[x]</c>, <c>`x`</c>), <c>--</c> and nested <c>/* */</c> comments, <c>$tag$ … $tag$</c> bodies, words
/// (<c>#temp</c> and <c>@var</c> are words) and single-character punctuation. Input must use <c>\n</c> newlines.
/// </summary>
internal static class SqlLexer
{
    private static bool IsWordStart(char c) => char.IsLetter(c) || c is '_' or '#' or '@';
    private static bool IsWordPart(char c) => char.IsLetterOrDigit(c) || c is '_' or '#' or '@' or '$';

    /// <summary>The tokens, or null with <paramref name="failure"/> set (1-based line and column of the unclosed construct).</summary>
    public static List<SqlToken>? Lex(string s, out FormatResult failure)
    {
        var box = new FormatResult[1];
        var tokens = Lex(s, box);
        failure = box[0];
        return tokens;
    }

    private static List<SqlToken>? Lex(string s, FormatResult[] failure)
    {
        var tokens = new List<SqlToken>();
        var i = 0;
        var prevEnd = 0;

        List<SqlToken>? Fail(string message, int offset, string? arg = null)
        {
            var (l, c) = FormatCore.LineColumn(s, offset);
            failure[0] = FormatResult.Fail(arg is null ? Loc.F(message, l) : Loc.F(message, arg, l), l, c);
            return null;
        }

        while (i < s.Length)
        {
            var c = s[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            var start = i;
            SqlKind kind;
            if (c == '-' && i + 1 < s.Length && s[i + 1] == '-')
            {
                while (i < s.Length && s[i] != '\n') i++;
                kind = SqlKind.LineComment;
            }
            else if (c == '/' && i + 1 < s.Length && s[i + 1] == '*')
            {
                var depth = 0;
                while (i < s.Length)
                {
                    if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '*') { depth++; i += 2; }
                    else if (s[i] == '*' && i + 1 < s.Length && s[i + 1] == '/')
                    {
                        i += 2;
                        if (--depth == 0) break;
                    }
                    else i++;
                }
                if (depth != 0)
                    return Fail("Can't format: the comment that starts on line {0} is never closed", start);
                kind = SqlKind.BlockComment;
            }
            else if (c == '\'')
            {
                if (!SkipString(s, ref i, false))
                    return Fail("Can't format: the string that starts on line {0} is never closed", start);
                kind = SqlKind.String;
            }
            else if (c is '"' or '`' or '[')
            {
                var close = c == '[' ? ']' : c;
                i++;
                while (true)
                {
                    if (i >= s.Length)
                        return Fail("Can't format: `{0}` opened on line {1} is never closed", start, c.ToString());
                    if (s[i] == close)
                    {
                        if (i + 1 < s.Length && s[i + 1] == close) { i += 2; continue; }
                        i++;
                        break;
                    }
                    i++;
                }
                kind = SqlKind.Quoted;
            }
            else if (c == '$' && i + 1 < s.Length && (s[i + 1] is '$' or '_' || char.IsLetter(s[i + 1])))
            {
                var j = i + 1;
                while (j < s.Length && (char.IsLetterOrDigit(s[j]) || s[j] == '_')) j++;
                if (j < s.Length && s[j] == '$')
                {
                    var delimiter = s.Substring(i, j - i + 1);
                    var end = s.IndexOf(delimiter, j + 1, StringComparison.Ordinal);
                    if (end < 0)
                        return Fail("Can't format: the `{0}` section that starts on line {1} is never closed", start, delimiter);
                    i = end + delimiter.Length;
                    kind = SqlKind.Dollar;
                }
                else
                {
                    // A lone `$name` parameter.
                    i = j;
                    kind = SqlKind.Word;
                }
            }
            else if (c == '$' && i + 1 < s.Length && char.IsAsciiDigit(s[i + 1]))
            {
                i++;
                while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
                kind = SqlKind.Word;
            }
            else if (IsWordStart(c) || char.IsDigit(c))
            {
                while (i < s.Length && IsWordPart(s[i])) i++;
                // N'…', E'…' and friends: a one-letter prefix glued to a string literal.
                if (i - start == 1 && i < s.Length && s[i] == '\'' && c is 'N' or 'n' or 'E' or 'e' or 'B' or 'b' or 'X' or 'x')
                {
                    if (!SkipString(s, ref i, c is 'E' or 'e'))
                        return Fail("Can't format: the string that starts on line {0} is never closed", start);
                    kind = SqlKind.String;
                }
                else
                    kind = SqlKind.Word;
            }
            else
            {
                i++;
                kind = SqlKind.Punct;
            }

            var token = new SqlToken { Kind = kind, Start = start, End = i, Text = s.Substring(start, i - start) };
            if (kind == SqlKind.Word)
                token.Upper = token.Text.ToUpperInvariant();
            for (var k = prevEnd; k < start; k++)
                if (s[k] == '\n')
                    token.NewlinesBefore++;
            token.SpaceBefore = start > prevEnd;
            tokens.Add(token);
            prevEnd = i;
        }

        return tokens;
    }

    /// <summary>Skips a string literal starting at the opening quote; false when it never closes.</summary>
    private static bool SkipString(string s, ref int i, bool backslashEscapes)
    {
        i++;
        while (i < s.Length)
        {
            if (backslashEscapes && s[i] == '\\')
            {
                i += 2;
                continue;
            }
            if (s[i] == '\'')
            {
                if (i + 1 < s.Length && s[i + 1] == '\'') { i += 2; continue; }
                i++;
                return true;
            }
            i++;
        }
        return false;
    }
}
