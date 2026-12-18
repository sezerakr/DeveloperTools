using System;
using System.Collections.Generic;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using DeveloperTools.Localization;
using DeveloperTools.Tools;

namespace DeveloperTools.ViewModels;

/// <summary>
/// One row of the editable JSON tree. Rows are reused across refreshes (matched by <see cref="Path"/>), so an edit
/// or a re-parse keeps expansion, selection and scroll position; children are built when first needed.
/// </summary>
public sealed partial class JsonEditNode : ObservableObject
{
    private const int MaxChildren = 500;

    private readonly HashSet<string> _expanded;
    private readonly bool _isMore;
    private List<JsonEditNode>? _children;
    private string _text;
    private bool _undecodable;

    internal JsonEditNode(JsonSpanNode span, string text, HashSet<string> expanded, bool isMore = false)
    {
        _expanded = expanded;
        _isMore = isMore;
        _text = text;
        Span = span;
        Path = isMore ? span.Path + "#more" : span.Path;
        _isExpanded = !isMore && expanded.Contains(Path);
        _name = "";
        _preview = "";
        _editText = "";
        _kindName = "";
        Update(span, text);
    }

    /// <summary>The node in the text it was read from; edits go through the view model, which finds it again by <see cref="Path"/>.</summary>
    public JsonSpanNode Span { get; private set; }

    public string Path { get; }

    /// <summary>"string", "number", "bool", "null", "container" or "more" (the "... n more" row); picks the value colour.</summary>
    [ObservableProperty] private string _kindName;

    /// <summary>The member name, "[i]" for array items, "$" for the root.</summary>
    [ObservableProperty] private string _name;

    /// <summary>Raw value text (trimmed) for primitives, "{n}" / "[n]" for containers.</summary>
    [ObservableProperty] private string _preview;

    /// <summary>What the value box starts with: a string without its quotes and escapes, other values as written.</summary>
    [ObservableProperty] private string _editText;

    /// <summary>The text of the inline box while a name or value is being edited.</summary>
    [ObservableProperty] private string _editBuffer = "";

    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _isEditingKey;
    [ObservableProperty] private bool _isEditingValue;
    [ObservableProperty] private bool _isInvalid;

    public bool IsMore => _isMore;
    public bool IsContainer => !_isMore && Span.Kind is JsonNodeKind.Object or JsonNodeKind.Array;
    public bool IsBool => !_isMore && Span.Kind is JsonNodeKind.True or JsonNodeKind.False;
    public bool HasMemberName => !_isMore && Span.KeyStart >= 0;
    /// <summary>Booleans toggle with a click and null changes through Change type; neither has an edit box.</summary>
    public bool CanEditValue => !_isMore && !IsContainer && !IsBool && !_undecodable && Span.Kind != JsonNodeKind.Null;

    public IReadOnlyList<JsonEditNode> Children => _children ??= Build(null);

    partial void OnIsExpandedChanged(bool value)
    {
        if (value) _expanded.Add(Path);
        else _expanded.Remove(Path);
    }

    internal void Update(JsonSpanNode span, string text)
    {
        Span = span;
        _text = text;
        if (_isMore)
        {
            var hidden = span.Children.Count - MaxChildren;
            Name = Loc.F("… {0} more", hidden);
            KindName = "more";
            return;
        }

        Name = span.Parent is null ? "$" : span.Key ?? "[" + span.Index + "]";
        switch (span.Kind)
        {
            case JsonNodeKind.Object:
            case JsonNodeKind.Array:
                var open = span.Kind == JsonNodeKind.Object ? "{" : "[";
                var close = span.Kind == JsonNodeKind.Object ? "}" : "]";
                Preview = open + span.Children.Count + close;
                KindName = "container";
                EditText = "";
                break;
            default:
                var raw = text.Substring(span.ValueStart, span.ValueLength);
                Preview = raw.Length > 120 ? raw[..118] + "…" + (span.Kind == JsonNodeKind.String ? "\"" : "") : raw;
                var decoded = span.Kind == JsonNodeKind.String ? Decode(raw) : raw;
                _undecodable = decoded is null;
                EditText = decoded ?? "";
                KindName = span.Kind switch
                {
                    JsonNodeKind.String => "string",
                    JsonNodeKind.Number => "number",
                    JsonNodeKind.Null => "null",
                    _ => "bool"
                };
                break;
        }
        OnPropertyChanged(nameof(IsContainer));
        OnPropertyChanged(nameof(IsBool));
        OnPropertyChanged(nameof(HasMemberName));
        OnPropertyChanged(nameof(CanEditValue));

        if (_children is not null)
        {
            var next = Build(_children);
            if (!SameNodes(_children, next))
            {
                _children = next;
                OnPropertyChanged(nameof(Children));
            }
        }
    }

