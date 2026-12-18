using DeveloperTools.Tools.Formatting;
using Xunit;

namespace DeveloperTools.Tests;

public class CssFormatterTests
{
    static string F(string input, string indent = "  ", string newLine = "\n")
    {
        var r = new CssFormatter().Format(input, new FormatOptions(indent, newLine));
        Assert.True(r.IsOk, r.Error);
        Assert.True(FormatCore.OnlyWhitespaceChanged(input, r.Text!));
        var again = new CssFormatter().Format(r.Text!, new FormatOptions(indent, newLine));
        Assert.Equal(r.Text, again.Text);
        return r.Text!;
    }

    [Fact]
    public void One_declaration_per_line() =>
        Assert.Equal("a {\n  color: red;\n  margin: 0\n}", F("a{color:red;margin:0}"));

    [Fact]
    public void Blank_line_between_rules() =>
        Assert.Equal("a {\n  color: red;\n}\n\nb {\n  margin: 0;\n}", F("a{color:red;}b{margin:0;}"));

    [Fact]
    public void Nested_rules_and_media_indented() =>
        Assert.Equal("@media (min-width:100px) {\n  a {\n    color: red;\n  }\n\n  b {\n    margin: 0;\n  }\n}",
            F("@media (min-width:100px){a{color:red;}b{margin:0;}}"));

    [Fact]
    public void Selector_list_kept_on_one_line() =>
        Assert.Equal("a, b > c,  d:hover {\n  color: red;\n}", F("a, b > c,  d:hover{color:red;}"));

    [Fact]
    public void Comments_kept() =>
        Assert.Equal("/* top */\na {\n  /* inside\n   keep   */\n  color: red; /* trail */\n  margin: 0;\n}",
            F("/* top */ a{\n /* inside\n   keep   */ color:red; /* trail */\nmargin:0;}"));

    [Fact]
    public void Strings_and_urls_untouched() =>
        Assert.Equal("a {\n  background: url( \"a b.png\" );\n  content: \"x:  y;{}\";\n  b: url(data:image/png;base64,AA==)\n}",
            F("a{background:url( \"a b.png\" );content:\"x:  y;{}\";b:url(data:image/png;base64,AA==)}"));

    [Fact]
    public void Missing_semicolon_on_last_declaration_not_added() =>
        Assert.Equal("a {\n  color: red\n}", F("a { color:red }"));

    [Fact]
    public void Colon_space_only_in_declarations() =>
        Assert.Equal("a:hover,a::before,:is(b,c) {\n  color: red;\n  width: calc(1px + 2px)\n}",
            F("a:hover,a::before,:is(b,c){color:red;width:calc(1px + 2px)}"));

    [Fact]
    public void Scss_nesting_and_variables() =>
        Assert.Equal("$c: red;\n\n.a {\n  &:hover {\n    color: $c;\n  }\n\n  .b:not(.c) {\n    margin: 0;\n  }\n\n  // note\n  width: #{$w}px;\n}",
            F("$c:red;.a{&:hover{color:$c;}.b:not(.c){margin:0;}\n// note\nwidth:#{$w}px;}"));

    [Fact]
    public void Less_mixin_call_inside_rule() =>
        Assert.Equal(".a {\n  .m();\n  &:extend(.b);\n  @v: 1px;\n  width: @v\n}", F(".a{.m();&:extend(.b);@v:1px;width:@v}"));

    [Fact]
    public void Multi_line_values_get_continuation_indent() =>
        Assert.Equal("a {\n  transition: opacity 1s,\n    color 2s;\n  grid:\n    \"a b\";\n}",
            F("a{\ntransition: opacity 1s,\n      color 2s;\ngrid:\n\"a b\";\n}"));

    [Fact]
    public void Line_comment_before_terminator_does_not_swallow_it() =>
        Assert.Equal("a {\n  color: red // c\n  ;\n}", F("a{color:red // c\n;}"));

    [Fact]
    public void Unbalanced_or_unterminated_fails_with_line_column()
    {
        var r = new CssFormatter().Format("a {\n  color: red;\n", new FormatOptions("  ", "\n"));
        Assert.False(r.IsOk);
        Assert.Equal((1, 3), (r.Line, r.Column));
        Assert.False(new CssFormatter().Format("a { content: \"x }", new FormatOptions("  ", "\n")).IsOk);
        Assert.False(new CssFormatter().Format("a { } /* x", new FormatOptions("  ", "\n")).IsOk);
        var stray = new CssFormatter().Format("a { }\n}", new FormatOptions("  ", "\n"));
        Assert.Equal((2, 1), (stray.Line, stray.Column));
    }

    [Fact]
    public void Crlf_and_missing_final_newline_are_kept()
    {
        Assert.Equal("a {\r\n  color: red;\r\n}\r\n", F("a{color:red;}\r\n", "  ", "\r\n"));
        Assert.Equal("a {\n  color: red;\n}", F("a{color:red;}"));
    }

    [Fact]
    public void Already_formatted_is_unchanged()
    {
        const string text = "@import \"x.css\";\n\n:root {\n  --a: 1;\n}\n\n/* c */\n.a,\n.b {\n  color: red;\n\n  &:hover {\n    color: blue;\n  }\n}\n";
        Assert.Equal(text, F(text));
    }

    [Fact]
    public void Empty_input() => Assert.Equal("", F(""));
}
