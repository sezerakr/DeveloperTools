using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace DeveloperTools.Tools;

/// <summary>One CSV record. <paramref name="Length"/> excludes the line break that ends it.</summary>
public sealed record CsvRecord(int Start, int Length, IReadOnlyList<string> Fields, IReadOnlyList<bool> Quoted);

public sealed class CsvTable
{
    public CsvTable(char delimiter, IReadOnlyList<CsvRecord> records, bool truncated)
    {
        Delimiter = delimiter;
        Records = records;
        Truncated = truncated;
        ColumnCount = records.Count == 0 ? 0 : records.Max(r => r.Fields.Count);
    }

    public char Delimiter { get; }
    public IReadOnlyList<CsvRecord> Records { get; }
    public int ColumnCount { get; }
    public bool Truncated { get; }
}

public static class CsvReader
{
    public const int MaxRows = 10_000;

    public static char DetectDelimiter(string text, string path)
    {
        if (string.Equals(Path.GetExtension(path), ".tsv", StringComparison.OrdinalIgnoreCase)) return '\t';
        var best = ',';
        var bestScore = 0;
        foreach (var candidate in new[] { ',', ';', '\t' })
        {
            var counts = Parse(text, candidate, 20).Records.Select(r => r.Fields.Count).Where(c => c > 1).ToList();
            if (counts.Count == 0) continue;
            var score = counts.GroupBy(c => c).Max(g => g.Count());
            if (score > bestScore) { best = candidate; bestScore = score; }
        }
        return best;
    }

    public static CsvTable Parse(string text, char delimiter) => Parse(text, delimiter, MaxRows);

    static CsvTable Parse(string text, char delimiter, int maxRecords)
    {
        var records = new List<CsvRecord>();
        var pos = 0;
        var truncated = false;
        while (pos < text.Length)
        {
            if (records.Count >= maxRecords) { truncated = maxRecords == MaxRows; break; }
            var spans = new List<(int Start, int End)>();
            var end = ScanRecord(text, pos, delimiter, spans);
            var fields = new List<string>(spans.Count);
            var quoted = new List<bool>(spans.Count);
            foreach (var (s, e) in spans)
            {
                fields.Add(Decode(text, s, e, out var q));
                quoted.Add(q);
            }
            records.Add(new CsvRecord(pos, end - pos, fields, quoted));
            pos = end + BreakLength(text, end);
        }
        return new CsvTable(delimiter, records, truncated);
    }

    internal static int BreakLength(string text, int index)
    {
        if (index >= text.Length) return 0;
        if (text[index] == '\r') return index + 1 < text.Length && text[index + 1] == '\n' ? 2 : 1;
        return text[index] == '\n' ? 1 : 0;
    }

    /// <summary>Scans one record from <paramref name="pos"/>, filling field spans; returns the offset of its line break (or text end).</summary>
    internal static int ScanRecord(string text, int pos, char delimiter, List<(int Start, int End)> spans)
    {
        var i = pos;
        while (true)
        {
            var fieldStart = i;
            if (i < text.Length && text[i] == '"')
            {
                i++;
                while (i < text.Length)
                {
                    if (text[i] == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"') { i += 2; continue; }
                        i++;
                        break;
                    }
                    i++;
                }
            }
            while (i < text.Length && text[i] != delimiter && text[i] != '\r' && text[i] != '\n') i++;
            spans.Add((fieldStart, i));
            if (i < text.Length && text[i] == delimiter) { i++; continue; }
            return i;
        }
    }

    static string Decode(string text, int start, int end, out bool quoted)
    {
        quoted = end > start && text[start] == '"';
        if (!quoted) return text.Substring(start, end - start);
        var sb = new StringBuilder();
        var i = start + 1;
        while (i < end)
        {
            if (text[i] == '"')
            {
                if (i + 1 < end && text[i + 1] == '"') { sb.Append('"'); i += 2; continue; }
                i++;
                break;
            }
            sb.Append(text[i++]);
        }
        sb.Append(text, i, end - i); // stray text after the closing quote is kept as-is
        return sb.ToString();
    }
}

