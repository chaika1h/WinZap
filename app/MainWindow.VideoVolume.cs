using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WinZap;

/// <summary>
/// The video's volume: a slider that opens to the right of the speaker
/// button while the pointer is on them, in room the video's line gives up.
/// The mouse wheel over either turns the volume up or down.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The slider's width when open, on a wide bar and a narrow one.</summary>
    private double _videoVolumeWidth = VolumeWidest;
    private const double VolumeWidest = 92, VolumeNarrowest = 60;

    private Grid BuildInlineVolume()
    {
        _videoVolume = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            Value = 100,
            Margin = new Thickness(6, 0, 10, 0),
            IsThumbToolTipEnabled = false,
            IsTabStop = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Width = VolumeWidest - 16,
        };
        SliderOnVideo(_videoVolume, OnVideo());
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_videoVolume, Strings.T("Volume"));
        _videoVolume.ValueChanged += (_, args) => SetVideoVolume(args.NewValue);
        _videoVolume.PointerWheelChanged += VolumeWheel;
        _videoMuteBtn.PointerWheelChanged += VolumeWheel;
        // Dragged off its end, it stays until let go.
        _videoVolume.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => _videoVolumeDragging = true), true);
        var letGo = new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) =>
        {
            _videoVolumeDragging = false;
            SyncInlineVolume();
        });
        _videoVolume.AddHandler(UIElement.PointerReleasedEvent, letGo, true);
        _videoVolume.AddHandler(UIElement.PointerCaptureLostEvent, letGo, true);
        _videoVolumeBox = new Grid { Width = 0, Opacity = 0, IsHitTestVisible = false };
        _videoVolumeBox.Children.Add(_videoVolume);
        return _videoVolumeBox;
    }

    private void FitInlineVolume(double bar)
    {
        _videoVolumeWidth = bar >= 420 ? VolumeWidest : VolumeNarrowest;
        _videoVolume.Width = _videoVolumeWidth - 16;
        if (_videoVolumeOpen)
        {
            _videoVolumeMotion?.Stop();
            _videoVolumeBox.Width = _videoVolumeWidth;
        }
    }

    /// <summary>The slider beside the speaker, opened or closed as the
    /// pointer comes and goes: what is after it moves over.</summary>
    private void SyncInlineVolume()
    {
        bool open = _videoVolumeHovered || _videoVolumeDragging;
        if (open == _videoVolumeOpen)
        {
            return;
        }
        _videoVolumeOpen = open;
        double fromWidth = _videoVolumeBox.Width, fromOpacity = _videoVolumeBox.Opacity;
        _videoVolumeMotion?.Stop();
        _videoVolumeBox.IsHitTestVisible = open;
        _videoVolumeBox.Width = open ? _videoVolumeWidth : 0;
        _videoVolumeBox.Opacity = open ? 1 : 0;
        if (!_uiSettings.AnimationsEnabled)
        {
            return;
        }
        int time = open ? Motion.Normal : Motion.Fast;
        var story = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        story.Children.Add(Motion.Tween(_videoVolumeBox, "Width", fromWidth, _videoVolumeBox.Width, time, Motion.DecelerateMid, layout: true));
        story.Children.Add(Motion.Tween(_videoVolumeBox, "Opacity", fromOpacity, _videoVolumeBox.Opacity, time, Motion.EasyEase));
        story.Completed += (_, _) => story.Stop();
        _videoVolumeMotion = story;
        story.Begin();
    }

    private void VolumeWheel(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs args)
    {
        int delta = args.GetCurrentPoint(null).Properties.MouseWheelDelta;
        if (delta != 0)
        {
            AdjustVolume(delta > 0 ? 0.05 : -0.05);
            args.Handled = true;
        }
    }
}