    private List<JsonEditNode> Build(List<JsonEditNode>? previous)
    {
        var result = new List<JsonEditNode>();
        if (_isMore || Span.Kind is not (JsonNodeKind.Object or JsonNodeKind.Array))
            return result;

        Dictionary<string, JsonEditNode>? old = null;
        if (previous is not null)
        {
            old = new Dictionary<string, JsonEditNode>();
            foreach (var node in previous)
                old.TryAdd(node.Path, node);
        }

        var count = Math.Min(Span.Children.Count, MaxChildren);
        for (var i = 0; i < count; i++)
            result.Add(Reuse(old, Span.Children[i], false));
        if (Span.Children.Count > MaxChildren)
            result.Add(Reuse(old, Span, true));
        return result;
    }

    private JsonEditNode Reuse(Dictionary<string, JsonEditNode>? old, JsonSpanNode span, bool more)
    {
        if (old is not null && old.TryGetValue(more ? span.Path + "#more" : span.Path, out var node))
        {
            node.Update(span, _text);
            return node;
        }
        return new JsonEditNode(span, _text, _expanded, more);
    }

    private static bool SameNodes(List<JsonEditNode> a, List<JsonEditNode> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
            if (!ReferenceEquals(a[i], b[i])) return false;
        return true;
    }

    private static string? Decode(string raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            return doc.RootElement.GetString() ?? "";
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) // e.g. a lone surrogate escape
        {
            return null; // not readable as JSON text: left alone rather than rewritten
        }
    }
}

public enum JsonTreeClickAction { None, Toggle, EditName, EditValue }

/// <summary>
/// The editable JSON tree of the Files page. It never edits from stale spans: every edit re-parses the current text,
/// finds the node again by path and does nothing when the text is invalid or the path is gone. Edits go to
/// <c>apply</c> (one undo step in the editor) and touch only their own spot.
/// </summary>
public sealed partial class JsonTreeEditorViewModel(Func<string> getText, Action<TextEdit> apply) : ObservableObject
{
    private readonly HashSet<string> _expanded = [];
    private string? _lastText;
    private string? _selectedPath;
    private bool _started;
    private bool _refreshing;