/// <summary>Builds one <see cref="TextEdit"/> per table action; nothing outside the edited spot changes.</summary>
public static class CsvEdits
{
    static List<(int Start, int End)> Spans(string text, CsvTable t, CsvRecord r)
    {
        var spans = new List<(int, int)>();
        CsvReader.ScanRecord(text, r.Start, t.Delimiter, spans);
        return spans;
    }

    static string Encode(string value, char delimiter)
    {
        if (value.IndexOfAny(new[] { delimiter, '"', '\r', '\n' }) < 0) return value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    public static TextEdit SetCell(string text, CsvTable t, int row, int column, string value)
    {
        var r = t.Records[row];
        var spans = Spans(text, t, r);
        var encoded = Encode(value, t.Delimiter);
        if (column < spans.Count) return new TextEdit(spans[column].Start, spans[column].End - spans[column].Start, encoded);
        var padding = new string(t.Delimiter, column - spans.Count + 1);
        return new TextEdit(r.Start + r.Length, 0, padding + encoded);
    }

    public static TextEdit AddRow(string text, CsvTable t, int afterRow, string lineEnding)
    {
        var blank = new string(t.Delimiter, Math.Max(0, t.ColumnCount - 1));
        if (t.Records.Count == 0) return new TextEdit(0, 0, lineEnding);
        if (afterRow < 0) return new TextEdit(0, 0, blank + lineEnding);
        var r = t.Records[afterRow];
        var end = r.Start + r.Length;
        var br = CsvReader.BreakLength(text, end);
        // A blank single-column row is an empty line, so after an unterminated last record it needs its own break to exist.
        return br == 0 ? new TextEdit(end, 0, blank.Length == 0 ? lineEnding + lineEnding : lineEnding + blank) : new TextEdit(end + br, 0, blank + lineEnding);
    }

    public static TextEdit DeleteRow(string text, CsvTable t, int row)
    {
        var r = t.Records[row];
        var end = r.Start + r.Length;
        var br = CsvReader.BreakLength(text, end);
        if (br > 0) return new TextEdit(r.Start, r.Length + br, "");
        if (row > 0)
        {
            var prev = t.Records[row - 1];
            var prevEnd = prev.Start + prev.Length;
            return new TextEdit(prevEnd, end - prevEnd, "");
        }
        return new TextEdit(r.Start, r.Length, "");
    }

    public static TextEdit AddColumn(string text, CsvTable t, int afterColumn) =>
        Rewrite(text, t, spans => afterColumn < spans.Count, (spans, r) =>
        {
            var at = afterColumn < 0 ? r.Start : spans[afterColumn].End;
            return (at, 0, t.Delimiter.ToString());
        });

    public static TextEdit DeleteColumn(string text, CsvTable t, int column) =>
        Rewrite(text, t, spans => column < spans.Count, (spans, r) =>
        {
            var f = spans[column];
            if (column < spans.Count - 1) return (f.Start, spans[column + 1].Start - f.Start, "");
            if (spans.Count > 1) return (spans[column - 1].End, f.End - spans[column - 1].End, "");
            return (f.Start, f.End - f.Start, "");
        });

    // One edit from the first affected record's start to the last affected record's end; unaffected text is copied back.
    static TextEdit Rewrite(string text, CsvTable t, Func<List<(int Start, int End)>, bool> affects,
        Func<List<(int Start, int End)>, CsvRecord, (int Offset, int Length, string Text)> change)
    {
        var changes = new List<(int Offset, int Length, string Text)>();
        var from = -1;
        var to = -1;
        foreach (var r in t.Records)
        {
            var spans = Spans(text, t, r);
            if (!affects(spans)) continue;
            if (from < 0) from = r.Start;
            to = r.Start + r.Length;
            changes.Add(change(spans, r));
        }
        if (from < 0) return new TextEdit(0, 0, "");
        var sb = new StringBuilder();
        var cursor = from;
        foreach (var (offset, length, replacement) in changes)
        {
            sb.Append(text, cursor, offset - cursor).Append(replacement);
            cursor = offset + length;
        }
        sb.Append(text, cursor, to - cursor);
        return new TextEdit(from, to - from, sb.ToString());
    }
}
