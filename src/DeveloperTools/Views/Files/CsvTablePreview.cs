using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DeveloperTools.Localization;
using DeveloperTools.ViewModels;

namespace DeveloperTools.Views.Files;

/// <summary>
/// The open CSV / TSV file as a table that can be edited in place: click selects a cell, double-click, F2 or typing
/// edits it (Enter commits and moves down, Tab moves right, Esc cancels), the context menu adds and deletes rows and
/// columns. Every action is one <see cref="FilesPageViewModel.ApplyEdit"/> (one undo step); the table re-parses
/// 250 ms after the text changes. Drawing and geometry are in <see cref="CsvGridCanvas"/>.
/// </summary>
public sealed class CsvTablePreview : UserControl
{
    private readonly FilesPageViewModel _files;
    private readonly CsvTableEditorViewModel _editor;
    private readonly CsvGridCanvas _canvas;
    private readonly TextBox _box;
    private readonly ScrollBar _vertical;
    private readonly ScrollBar _horizontal;
    private readonly TextBlock _note;
    private readonly Border _noteStrip;
    private readonly DispatcherTimer _timer;
    private readonly MenuItem _menuEdit, _menuAddRow, _menuDeleteRow, _menuAddColumn, _menuDeleteColumn;
    private bool _menuFromPointer;
    private (int Row, int Column)? _menuHit;
    private (int Row, int Column) _menuTarget = (-1, -1);
    private bool _editing;
    private int _editRow, _editColumn;
    private bool _syncingBars;
    private Vector _lastOffset;
    private string? _shownPath;
    private bool _isActive;
    private bool _stale = true;

