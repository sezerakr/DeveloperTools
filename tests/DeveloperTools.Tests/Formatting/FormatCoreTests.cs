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
    public void DetectIndent_ignores_doc_comment_star_lines() =>
        Assert.Equal("  ", FormatCore.DetectIndent("class A {\n  /**\n   * x\n   */\n  void F() {\n    x;\n  }\n}", "    "));

    [Fact]
    public void DetectIndent_survives_one_odd_line() =>
        Assert.Equal("    ", FormatCore.DetectIndent("a\n    b\n        c\n     d\n    e\n        f\n    g", "  "));

    [Fact]
    public void DetectIndent_tab_file_with_space_aligned_continuations() =>
        Assert.Equal("\t", FormatCore.DetectIndent("a {\n\tb(x,\n\t  y);\n\tc;\n\t\td;\n}", "    "));

    [Fact]
    public void DetectIndent_tie_goes_to_spaces() =>
        Assert.Equal("    ", FormatCore.DetectIndent("a\n\tb\n    c", "  "));

    [Fact]
    public void Normalize_drops_leading_and_trailing_blank_lines() =>
        Assert.Equal("a\n", FormatCore.Normalize("\n\na\n\n\n", "a\n", "\n"));

    [Fact]
    public void DefaultIndent_covers_script_extensions()
    {
        foreach (var l in new[] { "mjs", "cjs", "jsx", "tsx", "javascript", "typescript", "htm" })
            Assert.Equal("  ", Formatters.DefaultIndent(l));
        Assert.Equal("\t", Formatters.DefaultIndent("go"));
    }

    [Fact]
    public void OptionsFor_unknown_setting_detects_and_newline_is_dominant()
    {
        Assert.Equal("  ", Formatters.OptionsFor("a\n  b", "cs", "8").IndentUnit);
        Assert.Equal("\n", Formatters.OptionsFor("a\nb\nc\r\nd", "cs", "detect").NewLine);
    }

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
        var edits = FormatCore.LineEdits(oldText, newText);
        Assert.NotNull(edits);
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

    [Fact]
    public void OnlyWhitespaceChanged_false_when_whitespace_between_word_chars_vanishes()
    {
        Assert.False(FormatCore.OnlyWhitespaceChanged("1 2", "12"));
        Assert.False(FormatCore.OnlyWhitespaceChanged("\"a\" \"b\"", "\"a\"\"b\""));
        Assert.False(FormatCore.OnlyWhitespaceChanged("a\nb", "ab"));
        Assert.True(FormatCore.OnlyWhitespaceChanged("a {", "a{"));
        Assert.True(FormatCore.OnlyWhitespaceChanged("a  b", "a b"));
        Assert.True(FormatCore.OnlyWhitespaceChanged("a\nb", "a b"));
    }
}
