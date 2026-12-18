using DeveloperTools.Tools;
using DeveloperTools.Tools.Formatting;
using Xunit;

namespace DeveloperTools.Tests;

public class XmlFormatterTests
{
    static string F(string input, string indent = "  ", string newLine = "\n")
    {
        var r = new XmlFormatter().Format(input, new FormatOptions(indent, newLine));
        Assert.True(r.IsOk, r.Error);
        Assert.True(FormatCore.OnlyWhitespaceChanged(input, r.Text!));
        var again = new XmlFormatter().Format(r.Text!, new FormatOptions(indent, newLine));
        Assert.Equal(r.Text, again.Text);
        return r.Text!;
    }

    static FormatResult Fails(string input)
    {
        var r = new XmlFormatter().Format(input, new FormatOptions("  ", "\n"));
        Assert.False(r.IsOk);
        Assert.Null(r.Text);
        return r;
    }

    [Fact]
    public void Elements_one_per_line_children_indented() =>
        Assert.Equal("<a>\n  <b>\n    <c/>\n  </b>\n  <d>x</d>\n</a>", F("<a><b><c/></b><d>x</d></a>"));

    [Fact]
    public void Text_only_element_stays_on_one_line() =>
        Assert.Equal("<Project>\n  <PropertyGroup>\n    <Version>1.4.0</Version>\n  </PropertyGroup>\n</Project>",
            F("<Project><PropertyGroup><Version>1.4.0</Version></PropertyGroup></Project>"));

    [Fact]
    public void Whitespace_only_element_collapses()
    {
        Assert.Equal("<a>\n  <b></b>\n</a>", F("<a><b>\n   </b></a>"));
    }

    [Fact]
    public void Mixed_content_copied()
    {
        Assert.Equal("<doc>\n  <p>Hello <b>big</b>   world</p>\n</doc>", F("<doc><p>Hello <b>big</b>   world</p></doc>"));
        Assert.Equal("<doc>\n  <p>a  \n   <b>x</b>\n  b</p>\n</doc>", F("<doc>\n<p>a  \n   <b>x</b>\n  b</p>\n</doc>"));
    }

    [Fact]
    public void Xml_space_preserve_copied() =>
        Assert.Equal("<a>\n  <b xml:space=\"preserve\">  <c/>\n  </b>\n</a>", F("<a><b xml:space=\"preserve\">  <c/>\n  </b></a>"));

    [Fact]
    public void Comments_cdata_pi_kept() =>
        Assert.Equal(
            "<?xml version=\"1.0\"?>\n<!-- c -->\n<a>\n  <!--  multi  \n   line  -->\n  <b/>\n  <d><![CDATA[ x < y\n  z ]]></d>\n</a>",
            F("<?xml version=\"1.0\"?>\n<!-- c -->\n<a>\n<!--  multi  \n   line  -->\n<b/>\n<d><![CDATA[ x < y\n  z ]]></d>\n</a>"));

    [Fact]
    public void Attributes_as_written() =>
        Assert.Equal("<a>\n  <b x=\"1\"\n     y=\"2\"  z='3 > 4'/>\n</a>", F("<a>\n<b x=\"1\"\n     y=\"2\"  z='3 > 4'/>\n</a>"));

    [Fact]
    public void Doctype_with_internal_subset_kept() =>
        Assert.Equal("<!DOCTYPE a [\n  <!ENTITY e \"x>y\">\n]>\n<a/>", F("<!DOCTYPE a [\n  <!ENTITY e \"x>y\">\n]>\n<a/>"));

    [Fact]
    public void Blank_line_between_children_kept_once() =>
        Assert.Equal("<a>\n  <b/>\n\n  <c/>\n</a>", F("<a><b/>\n\n\n\n<c/></a>"));

    [Fact]
    public void Names_are_case_sensitive()
    {
        Assert.Equal("<A>\n  <a/>\n</A>", F("<A><a/></A>"));
        Fails("<A></a>");
    }

    [Fact]
    public void Unclosed_element_fails()
    {
        var r = Fails("<a>\n  <b>\n</a>");
        Assert.Equal(2, r.Line);
        Assert.Equal(3, r.Column);
    }

    [Fact]
    public void Unclosed_at_end_of_file_fails() => Assert.Equal(1, Fails("<a>").Line);

    [Fact]
    public void Stray_closing_tag_fails_with_line()
    {
        var r = Fails("<a/>\n\n</b>");
        Assert.Equal(3, r.Line);
        Assert.Equal(1, r.Column);
    }

    [Theory]
    [InlineData("<a><!-- x </a>")]
    [InlineData("<a><![CDATA[ x </a>")]
    [InlineData("<?pi x <a/>")]
    [InlineData("<a b=\"x></a>")]
    [InlineData("<a")]
    public void Unterminated_constructs_fail(string input) => Fails(input);

    [Fact]
    public void Crlf_stays_crlf_and_missing_final_newline_stays_missing()
    {
        Assert.Equal("<a>\r\n  <b/>\r\n</a>\r\n", F("<a>\r\n<b/>\r\n</a>\r\n", newLine: "\r\n"));
        Assert.Equal("<a>\n  <b/>\n</a>", F("<a>\n<b/>\n</a>"));
        Assert.Equal("<a>\n  <b/>\n</a>\n", F("<a><b/></a>\n"));
    }

    [Fact]
    public void Already_formatted_document_is_unchanged()
    {
        const string doc = "<?xml version=\"1.0\"?>\n<Project Sdk=\"X\">\n  <!-- c -->\n  <PropertyGroup>\n    <A>1</A>\n\n    <B>2</B>\n  </PropertyGroup>\n</Project>\n";
        Assert.Equal(doc, F(doc));
    }

    [Fact]
    public void Tab_indent_used()
    {
        Assert.Equal("<a>\n\t<b/>\n</a>", F("<a><b/></a>", "\t"));
    }

    [Fact]
    public void Registered_for_xml_alias() =>
        Assert.IsType<XmlFormatter>(Formatters.BuiltInFor("xml", FileKind.Text));
}
