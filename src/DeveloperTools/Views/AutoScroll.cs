using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace DeveloperTools.Views;

/// <summary>A custom scrolling control (not a <see cref="ScrollViewer"/>) that middle-click auto-scroll can drive.</summary>
public interface IAutoScrollTarget
{
    Vector Offset { get; set; }
    Size Extent { get; }
    Size Viewport { get; }
}

/// <summary>
/// Middle-click auto-scroll, like in browsers. Press the middle button over something scrollable: a glyph appears at
/// the pointer and the content scrolls toward wherever the pointer is relative to it, faster the farther away.
/// A click (press and release without moving) keeps it going until any button, key, wheel turn, or the pointer
/// leaving the window; holding and dragging scrolls only while the button is down. Scrolling is done by setting
/// <see cref="ScrollViewer.Offset"/> (or <see cref="IAutoScrollTarget.Offset"/>) once per animation frame.
/// </summary>
public static class AutoScroll
{
    private const double DeadZone = 12, Gain = 0.25, MaxSpeed = 80;
    private const double ClickThreshold = 4;
    private const long ClickMaxMs = 500;

    private static readonly ConditionalWeakTable<TopLevel, Controller> Controllers = new();

    /// <summary>Installs the behaviour on a top level (once; repeated calls are ignored).</summary>
    public static void Install(TopLevel top)
    {
        if (Controllers.TryGetValue(top, out _))
            return;
        var controller = new Controller(top);
        Controllers.Add(top, controller);
        controller.Attach();
    }

    /// <summary>Removes the behaviour again and stops any running auto-scroll.</summary>
    public static void Uninstall(TopLevel top)
    {
        if (Controllers.TryGetValue(top, out var controller))
        {
            controller.Detach();
            Controllers.Remove(top);
        }
    }

    // ------------------------------------------------------------------ pure logic

    /// <summary>Pixels per frame for a pointer offset from the anchor: nothing inside the 12 px dead zone, then 0.25 px per px beyond it, capped at 80.</summary>
    public static double Speed(double distance)
    {
        var magnitude = Math.Abs(distance);
        if (magnitude <= DeadZone)
            return 0;
        return Math.Sign(distance) * Math.Min((magnitude - DeadZone) * Gain, MaxSpeed);
    }

    public readonly record struct ScrollInfo(Vector Offset, Size Extent, Size Viewport);

    public enum Mode { Click, Drag }

    /// <summary>Which directions have something to scroll (more than a pixel of overflow).</summary>
    public static (bool X, bool Y) CanScroll(ScrollInfo info) =>
        (info.Extent.Width - info.Viewport.Width > 1, info.Extent.Height - info.Viewport.Height > 1);

    /// <summary>Index of the first (nearest) candidate that can scroll in either direction, or -1.</summary>
    public static int ChooseTarget(IReadOnlyList<ScrollInfo> candidates)
    {
        for (var i = 0; i < candidates.Count; i++)
        {
            var (x, y) = CanScroll(candidates[i]);
            if (x || y)
                return i;
        }
        return -1;
    }

    public static bool ExceedsThreshold(Point press, Point current) =>
        Math.Abs(current.X - press.X) > ClickThreshold || Math.Abs(current.Y - press.Y) > ClickThreshold;

    /// <summary>Press and release that stay put and are quick make click mode; anything else is a drag.</summary>
    public static Mode DecideMode(Point press, Point release, long elapsedMs, bool movedBeyondThreshold) =>
        !movedBeyondThreshold && !ExceedsThreshold(press, release) && elapsedMs <= ClickMaxMs ? Mode.Click : Mode.Drag;

    /// <summary>The next offset for a pointer that is (dx, dy) away from the anchor: only scrollable directions move, clamped to the range.</summary>
    public static Vector Step(ScrollInfo info, double dx, double dy)
    {
        var (canX, canY) = CanScroll(info);
        var maxX = Math.Max(info.Extent.Width - info.Viewport.Width, 0);
        var maxY = Math.Max(info.Extent.Height - info.Viewport.Height, 0);
        var x = canX ? info.Offset.X + Speed(dx) : info.Offset.X;
        var y = canY ? info.Offset.Y + Speed(dy) : info.Offset.Y;
        return new Vector(Math.Clamp(x, 0, maxX), Math.Clamp(y, 0, maxY));
    }

