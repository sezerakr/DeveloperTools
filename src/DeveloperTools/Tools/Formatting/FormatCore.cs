using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    /// <summary>Tabs if most indented lines start with a tab; otherwise 2 or 4 spaces from the GCD of leading spaces; else the fallback.</summary>
    public static string DetectIndent(string text, string fallback)
    {
        int tabs = 0, spaces = 0, gcd = 0;
        foreach (var line in text.Split('\n'))
        {
            if (line.Trim().Length == 0)
                continue;
            if (line[0] == '\t')
                tabs++;
            else if (line[0] == ' ')
            {
                var n = 0;
                while (n < line.Length && line[n] == ' ') n++;
                spaces++;
                gcd = Gcd(gcd, n);
            }
        }

        if (tabs > spaces)
            return "\t";
        return spaces > 0 && gcd is 2 or 4 ? new string(' ', gcd) : fallback;
    }

    private static int Gcd(int a, int b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return a;
    }

    /// <summary>Trims trailing whitespace, collapses blank-line runs, and applies the newline style and the original's final-newline state.</summary>
    public static string Normalize(string formatted, string original, string newLine)
    {
        var lines = formatted.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var sb = new StringBuilder(formatted.Length);
        var pendingBlank = false;
        var any = false;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (line.Length == 0)
            {
                pendingBlank = any;
                continue;
            }
            if (any)
            {
                sb.Append(newLine);
                if (pendingBlank) sb.Append(newLine);
            }
            sb.Append(line);
            pendingBlank = false;
            any = true;
        }

        if (any && original.Length > 0 && original[^1] is '\n' or '\r')
            sb.Append(newLine);
        return sb.ToString();
    }

    /// <summary>True when the two texts are equal once all whitespace is removed (the formatter's safety check).</summary>
    public static bool OnlyWhitespaceChanged(string before, string after)
    {
        int i = 0, j = 0;
        while (true)
        {
            while (i < before.Length && char.IsWhiteSpace(before[i])) i++;
            while (j < after.Length && char.IsWhiteSpace(after[j])) j++;
            if (i == before.Length || j == after.Length)
                return i == before.Length && j == after.Length;
            if (before[i++] != after[j++])
                return false;
        }
    }

    /// <summary>One edit per changed hunk of lines, offsets into <paramref name="oldText"/>; null if the diff timed out.</summary>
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

        var (delA, insB, timedOut) = DiffEngine.LineDiff(Ids(a, oldText), Ids(b, newText), Stopwatch.StartNew());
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