    /// <param name="files">The page's view model: the document, edits and read-only state.</param>
    public CsvTablePreview(FilesPageViewModel files)
    {
        _files = files;
        _editor = new CsvTableEditorViewModel(() => files.Document.Text, () => files.CurrentFilePath ?? "", files.ApplyEdit);
        _canvas = new CsvGridCanvas(_editor);

        _box = new TextBox
        {
            IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            FontSize = 12.5,
            MinHeight = 0,
            Padding = new Thickness(CsvGridLayout.CellPadding - 2, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            AcceptsReturn = false
        };
        if (Application.Current?.TryFindResource("Font.Mono", Application.Current.ActualThemeVariant, out var mono) == true && mono is FontFamily family)
            _box.FontFamily = family;

        _vertical = new ScrollBar { Orientation = Orientation.Vertical, AllowAutoHide = false, IsVisible = false };
        _horizontal = new ScrollBar { Orientation = Orientation.Horizontal, AllowAutoHide = false, IsVisible = false };

        _note = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        _note.Classes.Add("secondary");
        _noteStrip = new Border
        {
            Padding = new Thickness(12, 6),
            BorderThickness = new Thickness(0, 0, 0, 1),
            IsVisible = false,
            Child = _note
        };
        _noteStrip.Bind(Border.BorderBrushProperty, _noteStrip.GetResourceObservable("Line"));
        _noteStrip.Bind(Border.BackgroundProperty, _noteStrip.GetResourceObservable("Bg.Subtle"));

        _menuEdit = new MenuItem { Header = Loc.T("Edit cell"), InputGesture = new KeyGesture(Key.F2) };
        _menuAddRow = new MenuItem { Header = Loc.T("Add row below") };
        _menuDeleteRow = new MenuItem { Header = Loc.T("Delete row") };
        _menuAddColumn = new MenuItem { Header = Loc.T("Add column right") };
        _menuDeleteColumn = new MenuItem { Header = Loc.T("Delete column") };
        var menu = new ContextMenu
        {
            ItemsSource = new Control[] { _menuEdit, new Separator(), _menuAddRow, _menuDeleteRow, new Separator(), _menuAddColumn, _menuDeleteColumn }
        };
        _canvas.ContextMenu = menu;
        menu.Opening += (_, _) => UpdateMenu();
        _menuEdit.Click += (_, _) =>
        {
            if (_menuTarget.Row >= 0 && _menuTarget.Column >= 0)
            {
                _editor.SelectedRow = _menuTarget.Row;
                _editor.SelectedColumn = _menuTarget.Column;
                BeginEditSelected(null);
            }
        };
        _menuAddRow.Click += (_, _) => { if (_menuTarget.Row >= 0) _editor.AddRow(_menuTarget.Row); };
        _menuDeleteRow.Click += (_, _) => { if (_menuTarget.Row >= 0) _editor.DeleteRow(_menuTarget.Row); };
        _menuAddColumn.Click += (_, _) => { if (_menuTarget.Column >= 0) _editor.AddColumn(_menuTarget.Column); };
        _menuDeleteColumn.Click += (_, _) => { if (_menuTarget.Column >= 0) _editor.DeleteColumn(_menuTarget.Column); };

        var surface = new Panel { Children = { _canvas, _box } };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumnSpan(_noteStrip, 2);
        Grid.SetRow(surface, 1);
        Grid.SetRow(_vertical, 1);
        Grid.SetColumn(_vertical, 1);
        Grid.SetRow(_horizontal, 2);
        grid.Children.Add(_noteStrip);
        grid.Children.Add(surface);
        grid.Children.Add(_vertical);
        grid.Children.Add(_horizontal);
        Content = grid;

        _vertical.ValueChanged += (_, e) => { if (!_syncingBars) _canvas.ScrollTo(_canvas.Offset.WithY(e.NewValue)); };
        _horizontal.ValueChanged += (_, e) => { if (!_syncingBars) _canvas.ScrollTo(_canvas.Offset.WithX(e.NewValue)); };
        _canvas.ScrollChanged += (_, _) => OnCanvasScrolled();

        _editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CsvTableEditorViewModel.Note))
                ApplyNote();
            else if (e.PropertyName == nameof(CsvTableEditorViewModel.Table))
                OnTableChanged();
        };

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
                _canvas.ResetView(); // scroll position and column widths start over with the next file
            }
            Invalidate(debounce: false);
        };

        _canvas.PointerPressed += OnPointerPressed;
        _canvas.KeyDown += OnCanvasKeyDown;
        _canvas.TextInput += OnCanvasTextInput;
        _box.AddHandler(KeyDownEvent, OnBoxKeyDown, RoutingStrategies.Tunnel);
        _box.LostFocus += (_, _) => CommitEdit();
        AddHandler(KeyDownEvent, OnUndoRedoKey, RoutingStrategies.Tunnel);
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

    private void ApplyNote()
    {
        _note.Text = _editor.Note;
        _noteStrip.IsVisible = _editor.HasNote;
    }

    private void OnTableChanged()
    {
        // A refresh can remove the cell being edited or move it: close the box or follow the cell.
        if (_editing && !_editor.CanEditCell(_editRow, _editColumn))
            CancelEdit();
        else if (_editing)
            PlaceBox();
    }

    // ------------------------------------------------------------------ scrolling

    private void OnCanvasScrolled()
    {
        _syncingBars = true;
        try
        {
            _vertical.Maximum = Math.Max(_canvas.BodyExtent - _canvas.BodyViewport, 0);
            _vertical.ViewportSize = _canvas.BodyViewport;
            _vertical.LargeChange = Math.Max(_canvas.BodyViewport - CsvGridLayout.RowHeight, CsvGridLayout.RowHeight);
            _vertical.SmallChange = CsvGridLayout.RowHeight;
            _vertical.Value = _canvas.Offset.Y;
            _vertical.IsVisible = _vertical.Maximum > 0;

            _horizontal.Maximum = Math.Max(_canvas.ColumnExtent - _canvas.ColumnViewport, 0);
            _horizontal.ViewportSize = _canvas.ColumnViewport;
            _horizontal.LargeChange = Math.Max(_canvas.ColumnViewport * 0.9, 40);
            _horizontal.SmallChange = 40;
            _horizontal.Value = _canvas.Offset.X;
            _horizontal.IsVisible = _horizontal.Maximum > 0;
        }
        finally
        {
            _syncingBars = false;
        }
        var moved = _canvas.Offset != _lastOffset;
        _lastOffset = _canvas.Offset;
        if (_editing && moved)
            CommitEdit(); // the cell moves under the box: finish the edit rather than leave the box floating
    }

    // ------------------------------------------------------------------ pointer and menu

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(_canvas);
        if (!point.Properties.IsLeftButtonPressed && !point.Properties.IsRightButtonPressed)
            return;
        CommitEdit();
        _canvas.Focus();
        var found = _canvas.HitCell(point.Position);
        _menuFromPointer = point.Properties.IsRightButtonPressed;
        _menuHit = found;
        if (found is not { } hit)
            return; // empty space: nothing is selected, and a right-click menu then has no target

        // The row number selects the row's cell in the current column; a right-click selects the cell under the
        // pointer first, so the menu acts on it.
        _editor.SelectedRow = hit.Row;
        if (hit.Column >= 0)
            _editor.SelectedColumn = hit.Column;
        else if (_editor.SelectedColumn < 0)
            _editor.SelectedColumn = 0;
        if (point.Properties.IsLeftButtonPressed && e.ClickCount == 2 && hit.Column >= 0)
            BeginEditSelected(null);
        e.Handled = point.Properties.IsLeftButtonPressed;
    }

    private void UpdateMenu()
    {
        _menuTarget = CsvGridLayout.MenuTarget(_menuHit, _menuFromPointer, _editor.SelectedRow, _editor.SelectedColumn);
        _menuFromPointer = false; // the next menu opened from the keyboard uses the selection again
        var (row, column) = _menuTarget;
        var writable = !_files.IsReadOnly;
        _menuEdit.IsEnabled = writable && _editor.CanEditCell(row, column);
        _menuAddRow.IsEnabled = writable && row >= 0;
        _menuDeleteRow.IsEnabled = writable && row >= 0;
        _menuAddColumn.IsEnabled = writable && column >= 0 && _editor.CanEditColumns;
        _menuDeleteColumn.IsEnabled = writable && column >= 0 && _editor.CanEditColumns;
    }

    // ------------------------------------------------------------------ keyboard

    private void OnCanvasKeyDown(object? sender, KeyEventArgs e)
    {
        if (_editing)
            return;
        var plain = e.KeyModifiers == KeyModifiers.None;
        var page = Math.Max((int)(_canvas.BodyViewport / CsvGridLayout.RowHeight) - 1, 1);
        switch (e.Key)
        {
            case Key.F2 when plain:
                BeginEditSelected(null);
                break;
            case Key.Up when plain: MoveSelection(-1, 0); break;
            case Key.Down when plain: MoveSelection(1, 0); break;
            case Key.Left when plain: MoveSelection(0, -1); break;
            case Key.Right when plain: MoveSelection(0, 1); break;
            case Key.PageUp when plain: MoveSelection(-page, 0); break;
            case Key.PageDown when plain: MoveSelection(page, 0); break;
            case Key.Home when plain: MoveSelection(0, -_editor.ColumnCount); break;
            case Key.End when plain: MoveSelection(0, _editor.ColumnCount); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>Moves the selection by a delta, clamped to the table; with nothing selected it starts at the first cell.</summary>
    private void MoveSelection(int rows, int columns)
    {
        if (_editor.RowCount == 0 || _editor.ColumnCount == 0)
            return;
        if (_editor.SelectedRow < 0 || _editor.SelectedColumn < 0)
        {
            _editor.SelectedRow = 0;
            _editor.SelectedColumn = 0;
            return;
        }
        _editor.SelectedRow = Math.Clamp(_editor.SelectedRow + rows, 0, _editor.RowCount - 1);
        _editor.SelectedColumn = Math.Clamp(_editor.SelectedColumn + columns, 0, _editor.ColumnCount - 1);
    }

    private void OnCanvasTextInput(object? sender, TextInputEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0]))
            return;
        if (_editing)
        {
            // Typing that arrives before the box has focus is not lost.
            _box.Text += e.Text;
            _box.CaretIndex = _box.Text.Length;
        }
        else
            BeginEditSelected(e.Text);
        e.Handled = true;
    }

    /// <summary>Ctrl+Z / Ctrl+Y act on the document while the table has focus (the editor is not the focused control).</summary>
    private void OnUndoRedoKey(object? sender, KeyEventArgs e)
    {
        if (_editing || e.Source is TextBox)
            return;
        var undo = _files.Document.UndoStack;
        switch (e.Key)
        {
            case Key.Z when e.KeyModifiers == KeyModifiers.Control && undo.CanUndo:
                undo.Undo();
                e.Handled = true;
                break;
            case Key.Y when e.KeyModifiers == KeyModifiers.Control && undo.CanRedo:
            case Key.Z when e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && undo.CanRedo:
                undo.Redo();
                e.Handled = true;
                break;
        }
    }

    // ------------------------------------------------------------------ cell editing

    /// <summary>Opens the box over the selected cell: with the cell's text selected, or with <paramref name="typed"/> replacing it.</summary>
    private void BeginEditSelected(string? typed)
    {
        var row = _editor.SelectedRow;
        var column = _editor.SelectedColumn;
        if (_files.IsReadOnly || !_editor.CanEditCell(row, column))
            return;
        CommitEdit();
        _canvas.EnsureVisible(row, column); // scrolls before the box exists: a scroll would end the edit
        _editRow = row;
        _editColumn = column;
        _editing = true;
        _box.Text = typed ?? _editor.CellText(row, column);
        PlaceBox();
        _box.IsVisible = true;

        void Focus()
        {
            if (!_editing || _box.IsFocused) return;
            _box.Focus();
            if (typed is null) _box.SelectAll();
            else _box.CaretIndex = _box.Text?.Length ?? 0;
        }
        Focus();
        Dispatcher.UIThread.Post(Focus, DispatcherPriority.Background); // the box may not take focus before its first layout
    }

    private void PlaceBox()
    {
        var cell = _canvas.CellRect(_editRow, _editColumn);
        _box.Margin = new Thickness(cell.X, cell.Y, 0, 0);
        _box.Width = Math.Max(cell.Width, 80);
        _box.Height = cell.Height;
    }

    /// <summary>Applies the box's text to its cell (one edit, none when unchanged) and closes it; false when there was no edit open.</summary>
    private bool CommitEdit()
    {
        if (!_editing)
            return false;
        _editing = false;
        var value = _box.Text ?? "";
        _box.IsVisible = false;
        _editor.SetCell(_editRow, _editColumn, value); // false: the table changed under the box (it refreshed) or the file is read-only
        return true;
    }

    private void CancelEdit()
    {
        if (!_editing)
            return;
        _editing = false;
        _box.IsVisible = false;
        _canvas.Focus();
    }

    private void OnBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_editing)
            return;
        switch (e.Key)
        {
            case Key.Enter:
                FinishAndMove(1, 0);
                break;
            case Key.Tab:
                FinishAndMove(0, e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
                break;
            case Key.Escape:
                CancelEdit();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>One commit (at most one edit) and then a selection move, which edits nothing.</summary>
    private void FinishAndMove(int rows, int columns)
    {
        CommitEdit();
        _canvas.Focus();
        MoveSelection(rows, columns);
    }
}
