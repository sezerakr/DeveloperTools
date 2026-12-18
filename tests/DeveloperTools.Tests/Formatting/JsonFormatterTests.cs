using DeveloperTools.Tools.Formatting;
using Xunit;

namespace DeveloperTools.Tests;

public class JsonFormatterTests
{
    static string F(string input, string indent = "  ", string newLine = "\n")
    {
        var r = new JsonFormatter().Format(input, new FormatOptions(indent, newLine));
        Assert.True(r.IsOk, r.Error);
        Assert.True(FormatCore.OnlyWhitespaceChanged(input, r.Text!));
        // Idempotent: formatting the output again changes nothing.
        var again = new JsonFormatter().Format(r.Text!, new FormatOptions(indent, newLine));
        Assert.Equal(r.Text, again.Text);
        return r.Text!;
    }

    [Fact]
    public void Lays_out_objects_and_arrays() =>
        Assert.Equal("{\n  \"a\": 1,\n  \"b\": [\n    1,\n    2\n  ],\n  \"c\": {}\n}",
            F("{\"a\":1,\"b\":[1,2],\"c\":{}}"));

    [Fact]
    public void Keeps_comments_in_place()
    {
        const string input = "{\n// x\n\"a\": 1, /* y */\n\"b\": 2 // z\n}";
        Assert.Equal("{\n  // x\n  \"a\": 1, /* y */\n  \"b\": 2 // z\n}", F(input));
        Assert.Equal("{\n  \"a\": 1 /* y */,\n  \"b\": 2\n}", F("{\"a\":1 /* y */,\"b\":2}"));
    }

    [Fact]
    public void Multi_line_block_comment_content_untouched() =>
        Assert.Equal("{\n  /* one  \n     two */\n  \"a\": 1\n}", F("{\n/* one  \n     two */ \"a\":1}"));

    [Fact]
    public void Keeps_trailing_commas_when_used() =>
        Assert.Equal("{\n  \"a\": [\n    1,\n    2,\n  ],\n}", F("{\"a\":[1,2,],}"));

    [Fact]
    public void Strings_untouched() =>
        Assert.Equal("{\n  \"k  k\": \"a  b\\\"c, {d}\"\n}", F("{\"k  k\" :\"a  b\\\"c, {d}\"}"));

    [Fact]
    public void Invalid_fails_with_line_column()
    {
        var r = new JsonFormatter().Format("{\n  \"a\": [1, 2\n}", new FormatOptions("  ", "\n"));
        Assert.False(r.IsOk);
        Assert.Null(r.Text);
        Assert.Equal(2, r.Line);
        Assert.Equal(8, r.Column);

        Assert.False(new JsonFormatter().Format("{\"a\": \"x", new FormatOptions("  ", "\n")).IsOk);
        Assert.False(new JsonFormatter().Format("{ /* x", new FormatOptions("  ", "\n")).IsOk);
        var stray = new JsonFormatter().Format("{}\n]", new FormatOptions("  ", "\n"));
        Assert.False(stray.IsOk);
        Assert.Equal((2, 1), (stray.Line, stray.Column));
    }

    [Fact]
    public void Crlf_and_missing_final_newline_are_kept()
    {
        Assert.Equal("{\r\n  \"a\": 1\r\n}\r\n", F("{\"a\":1}\r\n", "  ", "\r\n"));
        Assert.Equal("{\n  \"a\": 1\n}", F("{\"a\":1}"));
        Assert.Equal("{\n  \"a\": 1\n}\n", F("{\"a\":1}\n"));
    }

    [Fact]
    public void Honors_indent_unit() =>
        Assert.Equal("[\n\t1\n]", F("[1]", "\t"));

    [Fact]
    public void Empty_file_and_top_level_scalar()
    {
        Assert.Equal("", F(""));
        Assert.Equal("", F("  \n"));
        Assert.Equal("42\n", F("  42  \n"));
        Assert.Equal("\"a  b\"", F("\"a  b\""));
        Assert.Equal("null", F("null"));
    }

    [Fact]
    public void Already_formatted_is_unchanged()
    {
        const string text = "{\n  // c\n  \"a\": [\n    {\n      \"b\": null\n    },\n    []\n  ]\n}\n";
        Assert.Equal(text, F(text));
    }

    [Fact]
    public void Multiple_top_level_values_go_on_separate_lines() =>
        Assert.Equal("{}\n{\n  \"a\": 1\n}", F("{} {\"a\":1}"));

    [Fact]
    public void Missing_comma_does_not_glue_tokens()
    {
        Assert.Equal("[\n  1 2\n]", F("[1\n2]"));
        Assert.Equal("[\n  \"a\" \"b\"\n]", F("[\"a\" \"b\"]"));
        Assert.Equal("{\n  'a b': 1\n}", F("{'a b': 1}"));
    }
}
