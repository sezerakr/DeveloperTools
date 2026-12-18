using System;
using DeveloperTools.Tools;

namespace DeveloperTools.Views.Files;

/// <summary>
/// The geometry of the CSV table, kept apart from drawing so it can be tested: which rows are on screen, how wide
/// the columns are and which cell a point falls in. Nothing here looks at more rows than it must, so a table of
/// 10,000 rows costs what its visible part costs.
/// </summary>
public static class CsvGridLayout
{
    public const double RowHeight = 26;
    public const double HeaderHeight = 28;
    public const double MinColumnWidth = 48;
    public const double MaxColumnWidth = 320;
    public const double CellPadding = 8;

    /// <summary>Column widths are fitted to this many rows (and the header); a longer value further down is clipped.</summary>
    public const int SampleRows = 500;

    /// <summary>The body rows (records after the header) that intersect the viewport: <c>[First, Last)</c>, 0-based among body rows.</summary>
    public static (int First, int Last) VisibleRows(double offsetY, double viewportHeight, int bodyRows)
    {
        if (bodyRows <= 0 || viewportHeight <= 0)
            return (0, 0);
        var first = (int)Math.Clamp(Math.Floor(Math.Max(offsetY, 0) / RowHeight), 0, bodyRows);
        var last = (int)Math.Clamp(Math.Ceiling((Math.Max(offsetY, 0) + viewportHeight) / RowHeight), first, bodyRows);
        return (first, last);
    }

    /// <summary>One width per column: the longest of the header and the sampled rows, within the limits.</summary>
    public static double[] FitWidths(CsvTable table, double charWidth)
    {
        var widths = new double[table.ColumnCount];
        var rows = Math.Min(table.Records.Count, SampleRows + 1);
        var longest = new int[widths.Length];
        for (var r = 0; r < rows; r++)
        {
            var fields = table.Records[r].Fields;
            for (var c = 0; c < fields.Count; c++)
                longest[c] = Math.Max(longest[c], Math.Min(fields[c].Length, 200));
        }
        for (var c = 0; c < widths.Length; c++)
            widths[c] = Math.Clamp(longest[c] * charWidth + 2 * CellPadding, MinColumnWidth, MaxColumnWidth);
        return widths;
    }

    public static double ColumnLeft(double[] widths, int column)
    {
        var x = 0.0;
        for (var c = 0; c < column && c < widths.Length; c++)
            x += widths[c];
        return x;
    }

    public static double TotalWidth(double[] widths) => ColumnLeft(widths, widths.Length);

    /// <summary>The column at <paramref name="x"/> (relative to the first column's left edge), or -1.</summary>
    public static int ColumnAt(double[] widths, double x)
    {
        if (x < 0) return -1;
        var left = 0.0;
        for (var c = 0; c < widths.Length; c++)
        {
            left += widths[c];
            if (x < left) return c;
        }
        return -1;
    }

    /// <summary>The record (0 = the pinned header) at <paramref name="y"/> from the control's top, or -1 below the last row.</summary>
    public static int RecordAt(double y, double offsetY, int rowCount)
    {
        if (y < 0 || rowCount <= 0) return -1;
        if (y < HeaderHeight) return 0;
        var record = 1 + (int)Math.Floor((y - HeaderHeight + offsetY) / RowHeight);
        return record < rowCount ? record : -1;
    }

    /// <summary>The width of the row-number gutter for the given number of rows.</summary>
    public static double GutterWidth(int rowCount, double charWidth) =>
        Math.Max(36, rowCount.ToString().Length * charWidth + 2 * CellPadding);

    /// <summary>
    /// What the context menu acts on. A right-click targets exactly what is under the pointer: a cell (both set), a
    /// row number (row only), or nothing (empty space: both -1). Opened from the keyboard it uses the selection.
    /// </summary>
    public static (int Row, int Column) MenuTarget((int Row, int Column)? hit, bool fromPointer, int selectedRow, int selectedColumn) =>
        !fromPointer ? (selectedRow, selectedColumn) : hit is { } h ? (h.Row, h.Column) : (-1, -1);
}
