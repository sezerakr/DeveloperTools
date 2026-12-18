using DeveloperTools.Tools;
using DeveloperTools.ViewModels;
using Xunit;

namespace DeveloperTools.Tests;

public class JsonTreeEditorTests
{
    /// <summary>A text buffer that applies the edits it is handed, like the editor does.</summary>
    sealed class Buffer(string text)
    {
        public string Text { get; set; } = text;
        public int Applied { get; private set; }

        public JsonTreeEditorViewModel NewEditor() => new(() => Text, edit =>
        {
            Applied++;
            Text = JsonEdits.Apply(Text, edit);
        });
    }

    static JsonEditNode Find(IEnumerable<JsonEditNode> level, string path)
    {
        foreach (var node in level)
        {
            if (node.Path == path) return node;
            if (path.StartsWith(node.Path, StringComparison.Ordinal))
                return Find(node.Children, path);
        }
        throw new InvalidOperationException("No node " + path);
    }

    [Fact]
    public void Edit_goes_through_apply_and_reparses()
    {
        var buffer = new Buffer("{\n  // keep\n  \"a\": 1,\n  \"b\": \"x\"\n}\n");
        var editor = buffer.NewEditor();
        editor.Refresh();

        var b = Find(editor.Roots, "$.b");
        Assert.True(editor.TryEditValue(b.Span, "y\"z"));

        Assert.Equal(1, buffer.Applied);
        Assert.Equal("{\n  // keep\n  \"a\": 1,\n  \"b\": \"y\\\"z\"\n}\n", buffer.Text);
        Assert.Null(editor.Error);
        Assert.Equal("\"y\\\"z\"", Find(editor.Roots, "$.b").Preview);
        Assert.False(editor.TryEditValue(Find(editor.Roots, "$.a").Span, "nope")); // invalid number: nothing applied
        Assert.Equal(1, buffer.Applied);
    }

    [Fact]
    public void Expansion_survives_edit()
    {
        var buffer = new Buffer("{\"a\": {\"x\": 1}, \"b\": 2}");
        var editor = buffer.NewEditor();
        editor.Refresh();
        Find(editor.Roots, "$.a").IsExpanded = true;

        Assert.True(editor.TryEditValue(Find(editor.Roots, "$.b").Span, "3"));
        Assert.Equal("{\"a\": {\"x\": 1}, \"b\": 3}", buffer.Text);
        Assert.True(Find(editor.Roots, "$.a").IsExpanded);

        buffer.Text = "{\"a\": {\"x\": 5}, \"b\": 3}"; // a format or typing, then the debounced refresh
        editor.Refresh();
        Assert.True(Find(editor.Roots, "$.a").IsExpanded);
        Assert.Equal("5", Find(editor.Roots, "$.a.x").Preview);
    }

    [Fact]
    public void Stale_tree_edit_is_ignored()
    {
        var buffer = new Buffer("{\"a\": 1, \"b\": 2}");
        var editor = buffer.NewEditor();
        editor.Refresh();
        var b = Find(editor.Roots, "$.b").Span;

        // The text moves under the tree: the path is found again in the new text, not at the old offsets.
        buffer.Text = "{\"zzzzzzzz\": 0, \"a\": 1, \"b\": 2}";
        Assert.True(editor.TryEditValue(b, "9"));
        Assert.Equal("{\"zzzzzzzz\": 0, \"a\": 1, \"b\": 9}", buffer.Text);

        // The path is gone.
        buffer.Text = "{\"a\": 1}";
        var applied = buffer.Applied;
        Assert.False(editor.TryEditValue(b, "7"));
        Assert.Equal(applied, buffer.Applied);
        Assert.Equal("{\"a\": 1}", buffer.Text);

        // The text is broken: the tree shows the error and nothing is applied.
        buffer.Text = "{\"a\": 1, \"b\": 2";
        Assert.False(editor.TryEditValue(b, "7"));
        Assert.Equal(applied, buffer.Applied);
        Assert.Equal("{\"a\": 1, \"b\": 2", buffer.Text);
        Assert.NotNull(editor.Error);
        Assert.Empty(editor.Roots);
        Assert.False(editor.Delete(b));
        Assert.False(editor.Rename(b, "c"));
        Assert.False(editor.ChangeType(b, JsonNodeKind.String));
        Assert.Equal(applied, buffer.Applied);
    }

    [Fact]
    public void Invalid_text_shows_error_not_tree()
    {
        var buffer = new Buffer("{\n  \"a\": 1,\n  \"b\": \n}");
        var editor = buffer.NewEditor();
        editor.Refresh();

        Assert.NotNull(editor.Error);
        Assert.Equal(4, editor.ErrorLine);
        Assert.Equal(1, editor.ErrorColumn);
        Assert.Empty(editor.Roots);

        buffer.Text = "{\"a\": 1}";
        editor.Refresh();
        Assert.Null(editor.Error);
        Assert.Single(editor.Roots);
    }

