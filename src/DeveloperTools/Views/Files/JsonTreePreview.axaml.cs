using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeveloperTools.Tools;
using DeveloperTools.ViewModels;

namespace DeveloperTools.Views.Files;

/// <summary>
/// The open JSON/JSONC file as a tree that can be edited in place: double-click or F2 edits a name or value
/// (Enter commits, Esc cancels, invalid input keeps the box open with a red outline), a click toggles a boolean,
/// the context menu adds, deletes and changes types. Every change goes through <see cref="FilesPageViewModel.ApplyEdit"/>
/// (one undo step); the tree re-parses 250 ms after the text changes.
/// </summary>
public partial class JsonTreePreview : UserControl
{
    private readonly FilesPageViewModel _files;
    private readonly Action<int, int> _goToError;
    private readonly JsonTreeEditorViewModel _editor;
    private readonly DispatcherTimer _timer;
    private JsonEditNode? _editing;
    private string? _shownPath;
    private bool _isActive;
    private bool _stale = true;

    /// <summary>Only for the XAML loader's constructor check; the page always passes its view model.</summary>
    public JsonTreePreview() => throw new NotSupportedException("Use the constructor that takes the page's view model.");

    /// <param name="files">The page's view model: the document, edits and read-only state.</param>
    /// <param name="goToError">Moves the editor caret to a 1-based line and column.</param>
    public JsonTreePreview(FilesPageViewModel files, Action<int, int> goToError)
    {
        _files = files;
        _goToError = goToError;
        _editor = new JsonTreeEditorViewModel(() => files.Document.Text, files.ApplyEdit);
        InitializeComponent();
        DataContext = _editor;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            Refresh();
        };
        files.Document.TextChanged += (_, _) => Invalidate(debounce: true);
        files.DocumentLoaded += (_, _) =>
        {
            if (files.CurrentFilePath != _shownPath)
            {
                _shownPath = files.CurrentFilePath;
                CancelEdit();
                _editor.Reset();
            }
            Invalidate(debounce: false);
        };

        GoToErrorButton.Click += (_, _) => _goToError(_editor.ErrorLine, _editor.ErrorColumn);
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        Tree.AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        Tree.AddHandler(LostFocusEvent, OnLostFocus);
        Tree.AddHandler(TextBox.TextChangedEvent, OnTextChanged);

