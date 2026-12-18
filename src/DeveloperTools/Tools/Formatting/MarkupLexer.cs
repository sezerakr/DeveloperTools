using System;
using System.Collections.Generic;
using System.Text;
using DeveloperTools.Localization;

namespace DeveloperTools.Tools.Formatting;

internal enum MarkupKind { Root, Text, Element, Comment, Cdata, Pi, Doctype, Raw }

/// <summary>A lexical piece of the source. <see cref="Name"/> is lower-cased for HTML and as written for XML.</summary>
internal readonly record struct MarkupToken(MarkupKind Kind, bool IsEnd, int Start, int End, string Name, bool SelfClosing);

/// <summary>A node of the markup tree. For an element, <see cref="OpenEnd"/> ends its start tag and <see cref="CloseStart"/> starts its end tag (-1 when closed implicitly or self-closing).</summary>
internal sealed class MarkupNode(MarkupKind kind, string name, int start, int end)
{
    public MarkupKind Kind = kind;
    public string Name = name;
    public int Start = start;
    public int End = end;
    public int OpenEnd = end;
    public int CloseStart = -1;
    public bool SelfClosing;
    public readonly List<MarkupNode> Children = [];
}

/// <summary>Tokenizer and tree builder shared by the XML and HTML formatters. Whitespace-bearing source spans (comments, raw text, attribute values) are recorded in a mask so the formatters never trim or re-indent them.</summary>
internal static class MarkupLexer
{
    private static readonly HashSet<string> RawTextNames = ["script", "style", "pre", "textarea"];

    private static readonly HashSet<string> VoidNames =
        ["area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr"];

    private static readonly HashSet<string> OptionalClose =
        [
            "li", "p", "td", "th", "tr", "option", "dt", "dd", "thead", "tbody", "tfoot", "html", "head", "body",
            "colgroup", "caption", "optgroup", "rt", "rp"
        ];

    private static readonly HashSet<string> ParagraphClosers =
    [
        "address", "article", "aside", "blockquote", "details", "div", "dl", "fieldset", "figcaption", "figure",
        "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr", "main", "menu", "nav", "ol", "p", "pre",
        "section", "table", "ul", "li", "dt", "dd", "td", "th", "tr", "thead", "tbody", "tfoot"
    ];

    public static bool IsRawText(string name) => RawTextNames.Contains(name);

