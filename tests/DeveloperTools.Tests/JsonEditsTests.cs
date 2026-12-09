using System;
using System.Collections.Generic;
using DeveloperTools.Tools;
using Xunit;

namespace DeveloperTools.Tests;

public class JsonEditsTests
{
    static JsonSpanNode Parse(string text)
    {
        var r = JsoncReader.Parse(text);
        Assert.Null(r.Error);
        return r.Root!;
    }

    static JsonSpanNode Find(JsonSpanNode root, string path) =>
        TryFind(root, path) ?? throw new InvalidOperationException("No node at " + path);

    static JsonSpanNode? TryFind(JsonSpanNode node, string path)
    {
        if (node.Path == path) return node;
        foreach (var child in node.Children)
        {
            var found = TryFind(child, path);
            if (found is not null) return found;
        }
        return null;
    }

    static string Set(string text, string path, string input)
    {
        var edit = JsonEdits.SetValue(Find(Parse(text), path), input);
        Assert.NotNull(edit);
        return JsonEdits.Apply(text, edit.Value);
    }

    static string Delete(string text, string path, bool trailingCommas = false) =>
        JsonEdits.Apply(text, JsonEdits.Delete(text, Find(Parse(text), path), trailingCommas));

    static string AddAfter(string text, string containerPath, string? afterPath, string lineEnding = "\n")
    {
        var root = Parse(text);
        var container = Find(root, containerPath);
        var after = afterPath is null ? null : Find(root, afterPath);
        return JsonEdits.Apply(text, JsonEdits.Add(text, container, after, lineEnding));
    }

    // ---- SetValue ----

    [Fact]
    public void String_stays_string()
    {
        Assert.Equal("{\"v\": \"2\"}", Set("{\"v\": \"1\"}", "$.v", "2"));
        Assert.Equal("{\"v\": \"null\"}", Set("{\"v\": \"1\"}", "$.v", "null"));
        Assert.Equal("{\"v\": \"a\\\"b\"}", Set("{\"v\": \"1\"}", "$.v", "a\"b"));
    }

    [Fact]
    public void String_escapes_backslash_and_control_chars_but_keeps_non_ascii()
    {
        Assert.Equal("{\"v\": \"c:\\\\x\\n\\t\\u0001 ğüş €\"}", Set("{\"v\": \"\"}", "$.v", "c:\\x\n\t\u0001 ğüş €"));
    }

    [Fact]
    public void Number_requires_number()
    {
        var n = Find(Parse("{\"n\": 1}"), "$.n");
        Assert.Null(JsonEdits.SetValue(n, "abc"));
        Assert.Equal("{\"n\": 3.5}", Set("{\"n\": 1}", "$.n", "3.5"));
    }

    [Theory]
    [InlineData("+1")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("01")]
    [InlineData("1.")]
    [InlineData(".5")]
    [InlineData("1e")]
    [InlineData("0x10")]
    [InlineData("1,5")]
    [InlineData("")]
    public void Number_rejects_non_json_numbers(string input)
    {
        Assert.Null(JsonEdits.SetValue(Find(Parse("{\"n\": 1}"), "$.n"), input));
    }

    [Theory]
    [InlineData("-0.5e+10")]
    [InlineData("0")]
    [InlineData("-12")]
    [InlineData("1E-3")]
    public void Number_accepts_json_numbers_verbatim(string input)
    {
        Assert.Equal("{\"n\": " + input + "}", Set("{\"n\": 1}", "$.n", input));
    }

    [Fact]
    public void Bool_accepts_true_false_only()
    {
        Assert.Equal("{\"b\": false}", Set("{\"b\": true}", "$.b", "false"));
        Assert.Null(JsonEdits.SetValue(Find(Parse("{\"b\": true}"), "$.b"), "yes"));
    }

    [Fact]
    public void Containers_and_null_take_no_typed_value()
    {
        var root = Parse("{\"o\": {}, \"a\": [], \"z\": null}");
        Assert.Null(JsonEdits.SetValue(Find(root, "$.o"), "{}"));
        Assert.Null(JsonEdits.SetValue(Find(root, "$.a"), "[]"));
        Assert.Null(JsonEdits.SetValue(Find(root, "$.z"), "1"));
    }

    // ---- RenameKey ----

    [Fact]
    public void Rename_key_escapes()
    {
        var text = "{\"a\": 1}";
        var edit = JsonEdits.RenameKey(Find(Parse(text), "$.a"), "x \"y\"");
        Assert.Equal("{\"x \\\"y\\\"\": 1}", JsonEdits.Apply(text, edit));
    }

    [Fact]
    public void Rename_without_key_throws()
    {
        var root = Parse("[1]");
        Assert.Throws<ArgumentException>(() => JsonEdits.RenameKey(root.Children[0], "x"));
        Assert.Throws<ArgumentException>(() => JsonEdits.RenameKey(root, "x"));
    }

