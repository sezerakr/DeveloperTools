using DeveloperTools.Tools;
using DeveloperTools.Tools.Formatting;
using Xunit;

namespace DeveloperTools.Tests;

public class HtmlFormatterTests
{
    static string F(string input, string indent = "  ", string newLine = "\n")
    {
        var r = new HtmlFormatter().Format(input, new FormatOptions(indent, newLine));
        Assert.True(r.IsOk, r.Error);
        Assert.True(FormatCore.OnlyWhitespaceChanged(input, r.Text!));
        var again = new HtmlFormatter().Format(r.Text!, new FormatOptions(indent, newLine));
        Assert.Equal(r.Text, again.Text);
        return r.Text!;
    }

    static FormatResult Fails(string input)
    {
        var r = new HtmlFormatter().Format(input, new FormatOptions("  ", "\n"));
        Assert.False(r.IsOk);
        Assert.Null(r.Text);
        return r;
    }

    [Fact]
    public void Block_children_indented() => Assert.Equal("<div>\n  <p>a</p>\n</div>", F("<div><p>a</p></div>"));

    [Fact]
    public void Inline_elements_stay_in_flow()
    {
        const string p = "<p>Hi <b>there</b> <a href=\"#\">x</a></p>";
        Assert.Equal(p, F(p));
        Assert.Equal("<div>\n  Hi <b>there</b>, <i>x</i>\n  <p>b</p>\n  tail\n</div>", F("<div>Hi <b>there</b>, <i>x</i><p>b</p>tail</div>"));
    }

    [Fact]
    public void Text_and_tag_never_glued_or_split()
    {
        Assert.Equal("<p>a<b>b</b>c <i>d</i>e</p>", F("<p>a<b>b</b>c <i>d</i>e</p>"));
        Assert.Equal("<p>one\n  two <b>x</b>\n  three</p>", F("<p>one\ntwo <b>x</b>\n  three</p>"));
    }

    [Fact]
    public void Flow_continuation_lines_reindented_to_child_level()
    {
        Assert.Equal("<p>a\n  b</p>", F("<p>a\nb</p>"));
        Assert.Equal("<div>\n  <p>\n    Some text\n    more\n  </p>\n</div>", F("<div>\n<p>\nSome text\n    more\n</p>\n</div>"));
        Assert.Equal("<div>\n  <p>x\n    <b>y</b> z</p>\n</div>", F("<div><p>x\n\t\t\t<b>y</b> z</p></div>"));
    }

    [Fact]
    public void Flow_lines_inside_pre_and_comments_not_reindented() =>
        Assert.Equal("<p>a<!-- c\n   d -->e\n  <code>x</code></p>", F("<p>a<!-- c\n   d -->e\n<code>x</code></p>"));

    [Fact]
    public void Document_without_closing_body_and_html_formats()
    {
        Assert.Equal("<html>\n  <head>\n    <title>x</title>\n  <body>\n    <p>a", F("<html><head><title>x</title><body><p>a"));
        Assert.Equal("<html>\n  <head>\n    <title>x</title>\n  </head>\n  <body>\n    <p>a\n  </body>\n</html>",
            F("<html><head><title>x</title></head><body><p>a</body></html>"));
    }

    [Fact]
    public void Paragraph_closed_by_block_start()
    {
        Assert.Equal("<p>a\n<div>b</div>", F("<p>a<div>b</div>"));
        Assert.Equal("<table>\n  <caption>c\n  <colgroup>\n    <col>\n  <tr>\n    <td>1\n</table>", F("<table><caption>c<colgroup><col><tr><td>1</table>"));
    }

    [Fact]
    public void Void_elements_need_no_close() =>
        Assert.Equal("<div>\n  <img src=x><br>\n  <meta charset=utf-8>\n  <hr>\n  <p>t</p>\n</div>",
            F("<div><img src=x><br><meta charset=utf-8><hr><p>t</p></div>"));

    [Fact]
    public void Self_closing_syntax_honoured() =>
        Assert.Equal("<div>\n  <custom-el a=\"1\"/>\n  <p>t</p>\n</div>", F("<div><custom-el a=\"1\"/><p>t</p></div>"));

    [Fact]
    public void Optional_closing_tags_inferred()
    {
        Assert.Equal("<ul>\n  <li>a\n  <li>b\n</ul>", F("<ul><li>a<li>b</ul>"));
        Assert.Equal("<table>\n  <tr>\n    <td>1\n    <td>2\n  <tr>\n    <td>3\n</table>", F("<table><tr><td>1<td>2<tr><td>3</table>"));
        Assert.Equal("<div>\n  <p>one\n  <p>two\n  <ul>\n    <li>x\n  </ul>\n</div>", F("<div><p>one<p>two<ul><li>x</ul></div>"));
    }

    [Fact]
    public void Pre_and_textarea_copied_byte_for_byte() =>
        Assert.Equal("<div>\n  <pre>  a  \n   <b>b</b>  </pre>\n  <textarea>\n x  \n\n\n</textarea>\n</div>",
            F("<div><pre>  a  \n   <b>b</b>  </pre><textarea>\n x  \n\n\n</textarea></div>"));

