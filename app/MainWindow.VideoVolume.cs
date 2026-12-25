using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WinZap;

/// <summary>
/// The video's volume: a slider that opens to the right of the speaker
/// button while the pointer is on them. Where there is room the time moves
/// over for it; on a narrow video it takes the time's place meanwhile, and
/// on the narrowest the right buttons' too. The mouse wheel over either
/// turns the volume up or down.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>What the bar's buttons leave for the slider and the time.</summary>
    private double _videoVolumeRoom = double.PositiveInfinity;
    /// <summary>The slider's width when open, and the least it is any use at.</summary>
    private double _videoVolumeWidth = VolumeWidest;
    private const double VolumeWidest = 92, VolumeNarrowest = 60;
    /// <summary>A button of the bar, with the gap after it.</summary>
    private const double BarButtonSpace = 38;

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

    /// <summary>The slider and the time made to fit in what the buttons
    /// leave of the bar.</summary>
    private void FitInlineVolume(double room, int rightButtons)
    {
        _videoVolumeRoom = room;
        // A long one is cut short, not laid over the buttons after it.
        _videoTime.MaxWidth = Math.Max(0, room - 16);
        _videoVolumeWidth = room >= VolumeNarrowest
            ? Math.Min(room, VolumeWidest)
            : Math.Clamp(room + rightButtons * BarButtonSpace, 48, VolumeWidest);
        _videoVolume.Width = _videoVolumeWidth - 16;
        if (_videoVolumeOpen)
        {
            _videoVolumeMotion?.Stop();
            _videoVolumeBox.Width = _videoVolumeWidth;
            MakeRoomForVolume();
        }
    }

    /// <summary>What the open slider needs the place of fades, and is back
    /// as it closes.</summary>
    private void MakeRoomForVolume()
    {
        Give(_videoTime, _videoVolumeOpen && _videoTime.ActualWidth + 16 > _videoVolumeRoom - _videoVolumeWidth);
        Give(_videoRight, _videoVolumeOpen && _videoVolumeRoom < VolumeNarrowest);

        void Give(FrameworkElement part, bool away)
        {
            part.IsHitTestVisible = !away;
            double to = away ? 0 : 1;
            if (part.Opacity == to)
            {
                return;
            }
            if (_uiSettings.AnimationsEnabled)
            {
                Motion.Fade(part, to, Motion.Faster, Motion.EasyEase);
            }
            else
            {
                Motion.Cancel(part);
                part.Opacity = to;
            }
        }
    }

    /// <summary>The slider beside the speaker, opened or closed as the
    /// pointer comes and goes: the time after it moves over.</summary>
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
        MakeRoomForVolume();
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
