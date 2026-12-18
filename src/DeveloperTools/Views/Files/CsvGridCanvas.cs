using System;
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using DeveloperTools.Tools;
using DeveloperTools.ViewModels;

namespace DeveloperTools.Views.Files;

/// <summary>
/// Draws the CSV table: a pinned header row, a pinned row-number gutter and only the body rows and columns that
/// intersect the viewport, each cell as one <see cref="FormattedText"/>. It owns the scroll offset and the geometry
/// (see <see cref="CsvGridLayout"/>); selection and editing live in the view model and the host control.
/// </summary>
public sealed class CsvGridCanvas : Control, IAutoScrollTarget
{
    private const double FontSize = 12.5;
    private const int MaxDrawnChars = 200;

    private readonly CsvTableEditorViewModel _editor;
    private double[] _widths = [];
    private double _charWidth = 8;
    private Vector _offset;
    private Typeface _body = Typeface.Default;
    private Typeface _head = Typeface.Default;
    private IBrush _bg = Brushes.White, _bgHeader = Brushes.White, _bgStripe = Brushes.White, _fg = Brushes.Black, _fgMuted = Brushes.Gray, _selection = Brushes.Gray, _accent = Brushes.Black;
    private IPen _line = new Pen(Brushes.Gray), _lineStrong = new Pen(Brushes.Gray), _accentPen = new Pen(Brushes.Black, 1.5);

    public CsvGridCanvas(CsvTableEditorViewModel editor)
    {
        _editor = editor;
        Focusable = true;
        ClipToBounds = true;
        editor.PropertyChanged += OnEditorChanged;
        SizeChanged += (_, _) => { ClampOffset(); Changed(); };
        ActualThemeVariantChanged += (_, _) => { ResolveResources(); InvalidateVisual(); };
        ResolveResources();
        Refit();
    }

    /// <summary>Raised when the offset, the extent or the viewport changed, so the host can update its scroll bars.</summary>
    public event EventHandler? ScrollChanged;

    public Vector Offset => _offset;

    // Middle-click auto-scroll drives this custom scroller through the same offset the scroll bars use.
    Vector IAutoScrollTarget.Offset { get => _offset; set => ScrollTo(value); }
    Size IAutoScrollTarget.Extent => new(ColumnExtent, BodyExtent);
    Size IAutoScrollTarget.Viewport => new(ColumnViewport, BodyViewport);

    public double[] ColumnWidths => _widths;

    public double GutterWidth => CsvGridLayout.GutterWidth(Math.Max(_editor.RowCount - 1, 0), _charWidth);

    private int BodyRows => Math.Max(_editor.RowCount - 1, 0);

    /// <summary>Height of the area the body rows scroll in.</summary>
    public double BodyViewport => Math.Max(Bounds.Height - CsvGridLayout.HeaderHeight, 0);

    public double BodyExtent => BodyRows * CsvGridLayout.RowHeight;

    public double ColumnViewport => Math.Max(Bounds.Width - GutterWidth, 0);

    public double ColumnExtent => CsvGridLayout.TotalWidth(_widths);

    // ------------------------------------------------------------------ scrolling and geometry

