using System;
using System.Collections.Generic;
using System.Text;

namespace DeveloperTools.Tools.Formatting;

public sealed record FormatOptions(string IndentUnit, string NewLine);

public readonly record struct FormatResult(string? Text, string? Error, int Line, int Column)
{
    public bool IsOk => Text is not null;
    public static FormatResult Ok(string text) => new(text, null, 0, 0);
    /// <summary>Failure at a 1-based line and column.</summary>
    public static FormatResult Fail(string error, int line, int column) => new(null, error, line, column);
}

public interface IFormatter
{
    FormatResult Format(string text, FormatOptions options);
}

/// <summary>Shared helpers for the built-in formatters and for applying their output.</summary>
public static class FormatCore
{
    /// <summary>
    /// Tabs if more indented lines start with a tab than with spaces (ties go to spaces); otherwise the most common
    /// positive indent step between consecutive lines, when it is 2 or 4; else the fallback. Block-comment continuation
    /// lines (first character <c>*</c>) are ignored because they sit one space off the indent grid.
    /// </summary>
    public static string DetectIndent(string text, string fallback)
    {
        int tabs = 0, spaces = 0;
        var steps = new Dictionary<int, int>();
        var previous = 0;
        foreach (var line in text.Split('\n'))
        {
            if (line.Trim().Length == 0)
                continue;
            if (line[0] == '\t')
            {
                tabs++;
                continue;
            }

            var width = 0;
            while (width < line.Length && line[width] == ' ') width++;
            if (width < line.Length && line[width] == '*')
                continue;
            if (width > 0)
                spaces++;
            if (width > previous)
                steps[width - previous] = steps.GetValueOrDefault(width - previous) + 1;
            previous = width;
        }

        if (tabs > spaces)
            return "\t";
        var best = 0;
        var bestCount = 0;
        foreach (var (step, count) in steps)
            if (count > bestCount || (count == bestCount && step < best))
                (best, bestCount) = (step, count);
        return spaces > 0 && best is 2 or 4 ? new string(' ', best) : fallback;
    }

    /// <summary>Trims trailing whitespace, collapses blank-line runs, and applies the newline style and the original's final-newline state.</summary>
    /// <param name="verbatimLines">0-based indices of lines of <paramref name="formatted"/> whose line end falls inside a string literal.
    /// They are never trimmed, and a run of blank lines containing any of them is left as is. The newline style still applies to them.</param>
    public static string Normalize(string formatted, string original, string newLine, IReadOnlySet<int>? verbatimLines = null)
    {
        var lines = formatted.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        bool Verbatim(int k) => verbatimLines is not null && verbatimLines.Contains(k);

        var count = lines.Length;
        // A final newline leaves an empty last element, which is not a line.
        if (count > 0 && lines[^1].Length == 0 && !Verbatim(count - 1))
            count--;

        var output = new List<string>(count);
        var i = 0;
        while (i < count)
        {
            if (lines[i].Trim().Length != 0)
            {
                output.Add(Verbatim(i) ? lines[i] : lines[i].TrimEnd());
                i++;
                continue;
            }

            var end = i;
            var keep = false;
            while (end < count && lines[end].Trim().Length == 0)
                keep |= Verbatim(end++);
            if (keep)
            {
                for (var k = i; k < end; k++)
                    output.Add(Verbatim(k) ? lines[k] : "");
            }
            else if (output.Count > 0 && end < count)
                output.Add("");
            i = end;
        }

        var text = string.Join(newLine, output);
        if (output.Count > 0 && original.Length > 0 && original[^1] is '\n' or '\r')
            text += newLine;
        return text;
    }

    /// <summary>True when the two texts are equal once all whitespace is removed (the formatter's safety check), and whitespace between two word or quote characters was not removed entirely. It cannot detect whitespace changes inside string literals.</summary>
    public static bool OnlyWhitespaceChanged(string before, string after)
    {
        int i = 0, j = 0;
        while (true)
        {
            var startBefore = i;
            var startAfter = j;
            while (i < before.Length && char.IsWhiteSpace(before[i])) i++;
            while (j < after.Length && char.IsWhiteSpace(after[j])) j++;
            // Whitespace between two word or quote characters must not disappear: that would glue two tokens together.
            if (i > startBefore && j == startAfter && startBefore > 0 && i < before.Length
                && IsGlueable(before[startBefore - 1]) && IsGlueable(before[i]))
                return false;
            if (i == before.Length || j == after.Length)
                return i == before.Length && j == after.Length;
            if (before[i++] != after[j++])
                return false;
        }
    }

    private static bool IsGlueable(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '$' or '"' or '\'' or '`';

    /// <summary>One edit per changed hunk of lines, offsets into <paramref name="oldText"/>; null when the diff gives up (its internal time budget ran out).</summary>
    public static IReadOnlyList<TextEdit>? LineEdits(string oldText, string newText)
    {
        // DiffEngine.SplitLines drops terminators, so split here keeping them for exact offsets.
        var a = Split(oldText);
        var b = Split(newText);
        var ids = new Dictionary<string, int>();
        int[] Ids(List<(int Start, int Length)> lines, string text)
        {
            var r = new int[lines.Count];
            for (var k = 0; k < r.Length; k++)
            {
                var s = text.Substring(lines[k].Start, lines[k].Length);
                if (!ids.TryGetValue(s, out r[k]))
                    ids[s] = r[k] = ids.Count;
            }
            return r;
        }

        var (delA, insB, timedOut) = DiffEngine.LineDiff(Ids(a, oldText), Ids(b, newText));
        if (timedOut)
            return null;

        var edits = new List<TextEdit>();
        int i = 0, j = 0;
        while (i < a.Count || j < b.Count)
        {
            if (i < a.Count && j < b.Count && !delA[i] && !insB[j])
            {
                i++;
                j++;
                continue;
            }

            var offset = i < a.Count ? a[i].Start : oldText.Length;
            var length = 0;
            while (i < a.Count && delA[i]) length += a[i++].Length;
            var sb = new StringBuilder();
            while (j < b.Count && insB[j])
            {
                sb.Append(newText, b[j].Start, b[j].Length);
                j++;
            }
            if (length == 0 && sb.Length == 0)
            {
                // Defensive: should not happen; avoid an endless loop.
                if (i < a.Count) i++; else j++;
                continue;
            }
            edits.Add(new TextEdit(offset, length, sb.ToString()));
        }
        return edits;
    }

    private static List<(int Start, int Length)> Split(string text)
    {
        var lines = new List<(int, int)>();
        var start = 0;
        for (var k = 0; k < text.Length; k++)
        {
            if (text[k] == '\n' || (text[k] == '\r' && (k + 1 >= text.Length || text[k + 1] != '\n')))
            {
                lines.Add((start, k + 1 - start));
                start = k + 1;
            }
        }
        if (start < text.Length)
            lines.Add((start, text.Length - start));
        return lines;
    }

    /// <summary>1-based line and column of a character offset (for error messages).</summary>
    public static (int Line, int Column) LineColumn(string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        var line = 1;
        var lineStart = 0;
        for (var k = 0; k < offset; k++)
            if (text[k] == '\n')
            {
                line++;
                lineStart = k + 1;
            }
        return (line, offset - lineStart + 1);
    }
}
