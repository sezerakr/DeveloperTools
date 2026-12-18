using System;
using System.Globalization;
using System.Linq;
using System.Text;

namespace DeveloperTools.Tools;

/// <summary>
/// Edits to JSONC text that touch only the edited spot: each returns one <see cref="TextEdit"/> computed from the
/// node spans of <see cref="JsoncReader"/>, so comments, whitespace and line endings elsewhere stay byte-identical.
/// </summary>
public static class JsonEdits
{
    const string NewKey = "newKey";

    /// <summary>Replaces a primitive value, keeping its type. Returns null when <paramref name="input"/> is not valid for it.</summary>
    public static TextEdit? SetValue(JsonSpanNode node, string input)
    {
        string? value = node.Kind switch
        {
            JsonNodeKind.String => Quote(input),
            JsonNodeKind.Number => IsJsonNumber(input.Trim()) ? input.Trim() : null,
            JsonNodeKind.True or JsonNodeKind.False => input.Trim() is "true" or "false" ? input.Trim() : null,
            JsonNodeKind.Null => input.Trim() == "null" ? "null" : null,
            _ => null,
        };
        return value is null ? null : new TextEdit(node.ValueStart, node.ValueLength, value);
    }

    public static TextEdit RenameKey(JsonSpanNode member, string newKey)
    {
        if (member.KeyStart < 0) throw new ArgumentException("The node has no key.", nameof(member));
        return new TextEdit(member.KeyStart, member.KeyLength, Quote(newKey));
    }

    /// <summary>
    /// Adds <c>"newKey": null</c> (objects) or <c>null</c> (arrays) after <paramref name="after"/>, or at the end when it is null,
    /// copying the indentation and separators of the siblings (parent indentation + 2 spaces when empty).
    /// </summary>
    public static TextEdit Add(string text, JsonSpanNode container, JsonSpanNode? after, string lineEnding)
    {
        if (container.Kind is not (JsonNodeKind.Object or JsonNodeKind.Array))
            throw new ArgumentException("Only objects and arrays can take new entries.", nameof(container));
        if (after is not null && after.Parent != container)
            throw new ArgumentException("The node is not a child of the container.", nameof(after));

        var kids = container.Children;
        var entry = container.Kind == JsonNodeKind.Object ? Quote(UniqueKey(container)) + ColonStyle(text, container) + "null" : "null";

        if (kids.Count == 0)
        {
            var inner = container.ValueStart + 1;
            var innerEnd = container.MemberEnd - 1;
            var parentIndent = LineIndent(text, container.ValueStart);
            var first = lineEnding + parentIndent + "  " + entry;
            return IsBlank(text, inner, innerEnd)
                ? new TextEdit(inner, innerEnd - inner, first + lineEnding + parentIndent)
                : new TextEdit(inner, 0, first);
        }

        after ??= kids[^1];
        var comma = CommaAfter(text, after.MemberEnd);
        if (comma >= 0)
        {
            // A sibling (or a trailing comma) follows: the new entry takes a comma of its own.
            var lineEnd = SkipSameLineTrivia(text, comma + 1);
            return IsLineBreakOrEnd(text, lineEnd)
                ? new TextEdit(lineEnd, 0, lineEnding + ChildIndent(text, container, after) + entry + ",")
                : new TextEdit(comma + 1, 0, InlineSeparator(text, container) + entry + ",");
        }

        // `after` is the last entry without a comma: give it one, keeping anything on the rest of its line in place.
        var end = SkipSameLineTrivia(text, after.MemberEnd);
        if (!IsLineBreakOrEnd(text, end))
            return new TextEdit(after.MemberEnd, 0, "," + InlineSeparator(text, container) + entry);
        var rest = text[after.MemberEnd..end];
        return new TextEdit(after.MemberEnd, end - after.MemberEnd,
            "," + rest + lineEnding + ChildIndent(text, container, after) + entry);
    }

