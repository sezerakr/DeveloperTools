using System;
using CommunityToolkit.Mvvm.ComponentModel;
using DeveloperTools.Localization;
using DeveloperTools.Tools;

namespace DeveloperTools.ViewModels;

/// <summary>
/// The editable table of the Files page's CSV / TSV preview. It never edits from a stale table: every edit re-parses
/// the current text, checks that the table still has the shape the user was looking at and does nothing otherwise
/// (it refreshes instead). Each action is one <c>apply</c> call (one undo step) that touches only its own spot.
/// Row 0 is the header record; rows and columns are 0-based record and field indexes.
/// </summary>
public sealed partial class CsvTableEditorViewModel(Func<string> getText, Func<string> getPath, Action<TextEdit> apply) : ObservableObject
{
    private string? _lastText;
    private string? _lastPath;

    [ObservableProperty] private CsvTable? _table;

    /// <summary>The row of the selected cell, or -1.</summary>
    [ObservableProperty] private int _selectedRow = -1;

    /// <summary>The column of the selected cell, or -1.</summary>
    [ObservableProperty] private int _selectedColumn = -1;

    /// <summary>A line shown above the table (a cut-off file, an empty one); null when there is nothing to say.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasNote))] private string? _note;

    public bool HasNote => Note is not null;

    public int RowCount => Table?.Records.Count ?? 0;

    public int ColumnCount => Table?.ColumnCount ?? 0;

    /// <summary>Adding or deleting a column rewrites every record, which a table cut off at 10,000 rows cannot do.</summary>
    public bool CanEditColumns => Table is { Truncated: false };

    /// <summary>The cell's text, "" outside the table and for a record with fewer fields.</summary>
    public string CellText(int row, int column) =>
        Table is { } table && row >= 0 && row < table.Records.Count && column >= 0 && column < table.Records[row].Fields.Count
            ? table.Records[row].Fields[column]
            : "";

    /// <summary>A cell can be edited in place unless it is outside the table or holds a line break (a single-line box would mangle it).</summary>
    public bool CanEditCell(int row, int column) =>
        Table is { } table && row >= 0 && row < table.Records.Count && column >= 0 && column < table.ColumnCount
        && CellText(row, column).AsSpan().IndexOfAny('\r', '\n') < 0;

    /// <summary>Forgets the table and the selection (another file was opened).</summary>
    public void Reset()
    {
        _lastText = null;
        _lastPath = null;
        Table = null;
        Note = null;
        SelectedRow = -1;
        SelectedColumn = -1;
        OnPropertyChanged(nameof(RowCount));
        OnPropertyChanged(nameof(ColumnCount));
        OnPropertyChanged(nameof(CanEditColumns));
    }

    /// <summary>Parses the text again (when it or the file name changed); the selection is kept and clamped to the new table.</summary>
    public void Refresh()
    {
        var text = getText();
        var path = getPath();
        if (_lastText is not null && string.Equals(text, _lastText, StringComparison.Ordinal) && _lastPath == path)
            return;
        _lastText = text;
        _lastPath = path;

        Table = Parse(text, path);
        Note = Table.Truncated
            ? Loc.F("Showing the first {0:N0} rows. Adding and deleting columns is off for a table cut off here.", CsvReader.MaxRows)
            : Table.Records.Count == 0 ? Loc.T("This file has no rows.") : null;
        OnPropertyChanged(nameof(RowCount));
        OnPropertyChanged(nameof(ColumnCount));
        OnPropertyChanged(nameof(CanEditColumns));
        ClampSelection();
    }

    private void ClampSelection()
    {
        if (RowCount == 0 || ColumnCount == 0)
        {
            SelectedRow = -1;
            SelectedColumn = -1;
            return;
        }
        if (SelectedRow >= RowCount) SelectedRow = RowCount - 1;
        if (SelectedColumn >= ColumnCount) SelectedColumn = ColumnCount - 1;
    }

    private static CsvTable Parse(string text, string path) =>
        CsvReader.Parse(text, CsvReader.DetectDelimiter(text, path));

    /// <summary>The file's own line break for rows that are added: CRLF, LF, or a lone CR in an old Mac file.</summary>
    private static string LineEnding(string text) =>
        text.Contains('\n') || !text.Contains('\r') ? TextFileCodec.DominantLineEnding(text) : "\r";

    // ------------------------------------------------------------------ edits