    [Fact]
    public void Rename_add_delete_and_change_type_edit_only_their_spot()
    {
        var buffer = new Buffer("{\r\n\t\"a\": 1, // one\r\n\t\"b\": [true]\r\n}");
        var editor = buffer.NewEditor();
        editor.Refresh();

        Assert.True(editor.Rename(Find(editor.Roots, "$.a").Span, "alpha"));
        Assert.Equal("{\r\n\t\"alpha\": 1, // one\r\n\t\"b\": [true]\r\n}", buffer.Text);
        Assert.False(editor.Rename(Find(editor.Roots, "$.b").Span, "alpha")); // duplicate key

        Assert.True(editor.Add(Find(editor.Roots, "$").Span, null));
        Assert.Equal("{\r\n\t\"alpha\": 1, // one\r\n\t\"b\": [true],\r\n\t\"newKey\": null\r\n}", buffer.Text);

        Assert.True(editor.ChangeType(Find(editor.Roots, "$.newKey").Span, JsonNodeKind.Number));
        Assert.True(editor.Delete(Find(editor.Roots, "$.b").Span));
        Assert.Equal("{\r\n\t\"alpha\": 1, // one\r\n\t\"newKey\": 0\r\n}", buffer.Text);
    }

    [Fact]
    public void Toggling_a_boolean_flips_it()
    {
        var buffer = new Buffer("[true]");
        var editor = buffer.NewEditor();
        editor.Refresh();
        Assert.True(editor.Toggle(Find(editor.Roots, "$[0]").Span));
        Assert.Equal("[false]", buffer.Text);
    }

    [Fact]
    public void Click_counts_decide_one_action()
    {
        var buffer = new Buffer("{\"flag\": true, \"n\": 1, \"o\": {}, \"z\": null}");
        var editor = buffer.NewEditor();
        editor.Refresh();
        var flag = Find(editor.Roots, "$.flag");
        var number = Find(editor.Roots, "$.n");
        var container = Find(editor.Roots, "$.o");

        Assert.Equal(JsonTreeClickAction.Toggle, JsonTreeEditorViewModel.DecideClick(flag, "ValueText", 1, false));
        Assert.Equal(JsonTreeClickAction.None, JsonTreeEditorViewModel.DecideClick(flag, "ValueText", 2, false));
        Assert.Equal(JsonTreeClickAction.None, JsonTreeEditorViewModel.DecideClick(flag, "ValueText", 3, false));
        Assert.Equal(JsonTreeClickAction.Toggle, JsonTreeEditorViewModel.DecideClick(flag, "ValueText", 1, false));
        Assert.Equal(JsonTreeClickAction.None, JsonTreeEditorViewModel.DecideClick(flag, "ValueText", 1, true));
        Assert.Equal(JsonTreeClickAction.EditName, JsonTreeEditorViewModel.DecideClick(flag, "KeyText", 2, false));

        Assert.Equal(JsonTreeClickAction.None, JsonTreeEditorViewModel.DecideClick(number, "ValueText", 1, false));
        Assert.Equal(JsonTreeClickAction.EditValue, JsonTreeEditorViewModel.DecideClick(number, "ValueText", 2, false));
        Assert.Equal(JsonTreeClickAction.EditName, JsonTreeEditorViewModel.DecideClick(container, "KeyText", 2, false));
        Assert.Equal(JsonTreeClickAction.None, JsonTreeEditorViewModel.DecideClick(container, "KeyText", 1, false));
        Assert.Equal(JsonTreeClickAction.None, JsonTreeEditorViewModel.DecideClick(container, "ValueText", 2, false));
        Assert.Equal(JsonTreeClickAction.None, JsonTreeEditorViewModel.DecideClick(Find(editor.Roots, "$.z"), "ValueText", 2, false));
        Assert.Equal(JsonTreeClickAction.None, JsonTreeEditorViewModel.DecideClick(Find(editor.Roots, "$"), "KeyText", 2, false)); // the root has no name
    }

    [Fact]
    public void Reset_gives_the_next_file_fresh_rows()
    {
        var buffer = new Buffer("{\"a\": {\"x\": 1}}");
        var editor = buffer.NewEditor();
        editor.Refresh();
        Find(editor.Roots, "$.a").IsExpanded = true;

        buffer.Text = "{\"a\": {\"y\": 2}}"; // another file with the same paths
        editor.Reset();
        editor.Refresh();

        Assert.False(Find(editor.Roots, "$.a").IsExpanded);
        Assert.True(Find(editor.Roots, "$").IsExpanded);
        Assert.Null(editor.SelectedNode);
    }

    [Fact]
    public void Unchanged_string_or_key_applies_no_edit()
    {
        var buffer = new Buffer("{\"caf\u00e9\": \"caf\u00e9 \\/ x\", \"b\": \"\\u00e9\"}");
        buffer.Text = buffer.Text.Replace("\\u00e9", "\u00e9"); // literal é in the key and first value, a \/ escape kept
        var raw = buffer.Text;
        var editor = buffer.NewEditor();
        editor.Refresh();

        var value = Find(editor.Roots, "$['caf\u00e9']");
        Assert.Equal("caf\u00e9 / x", value.EditText);
        Assert.True(editor.TryEditValue(value.Span, value.EditText));
        Assert.True(editor.Rename(value.Span, "caf\u00e9"));
        Assert.Equal(0, buffer.Applied);
        Assert.Equal(raw, buffer.Text);

        Assert.True(editor.TryEditValue(value.Span, "changed"));
        Assert.Equal(1, buffer.Applied);
    }

    [Fact]
    public void Lone_surrogate_escape_does_not_throw_and_is_not_editable()
    {
        var buffer = new Buffer("{\"a\": \"\\ud800\"}");
        var raw = buffer.Text;
        var editor = buffer.NewEditor();
        editor.Refresh();

        var a = Find(editor.Roots, "$.a");
        Assert.False(a.CanEditValue);
        Assert.False(editor.TryEditValue(a.Span, "x"));
        Assert.Equal(0, buffer.Applied);
        Assert.Equal(raw, buffer.Text);
    }
}
