using System;
using System.Collections.Generic;

namespace DeveloperTools.Tools.Formatting;

/// <summary>
/// HTML layout: block elements on their own lines with children indented; text and inline elements form one flow kept
/// as written; void elements and optional end tags are understood; <c>pre</c> / <c>textarea</c> are copied byte for
/// byte; <c>script</c> and <c>style</c> bodies are re-indented with the JS / CSS formatters. Whitespace only.
/// </summary>
public sealed class HtmlFormatter : IFormatter
{
    private static readonly HashSet<string> Inline =
    [
        "a", "abbr", "b", "bdi", "bdo", "br", "cite", "code", "data", "dfn", "em", "i", "img", "input", "kbd", "label",
        "mark", "q", "s", "samp", "select", "small", "span", "strong", "sub", "sup", "time", "u", "var", "button",
        "textarea"
    ];

    private static readonly HashSet<string> JsTypes =
    [
        "text/javascript", "application/javascript", "module", "text/ecmascript", "application/ecmascript",
        "application/x-javascript", "text/jscript", "text/livescript"
    ];

    public FormatResult Format(string text, FormatOptions options)
    {
        var s = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var mask = new bool[s.Length];
        var tokens = MarkupLexer.Tokenize(s, true, mask, out var failure);
        if (tokens is null) return failure!.Value;
        var root = MarkupLexer.Build(s, tokens, true, out failure);
        if (root is null) return failure!.Value;

        var run = new Run(s, new MarkupWriter(s, mask, options.IndentUnit), options);
        run.Children(root, 0);
        return FormatResult.Ok(FormatCore.Normalize(run.Writer.Text, text, options.NewLine, run.Writer.Verbatim));
    }

    private sealed class Run(string s, MarkupWriter w, FormatOptions options)
    {
        public MarkupWriter Writer => w;

        private bool IsInlineElement(MarkupNode n) => n.Kind == MarkupKind.Element && Inline.Contains(n.Name);

        /// <summary>Text, inline elements and comments glued to them belong to a flow; everything else is a block item.</summary>
        private bool InFlow(List<MarkupNode> items, int k)
        {
            var n = items[k];
            if (n.Kind == MarkupKind.Text || IsInlineElement(n)) return true;
            if (n.Kind != MarkupKind.Comment) return false;
            return (k > 0 && items[k - 1].End == n.Start && !MarkupLexer.IsWs(s[n.Start - 1]) && IsFlowLike(items[k - 1]))
                || (k + 1 < items.Count && items[k + 1].Start == n.End && n.End < s.Length && !MarkupLexer.IsWs(s[n.End]) && IsFlowLike(items[k + 1]));
        }

        private bool IsFlowLike(MarkupNode n) => n.Kind is MarkupKind.Text or MarkupKind.Comment || IsInlineElement(n);

        public void Children(MarkupNode parent, int depth)
        {
            var items = parent.Children;
            var prevEnd = -1;
            var k = 0;
            while (k < items.Count)
            {
                if (InFlow(items, k))
                {
                    var j = k;
                    while (j < items.Count && InFlow(items, j)) j++;
                    var (a, b) = XmlFormatter.Trim(s, items[k].Start, items[j - 1].End);
                    k = j;
                    if (a >= b) continue;
                    w.NewLine(depth, prevEnd >= 0 && w.NewlinesBetween(prevEnd, a) >= 2);
                    w.CopyFlow(a, b, depth);
                    prevEnd = b;
                    continue;
                }

                var node = items[k++];
                w.NewLine(depth, prevEnd >= 0 && w.NewlinesBetween(prevEnd, node.Start) >= 2);
                prevEnd = node.End;
                Block(node, depth);
            }
        }

