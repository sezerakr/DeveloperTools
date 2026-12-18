using System;
using System.ComponentModel;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using DeveloperTools.Localization;
using DeveloperTools.ViewModels;

namespace DeveloperTools.Views.Files;

/// <summary>The open image (<see cref="FilesPageViewModel.ImageBytes"/>), fitted to the pane or at 100%.</summary>
public sealed class ImagePreview : UserControl
{
    private readonly FilesPageViewModel _vm;
    private readonly Action _sizeChanged;
    private readonly Image _image = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _error;
    private readonly RadioButton _fit;
    private Bitmap? _bitmap;

    /// <param name="sizeChanged">Called when a new image is shown (the page puts its size in the status bar).</param>
    public ImagePreview(FilesPageViewModel vm, Action sizeChanged)
    {
        _vm = vm;
        _sizeChanged = sizeChanged;

        _scroll = new ScrollViewer { Content = _image, Padding = new Thickness(24) };
        _error = new TextBlock
        {
            Text = Loc.T("This image can't be shown."),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false
        };
        _error.Classes.Add("secondary");

        _fit = Segment(Loc.T("Fit"), Loc.T("Fit the image to the pane"));
        var actual = Segment(Loc.T("100%"), Loc.T("Show the image at its actual size"));
        _fit.IsChecked = true;
        _fit.IsCheckedChanged += (_, _) => ApplyZoom();

        var segmented = new Border
        {
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _fit, actual } },
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 12, 16, 0)
        };
        segmented.Classes.Add("segmented");

        Content = new Panel { Children = { _scroll, _error, segmented } };

        _vm.PropertyChanged += OnViewModelPropertyChanged;
        ApplyZoom();
        ShowImage();
    }

    /// <summary>Size of the shown image in pixels, or null when there is none.</summary>
    public PixelSize? PixelSize => _bitmap?.PixelSize;

    private static RadioButton Segment(string text, string tip)
    {
        var button = new RadioButton { Content = text, GroupName = "filesimagezoom" };
        button.Classes.Add("segment");
        ToolTip.SetTip(button, tip);
        return button;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FilesPageViewModel.ImageBytes))
            ShowImage();
    }

    private void ShowImage()
    {
        var old = _bitmap;
        _bitmap = null;
        if (_vm.ImageBytes is { } bytes)
        {
            try
            {
                using var stream = new MemoryStream(bytes);
                _bitmap = new Bitmap(stream);
            }
            catch (Exception)
            {
                _bitmap = null; // unsupported or damaged image: say so instead of failing
            }
        }

        _image.Source = _bitmap;
        old?.Dispose();
        _error.IsVisible = _vm.ImageBytes is not null && _bitmap is null;
        _sizeChanged();
    }

    /// <summary>Fit: shrink large images to the pane (small ones stay sharp at their size). 100%: scroll around.</summary>
    private void ApplyZoom()
    {
        var fit = _fit.IsChecked == true;
        _image.Stretch = fit ? Stretch.Uniform : Stretch.None;
        _image.StretchDirection = StretchDirection.DownOnly;
        var bars = fit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        _scroll.HorizontalScrollBarVisibility = bars;
        _scroll.VerticalScrollBarVisibility = bars;
    }
}
