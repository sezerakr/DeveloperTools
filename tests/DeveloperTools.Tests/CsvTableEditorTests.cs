using System.Text;
using DeveloperTools.Services;
using DeveloperTools.Tools;
using DeveloperTools.ViewModels;
using DeveloperTools.Views.Files;
using Xunit;

namespace DeveloperTools.Tests;

[Collection("AppServices")]
public class CsvTableEditorTests
{
    /// <summary>A text buffer that applies the edits it is handed, like the editor does.</summary>
    sealed class Buffer(string text, string path = "data.csv")
    {
        public string Text { get; set; } = text;
        public string Path { get; set; } = path;
        public int Applied { get; private set; }
        public bool ReadOnly { get; set; }

        public CsvTableEditorViewModel NewEditor() => new(() => Text, () => Path, edit =>
        {
            if (ReadOnly) return;
            Applied++;
            Text = Text.Remove(edit.Offset, edit.Length).Insert(edit.Offset, edit.Text);
        });
    }

    static string Cell(CsvTableEditorViewModel vm, int row, int col) => vm.CellText(row, col);

    // ------------------------------------------------------------------ cell edits

    [Fact]
    public void SetCell_applies_one_edit_and_refreshes()
    {
        var buffer = new Buffer("name;city\r\nAda;Rome\r\nBob;\"Oslo; N\"\r\n");
        var vm = buffer.NewEditor();
        vm.Refresh();
        Assert.Equal(';', vm.Table!.Delimiter);

        Assert.True(vm.SetCell(1, 1, "Paris"));

        Assert.Equal(1, buffer.Applied);
        Assert.Equal("name;city\r\nAda;Paris\r\nBob;\"Oslo; N\"\r\n", buffer.Text);
        Assert.Equal("Paris", Cell(vm, 1, 1));
        Assert.Equal("Oslo; N", Cell(vm, 2, 1)); // untouched cell keeps its quoting

        Assert.True(vm.SetCell(2, 0, "Bo;b")); // needs quoting
        Assert.Equal(2, buffer.Applied);
        Assert.Equal("name;city\r\nAda;Paris\r\n\"Bo;b\";\"Oslo; N\"\r\n", buffer.Text);
    }

    [Fact]
    public void Committing_the_current_value_applies_nothing()
    {
        var buffer = new Buffer("a,b\n\"x\",2\n");
        var vm = buffer.NewEditor();
        vm.Refresh();

        Assert.True(vm.SetCell(1, 0, "x")); // quoted needlessly: stays as it was
        Assert.True(vm.SetCell(1, 1, "2"));
        Assert.Equal(0, buffer.Applied);
        Assert.Equal("a,b\n\"x\",2\n", buffer.Text);
    }

    [Fact]
    public void Stale_cell_edit_is_ignored()
    {
        var buffer = new Buffer("a,b\n1,2\n3,4\n5,6\n");
        var vm = buffer.NewEditor();
        vm.Refresh();

        buffer.Text = "a,b\n1,2\n"; // changed in the text editor, no Refresh yet
        Assert.False(vm.SetCell(3, 0, "x"));
        Assert.False(vm.AddRow(3));
        Assert.False(vm.DeleteRow(3));
        Assert.Equal(0, buffer.Applied);
        Assert.Equal("a,b\n1,2\n", buffer.Text);
        Assert.Equal(2, vm.Table!.Records.Count); // it refreshed to what the text says
    }

    [Fact]
    public void Same_shape_change_then_SetCell_applies_nothing()
    {
        var buffer = new Buffer("a,b\n1,2\n3,4\n");
        var vm = buffer.NewEditor();
        vm.Refresh();

        buffer.Text = "a,b\n7,8\n3,4\n"; // e.g. an undo or an edit in the text pane: same rows and columns
        Assert.False(vm.SetCell(1, 0, "x"));
        Assert.Equal(0, buffer.Applied);
        Assert.Equal("a,b\n7,8\n3,4\n", buffer.Text);
        Assert.Equal("7", Cell(vm, 1, 0)); // refreshed

        Assert.True(vm.SetCell(1, 0, "x")); // now it was what the user saw
        Assert.Equal(1, buffer.Applied);
    }