        private void Block(MarkupNode n, int depth)
        {
            if (n.Kind != MarkupKind.Element)
            {
                w.Copy(n.Start, n.End);
                return;
            }
            if (n.Name == "pre")
            {
                w.Copy(n.Start, n.End);
                return;
            }
            if (n.Name is "script" or "style")
            {
                Embedded(n, depth);
                return;
            }

            // First and last child that are not whitespace-only text.
            MarkupNode? first = null, last = null;
            var allFlow = true;
            for (var k = 0; k < n.Children.Count; k++)
            {
                var c = n.Children[k];
                if (c.Kind == MarkupKind.Text && XmlFormatter.IsBlank(s, c.Start, c.End)) continue;
                first ??= c;
                last = c;
                allFlow &= InFlow(n.Children, k);
            }

            w.Copy(n.Start, n.OpenEnd);
            if (first is null)
            {
                if (n.CloseStart >= 0) w.Copy(n.CloseStart, n.End);
                return;
            }

            var (a, b) = XmlFormatter.Trim(s, first.Start, last!.End);
            // A flow that starts on the start tag's line stays there; its later lines sit at the child level.
            if (allFlow && s.IndexOf('\n', n.OpenEnd, a - n.OpenEnd) < 0)
            {
                w.CopyFlow(a, b, depth + 1);
                if (n.CloseStart >= 0) w.Copy(n.CloseStart, n.End);
                return;
            }

            Children(n, depth + 1);
            if (n.CloseStart >= 0)
            {
                w.NewLine(depth);
                w.Copy(n.CloseStart, n.End);
            }
        }

        private void Embedded(MarkupNode n, int depth)
        {
            var body = n.Children.Count > 0 && n.Children[0].Kind == MarkupKind.Raw ? n.Children[0] : null;
            if (body is null || XmlFormatter.IsBlank(s, body.Start, body.End))
            {
                w.Copy(n.Start, n.OpenEnd);
                w.Copy(n.CloseStart, n.End);
                return;
            }

            var type = MarkupLexer.Attribute(s, n.Start, n.OpenEnd, "type")?.Trim();
            var isScript = n.Name == "script";
            var known = isScript
                ? string.IsNullOrEmpty(type) || JsTypes.Contains(type.ToLowerInvariant())
                : string.IsNullOrEmpty(type) || type.Equals("text/css", StringComparison.OrdinalIgnoreCase);

            FormatResult formatted = default;
            var verbatim = new HashSet<int>();
            if (known)
            {
                var source = s.Substring(body.Start, body.End - body.Start);
                if (isScript)
                {
                    formatted = new CFamilyFormatter(CLanguage.JavaScript).FormatUnnormalized(source, options.IndentUnit, out verbatim);
                    if (formatted.IsOk)
                        AddMultiLineComments(source, verbatim);
                }
                else
                    formatted = new CssFormatter().FormatUnnormalized(source, options with { NewLine = "\n" }, out verbatim);
            }

            if (!known || !formatted.IsOk)
            {
                w.Copy(n.Start, n.End);
                return;
            }

            var lines = formatted.Text!.Split('\n');
            var from = 0;
            var to = lines.Length;
            while (from < to && lines[from].Trim().Length == 0 && !verbatim.Contains(from)) from++;
            while (to > from && lines[to - 1].Trim().Length == 0 && !verbatim.Contains(to - 1)) to--;

            w.Copy(n.Start, n.OpenEnd);
            for (var k = from; k < to; k++)
            {
                // A line that begins inside a multi-line string or comment keeps its content, so no indent is added.
                var asIs = verbatim.Contains(k - 1);
                w.BodyLine(lines[k], depth + 1, asIs, verbatim.Contains(k));
            }
            w.NewLine(depth);
            w.Copy(n.CloseStart, n.End);
        }

        /// <summary>The JS re-indenter only protects string lines; block-comment lines must not change either (line k of its output is line k of the source).</summary>
        private static void AddMultiLineComments(string source, HashSet<int> verbatim)
        {
            var tokens = CLexer.Tokenize(source, CLanguage.JavaScript, out _);
            foreach (var t in tokens)
            {
                if (t.Kind != CTokenKind.BlockComment) continue;
                var line = 0;
                for (var k = 0; k < t.Start; k++)
                    if (source[k] == '\n') line++;
                for (var k = t.Start; k < t.End - 1; k++)
                    if (source[k] == '\n') verbatim.Add(line++);
            }
        }
    }
}
