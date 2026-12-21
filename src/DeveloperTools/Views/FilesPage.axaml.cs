using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Search;
using DeveloperTools.Localization;
using DeveloperTools.Markdown;
using DeveloperTools.Models;
using DeveloperTools.Services;
using DeveloperTools.Tools;
using DeveloperTools.ViewModels;
using DeveloperTools.Views.Files;

namespace DeveloperTools.Views;

/// <summary>
/// The Files page: explorer, editor and a preview for the open file's kind. Layout follows the Markdown page.
/// </summary>
public partial class FilesPage : UserControl
{
    /// <summary>Below this page width the explorer hides automatically.</summary>
    private const double ExplorerBreakpoint = 760;

    private const double DefaultExplorerWidth = 264;

    private readonly LineTokenColorizer _colorizer = new();
    private readonly CodeBlockColorizer _codeBlocks;
    private readonly SearchPanel _search;

    /// <summary>Previews made so far, one per kind, kept for the page's lifetime (null: the kind has none yet).</summary>
    private readonly Dictionary<FileKind, Control?> _previews = new();

    /// <summary>Folders whose children are watched for the explorer's file count.</summary>
    private readonly ConditionalWeakTable<FileNode, object> _watched = new();

    private FilesPageViewModel? _vm;
    private string? _shownPath;
    private bool? _wasNarrow;
    private double _explorerWidth = DefaultExplorerWidth;
    private bool _summaryPending;

    /// <summary>The node that was right-clicked (not necessarily the selected one, so opening is not forced).</summary>
    private FileNode? _menuNode;

    public FilesPage()
    {
        InitializeComponent();

        Editor.Options.EnableHyperlinks = false;
        Editor.Options.EnableEmailHyperlinks = false;
        Editor.Options.HighlightCurrentLine = true;
        ApplyEditorIndent();
        foreach (var margin in Editor.TextArea.LeftMargins)
            if (margin is AvaloniaEdit.Editing.LineNumberMargin)
                margin.Margin = new Thickness(4, 0, 14, 0);

        var textView = Editor.TextArea.TextView;
        textView.LineTransformers.Add(_colorizer);
        _codeBlocks = new CodeBlockColorizer(textView); // fenced code in Markdown files only
        _search = SearchPanel.Install(Editor); // Ctrl+F / F3 inside the editor

        Editor.TextArea.Caret.PositionChanged += (_, _) => UpdateCaret();
        textView.ScrollOffsetChanged += (_, _) => SyncPreviewScroll();

        ActualThemeVariantChanged += (_, _) => ApplyEditorColors();
        ApplyEditorColors();

        // Clicking a folder's name folds it (the chevron keeps working on its own).
        ExplorerTree.AddHandler(TappedEvent, OnTreeTapped, RoutingStrategies.Bubble, handledEventsToo: true);
        ExplorerTree.AddHandler(DoubleTappedEvent, OnTreeDoubleTapped, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnPageKeyDown);

        var desktop = !AppServices.IsBrowser;
        RevealButton.IsVisible = desktop;
        DeleteButton.IsVisible = desktop;
        BinaryRevealButton.IsVisible = desktop;
        ExplorerToggle.IsVisible = desktop;

        PageGrid.SizeChanged += (_, e) => ApplyResponsive(e.NewSize.Width);
        DocumentArea.SizeChanged += (_, e) => ApplyToolbarDensity(e.NewSize.Width);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
            _vm.DocumentLoaded -= OnDocumentLoaded;
            _vm.GoToLineRequested -= OnGoToLine;
            _vm.Roots.CollectionChanged -= OnTreeChanged;
        }

        _vm = DataContext as FilesPageViewModel;
        if (_vm is not null)
        {
            _vm.PropertyChanged += OnViewModelPropertyChanged;
            _vm.DocumentLoaded += OnDocumentLoaded;
            if (this.IsAttachedToVisualTree())
                _vm.GoToLineRequested += OnGoToLine;
            _vm.Roots.CollectionChanged += OnTreeChanged;
            Watch(_vm.Roots);
        }

