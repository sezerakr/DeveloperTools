using System;

namespace DeveloperTools.Tools.Formatting;

/// <summary>
/// XML layout: elements one per line with children indented; an element holding only text stays on one line; mixed
/// content and <c>xml:space="preserve"</c> subtrees are copied as written; comments, CDATA, processing instructions and
/// attributes are kept. Whitespace only.
/// </summary>
public sealed class XmlFormatter : IFormatter
{
    public FormatResult Format(string text, FormatOptions options)
    {
        var s = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var mask = new bool[s.Length];
        var tokens = MarkupLexer.Tokenize(s, false, mask, out var failure);
        if (tokens is null) return failure!.Value;
        var root = MarkupLexer.Build(s, tokens, false, out failure);
        if (root is null) return failure!.Value;

        var w = new MarkupWriter(s, mask, options.IndentUnit);
        Children(s, w, root, 0);
        return FormatResult.Ok(FormatCore.Normalize(w.Text, text, options.NewLine, w.Verbatim));
    }

    private static void Children(string s, MarkupWriter w, MarkupNode parent, int depth)
    {
        var prevEnd = -1;
        foreach (var child in parent.Children)
        {
            var start = child.Start;
            var end = child.End;
            if (child.Kind == MarkupKind.Text)
            {
                (start, end) = Trim(s, start, end);
                if (start >= end) continue;
            }

            w.NewLine(depth, prevEnd >= 0 && w.NewlinesBetween(prevEnd, start) >= 2);
            prevEnd = end;
            if (child.Kind == MarkupKind.Element)
                Element(s, w, child, depth);
            else
                w.Copy(start, end);
        }
    }

    private static void Element(string s, MarkupWriter w, MarkupNode e, int depth)
    {
        if (e.CloseStart < 0)
        {
            w.Copy(e.Start, e.End);
            return;
        }

        var hasText = false;
        var hasMarkup = false;
        foreach (var c in e.Children)
        {
            if (c.Kind == MarkupKind.Cdata) hasText = true;
            else if (c.Kind == MarkupKind.Text) hasText |= !IsBlank(s, c.Start, c.End);
            else hasMarkup = true;
        }

        var preserve = string.Equals(MarkupLexer.Attribute(s, e.Start, e.OpenEnd, "xml:space"), "preserve", StringComparison.Ordinal);
        if (preserve || (hasText && hasMarkup))
        {
            w.Copy(e.Start, e.End, force: true);
            return;
        }

        if (!hasMarkup)
        {
            if (!hasText)
            {
                w.Copy(e.Start, e.OpenEnd);
                w.Copy(e.CloseStart, e.End);
            }
            else
                w.Copy(e.Start, e.End, force: s.IndexOf('\n', e.OpenEnd, e.CloseStart - e.OpenEnd) >= 0);
            return;
        }

        w.Copy(e.Start, e.OpenEnd);
        Children(s, w, e, depth + 1);
        w.NewLine(depth);
        w.Copy(e.CloseStart, e.End);
    }

    internal static (int Start, int End) Trim(string s, int start, int end)
    {
        while (start < end && MarkupLexer.IsWs(s[start])) start++;
        while (end > start && MarkupLexer.IsWs(s[end - 1])) end--;
        return (start, end);
    }

    internal static bool IsBlank(string s, int start, int end)
    {
        for (var k = start; k < end; k++)
            if (!MarkupLexer.IsWs(s[k])) return false;
        return true;
    }
}