    [Theory]
    [InlineData("DeleteRow")]
    [InlineData("AddRow")]
    [InlineData("DeleteColumn")]
    [InlineData("AddColumn")]
    public void Same_shape_change_then_row_and_column_operations_apply_nothing(string operation)
    {
        var buffer = new Buffer("a,b\n1,2\n3,4\n");
        var vm = buffer.NewEditor();
        vm.Refresh();
        buffer.Text = "a,b\n1,2\n3,5\n"; // same rows and columns, other content

        var applied = operation switch
        {
            "DeleteRow" => vm.DeleteRow(2),
            "AddRow" => vm.AddRow(2),
            "DeleteColumn" => vm.DeleteColumn(1),
            _ => vm.AddColumn(1)
        };

        Assert.False(applied);
        Assert.Equal(0, buffer.Applied);
        Assert.Equal("a,b\n1,2\n3,5\n", buffer.Text);
        Assert.Equal("5", Cell(vm, 2, 1)); // refreshed
    }

    [Fact]
    public void Menu_targets_what_is_under_the_pointer()
    {
        Assert.Equal((-1, -1), CsvGridLayout.MenuTarget(null, fromPointer: true, selectedRow: 3, selectedColumn: 2)); // empty space
        Assert.Equal((4, 1), CsvGridLayout.MenuTarget((4, 1), true, 3, 2));
        Assert.Equal((4, -1), CsvGridLayout.MenuTarget((4, -1), true, 3, 2)); // row number: row only
        Assert.Equal((3, 2), CsvGridLayout.MenuTarget(null, fromPointer: false, 3, 2)); // keyboard: the selection
    }

    [Fact]
    public void Stale_edit_when_the_column_count_changed_is_ignored()
    {
        var buffer = new Buffer("a,b\n1,2\n");
        var vm = buffer.NewEditor();
        vm.Refresh();

        buffer.Text = "a,b,c\n1,2,3\n";
        Assert.False(vm.SetCell(1, 0, "x"));
        Assert.Equal(0, buffer.Applied);
        Assert.Equal(3, vm.Table!.ColumnCount);
    }

    [Fact]
    public void Cell_outside_the_table_is_refused()
    {
        var buffer = new Buffer("a,b\n1,2\n");
        var vm = buffer.NewEditor();
        vm.Refresh();

        Assert.False(vm.SetCell(2, 0, "x"));
        Assert.False(vm.SetCell(0, 2, "x"));
        Assert.False(vm.SetCell(-1, 0, "x"));
        Assert.False(vm.DeleteColumn(5));
        Assert.Equal(0, buffer.Applied);
    }

    [Fact]
    public void Read_only_document_refuses_edits()
    {
        var buffer = new Buffer("a,b\n1,2\n") { ReadOnly = true };
        var vm = buffer.NewEditor();
        vm.Refresh();

        Assert.False(vm.SetCell(1, 0, "x"));
        Assert.Equal("a,b\n1,2\n", buffer.Text);
    }

    [Fact]
    public void Short_row_is_padded_when_a_later_cell_is_set()
    {
        var buffer = new Buffer("a,b,c\n1\n");
        var vm = buffer.NewEditor();
        vm.Refresh();

        Assert.Equal("", Cell(vm, 1, 2));
        Assert.True(vm.SetCell(1, 2, "z"));
        Assert.Equal("a,b,c\n1,,z\n", buffer.Text);
    }

    [Fact]
    public void Multi_line_cells_are_not_editable_in_the_table()
    {
        var buffer = new Buffer("a,b\n\"l1\nl2\",2\n");
        var vm = buffer.NewEditor();
        vm.Refresh();

        Assert.False(vm.CanEditCell(1, 0));
        Assert.True(vm.CanEditCell(1, 1));
        Assert.False(vm.CanEditCell(5, 0));
    }

    // ------------------------------------------------------------------ rows and columns