    [ObservableProperty] private IReadOnlyList<JsonEditNode> _roots = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasError)), NotifyPropertyChangedFor(nameof(ErrorSummary))] private string? _error;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ErrorSummary))] private int _errorLine;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ErrorSummary))] private int _errorColumn;
    [ObservableProperty] private JsonEditNode? _selectedNode;

    /// <summary>
    /// What a left press on a row part ("KeyText" or "ValueText") does, by click count: a boolean toggles on the first
    /// click only (a double-click must not toggle again), a double-click edits a name or value.
    /// </summary>
    public static JsonTreeClickAction DecideClick(JsonEditNode node, string part, int clickCount, bool readOnly)
    {
        if (readOnly || node.IsMore)
            return JsonTreeClickAction.None;
        return part switch
        {
            "ValueText" when node.IsBool => clickCount == 1 ? JsonTreeClickAction.Toggle : JsonTreeClickAction.None,
            "ValueText" when node.CanEditValue && clickCount == 2 => JsonTreeClickAction.EditValue,
            "KeyText" when node.HasMemberName && clickCount == 2 => JsonTreeClickAction.EditName,
            _ => JsonTreeClickAction.None
        };
    }

    public bool HasError => Error is not null;

    public string ErrorSummary => Error is null ? "" : Loc.F("Line {0}, column {1}: {2}", ErrorLine, ErrorColumn, Error);

    partial void OnSelectedNodeChanged(JsonEditNode? value)
    {
        if (!_refreshing && value is { IsMore: false })
            _selectedPath = value.Path;
    }

    /// <summary>Forgets expansion and selection (another file was opened).</summary>
    public void Reset()
    {
        _expanded.Clear();
        _selectedPath = null;
        _started = false;
        _lastText = null;
        SelectedNode = null;
        Roots = []; // rows keep their own expansion and edit state: the next file starts from new ones
    }

    /// <summary>Re-parses the text. A parse error replaces the tree with <see cref="Error"/>; expansion and selection are kept by path.</summary>
    public void Refresh()
    {
        var text = getText();
        if (_lastText is not null && string.Equals(text, _lastText, StringComparison.Ordinal))
            return;
        _lastText = text;

        var result = JsoncReader.Parse(text);
        _refreshing = true;
        try
        {
            if (result.Root is not { } root)
            {
                Error = result.Error;
                ErrorLine = result.Line;
                ErrorColumn = result.Column;
                if (Roots.Count > 0) Roots = [];
                SelectedNode = null;
                return;
            }

            Error = null;
            if (!_started)
            {
                _started = true;
                _expanded.Add("$");
            }
            if (Roots.Count == 1)
                Roots[0].Update(root, text);
            else
                Roots = [new JsonEditNode(root, text, _expanded)];
            SelectedNode = _selectedPath is null ? null : FindNode(_selectedPath);
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>The row for a path, walking down through the rows built so far; null when there is none.</summary>
    public JsonEditNode? FindNode(string path)
    {
        IReadOnlyList<JsonEditNode> level = Roots;
        while (true)
        {
            JsonEditNode? next = null;
            foreach (var node in level)
            {
                if (node.IsMore || !IsPathPrefix(node.Path, path)) continue;
                if (node.Path.Length == path.Length) return node;
                next = node;
                break;
            }
            if (next is null) return null;
            level = next.Children;
        }
    }

    public bool TryEditValue(JsonSpanNode node, string input)
    {
        if (!Fresh(node, out var text, out var current) || !SameType(current.Kind, node.Kind))
            return false;
        if (current.Kind == JsonNodeKind.String)
        {
            var decoded = JsonEdits.DecodeString(text, current);
            if (decoded is null)
                return false; // not readable as text (lone surrogate escape): not edited here
            if (string.Equals(decoded, input, StringComparison.Ordinal))
                return true; // unchanged: re-quoting would rewrite escapes and non-ASCII characters
        }
        return JsonEdits.SetValue(current, input) is { } edit && Commit(text, edit);
    }

    /// <summary>Flips a boolean.</summary>
    public bool Toggle(JsonSpanNode node)
    {
        if (!Fresh(node, out var text, out var current) || current.Kind is not (JsonNodeKind.True or JsonNodeKind.False))
            return false;
        var flipped = JsonEdits.SetValue(current, current.Kind == JsonNodeKind.True ? "false" : "true");
        return flipped is { } edit && Commit(text, edit);
    }

    /// <summary>Renames a member; false for array items, the root and names a sibling already has.</summary>
    public bool Rename(JsonSpanNode node, string newName)
    {
        if (!Fresh(node, out var text, out var current) || current.KeyStart < 0 || current.Parent is not { } parent)
            return false;
        foreach (var sibling in parent.Children)
            if (!ReferenceEquals(sibling, current) && string.Equals(sibling.Key, newName, StringComparison.Ordinal))
                return false;
        if (string.Equals(current.Key, newName, StringComparison.Ordinal))
            return true;
        return Commit(text, JsonEdits.RenameKey(current, newName));
    }

    /// <summary>Adds a null entry to an object or array, after <paramref name="after"/> or at the end.</summary>
    public bool Add(JsonSpanNode container, JsonSpanNode? after)
    {
        if (!Fresh(container, out var text, out var current) || current.Kind is not (JsonNodeKind.Object or JsonNodeKind.Array))
            return false;
        JsonSpanNode? currentAfter = null;
        if (after is not null)
        {
            foreach (var child in current.Children)
                if (child.Path == after.Path) currentAfter = child;
            if (currentAfter is null) return false;
        }
        var edit = JsonEdits.Add(text, current, currentAfter, TextFileCodec.DominantLineEnding(text));
        var path = current.Path;
        if (!Commit(text, edit))
            return false;
        if (FindNode(path) is { } row)
            row.IsExpanded = true;
        return true;
    }

    public bool Delete(JsonSpanNode node)
    {
        if (!Fresh(node, out var text, out var current, out var trailingCommas) || current.Parent is null)
            return false;
        return Commit(text, JsonEdits.Delete(text, current, trailingCommas));
    }

    /// <summary>Replaces the value with the default of <paramref name="kind"/>; the same type leaves it alone.</summary>
    public bool ChangeType(JsonSpanNode node, JsonNodeKind kind)
    {
        if (!Fresh(node, out var text, out var current))
            return false;
        if (SameType(current.Kind, kind))
            return true;
        return Commit(text, JsonEdits.ChangeType(current, kind));
    }

    private bool Fresh(JsonSpanNode node, out string text, out JsonSpanNode current) =>
        Fresh(node, out text, out current, out _);

    /// <summary>Parses the text as it is now and finds the node again; on failure the tree is refreshed (showing the error) and nothing may be edited.</summary>
    private bool Fresh(JsonSpanNode node, out string text, out JsonSpanNode current, out bool trailingCommas)
    {
        text = getText();
        var result = JsoncReader.Parse(text);
        trailingCommas = result.UsesTrailingCommas;
        current = null!;
        if (result.Root is { } root && Locate(root, node.Path) is { } found)
        {
            current = found;
            return true;
        }
        Refresh();
        return false;
    }

    private bool Commit(string text, TextEdit edit)
    {
        if (text.AsSpan(edit.Offset, edit.Length).SequenceEqual(edit.Text))
            return true; // nothing to change
        apply(edit);
        var after = getText();
        if (string.Equals(after, text, StringComparison.Ordinal))
            return false; // refused (read-only file)
        Refresh();
        return true;
    }

    private static JsonSpanNode? Locate(JsonSpanNode root, string path)
    {
        var node = root;
        while (node.Path.Length != path.Length)
        {
            JsonSpanNode? next = null;
            foreach (var child in node.Children)
                if (IsPathPrefix(child.Path, path)) { next = child; break; }
            if (next is null) return null;
            node = next;
        }
        return node.Path == path ? node : null;
    }

    private static bool IsPathPrefix(string prefix, string path) =>
        path.StartsWith(prefix, StringComparison.Ordinal)
        && (path.Length == prefix.Length || path[prefix.Length] is '.' or '[');

    private static bool SameType(JsonNodeKind a, JsonNodeKind b) =>
        a == b || (a is JsonNodeKind.True or JsonNodeKind.False && b is JsonNodeKind.True or JsonNodeKind.False);
}
