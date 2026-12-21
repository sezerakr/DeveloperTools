using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using DeveloperTools.Localization;
using DeveloperTools.Markdown;
using DeveloperTools.Tools;
using DeveloperTools.ViewModels;

namespace DeveloperTools.Views.Files;

/// <summary>
/// The rendered Markdown of the open file, updated 250 ms after the text stops changing. Ticking a task box
/// writes "[x]" / "[ ]" back through <see cref="FilesPageViewModel.ApplyEdit"/> (one undo step in the editor).
/// </summary>
public sealed class MarkdownPreview : UserControl
{
    /// <summary>New blocks rendered at once; the rest follow in idle-time batches so large files stay responsive.</summary>
    private const int SyncRenderBudget = 30;

    private const int BatchSize = 25;

    private readonly FilesPageViewModel _vm;
    private readonly ScrollViewer _scroll;
    private readonly StackPanel _host;
    private readonly DispatcherTimer _timer;

    /// <summary>Controls of the last render, by block position and source, reused while both are unchanged.</summary>
    private Dictionary<string, Control> _cache = new();

    private string? _cacheContext;
    private MarkdownRenderer? _renderer;
    private int _generation;
    private bool _isActive;
    private bool _stale = true;

    public MarkdownPreview(FilesPageViewModel vm)
    {
        _vm = vm;
        _host = new StackPanel { MaxWidth = 860 };
        _scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = _host
        };
        Content = _scroll;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            Render();
        };

        _vm.Document.TextChanged += (_, _) => Invalidate(debounce: true);
        _vm.DocumentLoaded += (_, _) =>
        {
            _scroll.Offset = default;
            Invalidate(debounce: false);
        };
        ActualThemeVariantChanged += (_, _) => Invalidate(debounce: false);
        SizeChanged += (_, e) => ApplyMargins(e.NewSize.Width);
        ApplyMargins(0);
    }

    /// <summary>Set by the page while this preview is on screen; hidden previews only remember that they are out of date.</summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            _isActive = value;
            if (value && _stale)
                Render();
        }
    }

    /// <summary>Scrolls to the same relative position as the editor (split mode).</summary>
    public void ScrollToRatio(double ratio)
    {
        var range = _scroll.Extent.Height - _scroll.Viewport.Height;
        if (range > 0)
            _scroll.Offset = new Vector(0, ratio * range);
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
            Render();
    }

    private void Render()
    {
        _stale = false;
        var generation = ++_generation;
        var saved = _scroll.Offset;

        // Anything that changes how every block looks (folder for images, theme) drops the reusable controls.
        var context = $"{_vm.CurrentFileDirectory}|{ActualThemeVariant}";
        if (context != _cacheContext)
        {
            _cache.Clear();
            _cacheContext = context;
        }

        _renderer = new MarkdownRenderer(this, _vm.CurrentFileDirectory, OnLinkClicked, ToggleTask);
        IReadOnlyList<PreviewBlock> blocks;
        try
        {
            blocks = _renderer.Parse(_vm.Document.Text);
        }
        catch (Exception e)
        {
            _cache.Clear();
            _host.Children.Clear();
            _host.Children.Add(new TextBlock { Text = Loc.F("Preview failed: {0}", e.Message), TextWrapping = TextWrapping.Wrap });
            return;
        }

        // A block's controls hold source offsets (task boxes), so they are reused only while the block starts
        // at the same place with the same text: edits further down the file leave the blocks above untouched.
        var pool = _cache;
        _cache = new Dictionary<string, Control>();
        var controls = new List<Control>(blocks.Count);
        var rendered = 0;
        var index = 0;
        for (; index < blocks.Count; index++)
        {
            var key = KeyOf(blocks[index]);
            if (!pool.Remove(key, out var control))
            {
                if (rendered == SyncRenderBudget)
                    break;
                control = _renderer.RenderTopLevel(blocks[index]);
                rendered++;
            }
            _cache[key] = control;
            controls.Add(control);
        }

        if (!_host.Children.SequenceEqual(controls))
        {
            _host.Children.Clear();
            _host.Children.AddRange(controls);
        }
        if (index < blocks.Count)
            RenderRemaining(generation, blocks, index);

        Dispatcher.UIThread.Post(() => _scroll.Offset = saved, DispatcherPriority.Loaded);
    }

    private void RenderRemaining(int generation, IReadOnlyList<PreviewBlock> blocks, int start)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _generation || _renderer is null)
                return; // a newer render replaced this one

            var end = Math.Min(blocks.Count, start + BatchSize);
            for (var i = start; i < end; i++)
            {
                var control = _renderer.RenderTopLevel(blocks[i]);
                _cache[KeyOf(blocks[i])] = control;
                _host.Children.Add(control);
            }
            if (end < blocks.Count)
                RenderRemaining(generation, blocks, end);
        }, DispatcherPriority.Background);
    }

    private static string KeyOf(PreviewBlock block) => $"{block.Block.Span.Start}|{block.Key}";

    /// <summary>Flips the task box whose "[" is at <paramref name="offset"/>, if the text still has one there.</summary>
    private void ToggleTask(int offset)
    {
        var document = _vm.Document;
        if (offset < 0 || offset + 2 >= document.TextLength
            || document.GetCharAt(offset) != '[' || document.GetCharAt(offset + 2) != ']')
            return;

        var mark = document.GetCharAt(offset + 1);
        _vm.ApplyEdit(new TextEdit(offset + 1, 1, mark == ' ' ? "x" : " "));
        Invalidate(debounce: false);
    }

    private async void OnLinkClicked(string url)
    {
        // async void: anything thrown here would end the app, so report it through the page instead.
        try
        {
            if (url.StartsWith('#'))
            {
                if (_renderer?.AnchorIndex.TryGetValue(url[1..], out var index) == true && index < _host.Children.Count)
                    _host.Children[index].BringIntoView();
                return;
            }
            await _vm.FollowLinkAsync(url);
        }
        catch (Exception e)
        {
            _vm.ReportLinkFailure(e);
        }
    }

    /// <summary>Tighter margins when the preview is narrow (split mode or a small window).</summary>
    private void ApplyMargins(double width)
    {
        var horizontal = width switch
        {
            < 520 => 18,
            < 800 => 28,
            _ => 48
        };
        _host.Margin = new Thickness(horizontal, horizontal < 48 ? 22 : 36, horizontal, 64);
    }
}
