using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// The size setting: everything in the window drawn larger (or smaller),
/// as a browser's zoom does. WinUI has no zoom of its own, so the window's
/// content is laid out in a smaller space and scaled up to fill it; it is
/// drawn at the scaled size's own resolution (RasterizationScale), so text
/// and icons stay sharp instead of being a stretched picture.
/// </summary>
public sealed partial class MainWindow
{
    private Grid? _scaleHost;
    private double _scale = 1;

    /// <summary>The sizes offered across the full 75%–200% zoom range.</summary>
    private static readonly double[] Scales = [0.75, 0.85, 0.9, 1.0, 1.1, 1.25, 1.4, 1.5, 1.75, 2.0];

    private void ApplyScale(double scale)
    {
        _scale = Math.Clamp(scale, 0.75, 2.0);
        if (_scaleHost is null)
        {
            // The window's content moves into a holder the size of the window.
            UIElement root = Root;
            Content = null;
            _scaleHost = new Grid();
            _scaleHost.Children.Add(root);
            Content = _scaleHost;
            _scaleHost.SizeChanged += (_, _) => FitScaled();
            // Moved to a screen with another scale: drawn for that one.
            _scaleHost.Loaded += (_, _) =>
            {
                if (_scaleHost.XamlRoot is XamlRoot xamlRoot)
                {
                    xamlRoot.Changed += (_, _) => FitScaled();
                }
                FitScaled();
            };
            Root.HorizontalAlignment = HorizontalAlignment.Left;
            Root.VerticalAlignment = VerticalAlignment.Top;
        }
        FitScaled();
        // Bigger text needs a bigger smallest window.
        ApplyMinimumSize();
    }

    private void FitScaled()
    {
        if (_scaleHost is null || _scaleHost.ActualWidth <= 0)
        {
            return;
        }
        Root.Width = _scaleHost.ActualWidth / _scale;
        Root.Height = _scaleHost.ActualHeight / _scale;
        Root.RenderTransform = Math.Abs(_scale - 1) < 0.001 ? null : new ScaleTransform { ScaleX = _scale, ScaleY = _scale };
        // Drawn at the pixels it ends up on, not drawn small and stretched.
        double screen = _scaleHost.XamlRoot?.RasterizationScale ?? 1;
        MessageItem.PixelsPerPoint = screen * _scale;
        try
        {
            Root.RasterizationScale = screen * _scale;
        }
        catch (Exception)
        {
            // Older Windows App SDK: the zoom stays as it was.
        }
    }

    /// <summary>Ctrl + and Ctrl - step through the sizes; Ctrl 0 goes back
    /// to 100%.</summary>
    private void AddScaleKeys()
    {
        foreach ((Windows.System.VirtualKey key, int step) in new[]
        {
            (Windows.System.VirtualKey.Add, 1), ((Windows.System.VirtualKey)187, 1),
            (Windows.System.VirtualKey.Subtract, -1), ((Windows.System.VirtualKey)189, -1),
            (Windows.System.VirtualKey.Number0, 0), (Windows.System.VirtualKey.NumberPad0, 0),
        })
        {
            var accelerator = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = key, Modifiers = Windows.System.VirtualKeyModifiers.Control };
            accelerator.Invoked += (_, args) =>
            {
                args.Handled = true;
                int at = Array.FindIndex(Scales, scale => Math.Abs(scale - _settings.Scale) < 0.001);
                double scale = step == 0 ? 1.0 : Scales[Math.Clamp((at < 0 ? 0 : at) + step, 0, Scales.Length - 1)];
                _settings.Scale = scale;
                _settings.Save();
                ApplyScale(scale);
            };
            Root.KeyboardAccelerators.Add(accelerator);
        }
    }

    /// <summary>The setting in Profile and settings.</summary>
    private ComboBox ScaleSetting()
    {
        var choice = new ComboBox
        {
            Header = Strings.T("Size of text and everything else"),
            ItemsSource = Scales.Select(scale => $"{scale * 100:0}%").ToList(),
            SelectedIndex = Math.Max(0, Array.FindIndex(Scales, scale => Math.Abs(scale - _settings.Scale) < 0.001)),
            MinWidth = 280,
            Margin = new Thickness(0, 8, 0, 0),
        };
        choice.SelectionChanged += (_, _) =>
        {
            double scale = Scales[Math.Max(0, choice.SelectedIndex)];
            _settings.Scale = scale;
            _settings.Save();
            ApplyScale(scale);
        };
        return choice;
    }
}
