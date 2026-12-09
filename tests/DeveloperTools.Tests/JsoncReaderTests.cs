using System.Linq;
using DeveloperTools.Tools;
using Xunit;

namespace DeveloperTools.Tests;

public class JsoncReaderTests
{
    [Fact]
    public void Parses_comments_and_trailing_commas()
    {
        var text = "{\"a\": 1, // c\n \"b\": [true, null,], /* x */}";
        var r = JsoncReader.Parse(text);
        Assert.Null(r.Error);
        Assert.True(r.UsesTrailingCommas);
        var root = r.Root!;
        Assert.Equal(["a", "b"], root.Children.Select(c => c.Key!).ToArray());
        var a = root.Children[0];
        var b = root.Children[1];
        Assert.Equal([JsonNodeKind.True, JsonNodeKind.Null], b.Children.Select(c => c.Kind).ToArray());
        Assert.Equal("1", text.Substring(a.ValueStart, a.ValueLength));
        Assert.Equal("\"a\"", text.Substring(a.KeyStart, a.KeyLength));
    }

    [Fact]
    public void String_span_includes_quotes_and_escapes()
    {
        var text = "{\"s\": \"x\\\"y\"}";
        var s = JsoncReader.Parse(text).Root!.Children[0];
        Assert.Equal("\"x\\\"y\"", text.Substring(s.ValueStart, s.ValueLength));
    }

    [Fact]
    public void Paths_use_dot_or_bracket_form()
    {
        var r = JsoncReader.Parse("{\"a b\": {\"c\": [1]}}");
        var item = r.Root!.Children[0].Children[0].Children[0];
        Assert.Equal("$['a b'].c[0]", item.Path);
        Assert.Equal("$", r.Root.Path);
    }

    [Fact]
    public void Reports_error_line_and_column()
    {
        var r = JsoncReader.Parse("{\n  \"a\": }");
        Assert.NotNull(r.Error);
        Assert.Equal(2, r.Line);
        Assert.Equal(8, r.Column);
        Assert.Null(r.Root);
    }

    [Fact]
    public void Strict_json_has_no_trailing_commas()
    {
        var r = JsoncReader.Parse("{\"a\":[1,2]}");
        Assert.Null(r.Error);
        Assert.False(r.UsesTrailingCommas);
    }

    [Fact]
    public void Unterminated_block_comment_is_an_error()
    {
        var r = JsoncReader.Parse("{\"a\": 1 /* oops");
        Assert.NotNull(r.Error);
        Assert.Null(r.Root);
    }

    [Fact]
    public void Member_spans_cover_key_to_value_end_and_index_siblings()
    {
        var text = "{\"a\": 1, \"b\": [10, 20]}";
        var root = JsoncReader.Parse(text).Root!;
        var b = root.Children[1];
        Assert.Equal("\"b\": [10, 20]", text.Substring(b.MemberStart, b.MemberEnd - b.MemberStart));
        Assert.Equal(1, b.Index);
        Assert.Same(root, b.Parent);
        var item = b.Children[1];
        Assert.Equal("20", text.Substring(item.MemberStart, item.MemberEnd - item.MemberStart));
        Assert.Equal(-1, item.KeyStart);
        Assert.Equal(0, item.KeyLength);
        Assert.Null(item.Key);
        Assert.Equal(0, root.MemberStart);
        Assert.Equal(text.Length, root.MemberEnd);
    }

    [Fact]
    public void Decodes_names_and_numbers_and_unicode_escapes()
    {
        var r = JsoncReader.Parse("{\"\\u0041b\": -1.5e+3}");
        Assert.Null(r.Error);
        Assert.Equal("Ab", r.Root!.Children[0].Key);
        Assert.Equal(JsonNodeKind.Number, r.Root.Children[0].Kind);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("// only a comment")]
    [InlineData("/* only */")]
    [InlineData("\"unterminated")]
    [InlineData("\"bad \\u12")]
    [InlineData("{")]
    [InlineData("[1,")]
    [InlineData("{\"a\"")]
    [InlineData("{\"a\":")]
    [InlineData("[,1]")]
    [InlineData("[1 2]")]
    [InlineData("01")]
    [InlineData("-")]
    [InlineData("1.")]
    [InlineData("tru")]
    [InlineData("{} x")]
    [InlineData("/")]
    [InlineData("\"a\nb\"")]
    public void Malformed_input_reports_error_without_throwing(string text)
    {
        var r = JsoncReader.Parse(text);
        Assert.NotNull(r.Error);
        Assert.Null(r.Root);
        Assert.InRange(r.ErrorOffset, 0, text.Length);
        Assert.True(r.Line >= 1);
        Assert.True(r.Column >= 1);
    }

    [Fact]
    public void Deep_nesting_is_an_error_not_a_stack_overflow()
    {
        var text = new string('[', 100_000);
        var r = JsoncReader.Parse(text);
        Assert.NotNull(r.Error);
        Assert.Null(r.Root);
    }

    [Fact]
    public void Nesting_at_the_limit_is_accepted()
    {
        var text = new string('[', 512) + new string(']', 512);
        Assert.Null(JsoncReader.Parse(text).Error);
    }
}