    // ------------------------------------------------------------------ interaction

    private sealed class Controller(TopLevel top)
    {
        private object? _target;
        private bool _active;
        private Mode? _mode;
        private bool _movedOut;
        private Point _anchor, _pointer;
        private long _pressedAt;
        private int _generation;
        private Glyph? _glyph;
        private Panel? _layer;
        private Window? _window;

        public void Attach()
        {
            top.AddHandler(InputElement.PointerPressedEvent, OnPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
            top.AddHandler(InputElement.PointerReleasedEvent, OnReleased, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
            top.AddHandler(InputElement.PointerMovedEvent, OnMoved, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
            top.AddHandler(InputElement.PointerWheelChangedEvent, OnWheel, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
            top.AddHandler(InputElement.KeyDownEvent, OnKey, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
            top.PointerExited += OnExited;
            if (top is Window window)
            {
                _window = window;
                window.Deactivated += OnDeactivated;
            }
        }

        public void Detach()
        {
            Stop();
            top.RemoveHandler(InputElement.PointerPressedEvent, OnPressed);
            top.RemoveHandler(InputElement.PointerReleasedEvent, OnReleased);
            top.RemoveHandler(InputElement.PointerMovedEvent, OnMoved);
            top.RemoveHandler(InputElement.PointerWheelChangedEvent, OnWheel);
            top.RemoveHandler(InputElement.KeyDownEvent, OnKey);
            top.PointerExited -= OnExited;
            if (_window is not null)
                _window.Deactivated -= OnDeactivated;
        }

        private void OnPressed(object? sender, PointerPressedEventArgs e)
        {
            if (_active)
            {
                // Any button ends click-mode auto-scroll; the press is swallowed so it does not also act on what is underneath.
                Stop();
                e.Handled = true;
                return;
            }
            if (e.GetCurrentPoint(top).Properties.PointerUpdateKind != PointerUpdateKind.MiddleButtonPressed)
                return;
            if (e.Source is not Visual source || FindTarget(source) is not { } target)
                return; // nothing scrolls here: leave the middle click alone

            _target = target;
            _anchor = _pointer = e.GetPosition(top);
            _pressedAt = Environment.TickCount64;
            _movedOut = false;
            _mode = null;
            _active = true;
            e.Handled = true;
            ShowGlyph();
            RequestFrame();
        }

        private void OnReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (!_active || _mode is not null || e.InitialPressMouseButton != MouseButton.Middle)
                return;
            e.Handled = true;
            _pointer = e.GetPosition(top);
            _mode = DecideMode(_anchor, _pointer, Environment.TickCount64 - _pressedAt, _movedOut);
            if (_mode == Mode.Drag)
                Stop();
        }

        private void OnMoved(object? sender, PointerEventArgs e)
        {
            if (!_active)
                return;
            _pointer = e.GetPosition(top);
            if (ExceedsThreshold(_anchor, _pointer))
                _movedOut = true;
        }

        private void OnWheel(object? sender, PointerWheelEventArgs e) => Stop();
        private void OnKey(object? sender, KeyEventArgs e) => Stop();
        private void OnExited(object? sender, PointerEventArgs e) => Stop();
        private void OnDeactivated(object? sender, EventArgs e) => Stop();

        private void Stop()
        {
            if (!_active && _glyph is null)
                return;
            _active = false;
            _mode = null;
            _target = null;
            _generation++;
            if (_glyph is not null)
            {
                _layer?.Children.Remove(_glyph);
                _glyph = null;
                _layer = null;
            }
        }

        // ------------------------------------------------------------------ per frame

        private void RequestFrame()
        {
            var generation = _generation;
            top.RequestAnimationFrame(_ =>
            {
                if (!_active || generation != _generation)
                    return;
                Tick();
                if (_active && generation == _generation)
                    RequestFrame();
            });
        }

        private void Tick()
        {
            if (_target is null)
                return;
            if (!Read(_target, out var info))
            {
                Stop(); // the target left the tree
                return;
            }
            var next = Step(info, _pointer.X - _anchor.X, _pointer.Y - _anchor.Y);
            if (next != info.Offset)
                Write(_target, next);
            _glyph?.Update(CanScroll(info));
        }

        // ------------------------------------------------------------------ targets

        private static object? FindTarget(Visual source)
        {
            var objects = new List<object>();
            var infos = new List<ScrollInfo>();
            for (Visual? visual = source; visual is not null; visual = visual.GetVisualParent())
            {
                if (Read(visual, out var info))
                {
                    objects.Add(visual);
                    infos.Add(info);
                }
            }
            var index = ChooseTarget(infos);
            return index < 0 ? null : objects[index];
        }

        private static bool Read(object target, out ScrollInfo info)
        {
            switch (target)
            {
                case IAutoScrollTarget custom when target is Visual visual && visual.IsAttachedToVisualTree():
                    info = new ScrollInfo(custom.Offset, custom.Extent, custom.Viewport);
                    return true;
                case ScrollViewer viewer when viewer.IsAttachedToVisualTree():
                    info = new ScrollInfo(viewer.Offset, viewer.Extent, viewer.Viewport);
                    return true;
            }
            info = default;
            return false;
        }

        private static void Write(object target, Vector offset)
        {
            if (target is IAutoScrollTarget custom)
                custom.Offset = offset;
            else if (target is ScrollViewer viewer)
                viewer.Offset = offset;
        }

        // ------------------------------------------------------------------ glyph

        private void ShowGlyph()
        {
            if (OverlayLayer.GetOverlayLayer(top) is not { } layer || _target is null || !Read(_target, out var info))
                return;
            var glyph = new Glyph();
            glyph.Update(CanScroll(info));
            Canvas.SetLeft(glyph, _anchor.X - Glyph.Size / 2);
            Canvas.SetTop(glyph, _anchor.Y - Glyph.Size / 2);
            layer.Children.Add(glyph);
            _layer = layer;
            _glyph = glyph;
        }
    }

    /// <summary>The anchor marker: a circle with an arrow for every direction that can scroll, drawn in theme colors.</summary>
    private sealed class Glyph : Control
    {
        public const double Size = 28;
        private bool _x, _y;

        public Glyph()
        {
            Width = Height = Size;
            IsHitTestVisible = false;
        }

        public void Update((bool X, bool Y) can)
        {
            if (can == (_x, _y))
                return;
            (_x, _y) = can;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            var fill = Brush("Bg.Surface");
            var ink = Brush("Fg.Secondary");
            var pen = new Pen(ink, 1.5);
            var c = new Point(Size / 2, Size / 2);
            context.DrawEllipse(fill, pen, c, Size / 2 - 1, Size / 2 - 1);
            context.DrawEllipse(ink, null, c, 2, 2);
            if (_y)
            {
                Arrow(context, ink, c, 0, -1);
                Arrow(context, ink, c, 0, 1);
            }
            if (_x)
            {
                Arrow(context, ink, c, -1, 0);
                Arrow(context, ink, c, 1, 0);
            }
        }

        private static void Arrow(DrawingContext context, IBrush ink, Point c, double dx, double dy)
        {
            const double reach = 9, half = 3.5, depth = 3.5;
            var tip = new Point(c.X + dx * reach, c.Y + dy * reach);
            var back = new Point(tip.X - dx * depth, tip.Y - dy * depth);
            var a = new Point(back.X - dy * half, back.Y + dx * half);
            var b = new Point(back.X + dy * half, back.Y - dx * half);
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(tip, true);
                g.LineTo(a);
                g.LineTo(b);
                g.EndFigure(true);
            }
            context.DrawGeometry(ink, null, geometry);
        }

        private IBrush Brush(string key) =>
            this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : Brushes.Gray;
    }
}