    public static bool IsWs(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';

    public static FormatResult Fail(string s, int offset, string format, params object[] args)
    {
        var (line, column) = FormatCore.LineColumn(s, offset);
        object[] all = [.. args, line];
        return FormatResult.Fail(Loc.F(format, all), line, column);
    }

    private static bool IsNameStart(char c, bool html) => char.IsLetter(c) || (!html && c is '_' or ':');

    private static bool StartsMarkup(string s, int i, bool html)
    {
        if (i + 1 >= s.Length) return false;
        var c = s[i + 1];
        if (c is '!' or '?') return true;
        if (c == '/') return i + 2 < s.Length && IsNameStart(s[i + 2], html);
        return IsNameStart(c, html);
    }

    private static void Mark(bool[] mask, int from, int to)
    {
        for (var k = from; k < to && k < mask.Length; k++) mask[k] = true;
    }

    /// <summary>Splits <paramref name="s"/> (newlines already <c>\n</c>) into tokens; null with <paramref name="failure"/> set when a comment, section, tag or raw-text element is never closed.</summary>
    public static List<MarkupToken>? Tokenize(string s, bool html, bool[] mask, out FormatResult? failure)
    {
        failure = null;
        var tokens = new List<MarkupToken>();
        var n = s.Length;
        var i = 0;
        while (i < n)
        {
            if (s[i] != '<' || !StartsMarkup(s, i, html))
            {
                var j = i + 1;
                while (j < n && !(s[j] == '<' && StartsMarkup(s, j, html))) j++;
                tokens.Add(new MarkupToken(MarkupKind.Text, false, i, j, "", false));
                i = j;
                continue;
            }

            if (string.CompareOrdinal(s, i, "<!--", 0, 4) == 0)
            {
                var end = s.IndexOf("-->", i + 4, StringComparison.Ordinal);
                if (end < 0)
                {
                    failure = Fail(s, i, "Can't format: the comment that starts on line {0} is never closed");
                    return null;
                }
                Add(MarkupKind.Comment, i, end + 3);
            }
            else if (string.CompareOrdinal(s, i, "<![CDATA[", 0, 9) == 0)
            {
                var end = s.IndexOf("]]>", i + 9, StringComparison.Ordinal);
                if (end < 0)
                {
                    failure = Fail(s, i, "Can't format: the `{0}` section that starts on line {1} is never closed", "<![CDATA[");
                    return null;
                }
                Add(MarkupKind.Cdata, i, end + 3);
            }
            else if (s[i + 1] == '?')
            {
                var end = html ? s.IndexOf('>', i + 2) : s.IndexOf("?>", i + 2, StringComparison.Ordinal);
                if (end < 0)
                {
                    failure = Fail(s, i, "Can't format: the `{0}` section that starts on line {1} is never closed", "<?");
                    return null;
                }
                Add(MarkupKind.Pi, i, end + (html ? 1 : 2));
            }
            else if (s[i + 1] == '!')
            {
                var end = DeclarationEnd(s, i + 2, html);
                if (end < 0)
                {
                    failure = Fail(s, i, "Can't format: the `{0}` section that starts on line {1} is never closed", "<!");
                    return null;
                }
                Add(MarkupKind.Doctype, i, end);
            }
            else if (s[i + 1] == '/')
            {
                var nameEnd = NameEnd(s, i + 2);
                var gt = s.IndexOf('>', nameEnd);
                if (gt < 0)
                {
                    failure = Fail(s, i, "Can't format: the tag that starts on line {0} is never closed");
                    return null;
                }
                tokens.Add(new MarkupToken(MarkupKind.Element, true, i, gt + 1, Norm(s.Substring(i + 2, nameEnd - i - 2), html), false));
                i = gt + 1;
            }
            else
            {
                var nameEnd = NameEnd(s, i + 1);
                var name = Norm(s.Substring(i + 1, nameEnd - i - 1), html);
                var k = nameEnd;
                var last = '\0';
                while (k < n && s[k] != '>')
                {
                    var c = s[k];
                    if (c is '"' or '\'' && last == '=')
                    {
                        var close = s.IndexOf(c, k + 1);
                        if (close < 0)
                        {
                            k = n;
                            break;
                        }
                        Mark(mask, k, close + 1);
                        k = close + 1;
                        last = c;
                        continue;
                    }
                    if (!IsWs(c)) last = c;
                    k++;
                }
                if (k >= n)
                {
                    failure = Fail(s, i, "Can't format: the tag that starts on line {0} is never closed");
                    return null;
                }
                var selfClosing = s[k - 1] == '/' && k - 1 >= nameEnd
                    && (!html || k - 1 == nameEnd || IsWs(s[k - 2]) || s[k - 2] is '"' or '\'');
                tokens.Add(new MarkupToken(MarkupKind.Element, false, i, k + 1, name, selfClosing));
                i = k + 1;

                if (html && !selfClosing && RawTextNames.Contains(name))
                {
                    var close = FindRawEnd(s, i, name);
                    if (close < 0)
                    {
                        failure = Fail(s, tokens[^1].Start, "Can't format: `{0}` opened on line {1} is never closed", "<" + name + ">");
                        return null;
                    }
                    if (close > i)
                    {
                        tokens.Add(new MarkupToken(MarkupKind.Raw, false, i, close, "", false));
                        Mark(mask, i, close);
                    }
                    i = close;
                }
            }
            continue;

            void Add(MarkupKind kind, int start, int end)
            {
                tokens.Add(new MarkupToken(kind, false, start, end, "", false));
                Mark(mask, start, end);
                i = end;
            }
        }
        return tokens;
    }

    private static string Norm(string name, bool html) => html ? name.ToLowerInvariant() : name;

    private static int NameEnd(string s, int from)
    {
        var j = from;
        while (j < s.Length && !IsWs(s[j]) && s[j] is not ('/' or '>')) j++;
        return j;
    }

    /// <summary>End (exclusive) of a <c>&lt;!...&gt;</c> declaration; XML allows a bracketed internal subset and quoted strings holding <c>&gt;</c>.</summary>
    private static int DeclarationEnd(string s, int from, bool html)
    {
        var depth = 0;
        for (var j = from; j < s.Length; j++)
        {
            var c = s[j];
            if (html)
            {
                if (c == '>') return j + 1;
                continue;
            }
            if (c is '"' or '\'')
            {
                var close = s.IndexOf(c, j + 1);
                if (close < 0) return -1;
                j = close;
            }
            else if (c == '[') depth++;
            else if (c == ']') depth--;
            else if (c == '>' && depth <= 0) return j + 1;
        }
        return -1;
    }

    private static int FindRawEnd(string s, int from, string name)
    {
        var p = from;
        while ((p = s.IndexOf("</", p, StringComparison.Ordinal)) >= 0)
        {
            var after = p + 2 + name.Length;
            if (string.Compare(s, p + 2, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) == 0
                && (after >= s.Length || IsWs(s[after]) || s[after] is '/' or '>'))
                return p;
            p += 2;
        }
        return -1;
    }

    /// <summary>Builds the tree. HTML infers optional end tags and knows void elements; XML requires every element to be closed.</summary>
    public static MarkupNode? Build(string s, List<MarkupToken> tokens, bool html, out FormatResult? failure)
    {
        failure = null;
        var root = new MarkupNode(MarkupKind.Root, "", 0, s.Length);
        var stack = new List<MarkupNode> { root };

        bool Optional(MarkupNode e) => html && OptionalClose.Contains(e.Name);

        void ImplicitClose()
        {
            var e = stack[^1];
            e.End = e.Children.Count > 0 ? e.Children[^1].End : e.OpenEnd;
            stack.RemoveAt(stack.Count - 1);
        }

        FormatResult Unclosed(MarkupNode e) =>
            Fail(s, e.Start, "Can't format: `{0}` opened on line {1} is never closed", "<" + SourceName(s, e) + ">");

        foreach (var t in tokens)
        {
            if (t.Kind != MarkupKind.Element)
            {
                stack[^1].Children.Add(new MarkupNode(t.Kind, "", t.Start, t.End));
                continue;
            }

            if (!t.IsEnd)
            {
                if (html)
                    while (stack.Count > 1 && Optional(stack[^1]) && ClosesOn(stack[^1].Name, t.Name))
                        ImplicitClose();
                var el = new MarkupNode(MarkupKind.Element, t.Name, t.Start, t.End) { SelfClosing = t.SelfClosing };
                stack[^1].Children.Add(el);
                if (!t.SelfClosing && !(html && VoidNames.Contains(t.Name)))
                    stack.Add(el);
                continue;
            }

            var match = stack.Count - 1;
            while (match > 0 && stack[match].Name != t.Name) match--;
            if (match == 0)
            {
                failure = Fail(s, t.Start, "Can't format: `{0}` on line {1} has no opening tag", "</" + s.Substring(t.Start + 2, t.End - t.Start - 3).Trim() + ">");
                return null;
            }
            while (stack.Count - 1 > match)
            {
                if (!Optional(stack[^1]))
                {
                    failure = Unclosed(stack[^1]);
                    return null;
                }
                ImplicitClose();
            }
            var open = stack[^1];
            open.CloseStart = t.Start;
            open.End = t.End;
            stack.RemoveAt(stack.Count - 1);
        }

        while (stack.Count > 1)
        {
            if (!Optional(stack[^1]))
            {
                failure = Unclosed(stack[^1]);
                return null;
            }
            ImplicitClose();
        }
        return root;
    }

    private static string SourceName(string s, MarkupNode e) => s.Substring(e.Start + 1, NameEnd(s, e.Start + 1) - e.Start - 1);

    private static bool ClosesOn(string open, string incoming) => open switch
    {
        "li" => incoming == "li",
        "dt" or "dd" => incoming is "dt" or "dd",
        "p" => ParagraphClosers.Contains(incoming),
        "td" or "th" => incoming is "td" or "th" or "tr" or "tbody" or "thead" or "tfoot",
        "tr" => incoming is "tr" or "tbody" or "thead" or "tfoot",
        "thead" or "tbody" or "tfoot" => incoming is "thead" or "tbody" or "tfoot",
        "option" => incoming is "option" or "optgroup",
        "optgroup" => incoming == "optgroup",
        "rt" or "rp" => incoming is "rt" or "rp",
        "colgroup" => incoming != "col" && incoming != "template",
        "caption" => incoming is "colgroup" or "thead" or "tbody" or "tfoot" or "tr",
        "head" => incoming is not ("title" or "meta" or "link" or "style" or "script" or "base" or "noscript" or "template"),
        _ => false
    };

    /// <summary>Value of an attribute in a start tag's source (<paramref name="from"/> to <paramref name="to"/>), or null.</summary>
    public static string? Attribute(string s, int from, int to, string name)
    {
        var i = NameEnd(s, from + 1);
        while (i < to)
        {
            while (i < to && (IsWs(s[i]) || s[i] == '/')) i++;
            var nameStart = i;
            while (i < to && !IsWs(s[i]) && s[i] is not ('=' or '>' or '/')) i++;
            var attr = s.Substring(nameStart, i - nameStart);
            while (i < to && IsWs(s[i])) i++;
            string? value = null;
            if (i < to && s[i] == '=')
            {
                i++;
                while (i < to && IsWs(s[i])) i++;
                if (i < to && s[i] is '"' or '\'')
                {
                    var close = s.IndexOf(s[i], i + 1);
                    if (close < 0 || close >= to) return null;
                    value = s.Substring(i + 1, close - i - 1);
                    i = close + 1;
                }
                else
                {
                    var vs = i;
                    while (i < to && !IsWs(s[i]) && s[i] != '>') i++;
                    value = s.Substring(vs, i - vs);
                }
            }
            if (attr.Length > 0 && attr.Equals(name, StringComparison.OrdinalIgnoreCase))
                return value ?? "";
            if (attr.Length == 0) i++;
        }
        return null;
    }
}

/// <summary>Accumulates output text and the 0-based lines that must be kept as they are (their line end lies inside masked source).</summary>
internal sealed class MarkupWriter(string source, bool[] mask, string unit)
{
    private readonly StringBuilder _sb = new();
    private int _line;
    private bool _any;