    public void ScrollTo(Vector offset)
    {
        var previous = _offset;
        _offset = offset;
        ClampOffset();
        if (_offset != previous)
        {
            InvalidateVisual();
            ScrollChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Back to the top left (another file was opened).</summary>
    public void ResetView()
    {
        _offset = default;
        Refit();
        InvalidateVisual();
        ScrollChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClampOffset() =>
        _offset = new Vector(
            Math.Clamp(_offset.X, 0, Math.Max(ColumnExtent - ColumnViewport, 0)),
            Math.Clamp(_offset.Y, 0, Math.Max(BodyExtent - BodyViewport, 0)));

    private void Changed()
    {
        InvalidateVisual();
        ScrollChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The cell's rectangle in this control's coordinates (the header row and the gutter do not scroll).</summary>
    public Rect CellRect(int row, int column)
    {
        var x = GutterWidth + CsvGridLayout.ColumnLeft(_widths, column) - _offset.X;
        var y = row <= 0 ? 0 : CsvGridLayout.HeaderHeight + (row - 1) * CsvGridLayout.RowHeight - _offset.Y;
        var width = column >= 0 && column < _widths.Length ? _widths[column] : 0;
        return new Rect(x, y, width, row <= 0 ? CsvGridLayout.HeaderHeight : CsvGridLayout.RowHeight);
    }

    /// <summary>Scrolls just enough to show the cell completely (as far as the viewport allows).</summary>
    public void EnsureVisible(int row, int column)
    {
        if (row < 0 || column < 0 || column >= _widths.Length)
            return;
        var x = _offset.X;
        var y = _offset.Y;
        var left = CsvGridLayout.ColumnLeft(_widths, column);
        if (left < x) x = left;
        else if (left + _widths[column] > x + ColumnViewport) x = left + _widths[column] - ColumnViewport;
        if (row > 0)
        {
            var top = (row - 1) * CsvGridLayout.RowHeight;
            if (top < y) y = top;
            else if (top + CsvGridLayout.RowHeight > y + BodyViewport) y = top + CsvGridLayout.RowHeight - BodyViewport;
        }
        ScrollTo(new Vector(x, y));
    }

    /// <summary>The cell under a point: a gutter hit has column -1; null for the empty area.</summary>
    public (int Row, int Column)? HitCell(Point point)
    {
        var row = CsvGridLayout.RecordAt(point.Y, _offset.Y, _editor.RowCount);
        if (row < 0 || point.X < 0)
            return null;
        if (point.X < GutterWidth)
            return (row, -1);
        var column = CsvGridLayout.ColumnAt(_widths, point.X - GutterWidth + _offset.X);
        return column < 0 ? null : (row, column);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        var shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        var step = CsvGridLayout.RowHeight * 3;
        var dx = shift ? -e.Delta.Y * step : -e.Delta.X * step;
        var dy = shift ? 0 : -e.Delta.Y * step;
        ScrollTo(new Vector(_offset.X + dx, _offset.Y + dy));
        e.Handled = true;
    }

    // ------------------------------------------------------------------ model changes

    private void OnEditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(CsvTableEditorViewModel.Table):
                Refit();
                ClampOffset();
                Changed();
                break;
            case nameof(CsvTableEditorViewModel.SelectedRow):
            case nameof(CsvTableEditorViewModel.SelectedColumn):
                EnsureVisible(_editor.SelectedRow, _editor.SelectedColumn);
                InvalidateVisual();
                break;
        }
    }

    private void Refit() =>
        _widths = _editor.Table is { } table ? CsvGridLayout.FitWidths(table, _charWidth) : [];

    // ------------------------------------------------------------------ resources

    private T? Find<T>(string key) where T : class
    {
        var variant = ActualThemeVariant;
        object? value = null;
        if (!this.TryFindResource(key, variant, out value))
            Application.Current?.TryFindResource(key, variant, out value);
        return value as T;
    }

    private void ResolveResources()
    {
        _bg = Find<IBrush>("Bg.Surface") ?? _bg;
        _bgHeader = Find<IBrush>("Bg.Subtle") ?? _bgHeader;
        _bgStripe = Find<IBrush>("Bg.Stripe") ?? _bgStripe;
        _fg = Find<IBrush>("Fg.Primary") ?? _fg;
        _fgMuted = Find<IBrush>("Fg.Muted") ?? _fgMuted;
        _selection = Find<IBrush>("Selection") ?? _selection;
        _accent = Find<IBrush>("Accent") ?? _accent;
        _line = new Pen(Find<IBrush>("Line") ?? Brushes.Gray, 1);
        _lineStrong = new Pen(Find<IBrush>("Line.Strong") ?? Brushes.Gray, 1);
        _accentPen = new Pen(_accent, 1.5);

        var family = Find<FontFamily>("Font.Mono") ?? FontFamily.Default;
        _body = new Typeface(family);
        _head = new Typeface(family, FontStyle.Normal, FontWeight.SemiBold);
        var width = Measure("0", _body).Width;
        if (width > 0 && Math.Abs(width - _charWidth) > 0.01)
        {
            _charWidth = width;
            Refit();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ResolveResources(); // resources resolve through the parents, which exist only now
        ClampOffset();
        Changed();
    }

    private static FormattedText Measure(string text, Typeface face) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, FontSize, Brushes.Black);

    // ------------------------------------------------------------------ drawing

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        context.FillRectangle(_bg, new Rect(size));
        if (_editor.Table is not { Records.Count: > 0 } table || _widths.Length == 0)
            return;

        var gutter = GutterWidth;
        var bodyTop = CsvGridLayout.HeaderHeight;
        var (first, last) = CsvGridLayout.VisibleRows(_offset.Y, BodyViewport, BodyRows);
        var firstColumn = Math.Max(CsvGridLayout.ColumnAt(_widths, _offset.X), 0);

        // Body cells, clipped so they slide under the pinned header and gutter.
        using (context.PushClip(new Rect(gutter, bodyTop, Math.Max(size.Width - gutter, 0), BodyViewport)))
        {
            for (var i = first; i < last; i++)
            {
                var y = bodyTop + i * CsvGridLayout.RowHeight - _offset.Y;
                DrawRow(context, table, i + 1, y, CsvGridLayout.RowHeight, i % 2 == 1 ? _bgStripe : _bg, _body, _fg, firstColumn, gutter, size.Width);
            }
        }

        // Row numbers.
        using (context.PushClip(new Rect(0, bodyTop, gutter, BodyViewport)))
        {
            for (var i = first; i < last; i++)
            {
                var y = bodyTop + i * CsvGridLayout.RowHeight - _offset.Y;
                var cell = new Rect(0, y, gutter, CsvGridLayout.RowHeight);
                context.FillRectangle(_bgHeader, cell);
                var selected = i + 1 == _editor.SelectedRow;
                DrawText(context, (i + 1).ToString(CultureInfo.InvariantCulture), cell, _body, selected ? _fg : _fgMuted, rightAlign: true);
                context.DrawLine(_line, new Point(0, cell.Bottom - 0.5), new Point(gutter, cell.Bottom - 0.5));
            }
        }

        // The header: its own clip so it does not need the body's.
        using (context.PushClip(new Rect(gutter, 0, Math.Max(size.Width - gutter, 0), bodyTop)))
            DrawRow(context, table, 0, 0, CsvGridLayout.HeaderHeight, _bgHeader, _head, _fg, firstColumn, gutter, size.Width);
        context.FillRectangle(_bgHeader, new Rect(0, 0, gutter, bodyTop));
        context.DrawLine(_lineStrong, new Point(0, bodyTop - 0.5), new Point(size.Width, bodyTop - 0.5));
        context.DrawLine(_lineStrong, new Point(gutter - 0.5, 0), new Point(gutter - 0.5, size.Height));
    }

    private void DrawRow(DrawingContext context, CsvTable table, int record, double y, double height, IBrush background,
        Typeface face, IBrush foreground, int firstColumn, double gutter, double viewWidth)
    {
        var rowRect = new Rect(gutter, y, Math.Max(viewWidth - gutter, 0), height);
        context.FillRectangle(background, rowRect);
        context.DrawLine(_line, new Point(gutter, y + height - 0.5), new Point(viewWidth, y + height - 0.5));

        var fields = table.Records[record].Fields;
        var x = gutter + CsvGridLayout.ColumnLeft(_widths, firstColumn) - _offset.X;
        for (var c = firstColumn; c < _widths.Length && x < viewWidth; c++)
        {
            var cell = new Rect(x, y, _widths[c], height);
            x += _widths[c];
            context.DrawLine(_line, new Point(cell.Right - 0.5, y), new Point(cell.Right - 0.5, y + height));
            if (record == _editor.SelectedRow && c == _editor.SelectedColumn)
            {
                context.FillRectangle(_selection, cell);
                context.DrawRectangle(null, _accentPen, cell.Deflate(0.75));
            }
            if (c < fields.Count && fields[c].Length > 0)
                DrawText(context, fields[c], cell, face, foreground, rightAlign: false);
        }
    }

    /// <summary>One line of text inside a cell, line breaks shown as "↵" and long values cut before they are shaped.</summary>
    private static void DrawText(DrawingContext context, string value, Rect cell, Typeface face, IBrush brush, bool rightAlign)
    {
        var text = Flatten(value);
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, FontSize, brush)
        {
            MaxTextWidth = Math.Max(cell.Width - 2 * CsvGridLayout.CellPadding, 1),
            MaxTextHeight = cell.Height,
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis
        };
        var x = rightAlign ? cell.Right - CsvGridLayout.CellPadding - formatted.Width : cell.X + CsvGridLayout.CellPadding;
        context.DrawText(formatted, new Point(x, cell.Y + (cell.Height - formatted.Height) / 2));
    }

    private static string Flatten(string value)
    {
        var text = value.Length > MaxDrawnChars ? value[..MaxDrawnChars] : value;
        return text.AsSpan().IndexOfAny('\r', '\n') < 0
            ? text
            : text.Replace("\r\n", "↵").Replace('\r', '↵').Replace('\n', '↵');
    }
}
