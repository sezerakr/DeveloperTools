using System.Collections.Generic;
using System.Linq;
using DeveloperTools.Tools;
using DeveloperTools.Tools.Formatting;
using Xunit;

namespace DeveloperTools.Tests;

public class FormatCoreTests
{
    [Fact]
    public void DetectIndent_finds_tabs() =>
        Assert.Equal("\t", FormatCore.DetectIndent("a\n\tb\n\t\tc", "  "));

    [Fact]
    public void DetectIndent_finds_four_spaces() =>
        Assert.Equal("    ", FormatCore.DetectIndent("a\n    b\n        c\n    d", "\t"));

    [Fact]
    public void DetectIndent_uses_fallback_when_flat() =>
        Assert.Equal("  ", FormatCore.DetectIndent("a\nb", "  "));

    [Fact]
    public void Normalize_trims_trailing_whitespace_and_collapses_blank_lines() =>
        Assert.Equal("a\n\nb\n", FormatCore.Normalize("a  \n\n\n\nb\n", "x\n", "\n"));

    [Fact]
    public void Normalize_keeps_missing_final_newline() =>
        Assert.Equal("a\nb", FormatCore.Normalize("a\nb\n", "a\nb", "\n"));

    [Fact]
    public void Normalize_uses_given_newline() =>
        Assert.Equal("a\r\nb\r\n", FormatCore.Normalize("a\nb\n", "a\r\nb\r\n", "\r\n"));

    [Fact]
    public void Normalize_keeps_trailing_whitespace_on_verbatim_lines() =>
        Assert.Equal("s = \"a  \n b\";\n", FormatCore.Normalize("s = \"a  \n b\";  \n", "x\n", "\n", new HashSet<int> { 0 }));

    [Fact]
    public void Normalize_does_not_collapse_blank_lines_inside_verbatim_range() =>
        Assert.Equal("s = \"a\n\n \n\nb\";\n",
            FormatCore.Normalize("s = \"a\n\n \n\nb\";\n", "x\n", "\n", new HashSet<int> { 0, 1, 2, 3 }));

    [Fact]
    public void LineEdits_handle_lone_cr()
    {
        const string oldText = "a\rb\rc", newText = "a\rB\rc";
        var result = oldText;
        foreach (var e in FormatCore.LineEdits(oldText, newText)!.OrderByDescending(e => e.Offset))
            result = result.Remove(e.Offset, e.Length).Insert(e.Offset, e.Text);
        Assert.Equal(newText, result);
    }

    [Fact]
    public void OnlyWhitespaceChanged_true_for_reindent() =>
        Assert.True(FormatCore.OnlyWhitespaceChanged("if(x){\ny;}", "if (x) {\n    y;\n}"));

    [Fact]
    public void OnlyWhitespaceChanged_false_when_a_character_changes() =>
        Assert.False(FormatCore.OnlyWhitespaceChanged("if(x){y;}", "if(x){z;}"));

    [Theory]
    [InlineData("a\nb\nc\n", "a\nB\nc\n")]
    [InlineData("a\r\nb\r\nc", "a\r\nb\r\nc\r\nd\r\n")]
    [InlineData("a\nb\nc\nd\ne\n", "x\nb\nd\ne\nf\n")]
    [InlineData("", "a\n")]
    [InlineData("a\n", "")]
    public void LineEdits_apply_to_new_text(string oldText, string newText)
    {
        var edits = FormatCore.LineEdits(oldText, newText)!;
        var result = oldText;
        foreach (var e in edits.OrderByDescending(e => e.Offset))
            result = result.Remove(e.Offset, e.Length).Insert(e.Offset, e.Text);
        Assert.Equal(newText, result);
    }

    [Fact]
    public void LineEdits_empty_when_equal() =>
        Assert.Empty(FormatCore.LineEdits("a\nb\n", "a\nb\n")!);

    [Fact]
    public void LineColumn_is_one_based()
    {
        Assert.Equal((1, 1), FormatCore.LineColumn("ab\ncd", 0));
        Assert.Equal((2, 2), FormatCore.LineColumn("ab\ncd", 4));
    }

    [Fact]
    public void OptionsFor_respects_setting()
    {
        Assert.Equal("    ", Formatters.OptionsFor("a\nb", "cs", "4").IndentUnit);
        Assert.Equal("\t", Formatters.OptionsFor("a\nb", "cs", "tab").IndentUnit);
        Assert.Equal("    ", Formatters.OptionsFor("a\nb", "cs", "detect").IndentUnit);
        Assert.Equal("\t", Formatters.OptionsFor("a\nb", "go", "detect").IndentUnit);
        Assert.Equal("\r\n", Formatters.OptionsFor("a\r\nb", "cs", "detect").NewLine);
    }
}