    /// <summary>
    /// Removes a member or item with its comma. When it sits on lines of its own, those lines go too, along with a
    /// comment on its last line; comments on lines above stay. The comma before a removed last entry is dropped unless
    /// <paramref name="trailingCommas"/>; an object or array left with nothing but whitespace becomes <c>{}</c>/<c>[]</c>.
    /// </summary>
    public static TextEdit Delete(string text, JsonSpanNode node, bool trailingCommas)
    {
        var container = node.Parent ?? throw new ArgumentException("The root cannot be deleted.", nameof(node));
        var siblings = container.Children;
        var comma = CommaAfter(text, node.MemberEnd);
        var itemEnd = comma >= 0 ? comma + 1 : node.MemberEnd;

        if (siblings.Count == 1)
        {
            var inner = container.ValueStart + 1;
            var innerEnd = container.MemberEnd - 1;
            if (IsBlank(text, inner, node.MemberStart) && IsBlank(text, itemEnd, innerEnd))
                return new TextEdit(inner, innerEnd - inner, "");
        }

        var isLast = node.Index == siblings.Count - 1;
        var lineStart = LineStart(text, node.MemberStart);
        var afterItem = SkipSameLineTrivia(text, itemEnd);
        var commaOnSameLine = comma < 0 || !HasLineBreak(text, node.MemberEnd, comma);
        int start, end;
        var ownLines = IsBlank(text, lineStart, node.MemberStart) && IsLineBreakOrEnd(text, afterItem) && commaOnSameLine;
        if (ownLines)
        {
            start = lineStart;
            end = SkipLineBreak(text, afterItem);
        }
        else
        {
            start = node.MemberStart;
            end = itemEnd;
            if (isLast)
                while (start > 0 && text[start - 1] is ' ' or '\t') start--;
            else
                while (end < text.Length && text[end] is ' ' or '\t') end++;
        }

        if (isLast && node.Index > 0 && !trailingCommas)
        {
            // Drop the previous entry's comma too, keeping whatever sits between it and the removed entry (comments).
            var prevComma = CommaAfter(text, siblings[node.Index - 1].MemberEnd);
            if (prevComma >= 0 && prevComma < start)
            {
                var between = text[(prevComma + 1)..start];
                if (!ownLines && IsBlank(between)) between = "";
                return new TextEdit(prevComma, end - prevComma, between);
            }
        }
        return new TextEdit(start, end - start, "");
    }

    /// <summary>Replaces the value with the default of <paramref name="kind"/>.</summary>
    public static TextEdit ChangeType(JsonSpanNode node, JsonNodeKind kind) =>
        new(node.ValueStart, node.ValueLength, kind switch
        {
            JsonNodeKind.String => "\"\"",
            JsonNodeKind.Number => "0",
            JsonNodeKind.True or JsonNodeKind.False => "false",
            JsonNodeKind.Null => "null",
            JsonNodeKind.Object => "{}",
            JsonNodeKind.Array => "[]",
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        });