    [Fact]
    public void Add_and_delete_row_each_apply_one_edit_with_the_files_line_ending()
    {
        var buffer = new Buffer("a,b\r\n1,2\r\n");
        var vm = buffer.NewEditor();
        vm.Refresh();

        Assert.True(vm.AddRow(1));
        Assert.Equal(1, buffer.Applied);
        Assert.Equal("a,b\r\n1,2\r\n,\r\n", buffer.Text);
        Assert.Equal(3, vm.Table!.Records.Count);
        Assert.Equal(2, vm.SelectedRow);

        Assert.True(vm.DeleteRow(1));
        Assert.Equal(2, buffer.Applied);
        Assert.Equal("a,b\r\n,\r\n", buffer.Text);
    }

    [Fact]
    public void Add_row_keeps_a_cr_only_file_cr_only()
    {
        var buffer = new Buffer("a,b\r1,2\r");
        var vm = buffer.NewEditor();
        vm.Refresh();

        Assert.True(vm.AddRow(1));
        Assert.Equal("a,b\r1,2\r,\r", buffer.Text);
    }

    [Fact]
    public void Add_and_delete_column_each_apply_one_edit()
    {
        var buffer = new Buffer("a,b\n1,2\n3\n");
        var vm = buffer.NewEditor();
        vm.Refresh();

        Assert.True(vm.AddColumn(0));
        Assert.Equal(1, buffer.Applied);
        Assert.Equal("a,,b\n1,,2\n3,\n", buffer.Text);
        Assert.Equal(1, vm.SelectedColumn);

        Assert.True(vm.DeleteColumn(1));
        Assert.Equal(2, buffer.Applied);
        Assert.Equal("a,b\n1,2\n3\n", buffer.Text);
    }

    [Fact]
    public void Selection_clamps_after_delete()
    {
        var buffer = new Buffer("a,b,c\n1,2,3\n4,5,6\n");
        var vm = buffer.NewEditor();
        vm.Refresh();
        vm.SelectedRow = 2;
        vm.SelectedColumn = 2;

        Assert.True(vm.DeleteRow(2));
        Assert.Equal(1, vm.SelectedRow);
        Assert.True(vm.DeleteColumn(2));
        Assert.Equal(1, vm.SelectedColumn);
        Assert.Equal(1, vm.SelectedRow);

        buffer.Text = "x\n"; // shrinks in the text editor
        vm.Refresh();
        Assert.Equal(0, vm.SelectedRow);
        Assert.Equal(0, vm.SelectedColumn);

        buffer.Text = "";
        vm.Refresh();
        Assert.Equal(-1, vm.SelectedRow);
        Assert.Equal(-1, vm.SelectedColumn);
    }

    [Fact]
    public void Truncated_table_reports_note()
    {
        var sb = new StringBuilder("h1,h2\n");
        for (var i = 0; i < CsvReader.MaxRows + 5; i++) sb.Append(i).Append(",x\n");
        var buffer = new Buffer(sb.ToString());
        var vm = buffer.NewEditor();
        vm.Refresh();

        Assert.True(vm.Table!.Truncated);
        Assert.Equal(CsvReader.MaxRows, vm.Table.Records.Count);
        Assert.NotNull(vm.Note);
        Assert.Contains(CsvReader.MaxRows.ToString("N0", DeveloperTools.Localization.Loc.Culture), vm.Note);
        Assert.False(vm.CanEditColumns);

        var small = new Buffer("a,b\n1,2\n").NewEditor();
        small.Refresh();
        Assert.Null(small.Note);
        Assert.True(small.CanEditColumns);
    }

    [Fact]
    public void Column_changes_are_refused_when_the_table_is_cut_off()
    {
        var sb = new StringBuilder("h1,h2\n");
        for (var i = 0; i < CsvReader.MaxRows + 5; i++) sb.Append(i).Append(",x\n");
        var buffer = new Buffer(sb.ToString());
        var vm = buffer.NewEditor();
        vm.Refresh();

        Assert.False(vm.AddColumn(0)); // would leave the rows past the cut-off with fewer columns
        Assert.False(vm.DeleteColumn(0));
        Assert.Equal(0, buffer.Applied);
        Assert.True(vm.SetCell(5, 0, "edited")); // cell and row edits stay fine
        Assert.Equal(1, buffer.Applied);
    }