    public HashSet<int> Verbatim { get; } = [];
    public string Text => _sb.ToString();

    /// <summary>Starts a new output line (none before the first) indented <paramref name="depth"/> units.</summary>
    public void NewLine(int depth, bool blankBefore = false)
    {
        if (_any)
        {
            _sb.Append('\n');
            _line++;
            if (blankBefore)
            {
                _sb.Append('\n');
                _line++;
            }
        }
        _any = true;
        for (var k = 0; k < depth; k++) _sb.Append(unit);
    }

    /// <summary>Copies source text as written; lines ending inside masked source (or all of them with <paramref name="force"/>) are marked verbatim.</summary>
    public void Copy(int start, int end, bool force = false)
    {
        for (var k = start; k < end; k++)
        {
            var c = source[k];
            if (c == '\n')
            {
                if (force || mask[k]) Verbatim.Add(_line);
                _line++;
            }
            _sb.Append(c);
        }
    }

    /// <summary>Writes a whole line of an embedded body, indented unless <paramref name="asIs"/>.</summary>
    public void BodyLine(string text, int indentLevels, bool asIs, bool verbatim)
    {
        _sb.Append('\n');
        _line++;
        if (text.Trim().Length > 0 || asIs)
        {
            if (!asIs)
                for (var k = 0; k < indentLevels; k++) _sb.Append(unit);
            _sb.Append(text);
        }
        if (verbatim) Verbatim.Add(_line);
    }

    /// <summary>
    /// Copies a text flow; every line after the first gets <paramref name="level"/> indent units in place of its own leading
    /// whitespace, except lines that begin inside masked source (raw text, comments, attribute values).
    /// </summary>
    public void CopyFlow(int start, int end, int level)
    {
        for (var k = start; k < end; k++)
        {
            var c = source[k];
            _sb.Append(c);
            if (c != '\n') continue;
            _line++;
            if (mask[k])
            {
                Verbatim.Add(_line - 1);
                continue;
            }
            while (k + 1 < end && source[k + 1] is ' ' or '\t') k++;
            if (k + 1 < end && source[k + 1] != '\n')
                for (var d = 0; d < level; d++) _sb.Append(unit);
        }
    }

    public void Append(string text) => _sb.Append(text);

    public int NewlinesBetween(int from, int to)
    {
        var n = 0;
        for (var k = from; k < to && k < source.Length; k++)
            if (source[k] == '\n') n++;
        return n;
    }
}