    [Fact]
    public void Script_body_reindented_as_js() =>
        Assert.Equal("<body>\n  <script>\n    var a = {\n      b: 1\n    };\n    f();\n  </script>\n</body>",
            F("<body><script>\nvar a = {\nb: 1\n};\n   f();</script></body>"));

    [Fact]
    public void Script_template_literal_lines_unchanged() =>
        Assert.Equal("<script>\n  const s = `a  \n  b\n\n\nc`;\n  foo();\n</script>", F("<script>\nconst s = `a  \n  b\n\n\nc`;\nfoo();\n</script>"));

    [Fact]
    public void Script_block_comment_lines_unchanged() =>
        Assert.Equal("<div>\n  <script>\n    /* a  \n  b */\n    f();\n  </script>\n</div>", F("<div><script>\n/* a  \n  b */\nf();\n</script></div>"));

    [Fact]
    public void Script_that_fails_to_format_is_copied()
    {
        const string html = "<div>\n<script>\nvar s = \"abc;\n  x  \n</script>\n</div>";
        Assert.Equal("<div>\n  <script>\nvar s = \"abc;\n  x  \n</script>\n</div>", F(html));
    }

    [Fact]
    public void Non_js_script_type_copied() =>
        Assert.Equal("<div>\n  <script type=\"text/template\">\n <b> </b>  \n</script>\n</div>",
            F("<div><script type=\"text/template\">\n <b> </b>  \n</script></div>"));

    [Fact]
    public void Script_with_src_and_no_body_stays_on_one_line() =>
        Assert.Equal("<head>\n  <script src=\"a.js\"></script>\n</head>", F("<head><script src=\"a.js\">\n</script></head>"));

    [Fact]
    public void Style_body_formatted_as_css() =>
        Assert.Equal("<style>\n  a {\n    color: red\n  }\n</style>", F("<style>a{color:red}</style>"));

    [Fact]
    public void Doctype_and_comments_kept() =>
        Assert.Equal("<!DOCTYPE html>\n<!-- c -->\n<html>\n  <!-- multi  \n   line -->\n  <body></body>\n</html>",
            F("<!DOCTYPE html>\n<!-- c -->\n<html><!-- multi  \n   line --><body></body></html>"));

    [Fact]
    public void Attribute_values_untouched()
    {
        Assert.Equal("<a href=\"x  y\" title='a>b'  data-x=1>t</a>", F("<a href=\"x  y\" title='a>b'  data-x=1>t</a>"));
        Assert.Equal("<div title=\"a > b  \n  c\">\n  <p>x</p>\n</div>", F("<div title=\"a > b  \n  c\"><p>x</p></div>"));
    }

    [Fact]
    public void Uppercase_tags_are_matched_case_insensitively() =>
        Assert.Equal("<DIV>\n  <P>a</P>\n</DIV>\n", F("<DIV><P>a</P></DIV>\n"));

    [Fact]
    public void Raw_text_end_tag_matched_case_insensitively() =>
        Assert.Equal("<div>\n  <SCRIPT>\n    f();\n  </SCRIPT>\n</div>", F("<div><SCRIPT>f();</SCRIPT></div>"));

    [Fact]
    public void Blank_line_between_blocks_kept_once() =>
        Assert.Equal("<div>\n  <p>a</p>\n\n  <p>b</p>\n</div>", F("<div><p>a</p>\n\n\n<p>b</p></div>"));

    [Fact]
    public void Stray_closing_tag_fails_with_line()
    {
        var r = Fails("<div>\n</div>\n</p>");
        Assert.Equal(3, r.Line);
        Assert.Equal(1, r.Column);
    }

    [Fact]
    public void Unclosed_block_element_fails()
    {
        var r = Fails("<p>x</p>\n<div>\n<span>a</span>");
        Assert.Equal(2, r.Line);
    }

    [Theory]
    [InlineData("<div><!-- x </div>")]
    [InlineData("<div class=\"a></div>")]
    [InlineData("<script>var a;")]
    [InlineData("<div")]
    public void Unterminated_constructs_fail(string input) => Fails(input);

    [Fact]
    public void Crlf_stays_crlf_and_missing_final_newline_stays_missing()
    {
        Assert.Equal("<div>\r\n  <p>a</p>\r\n</div>\r\n", F("<div>\r\n<p>a</p>\r\n</div>\r\n", newLine: "\r\n"));
        Assert.Equal("<div>\n  <p>a</p>\n</div>", F("<div><p>a</p></div>"));
    }

    [Fact]
    public void Already_formatted_document_is_unchanged()
    {
        const string doc = "<!DOCTYPE html>\n<html lang=\"en\">\n  <head>\n    <meta charset=\"utf-8\">\n    <title>T</title>\n    <style>\n      a {\n        color: red;\n      }\n    </style>\n  </head>\n  <body>\n    <p>Hi <b>there</b></p>\n    <ul>\n      <li>a\n      <li>b\n    </ul>\n    <script>\n      f();\n    </script>\n  </body>\n</html>\n";
        Assert.Equal(doc, F(doc));
    }

    [Fact]
    public void Registered_for_html_aliases()
    {
        Assert.IsType<HtmlFormatter>(Formatters.BuiltInFor("html", FileKind.Text));
        Assert.IsType<HtmlFormatter>(Formatters.BuiltInFor("htm", FileKind.Text));
    }
}