    // ------------------------------------------------------------------ file switch and odd input

    [Fact]
    public void Reset_gives_the_next_file_fresh_state()
    {
        var buffer = new Buffer("a,b\n1,2\n3,4\n");
        var vm = buffer.NewEditor();
        vm.Refresh();
        vm.SelectedRow = 2;
        vm.SelectedColumn = 1;

        vm.Reset();
        Assert.Null(vm.Table);
        Assert.Equal(-1, vm.SelectedRow);
        Assert.Equal(-1, vm.SelectedColumn);

        buffer.Text = "x;y;z\n9;8;7\n6;5;4\n";
        buffer.Path = "other.csv";
        vm.Refresh();
        Assert.Equal(';', vm.Table!.Delimiter);
        Assert.Equal(-1, vm.SelectedRow);
        Assert.Equal(-1, vm.SelectedColumn);
        Assert.Equal("z", Cell(vm, 0, 2));
    }

    [Fact]
    public void Refresh_without_a_text_change_keeps_the_table()
    {
        var buffer = new Buffer("a,b\n1,2\n");
        var vm = buffer.NewEditor();
        vm.Refresh();
        var table = vm.Table;
        vm.Refresh();
        Assert.Same(table, vm.Table);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a,b,c")]
    [InlineData("a,b\n\"unterminated,1\n2,3")]
    [InlineData("a,b\r1,2\r3")]
    [InlineData("a,b\n1\n1,2,3,4\n\n\n")]
    [InlineData("\n\n\n")]
    [InlineData("\"\"\"\"\"\",\"")]
    [InlineData("a,b\r\n\"x\"y,\"z\r\n")]
    public void Odd_input_never_throws_in_any_operation(string text)
    {
        var buffer = new Buffer(text);
        var vm = buffer.NewEditor();
        vm.Refresh();
        Assert.NotNull(vm.Table);

        var rows = vm.RowCount;
        var cols = vm.ColumnCount;
        for (var r = -1; r <= rows; r++)
            for (var c = -1; c <= cols; c++)
            {
                vm.CanEditCell(r, c);
                vm.CellText(r, c);
            }
        vm.SetCell(0, 0, "q\"x,y");
        vm.Refresh();
        vm.AddRow(0);
        vm.AddColumn(0);
        vm.DeleteColumn(0);
        vm.DeleteRow(0);
        vm.Refresh();
        Assert.NotNull(vm.Table);
    }

    [Fact]
    public void Header_only_file_shows_a_table_with_no_body_rows()
    {
        var buffer = new Buffer("a,b,c");
        var vm = buffer.NewEditor();
        vm.Refresh();

        Assert.Equal(1, vm.RowCount);
        Assert.Equal(3, vm.ColumnCount);
        Assert.True(vm.AddRow(0));
        Assert.Equal("a,b,c\n,,", buffer.Text); // no final line break in the file, none added
    }

    // ------------------------------------------------------------------ layout (virtualisation, widths, hit-testing)

    [Fact]
    public void Ten_thousand_rows_touch_only_the_visible_ones()
    {
        var viewport = 600.0;
        var (first, last) = CsvGridLayout.VisibleRows(offsetY: 5_000 * CsvGridLayout.RowHeight + 7, viewport, bodyRows: 9_999);

        Assert.Equal(5_000, first);
        Assert.InRange(last - first, 1, (int)Math.Ceiling(viewport / CsvGridLayout.RowHeight) + 2);

        var top = CsvGridLayout.VisibleRows(0, viewport, 9_999);
        Assert.Equal(0, top.First);
        Assert.True(top.Last <= 30);

        var past = CsvGridLayout.VisibleRows(1e9, viewport, 9_999); // offset beyond the end never goes out of range
        Assert.True(past.First <= past.Last && past.Last <= 9_999);

        Assert.Equal((0, 0), CsvGridLayout.VisibleRows(0, viewport, 0));
    }

    [Fact]
    public void Column_widths_fit_content_up_to_the_limit_and_sample_only_the_first_rows()
    {
        var sb = new StringBuilder("id,note,tiny\n");
        sb.Append("1,").Append(new string('x', 500)).Append(",a\n");
        for (var i = 0; i < 9_000; i++) sb.Append(i).Append(",y,b\n");
        sb.Append("9,y,").Append(new string('z', 5_000)).Append('\n'); // far below the sampled rows
        var table = CsvReader.Parse(sb.ToString(), ',');

        var widths = CsvGridLayout.FitWidths(table, charWidth: 8);

        Assert.Equal(3, widths.Length);
        Assert.Equal(CsvGridLayout.MaxColumnWidth, widths[1]);
        Assert.InRange(widths[0], CsvGridLayout.MinColumnWidth, 120);
        Assert.Equal(CsvGridLayout.MinColumnWidth, widths[2]);

        var narrow = CsvGridLayout.FitWidths(CsvReader.Parse("a,b\n1,2\n", ','), 8);
        Assert.All(narrow, w => Assert.Equal(CsvGridLayout.MinColumnWidth, w));
        Assert.Empty(CsvGridLayout.FitWidths(CsvReader.Parse("", ','), 8));
    }

    [Fact]
    public void Hit_testing_finds_columns_and_rows()
    {
        double[] widths = [100, 50, 200];
        Assert.Equal(0, CsvGridLayout.ColumnAt(widths, 0));
        Assert.Equal(0, CsvGridLayout.ColumnAt(widths, 99.9));
        Assert.Equal(1, CsvGridLayout.ColumnAt(widths, 100));
        Assert.Equal(2, CsvGridLayout.ColumnAt(widths, 349));
        Assert.Equal(-1, CsvGridLayout.ColumnAt(widths, 350));
        Assert.Equal(-1, CsvGridLayout.ColumnAt(widths, -1));
        Assert.Equal(150, CsvGridLayout.ColumnLeft(widths, 2));

        Assert.Equal(0, CsvGridLayout.RecordAt(y: 5, offsetY: 500, rowCount: 100)); // the pinned header
        var body = CsvGridLayout.HeaderHeight + 3.5 * CsvGridLayout.RowHeight;
        Assert.Equal(1 + 3, CsvGridLayout.RecordAt(body, 0, 100));
        Assert.Equal(1 + 3 + 10, CsvGridLayout.RecordAt(body, 10 * CsvGridLayout.RowHeight, 100));
        Assert.Equal(-1, CsvGridLayout.RecordAt(body, 0, 3)); // below the last row
    }

    // ------------------------------------------------------------------ bytes on disk, through the page view model

    [Fact]
    public void Saved_file_differs_only_in_the_edited_cell() => SingleThread.Run(async () =>
    {
        var dir = Directory.CreateTempSubdirectory("dt-csv-").FullName;
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            AppServices.Storage = new MemoryStorage();
            var vm = new FilesPageViewModel(new SettingsService(), new ScriptedDialogs()) { LegacyCodePageForTests = 1254 };

            // "ad;şehir\r\nGül;İzmir\r\nAli;\"Ankara; Çankaya\"\r\n" in Windows-1254, CRLF, semicolons, one quoted cell
            var original = Encoding.GetEncoding(1254).GetBytes("ad;şehir\r\nGül;İzmir\r\nAli;\"Ankara; Çankaya\"\r\n");
            var path = Path.Combine(dir, "kisiler.csv");
            File.WriteAllBytes(path, original);
            Assert.True(await vm.OpenFileAsync(path));

            var editor = new CsvTableEditorViewModel(() => vm.Document.Text, () => vm.CurrentFilePath ?? "", vm.ApplyEdit);
            editor.Refresh();
            Assert.Equal("Ankara; Çankaya", Cell(editor, 2, 1));

            Assert.True(editor.SetCell(1, 1, "Şanlıurfa"));
            Assert.True(await vm.SaveAsync());

            var expected = Encoding.GetEncoding(1254).GetBytes("ad;şehir\r\nGül;Şanlıurfa\r\nAli;\"Ankara; Çankaya\"\r\n");
            Assert.Equal(expected, File.ReadAllBytes(path));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    });
}