    /// <summary>The text of a string node without quotes and escapes; null when it is not a string or cannot be read.</summary>
    public static string? DecodeString(string text, JsonSpanNode node)
    {
        if (node.Kind != JsonNodeKind.String) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(text.Substring(node.ValueStart, node.ValueLength));
            return doc.RootElement.GetString();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException) // e.g. a lone surrogate escape
        {
            return null;
        }
    }

    public static string Apply(string text, TextEdit edit) =>
        string.Concat(text.AsSpan(0, edit.Offset), edit.Text, text.AsSpan(edit.Offset + edit.Length));

    /// <summary>A JSON string literal; escapes only quote, backslash and control characters (non-ASCII is kept as-is).</summary>
    static string Quote(string s)
    {
        var sb = new StringBuilder(s.Length + 2).Append('"');
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else sb.Append(c);
                    break;
            }
        }
        return sb.Append('"').ToString();
    }

    static bool IsJsonNumber(string s)
    {
        var i = 0;
        if (i < s.Length && s[i] == '-') i++;
        if (i >= s.Length) return false;
        if (s[i] == '0') i++;
        else if (s[i] is >= '1' and <= '9') i = Digits(s, i);
        else return false;
        if (i < s.Length && s[i] == '.')
        {
            var d = Digits(s, i + 1);
            if (d == i + 1) return false;
            i = d;
        }
        if (i < s.Length && s[i] is 'e' or 'E')
        {
            i++;
            if (i < s.Length && s[i] is '+' or '-') i++;
            var d = Digits(s, i);
            if (d == i) return false;
            i = d;
        }
        return i == s.Length && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
    }

    static int Digits(string s, int i)
    {
        while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
        return i;
    }

    static string UniqueKey(JsonSpanNode container)
    {
        var key = NewKey;
        for (var n = 2; container.Children.Any(c => c.Key == key); n++) key = NewKey + n;
        return key;
    }

    /// <summary>The `": "` between key and value, as the first member writes it (when it is plain whitespace and a colon).</summary>
    static string ColonStyle(string text, JsonSpanNode container)
    {
        if (container.Children.Count > 0)
        {
            var first = container.Children[0];
            var between = text[(first.KeyStart + first.KeyLength)..first.ValueStart];
            if (between.Trim(' ', '\t') == ":") return between;
        }
        return ": ";
    }

    /// <summary>What follows a comma between entries written on one line (e.g. " " or ""); " " when nothing shows it.</summary>
    static string InlineSeparator(string text, JsonSpanNode container)
    {
        var kids = container.Children;
        for (var i = 0; i + 1 < kids.Count; i++)
        {
            var comma = CommaAfter(text, kids[i].MemberEnd);
            if (comma < 0) continue;
            var between = text[(comma + 1)..kids[i + 1].MemberStart];
            if (between.Trim(' ', '\t').Length == 0) return between;
        }
        return " ";
    }

    /// <summary>Indentation for a new line in the container: that of <paramref name="preferred"/> or another sibling on its own line, else parent + 2 spaces.</summary>
    static string ChildIndent(string text, JsonSpanNode container, JsonSpanNode preferred)
    {
        if (OwnLineIndent(text, preferred.MemberStart) is { } indent) return indent;
        foreach (var child in container.Children)
            if (OwnLineIndent(text, child.MemberStart) is { } other) return other;
        return LineIndent(text, container.ValueStart) + "  ";
    }

    /// <summary>The whitespace before <paramref name="pos"/> when nothing else precedes it on its line; otherwise null.</summary>
    static string? OwnLineIndent(string text, int pos)
    {
        var start = LineStart(text, pos);
        return IsBlank(text, start, pos) ? text[start..pos] : null;
    }

    /// <summary>The leading whitespace of the line containing <paramref name="pos"/>.</summary>
    static string LineIndent(string text, int pos)
    {
        var start = LineStart(text, pos);
        var end = start;
        while (end < text.Length && text[end] is ' ' or '\t') end++;
        return text[start..end];
    }

    static int LineStart(string text, int pos)
    {
        while (pos > 0 && text[pos - 1] is not ('\n' or '\r')) pos--;
        return pos;
    }

    static bool IsLineBreakOrEnd(string text, int pos) => pos >= text.Length || text[pos] is '\r' or '\n';

    static int SkipLineBreak(string text, int pos)
    {
        if (pos < text.Length && text[pos] == '\r') pos++;
        if (pos < text.Length && text[pos] == '\n') pos++;
        return pos;
    }

    static bool HasLineBreak(string text, int start, int end) => text.AsSpan(start, end - start).IndexOfAny('\r', '\n') >= 0;

    static bool IsBlank(string text, int start, int end) => start >= end || IsBlank(text.AsSpan(start, end - start));

    static bool IsBlank(ReadOnlySpan<char> s) => s.IndexOfAnyExcept(" \t\r\n") < 0;

    /// <summary>Position of the comma after a value (past any whitespace and comments), or -1 when the container closes instead.</summary>
    static int CommaAfter(string text, int pos)
    {
        while (pos < text.Length)
        {
            var c = text[pos];
            if (c is ' ' or '\t' or '\r' or '\n') pos++;
            else if (c == '/' && pos + 1 < text.Length && text[pos + 1] == '/')
                while (pos < text.Length && text[pos] != '\n') pos++;
            else if (c == '/' && pos + 1 < text.Length && text[pos + 1] == '*')
            {
                var end = text.IndexOf("*/", pos + 2, StringComparison.Ordinal);
                if (end < 0) return -1;
                pos = end + 2;
            }
            else return c == ',' ? pos : -1;
        }
        return -1;
    }

    /// <summary>Skips spaces, tabs and comments that end on this line; returns the first other position (a line break, a token or the end).</summary>
    static int SkipSameLineTrivia(string text, int pos)
    {
        while (pos < text.Length)
        {
            var c = text[pos];
            if (c is ' ' or '\t') pos++;
            else if (c == '/' && pos + 1 < text.Length && text[pos + 1] == '/')
                while (pos < text.Length && text[pos] is not ('\r' or '\n')) pos++;
            else if (c == '/' && pos + 1 < text.Length && text[pos + 1] == '*')
            {
                var end = text.IndexOf("*/", pos + 2, StringComparison.Ordinal);
                if (end < 0 || HasLineBreak(text, pos, end)) return pos;
                pos = end + 2;
            }
            else break;
        }
        return pos;
    }
}