        Menu.Opening += (_, _) => UpdateMenu();
        MenuEdit.Click += (_, _) => BeginDefaultEdit();
        MenuAdd.Click += (_, _) => AddEntry();
        MenuDelete.Click += (_, _) => DeleteSelected();
        TypeString.Click += (_, _) => ChangeType(JsonNodeKind.String);
        TypeNumber.Click += (_, _) => ChangeType(JsonNodeKind.Number);
        TypeBool.Click += (_, _) => ChangeType(JsonNodeKind.False);
        TypeNull.Click += (_, _) => ChangeType(JsonNodeKind.Null);
        TypeObject.Click += (_, _) => ChangeType(JsonNodeKind.Object);
        TypeArray.Click += (_, _) => ChangeType(JsonNodeKind.Array);
    }

    /// <summary>Set by the page while this preview is on screen; a hidden one only remembers that it is out of date.</summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            _isActive = value;
            if (value && _stale)
                Refresh();
        }
    }

    private void Invalidate(bool debounce)
    {
        _stale = true;
        _timer.Stop();
        if (!_isActive)
            return;
        if (debounce)
            _timer.Start();
        else
            Refresh();
    }

    private void Refresh()
    {
        _stale = false;
        _editor.Refresh();
    }

    // ------------------------------------------------------------------ inline editing

    private void BeginEdit(JsonEditNode node, bool name)
    {
        if (_files.IsReadOnly || node.IsMore)
            return;
        if (name ? !node.HasMemberName : !node.CanEditValue)
            return;
        CancelEdit();
        node.IsInvalid = false;
        if (name)
        {
            node.EditBuffer = node.Span.Key ?? "";
            node.IsEditingKey = true;
        }
        else
        {
            node.EditBuffer = node.EditText;
            node.IsEditingValue = true;
        }
        _editing = node;

        // The box appears with the next layout pass: focus it with everything selected.
        Dispatcher.UIThread.Post(() =>
        {
            var box = Tree.TreeContainerFromItem(node)?.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(t => t.IsVisible && t.Classes.Contains("treeedit"));
            box?.Focus();
            box?.SelectAll();
        }, DispatcherPriority.Background);
    }

    private void BeginDefaultEdit()
    {
        if (_editor.SelectedNode is not { } node)
            return;
        BeginEdit(node, name: !node.CanEditValue);
    }

    private void CommitEdit()
    {
        if (_editing is not { } node)
            return;
        var ok = node.IsEditingKey
            ? _editor.Rename(node.Span, node.EditBuffer)
            : _editor.TryEditValue(node.Span, node.EditBuffer);
        if (ok)
        {
            CancelEdit();
            Tree.Focus();
        }
        else
            node.IsInvalid = true; // the box stays open
    }

    private void CancelEdit()
    {
        if (_editing is not { } node)
            return;
        _editing = null;
        node.IsEditingKey = false;
        node.IsEditingValue = false;
        node.IsInvalid = false;
    }

    private static JsonEditNode? NodeOf(object? source) => (source as Control)?.DataContext as JsonEditNode;

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is TextBox)
        {
            if (_editing is null)
                return;
            if (e.Key == Key.Enter)
            {
                CommitEdit();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                CancelEdit();
                Tree.Focus();
                e.Handled = true;
            }
            return;
        }

        switch (e.Key)
        {
            case Key.F2:
                BeginDefaultEdit();
                e.Handled = true;
                break;
            case Key.Delete:
                DeleteSelected();
                e.Handled = true;
                break;
            case Key.Z when e.KeyModifiers == KeyModifiers.Control && _files.Document.UndoStack.CanUndo:
                _files.Document.UndoStack.Undo();
                e.Handled = true;
                break;
            case Key.Y when e.KeyModifiers == KeyModifiers.Control && _files.Document.UndoStack.CanRedo:
            case Key.Z when e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && _files.Document.UndoStack.CanRedo:
                _files.Document.UndoStack.Redo();
                e.Handled = true;
                break;
        }
    }

    /// <summary>One press decides one action (<see cref="JsonTreeEditorViewModel.DecideClick"/>): a bool toggles on the first click only.</summary>
    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(Tree).Properties.IsRightButtonPressed && NodeOf(e.Source) is { } target)
        {
            // A right-click does not select in the TreeView: the menu acts on the selection, so select the row under the pointer first.
            _editor.SelectedNode = target;
            return;
        }
        if (!e.GetCurrentPoint(Tree).Properties.IsLeftButtonPressed || e.Source is not Control { Name: { } part } || NodeOf(e.Source) is not { } node)
            return;
        var action = JsonTreeEditorViewModel.DecideClick(node, part, e.ClickCount, _files.IsReadOnly);
        switch (action)
        {
            case JsonTreeClickAction.Toggle:
                _editor.Toggle(node.Span); // the press still selects the row
                break;
            case JsonTreeClickAction.EditName:
            case JsonTreeClickAction.EditValue:
                // The tree also expands or collapses a container on a double-click; the rename leaves expansion as it was.
                var expanded = node.IsExpanded;
                BeginEdit(node, name: action == JsonTreeClickAction.EditName);
                Dispatcher.UIThread.Post(() => node.IsExpanded = expanded, DispatcherPriority.Background);
                e.Handled = true;
                break;
            default:
                if (e.ClickCount > 1 && node.IsBool && part == "ValueText")
                    e.Handled = true; // no second toggle, no editing
                break;
        }
    }

    private void OnLostFocus(object? sender, RoutedEventArgs e)
    {
        if (e.Source is TextBox && NodeOf(e.Source) is { } node && ReferenceEquals(node, _editing))
            CancelEdit();
    }

    private void OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (NodeOf(e.Source) is { IsInvalid: true } node)
            node.IsInvalid = false;
    }

    // ------------------------------------------------------------------ menu and commands

    private void UpdateMenu()
    {
        var node = _editor.SelectedNode;
        var writable = !_files.IsReadOnly && node is { IsMore: false };
        MenuEdit.IsEnabled = writable && (node!.CanEditValue || node.HasMemberName);
        MenuAdd.IsEnabled = writable && (node!.IsContainer || node.Span.Parent is not null);
        MenuDelete.IsEnabled = writable && node!.Span.Parent is not null;
        MenuChangeType.IsEnabled = writable;
    }

    private void AddEntry()
    {
        if (_editor.SelectedNode is not { IsMore: false } node)
            return;
        if (node.IsContainer)
            _editor.Add(node.Span, null);
        else if (node.Span.Parent is { } parent)
            _editor.Add(parent, node.Span);
    }

    private void DeleteSelected()
    {
        if (!_files.IsReadOnly && _editor.SelectedNode is { IsMore: false } node)
            _editor.Delete(node.Span);
    }

    private void ChangeType(JsonNodeKind kind)
    {
        if (!_files.IsReadOnly && _editor.SelectedNode is { IsMore: false } node)
            _editor.ChangeType(node.Span, kind);
    }
}