        ApplyExplorer();
        OnDocumentLoaded(this, EventArgs.Empty);
        UpdateSummary();
        base.OnDataContextChanged(e);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_vm is not null)
        {
            _vm.GoToLineRequested -= OnGoToLine;
            _vm.GoToLineRequested += OnGoToLine;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_vm is not null)
            _vm.GoToLineRequested -= OnGoToLine;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>"Go to line" on a formatting error: caret to the spot, scrolled into view, editor focused.</summary>
    private void OnGoToLine(object? sender, (int Line, int Column) at)
    {
        if (_vm is null)
            return;
        if (!Editor.IsVisible)
            _vm.ViewMode = ViewMode.Edit; // the editor is hidden in Preview mode
        var document = Editor.Document;
        var line = Math.Clamp(at.Line, 1, document.LineCount);
        var column = Math.Clamp(at.Column, 1, document.GetLineByNumber(line).Length + 1);
        Editor.TextArea.Caret.Location = new AvaloniaEdit.Document.TextLocation(line, column);
        Editor.TextArea.Caret.BringCaretToView();
        Editor.ScrollTo(line, column);
        Editor.TextArea.Focus();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(FilesPageViewModel.ViewMode):
            case nameof(FilesPageViewModel.PreviewSuppressed):
                ApplyLayout();
                break;
            case nameof(FilesPageViewModel.Notice):
                ApplyNotice();
                break;
            case nameof(FilesPageViewModel.FormatIndent):
                ApplyEditorIndent();
                break;
            case nameof(FilesPageViewModel.IsExplorerVisible):
                ApplyExplorer();
                break;
            case nameof(FilesPageViewModel.HasFolders):
                UpdateSummary();
                break;
        }
    }

    /// <summary>A file was opened, reloaded or closed: colours, preview and layout follow its kind.</summary>
    private void OnDocumentLoaded(object? sender, EventArgs e)
    {
        if (_vm?.CurrentFilePath != _shownPath)
        {
            _shownPath = _vm?.CurrentFilePath;
            Editor.ScrollToHome();
            Editor.TextArea.Caret.Offset = 0;
        }

        ApplyEditorColors();
        ApplyEditorIndent();
        ApplyLayout();
        ApplyNotice();
    }

    /// <summary>Tab inserts what the open file uses (tabs for Makefile/Go/tab-indented files, else N spaces).</summary>
    private void ApplyEditorIndent()
    {
        var (useTabs, size) = _vm?.CurrentEditorIndent ?? (false, 4);
        Editor.Options.ConvertTabsToSpaces = !useTabs;
        Editor.Options.IndentationSize = size;
    }

    // ------------------------------------------------------------------ previews

    /// <summary>Returns the preview control for a kind, or null when the kind has no preview here yet.</summary>
    private Control? CreatePreview(FileKind kind) => kind switch
    {
        FileKind.Markdown => new MarkdownPreview(_vm!),
        FileKind.Image => new ImagePreview(_vm!, UpdateCaret),
        FileKind.Json => new JsonTreePreview(_vm!, (line, column) => OnGoToLine(this, (line, column))),
        FileKind.Csv => new CsvTablePreview(_vm!),
        _ => null
    };

    private Control? PreviewFor(FileKind kind)
    {
        if (!_previews.TryGetValue(kind, out var preview))
            _previews[kind] = preview = CreatePreview(kind);
        return preview;
    }

    // ------------------------------------------------------------------ layout

    /// <summary>The open file can't be shown at all (binary): no editor, no preview.</summary>
    private bool IsBinary => _vm is { HasDocument: true, Format: null } vm && vm.Kind != FileKind.Image;

    private ViewMode EffectiveMode => _vm is null || PreviewHost.Content is null ? ViewMode.Edit
        : _vm.Kind == FileKind.Image ? ViewMode.Preview // images: no text to edit
        : _vm.ViewMode;

    private void ApplyLayout()
    {
        var hasDocument = _vm?.HasDocument ?? false;
        var shown = hasDocument && !IsBinary;
        var preview = shown && _vm!.HasPreview ? PreviewFor(_vm.Kind) : null;
        PreviewHost.Content = preview;

        var mode = EffectiveMode;
        var showEditor = shown && mode != ViewMode.Preview;
        var showPreview = shown && mode != ViewMode.Edit;
        var suppressed = _vm?.PreviewSuppressed ?? false;

        var columns = DocumentGrid.ColumnDefinitions;
        columns[0].Width = showEditor ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        columns[2].Width = showPreview ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        DocumentGrid.IsVisible = shown;
        Editor.IsVisible = showEditor;
        PreviewPane.IsVisible = showPreview;
        Splitter.IsVisible = showEditor && showPreview;
        PreviewHost.IsVisible = !suppressed;
        SuppressedPanel.IsVisible = suppressed;
        BinaryPanel.IsVisible = hasDocument && IsBinary;

        ModeSwitch.IsVisible = preview is not null && _vm!.Kind != FileKind.Image;
        FindButton.IsVisible = showEditor;
        ApplyToolbarDensity(DocumentArea.Bounds.Width);

        // Only the visible Markdown / JSON / CSV preview renders as the text changes.
        foreach (var cached in _previews.Values)
        {
            var active = ReferenceEquals(cached, preview) && showPreview && !suppressed;
            if (cached is MarkdownPreview markdown)
                markdown.IsActive = active;
            else if (cached is JsonTreePreview tree)
                tree.IsActive = active;
            else if (cached is CsvTablePreview table)
                table.IsActive = active;
        }

        UpdateCaret();
        if (showEditor)
            Dispatcher.UIThread.Post(() => Editor.TextArea.Focus(), DispatcherPriority.Background);
    }

    private void ApplyNotice() =>
        NoticeStrip.IsVisible = _vm?.HasNotice == true && !IsBinary; // binary files show it in the middle

    private void ApplyExplorer()
    {
        var visible = (_vm?.IsExplorerVisible ?? true) && !AppServices.IsBrowser; // no folders in the browser
        var column = PageGrid.ColumnDefinitions[0];
        if (!visible && column.Width.Value > 0)
            _explorerWidth = Math.Clamp(column.Width.Value, 180, 480); // remember a user resize

        column.Width = new GridLength(visible ? _explorerWidth : 0);
        column.MinWidth = visible ? 180 : 0;
        column.MaxWidth = visible ? 480 : 0;
        ExplorerPane.IsVisible = visible;
        ExplorerSplitter.IsVisible = visible;
    }

    private void ApplyResponsive(double width)
    {
        if (_vm is null || AppServices.IsBrowser)
            return;

        // Hide/show the explorer only when crossing the breakpoint so manual toggles stick.
        var narrow = width < ExplorerBreakpoint;
        if (_wasNarrow != narrow)
        {
            _wasNarrow = narrow;
            _vm.IsExplorerVisible = !narrow;
        }
    }

    private void ApplyToolbarDensity(double width)
    {
        PathText.IsVisible = width >= 820;
        SaveLabel.IsVisible = width >= 560;
        RevealButton.IsVisible = width >= 480 && !AppServices.IsBrowser;
        ActionsSeparator.IsVisible = width >= 480 && ModeSwitch.IsVisible;
    }

    // ------------------------------------------------------------------ editor

    private void ApplyEditorColors()
    {
        var markdown = _vm is { Kind: FileKind.Markdown, Format: not null };
        Editor.SyntaxHighlighting = markdown ? MarkdownHighlighting.Get(ActualThemeVariant == ThemeVariant.Dark) : null;
        _colorizer.Language = markdown ? null : _vm?.Language;

        var transformers = Editor.TextArea.TextView.LineTransformers;
        if (markdown && !transformers.Contains(_codeBlocks))
            transformers.Add(_codeBlocks);
        else if (!markdown)
            transformers.Remove(_codeBlocks);

        var textView = Editor.TextArea.TextView;
        textView.CurrentLineBackground = Resource("Editor.CurrentLine");
        textView.CurrentLineBorder = new Pen(Brushes.Transparent);
        Editor.TextArea.SelectionBrush = Resource("Selection");
        Editor.TextArea.SelectionBorder = null;
        Editor.TextArea.SelectionForeground = null;
        Editor.TextArea.CaretBrush = Resource("Fg.Primary");

        var palette = new Dictionary<TokenKind, IBrush>();
        foreach (var kind in Enum.GetValues<TokenKind>())
            palette[kind] = Resource("Syntax." + kind);
        _colorizer.Palette = palette;
        _codeBlocks.SetPalette(palette);
        textView.Redraw();
    }

    private IBrush Resource(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : Brushes.Gray;

    /// <summary>Caret position while the editor shows; image size for pictures.</summary>
    private void UpdateCaret()
    {
        if (PreviewHost.Content is ImagePreview { PixelSize: { } size } && _vm?.Kind == FileKind.Image)
            CaretText.Text = Loc.F("{0} × {1} px", size.Width, size.Height);
        else if (Editor.IsVisible && _vm?.HasDocument == true)
            CaretText.Text = Loc.F("Ln {0}, Col {1}", Editor.TextArea.Caret.Line, Editor.TextArea.Caret.Column);
        else
            CaretText.Text = "";
    }

    /// <summary>In split mode, keep the Markdown preview at the same relative position as the editor.</summary>
    private void SyncPreviewScroll()
    {
        if (EffectiveMode != ViewMode.Split || PreviewHost.Content is not MarkdownPreview preview)
            return;
        var textView = Editor.TextArea.TextView;
        var range = textView.DocumentHeight - textView.Bounds.Height;
        if (range > 0)
            preview.ScrollToRatio(Math.Clamp(textView.ScrollOffset.Y / range, 0, 1));
    }

    private void OnFindClick(object? sender, RoutedEventArgs e) => _search.Open();

    /// <summary>F2 renames the selected file in the explorer, or the open file elsewhere on the page.</summary>
    private async void OnPageKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.F2 || e.KeyModifiers != KeyModifiers.None || _vm is null || AppServices.IsBrowser)
            return;
        var path = ExplorerTree.IsKeyboardFocusWithin && _vm.SelectedNode is { IsFile: true, IsPlaceholder: false } node
            ? node.FullPath
            : _vm.CurrentFilePath;
        if (path is null)
            return;
        e.Handled = true;
        await _vm.RenameFileAsync(path);
    }

    // ------------------------------------------------------------------ explorer

    /// <summary>The folder toggled by the last click on its row, its state after that click, and when.</summary>
    private (FileNode? Folder, bool Expanded, long Ticks) _lastToggle;

    /// <summary>One click on a folder's row folds or unfolds it.</summary>
    private void OnTreeTapped(object? sender, TappedEventArgs e)
    {
        if (FolderRowAt(e.Source) is not { } folder)
            return;
        if (IsSecondClick(folder))
            return; // the second click of a double-click: the first one already toggled
        folder.IsExpanded = !folder.IsExpanded;
        _lastToggle = (folder, folder.IsExpanded, Environment.TickCount64);
    }

    /// <summary>
    /// A double-click on a folder's row ends as the first click left it: the tree item's own double-click
    /// toggle would otherwise fold it straight back.
    /// </summary>
    private void OnTreeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (FolderRowAt(e.Source) is not { } folder || !IsSecondClick(folder))
            return;
        folder.IsExpanded = _lastToggle.Expanded;
        e.Handled = true;
    }

    private bool IsSecondClick(FileNode folder)
    {
        var doubleClick = Application.Current?.PlatformSettings?.GetDoubleTapTime(PointerType.Mouse)
                          ?? TimeSpan.FromMilliseconds(500);
        return ReferenceEquals(_lastToggle.Folder, folder)
               && Environment.TickCount64 - _lastToggle.Ticks <= doubleClick.TotalMilliseconds;
    }

    /// <summary>The folder whose row (not its chevron) contains the clicked element.</summary>
    private FileNode? FolderRowAt(object? source)
    {
        for (var visual = source as Visual; visual is not null && visual != ExplorerTree; visual = visual.GetVisualParent())
        {
            if (visual is ToggleButton)
                return null; // the chevron folds by itself
            if (visual is TreeViewItem item)
                return item.DataContext as FileNode is { IsDirectory: true, IsMissing: false } folder ? folder : null;
        }
        return null;
    }

    private void OnExplorerContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        _menuNode = (e.Source as StyledElement)?.DataContext as FileNode;
        if (_menuNode is null or { IsPlaceholder: true })
        {
            e.Handled = true; // empty space: no menu
            return;
        }

        var isFile = _menuNode.IsFile;
        var present = !_menuNode.IsMissing;
        MenuOpen.IsVisible = isFile;
        MenuRename.IsVisible = isFile;
        MenuDelete.IsVisible = isFile;
        MenuSeparator.IsVisible = isFile;
        MenuNewHere.IsVisible = !isFile && present;
        MenuReveal.IsVisible = present;
        MenuRemove.IsVisible = _menuNode.IsRoot;
    }

    private async void OnMenuOpen(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null && _menuNode is { IsFile: true } node)
            await _vm.OpenFileAsync(node.FullPath);
    }

    private async void OnMenuRename(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null && _menuNode is { IsFile: true } node)
            await _vm.RenameFileAsync(node.FullPath);
    }

    private void OnMenuNewHere(object? sender, RoutedEventArgs e) => _vm?.NewFileCommand.Execute(_menuNode);

    private void OnMenuReveal(object? sender, RoutedEventArgs e) => _vm?.RevealCommand.Execute(_menuNode);

    private async void OnMenuRemove(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null && _menuNode is { IsRoot: true } root)
            await _vm.RemoveFolderAsync(root);
    }

    private async void OnMenuDelete(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null && _menuNode is { IsFile: true } node)
            await _vm.DeleteFileAsync(node.FullPath);
    }

    // ------------------------------------------------------------------ explorer file count

    private void Watch(IEnumerable<FileNode> nodes)
    {
        foreach (var node in nodes)
        {
            if (!node.IsDirectory || _watched.TryGetValue(node, out _))
                continue;
            _watched.Add(node, node);
            node.Children.CollectionChanged += OnTreeChanged;
            Watch(node.Children);
        }
    }

    private void OnTreeChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is { } added)
            Watch(added.OfType<FileNode>());
        if (_summaryPending)
            return;
        _summaryPending = true; // folders fill one entry at a time: count once they are done
        Dispatcher.UIThread.Post(UpdateSummary, DispatcherPriority.Background);
    }

    /// <summary>"{0} files in {1} folders", counting only files in folders that were read so far.</summary>
    private void UpdateSummary()
    {
        _summaryPending = false;
        if (_vm is null)
            return;
        var files = MarkdownTree.Flatten(_vm.Roots).Count(n => n is { IsFile: true, IsPlaceholder: false });
        TreeSummary.Text = Loc.F("{0} files in {1} folders", files, _vm.Roots.Count);
    }
}