    /// <summary>Sets a cell; true when it was applied or already had that value (nothing is applied then).</summary>
    public bool SetCell(int row, int column, string value)
    {
        if (!Fresh(out var text, out var current, row, -1) || row < 0 || row >= current.Records.Count || column < 0 || column >= current.ColumnCount)
            return false;
        var fields = current.Records[row].Fields;
        if (string.Equals(column < fields.Count ? fields[column] : "", value, StringComparison.Ordinal))
            return true; // unchanged: re-quoting would rewrite the cell
        return Commit(text, CsvEdits.SetCell(text, current, row, column, value));
    }

    /// <summary>Inserts an empty row after <paramref name="after"/> (-1: at the top) and selects its first cell.</summary>
    public bool AddRow(int after)
    {
        if (!Fresh(out var text, out var current, after, -1) || after < -1 || after >= current.Records.Count)
            return false;
        if (!Commit(text, CsvEdits.AddRow(text, current, after, LineEnding(text))))
            return false;
        SelectedRow = Math.Min(after + 1, Math.Max(RowCount - 1, 0));
        if (SelectedColumn < 0 && ColumnCount > 0) SelectedColumn = 0;
        return true;
    }

    public bool DeleteRow(int row)
    {
        if (!Fresh(out var text, out var current, row, -1) || row < 0 || row >= current.Records.Count)
            return false;
        return Commit(text, CsvEdits.DeleteRow(text, current, row)); // the refresh clamps the selection
    }

    /// <summary>Inserts an empty column after <paramref name="after"/> (-1: first) in every record and selects it.</summary>
    public bool AddColumn(int after)
    {
        if (!Fresh(out var text, out var current, -1, after) || current.Truncated || after < -1 || after >= current.ColumnCount)
            return false;
        if (!Commit(text, CsvEdits.AddColumn(text, current, after)))
            return false;
        SelectedColumn = Math.Min(after + 1, Math.Max(ColumnCount - 1, 0));
        if (SelectedRow < 0 && RowCount > 0) SelectedRow = 0;
        return true;
    }

    public bool DeleteColumn(int column)
    {
        if (!Fresh(out var text, out var current, -1, column) || current.Truncated || column < 0 || column >= current.ColumnCount)
            return false;
        return Commit(text, CsvEdits.DeleteColumn(text, current, column));
    }

    /// <summary>
    /// Parses the text as it is now. False (after refreshing the table) when it no longer has the shape on screen:
    /// the rows, columns or delimiter changed since the last refresh, so row and column numbers cannot be trusted.
    /// </summary>
    private bool Fresh(out string text, out CsvTable current, int row, int column)
    {
        text = getText();
        current = Parse(text, getPath());
        if (Table is { } shown
            && current.Records.Count == shown.Records.Count
            && current.ColumnCount == shown.ColumnCount
            && current.Delimiter == shown.Delimiter
            && current.Truncated == shown.Truncated
            && SameRow(shown, current, row)
            && SameColumn(shown, current, column))
            return true;
        Refresh();
        return false;
    }

    /// <summary>The target row has the cells the user was shown (a same-shape change, e.g. an undo, must not be edited blindly).</summary>
    private static bool SameRow(CsvTable shown, CsvTable current, int row)
    {
        if (row < 0 || row >= shown.Records.Count || row >= current.Records.Count)
            return true; // out of range: the caller refuses it
        var a = shown.Records[row].Fields;
        var b = current.Records[row].Fields;
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
            if (!string.Equals(a[i], b[i], StringComparison.Ordinal)) return false;
        return true;
    }

    /// <summary>The target column holds the values the user was shown, in every record.</summary>
    private static bool SameColumn(CsvTable shown, CsvTable current, int column)
    {
        if (column < 0 || column >= shown.ColumnCount)
            return true;
        for (var r = 0; r < shown.Records.Count && r < current.Records.Count; r++)
        {
            var a = shown.Records[r].Fields;
            var b = current.Records[r].Fields;
            if (!string.Equals(column < a.Count ? a[column] : "", column < b.Count ? b[column] : "", StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private bool Commit(string text, TextEdit edit)
    {
        if (text.AsSpan(edit.Offset, edit.Length).SequenceEqual(edit.Text))
            return true; // nothing to change
        apply(edit);
        if (string.Equals(getText(), text, StringComparison.Ordinal))
            return false; // refused (read-only file)
        Refresh();
        return true;
    }
}
