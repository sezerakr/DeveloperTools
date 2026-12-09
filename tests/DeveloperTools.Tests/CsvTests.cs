using System.Text;
using DeveloperTools.Tools;
using Xunit;

namespace DeveloperTools.Tests;

public class CsvTests
{
    static CsvTable P(string text, char d = ',') => CsvReader.Parse(text, d);

    static string Apply(string text, TextEdit e) => text.Remove(e.Offset, e.Length).Insert(e.Offset, e.Text);

    [Fact]
    public void Parses_quotes_and_escaped_quotes()
    {
        var t = P("a,b\n\"x,1\",\"he said \"\"hi\"\"\"\n");
        Assert.Equal(2, t.Records.Count);
        Assert.Equal(new[] { "x,1", "he said \"hi\"" }, t.Records[1].Fields);
        Assert.Equal(new[] { true, true }, t.Records[1].Quoted);
    }

    [Fact]
    public void Quoted_field_may_span_lines()
    {
        var t = P("a\n\"l1\nl2\"\n");
        Assert.Equal(2, t.Records.Count);
        Assert.Equal("l1\nl2", t.Records[1].Fields[0]);
    }

    [Fact]
    public void Detects_semicolon_and_tab()
    {
        Assert.Equal(';', CsvReader.DetectDelimiter("a;b;c\n1;2;3", "x.csv"));
        Assert.Equal('\t', CsvReader.DetectDelimiter("a,b\n1,2", "x.tsv"));
    }

    [Fact]
    public void Detection_does_not_throw_on_empty_or_single_line()
    {
        Assert.Equal(',', CsvReader.DetectDelimiter("", "x.csv"));
        Assert.Equal(';', CsvReader.DetectDelimiter("a;b", "x.csv"));
        Assert.Equal(',', CsvReader.DetectDelimiter("abc", "x.csv"));
    }

    [Fact]
    public void Trailing_line_break_adds_no_record_and_empty_file_has_none()
    {
        Assert.Equal(2, P("a\nb\n").Records.Count);
        Assert.Equal(2, P("a\r\nb\r\n").Records.Count);
        var empty = P("");
        Assert.Empty(empty.Records);
        Assert.Equal(0, empty.ColumnCount);
    }

    [Fact]
    public void Lone_cr_ends_a_record()
    {
        Assert.Equal(2, P("a\rb").Records.Count);
    }

    [Fact]
    public void SetCell_quotes_only_when_needed_and_keeps_other_quoting()
    {
        var text = "\"x\",y";
        Assert.Equal("\"x\",\"z,w\"", Apply(text, CsvEdits.SetCell(text, P(text), 0, 1, "z,w")));
        Assert.Equal("\"x\",q", Apply(text, CsvEdits.SetCell(text, P(text), 0, 1, "q")));
        Assert.Equal("\"x\",\"a\"\"b\"", Apply(text, CsvEdits.SetCell(text, P(text), 0, 1, "a\"b")));
    }

    [Fact]
    public void SetCell_beyond_record_pads_with_delimiters()
    {
        var text = "a,b,c\r\n1";
        Assert.Equal("a,b,c\r\n1,,,x", Apply(text, CsvEdits.SetCell(text, P(text), 1, 3, "x")));
    }

    [Fact]
    public void DeleteRow_removes_line_break()
    {
        var text = "a\nb\nc\n";
        Assert.Equal("a\nc\n", Apply(text, CsvEdits.DeleteRow(text, P(text), 1)));
    }

    [Fact]
    public void DeleteRow_of_last_record_without_trailing_break_removes_preceding_break()
    {
        var text = "a\nb";
        Assert.Equal("a", Apply(text, CsvEdits.DeleteRow(text, P(text), 1)));
        var crlf = "a\r\nb";
        Assert.Equal("a", Apply(crlf, CsvEdits.DeleteRow(crlf, P(crlf), 1)));
    }

    [Fact]
    public void AddRow_uses_file_line_ending()
    {
        var text = "a,b\r\n1,2";
        Assert.Equal("a,b\r\n1,2\r\n,", Apply(text, CsvEdits.AddRow(text, P(text), 1, "\r\n")));
        var mid = "a,b\r\n1,2\r\n";
        Assert.Equal("a,b\r\n,\r\n1,2\r\n", Apply(mid, CsvEdits.AddRow(mid, P(mid), 0, "\r\n")));
    }

    [Fact]
    public void Add_and_delete_column()
    {
        var text = "a,b\n1,2";
        Assert.Equal("a,,b\n1,,2", Apply(text, CsvEdits.AddColumn(text, P(text), 0)));
        Assert.Equal("a\n1", Apply(text, CsvEdits.DeleteColumn(text, P(text), 1)));
        Assert.Equal("b\n2", Apply(text, CsvEdits.DeleteColumn(text, P(text), 0)));
    }

    [Fact]
    public void Column_edits_leave_short_records_and_other_bytes_alone()
    {
        var text = "a,b,c\r\n\"q\"\r\n1,2,3\n";
        var t = P(text);
        Assert.Equal("a,b,,c\r\n\"q\"\r\n1,2,,3\n", Apply(text, CsvEdits.AddColumn(text, t, 1)));
        Assert.Equal("a,c\r\n\"q\"\r\n1,3\n", Apply(text, CsvEdits.DeleteColumn(text, t, 1)));
        var e = CsvEdits.DeleteColumn(text, t, 2);
        Assert.Equal(0, e.Offset);
        Assert.Equal("a,b\r\n\"q\"\r\n1,2\n", Apply(text, e));
    }

    [Fact]
    public void Truncates_after_max_rows()
    {
        var sb = new StringBuilder();
        for (var i = 0; i < 10_001; i++) sb.Append("r\n");
        var t = P(sb.ToString());
        Assert.Equal(10_000, t.Records.Count);
        Assert.True(t.Truncated);
        Assert.False(P("a\nb\n").Truncated);
    }

    [Theory]
    [InlineData("a", 0)]
    [InlineData("a\n", 0)]
    [InlineData("a,b", 0)]
    [InlineData("a,b\n", 0)]
    [InlineData("a\nb", 0)]
    [InlineData("a", -1)]
    [InlineData("a,b\n", -1)]
    [InlineData("", -1)]
    [InlineData("", 0)]
    public void AddRow_always_adds_exactly_one_record(string text, int afterRow)
    {
        var t = P(text);
        var edit = CsvEdits.AddRow(text, t, afterRow, "\n");
        Assert.Equal(t.Records.Count + 1, P(Apply(text, edit)).Records.Count);
    }

    [Fact]
    public void SetCell_on_quoted_cell_drops_quotes_when_not_needed()
    {
        var text = "\"x\",y";
        Assert.Equal("z,y", Apply(text, CsvEdits.SetCell(text, P(text), 0, 0, "z")));
    }
}