    // ---- Delete ----

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Delete_middle_member_removes_its_line(string le)
    {
        var text = "{\n  \"a\": 1,\n  \"b\": 2,\n  \"c\": 3\n}".Replace("\n", le);
        Assert.Equal("{\n  \"a\": 1,\n  \"c\": 3\n}".Replace("\n", le), Delete(text, "$.b"));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Delete_last_member_removes_previous_comma(string le)
    {
        var text = "{\n  \"a\": 1,\n  \"b\": 2,\n  \"c\": 3\n}".Replace("\n", le);
        Assert.Equal("{\n  \"a\": 1,\n  \"b\": 2\n}".Replace("\n", le), Delete(text, "$.c"));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Delete_first_member_removes_its_comma(string le)
    {
        var text = "{\n  \"a\": 1,\n  \"b\": 2,\n  \"c\": 3\n}".Replace("\n", le);
        Assert.Equal("{\n  \"b\": 2,\n  \"c\": 3\n}".Replace("\n", le), Delete(text, "$.a"));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Delete_keeps_comment_above_removes_same_line_comment(string le)
    {
        var text = "{\n  // keep\n  \"a\": 1, // drop\n  \"b\": 2\n}".Replace("\n", le);
        Assert.Equal("{\n  // keep\n  \"b\": 2\n}".Replace("\n", le), Delete(text, "$.a"));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Delete_handles_comment_between_value_and_comma(string le)
    {
        var text = "{\n  \"a\": 1 /*x*/,\n  \"b\": 2\n}".Replace("\n", le);
        Assert.Equal("{\n  \"b\": 2\n}".Replace("\n", le), Delete(text, "$.a"));
        Assert.Equal("{\"b\": 2}", Delete("{\"a\": 1 /*x*/, \"b\": 2}", "$.a"));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Delete_last_keeps_comments_around_previous_comma(string le)
    {
        var text = "{\n  \"a\": 1 /*x*/, // about a\n  // above b\n  \"b\": 2\n}".Replace("\n", le);
        Assert.Equal("{\n  \"a\": 1 /*x*/ // about a\n  // above b\n}".Replace("\n", le), Delete(text, "$.b"));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Delete_multi_line_value_removes_all_its_lines(string le)
    {
        var text = "{\n  \"o\": {\n    \"x\": 1\n  },\n  \"b\": 2\n}".Replace("\n", le);
        Assert.Equal("{\n  \"b\": 2\n}".Replace("\n", le), Delete(text, "$.o"));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Delete_last_keeps_previous_comma_when_file_uses_trailing_commas(string le)
    {
        var text = "{\n  \"a\": 1,\n  \"b\": 2,\n}".Replace("\n", le);
        Assert.Equal("{\n  \"a\": 1,\n}".Replace("\n", le), Delete(text, "$.b", trailingCommas: true));
        var strict = "{\n  \"a\": 1,\n  \"b\": 2\n}".Replace("\n", le);
        Assert.Equal("{\n  \"a\": 1,\n}".Replace("\n", le), Delete(strict, "$.b", trailingCommas: true));
    }

    [Fact]
    public void Delete_in_single_line_array()
    {
        Assert.Equal("[1, 3]", Delete("[1, 2, 3]", "$[1]"));
        Assert.Equal("[2, 3]", Delete("[1, 2, 3]", "$[0]"));
        Assert.Equal("[1, 2]", Delete("[1, 2, 3]", "$[2]"));
        Assert.Equal("[1,2]", Delete("[1,2,3]", "$[2]"));
        Assert.Equal("[1, 2,]", Delete("[1, 2, 3,]", "$[2]", trailingCommas: true));
    }

    [Theory]
    [InlineData("{\"a\": 1}", "{}")]
    [InlineData("{ \"a\": 1 }", "{}")]
    [InlineData("{\n  \"a\": 1\n}", "{}")]
    [InlineData("{\r\n  \"a\": 1\r\n}", "{}")]
    [InlineData("[\n  1,\n]", "[]")]
    public void Delete_only_member_leaves_empty_container(string text, string expected)
    {
        var path = text.StartsWith('[') ? "$[0]" : "$.a";
        Assert.Equal(expected, Delete(text, path, trailingCommas: text.Contains(",\n")));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Delete_only_member_keeps_comments_inside(string le)
    {
        var text = "{\n  // keep\n  \"a\": 1 // drop\n}".Replace("\n", le);
        Assert.Equal("{\n  // keep\n}".Replace("\n", le), Delete(text, "$.a"));
    }

    [Fact]
    public void Delete_nested_only_member_collapses_to_empty_braces()
    {
        var text = "{\n  \"x\": {\n    \"a\": 1\n  }\n}";
        Assert.Equal("{\n  \"x\": {}\n}", Delete(text, "$.x.a"));
    }

    [Fact]
    public void Delete_root_throws()
    {
        var text = "{}";
        Assert.Throws<ArgumentException>(() => JsonEdits.Delete(text, Parse(text), false));
    }

    // ---- Add ----

    [Fact]
    public void Add_copies_sibling_indentation()
    {
        Assert.Equal("{\n  \"a\": 1,\n  \"newKey\": null\n}", AddAfter("{\n  \"a\": 1\n}", "$", "$.a"));
        Assert.Equal("{\"a\": 1, \"newKey\": null}", AddAfter("{\"a\": 1}", "$", "$.a"));
        Assert.Equal("{\r\n  \"newKey\": null\r\n}", AddAfter("{}", "$", null, "\r\n"));
        Assert.Equal("[1, 2, null]", AddAfter("[1, 2]", "$", "$[1]"));
        Assert.Equal("{\"newKey\": 1, \"newKey2\": null}", AddAfter("{\"newKey\": 1}", "$", "$.newKey"));
        Assert.Equal("{\"newKey\": 1, \"newKey2\": 2, \"newKey3\": null}",
            AddAfter("{\"newKey\": 1, \"newKey2\": 2}", "$", null));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Add_after_middle_member_goes_on_its_own_line(string le)
    {
        var text = "{\n    \"a\": 1, // about a\n    \"b\": 2\n}".Replace("\n", le);
        Assert.Equal("{\n    \"a\": 1, // about a\n    \"newKey\": null,\n    \"b\": 2\n}".Replace("\n", le),
            AddAfter(text, "$", "$.a", le));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Add_at_end_keeps_same_line_comment_on_previous_member(string le)
    {
        var text = "{\n  \"a\": 1 // about a\n}".Replace("\n", le);
        Assert.Equal("{\n  \"a\": 1, // about a\n  \"newKey\": null\n}".Replace("\n", le), AddAfter(text, "$", null, le));
    }

    [Fact]
    public void Add_keeps_trailing_comma_style()
    {
        Assert.Equal("[\n  1,\n  null,\n]", AddAfter("[\n  1,\n]", "$", null));
        Assert.Equal("[1, 2, null,]", AddAfter("[1, 2,]", "$", null));
    }

    [Fact]
    public void Add_copies_compact_separators()
    {
        Assert.Equal("{\"a\":1,\"b\":2,\"newKey\":null}", AddAfter("{\"a\":1,\"b\":2}", "$", null));
        Assert.Equal("[1,null,2]", AddAfter("[1,2]", "$", "$[0]"));
    }

    [Fact]
    public void Add_to_empty_nested_container_indents_from_parent_line()
    {
        var text = "{\n  \"x\": [],\n  \"y\": 1\n}";
        Assert.Equal("{\n  \"x\": [\n    null\n  ],\n  \"y\": 1\n}", AddAfter(text, "$.x", null));
    }

    [Fact]
    public void Add_rejects_non_container_or_foreign_after()
    {
        var text = "{\"a\": 1, \"b\": [2]}";
        var root = Parse(text);
        Assert.Throws<ArgumentException>(() => JsonEdits.Add(text, Find(root, "$.a"), null, "\n"));
        Assert.Throws<ArgumentException>(() => JsonEdits.Add(text, root, Find(root, "$.b[0]"), "\n"));
    }

    // ---- ChangeType ----

    [Fact]
    public void Change_type_writes_default()
    {
        var text = "{\"v\": \"x\"}";
        var v = Find(Parse(text), "$.v");
        Assert.Equal("{\"v\": 0}", JsonEdits.Apply(text, JsonEdits.ChangeType(v, JsonNodeKind.Number)));
        Assert.Equal("{\"v\": []}", JsonEdits.Apply(text, JsonEdits.ChangeType(v, JsonNodeKind.Array)));
        Assert.Equal("{\"v\": {}}", JsonEdits.Apply(text, JsonEdits.ChangeType(v, JsonNodeKind.Object)));
        Assert.Equal("{\"v\": \"\"}", JsonEdits.Apply(text, JsonEdits.ChangeType(v, JsonNodeKind.String)));
        Assert.Equal("{\"v\": false}", JsonEdits.Apply(text, JsonEdits.ChangeType(v, JsonNodeKind.True)));
        Assert.Equal("{\"v\": false}", JsonEdits.Apply(text, JsonEdits.ChangeType(v, JsonNodeKind.False)));
        Assert.Equal("{\"v\": null}", JsonEdits.Apply(text, JsonEdits.ChangeType(v, JsonNodeKind.Null)));
    }

    // ---- Formatting guarantee ----

    const string Doc =
        "// header comment\r\n" +
        "{\r\n" +
        "  /* block above name */\r\n" +
        "  \"name\": \"demo\", // name comment\r\n" +
        "  \"count\": 3,\r\n" +
        "  // above list\r\n" +
        "  \"list\": [\r\n" +
        "    1, // one\r\n" +
        "    2,\r\n" +
        "    3 /* three */\r\n" +
        "  ],\r\n" +
        "  \"nested\": {\r\n" +
        "    \"deep\": true // deep comment\r\n" +
        "  },\r\n" +
        "  \"last\": null\r\n" +
        "}\r\n" +
        "// footer comment\r\n";

    static readonly string[] DocComments =
    [
        "// header comment", "/* block above name */", "// name comment", "// above list", "// one",
        "/* three */", "// deep comment", "// footer comment",
    ];

    public static IEnumerable<object[]> EditsOnDoc()
    {
        yield return ["set string", (Func<string, JsonSpanNode, TextEdit>)((_, r) => JsonEdits.SetValue(Find(r, "$.name"), "new \"value\"")!.Value), 1, 0];
        yield return ["set number", (Func<string, JsonSpanNode, TextEdit>)((_, r) => JsonEdits.SetValue(Find(r, "$.count"), "42")!.Value), 1, 0];
        yield return ["set item", (Func<string, JsonSpanNode, TextEdit>)((_, r) => JsonEdits.SetValue(Find(r, "$.list[2]"), "-7.5")!.Value), 1, 0];
        yield return ["set bool", (Func<string, JsonSpanNode, TextEdit>)((_, r) => JsonEdits.SetValue(Find(r, "$.nested.deep"), "false")!.Value), 1, 0];
        yield return ["rename", (Func<string, JsonSpanNode, TextEdit>)((_, r) => JsonEdits.RenameKey(Find(r, "$.count"), "total")), 1, 0];
        yield return ["change type", (Func<string, JsonSpanNode, TextEdit>)((_, r) => JsonEdits.ChangeType(Find(r, "$.last"), JsonNodeKind.Object)), 1, 0];
        yield return ["add after name", (Func<string, JsonSpanNode, TextEdit>)((t, r) => JsonEdits.Add(t, r, Find(r, "$.name"), "\r\n")), 1, 1];
        yield return ["add to list", (Func<string, JsonSpanNode, TextEdit>)((t, r) => JsonEdits.Add(t, Find(r, "$.list"), null, "\r\n")), 1, 1];
        yield return ["add to nested", (Func<string, JsonSpanNode, TextEdit>)((t, r) => JsonEdits.Add(t, Find(r, "$.nested"), null, "\r\n")), 1, 1];
        yield return ["delete count", (Func<string, JsonSpanNode, TextEdit>)((t, r) => JsonEdits.Delete(t, Find(r, "$.count"), false)), 1, -1];
        yield return ["delete list item", (Func<string, JsonSpanNode, TextEdit>)((t, r) => JsonEdits.Delete(t, Find(r, "$.list[1]"), false)), 1, -1];
        yield return ["delete last", (Func<string, JsonSpanNode, TextEdit>)((t, r) => JsonEdits.Delete(t, Find(r, "$.last"), false)), 2, -1];
    }

    [Theory]
    [MemberData(nameof(EditsOnDoc))]
    public void Comments_elsewhere_survive_every_edit(string name, Func<string, JsonSpanNode, TextEdit> makeEdit, int touchedLines, int lineDelta)
    {
        var edit = makeEdit(Doc, Parse(Doc));
        var result = JsonEdits.Apply(Doc, edit);

        // Still valid JSONC, still CRLF everywhere.
        Assert.Null(JsoncReader.Parse(result).Error);
        Assert.DoesNotContain("\n", result.Replace("\r\n", ""));
        Assert.DoesNotContain("\r", result.Replace("\r\n", ""));

        // Every line is byte-identical except the edited ones: a common prefix and suffix of whole lines
        // cover all but `touchedLines` original lines, and only the expected number of lines appears or goes.
        var before = Doc.Split("\r\n");
        var after = result.Split("\r\n");
        Assert.Equal(before.Length + lineDelta, after.Length);
        var prefix = 0;
        while (prefix < before.Length && prefix < after.Length && before[prefix] == after[prefix]) prefix++;
        var suffix = 0;
        while (suffix < before.Length - prefix && suffix < after.Length - prefix &&
               before[^(suffix + 1)] == after[^(suffix + 1)]) suffix++;
        var changedOriginal = before.Length - prefix - suffix;
        Assert.True(changedOriginal <= touchedLines,
            $"{name}: {changedOriginal} original lines changed (allowed {touchedLines}):\n{result}");

        // Every comment is still there, exactly once.
        foreach (var comment in DocComments)
            Assert.Equal(2, result.Split(comment).Length);
    }
}
