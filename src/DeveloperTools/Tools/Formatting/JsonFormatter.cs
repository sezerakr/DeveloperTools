using System.Collections.Generic;
using System.Text;
using DeveloperTools.Localization;

namespace DeveloperTools.Tools.Formatting;

/// <summary>
/// Token-based JSON / JSONC layout: one member per line, <c>"key": value</c>, empty <c>{}</c> / <c>[]</c> inline.
/// Comments stay where they were (own line or trailing) and trailing commas are kept as written. Whitespace only.
/// </summary>
public sealed class JsonFormatter : IFormatter
{
    private static bool IsPunct(char c) => c is '{' or '}' or '[' or ']' or ',' or ':';

    public FormatResult Format(string text, FormatOptions options)
    {
        var s = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var sb = new StringBuilder();
        var verbatim = new HashSet<int>();
        var stack = new List<int>();
        var line = 0;
        var depth = 0;
        var pb = false;          // a line break is owed before the next token
        var spaceNext = false;   // a single space is owed before the next token on the same line
        var any = false;
        var topDone = false;     // a complete top-level value has been written
        var lastEnd = -1;

        void Write(string t, bool isVerbatim)
        {
            foreach (var c in t)
            {
                if (c == '\n')
                {
                    if (isVerbatim)
                        verbatim.Add(line);
                    line++;
                }
                sb.Append(c);
            }
        }

        void Emit(string t, bool space, bool isVerbatim = false)
        {
            if (pb && any)
            {
                sb.Append('\n');
                line++;
                for (var k = 0; k < depth; k++)
                    sb.Append(options.IndentUnit);
            }
            else if (any && (space || (sb.Length > 0 && !IsPunct(sb[^1]) && t.Length > 0 && !IsPunct(t[0]))))
                sb.Append(' ');
            pb = false;
            spaceNext = false;
            any = true;
            Write(t, isVerbatim);
        }

        FormatResult Fail(string message, int offset, string? bracket = null)
        {
            var (l, c) = FormatCore.LineColumn(s, offset);
            return FormatResult.Fail(bracket is null ? Loc.F(message, l) : Loc.F(message, bracket, l), l, c);
        }

        void StartValue()
        {
            if (stack.Count == 0 && topDone)
                pb = true;
        }

        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (c == '/' && i + 1 < s.Length && s[i + 1] is '/' or '*')
            {
                var isLine = s[i + 1] == '/';
                int end;
                if (isLine)
                {
                    end = s.IndexOf('\n', i);
                    if (end < 0) end = s.Length;
                }
                else
                {
                    var close = s.IndexOf("*/", i + 2, System.StringComparison.Ordinal);
                    if (close < 0)
                        return Fail("Can't format: the comment that starts on line {0} is never closed", i);
                    end = close + 2;
                }

                var comment = s.Substring(i, end - i);
                var ownLine = lastEnd < 0 || s.IndexOf('\n', lastEnd, i - lastEnd) >= 0;
                if (ownLine)
                {
                    pb = true;
                    Emit(comment, false, !isLine);
                    pb = true;
                }
                else
                {
                    var saved = pb;
                    pb = false;
                    Emit(comment, true, !isLine);
                    pb = isLine || saved;
                    spaceNext = !pb;
                }
                i = lastEnd = end;
                continue;
            }

            switch (c)
            {
                case '"':
                {
                    var j = i + 1;
                    while (j < s.Length && s[j] != '"' && s[j] != '\n')
                        j += s[j] == '\\' && j + 1 < s.Length && s[j + 1] != '\n' ? 2 : 1;
                    if (j >= s.Length || s[j] != '"')
                        return Fail("Can't format: the string that starts on line {0} is never closed", i);
                    StartValue();
                    Emit(s.Substring(i, j + 1 - i), spaceNext);
                    if (stack.Count == 0) topDone = true;
                    i = lastEnd = j + 1;
                    break;
                }
                case '{' or '[':
                {
                    StartValue();
                    var closer = c == '{' ? '}' : ']';
                    var j = i + 1;
                    while (j < s.Length && char.IsWhiteSpace(s[j])) j++;
                    if (j < s.Length && s[j] == closer)
                    {
                        Emit(c.ToString() + closer, spaceNext);
                        if (stack.Count == 0) topDone = true;
                        i = lastEnd = j + 1;
                        break;
                    }
                    Emit(c.ToString(), spaceNext);
                    stack.Add(i);
                    depth++;
                    pb = true;
                    i = lastEnd = i + 1;
                    break;
                }
                case '}' or ']':
                {
                    if (stack.Count == 0)
                        return Fail("Can't format: `{0}` on line {1} has no opening bracket", i, c.ToString());
                    var open = stack[^1];
                    if ((s[open] == '{' ? '}' : ']') != c)
                        return Fail("Can't format: `{0}` opened on line {1} is never closed", open, s[open].ToString());
                    stack.RemoveAt(stack.Count - 1);
                    depth--;
                    pb = true;
                    Emit(c.ToString(), false);
                    if (stack.Count == 0) topDone = true;
                    i = lastEnd = i + 1;
                    break;
                }
                case ',':
                    Emit(",", false);
                    pb = true;
                    i = lastEnd = i + 1;
                    break;
                case ':':
                    Emit(":", false);
                    spaceNext = true;
                    i = lastEnd = i + 1;
                    break;
                default:
                {
                    var j = i;
                    while (j < s.Length && !char.IsWhiteSpace(s[j]) && s[j] is not ('{' or '}' or '[' or ']' or ',' or ':' or '"')
                           && !(s[j] == '/' && j + 1 < s.Length && s[j + 1] is '/' or '*'))
                        j++;
                    if (j == i) j++;
                    StartValue();
                    Emit(s.Substring(i, j - i), spaceNext);
                    if (stack.Count == 0) topDone = true;
                    i = lastEnd = j;
                    break;
                }
            }
        }

        if (stack.Count > 0)
            return Fail("Can't format: `{0}` opened on line {1} is never closed", stack[^1], s[stack[^1]].ToString());

        return FormatResult.Ok(FormatCore.Normalize(sb.ToString(), text, options.NewLine, verbatim));
    }
}
