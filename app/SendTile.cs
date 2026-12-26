using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// The small picture of one of several about to be sent. The one shown has a
/// ring round it; the pointer brings up the cross that takes it out, which
/// the one shown always has. A dot says that it has a caption.
/// </summary>
internal sealed class SendTile
{
    private const double Side = 52, Round = 8;

    private readonly Border _picture, _ring, _dot;
    private readonly Grid _marks;
    private readonly Button _open, _remove;
    private ImageSource? _shown;
    private string _kind = "";
    private bool _once, _over, _picked;

    public SendTile(Action open, Action remove)
    {
        _picture = new Border { CornerRadius = new CornerRadius(Round), Width = Side, Height = Side };
        _marks = new Grid { IsHitTestVisible = false };
        _open = InfoPieces.Quiet(new Grid { Children = { _picture, _marks } }, Side, null, open);
        _open.Width = Side;
        _open.CornerRadius = new CornerRadius(Round);
        _ring = new Border
        {
            CornerRadius = new CornerRadius(Round + 4),
            BorderThickness = new Thickness(2),
            BorderBrush = Theme.Brush("AccentFillColorDefaultBrush"),
            Opacity = 0,
            IsHitTestVisible = false,
        };
        _dot = new Border
        {
            Width = 9,
            Height = 9,
            Margin = new Thickness(9, 0, 0, 9),
            CornerRadius = new CornerRadius(4.5),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x66, 0, 0, 0)),
            Background = new SolidColorBrush(Microsoft.UI.Colors.White),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        _remove = InfoPieces.Quiet(
            new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xD0, 0x1C, 0x1A, 0x19)),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF)),
                Child = FluentIcons.MakeSmall(FluentIcons.Small.Dismiss, 9, new SolidColorBrush(Microsoft.UI.Colors.White)),
            },
            24, Strings.T("Remove"), remove);
        _remove.Width = 24;
        _remove.CornerRadius = new CornerRadius(12);
        _remove.HorizontalAlignment = HorizontalAlignment.Right;
        _remove.VerticalAlignment = VerticalAlignment.Top;
        _remove.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Faster) };
        _picture.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) };
        _ring.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) };
        View = new Grid
        {
            Width = Side + 10,
            Height = Side + 10,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Children = { new Border { Margin = new Thickness(1), Child = _ring }, _open, _dot, _remove },
        };
        _open.HorizontalAlignment = HorizontalAlignment.Center;
        View.PointerEntered += (_, _) => Over(true);
        View.PointerExited += (_, _) => Over(false);
        View.PointerCanceled += (_, _) => Over(false);
    }

    public Grid View { get; }

    private void Over(bool on)
    {
        _over = on;
        Lift();
    }

    private void Lift()
    {
        bool up = _over || _picked;
        _picture.Opacity = up ? 1 : 0.72;
        _remove.Opacity = up ? 1 : 0;
        _remove.IsHitTestVisible = up;
    }

    /// <param name="still">Being sent: none is taken out any more.</param>
    public void Show(ImageSource? picture, string name, string kind, bool once, bool said, bool picked, bool still)
    {
        _picked = picked;
        _ring.Opacity = picked ? 1 : 0;
        _dot.Visibility = said ? Visibility.Visible : Visibility.Collapsed;
        _remove.Visibility = still ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(_open, picked ? $"{name}, {Strings.T("Selected")}" : name);
        AutomationProperties.SetName(_remove, Strings.F($"Remove {name}"));
        ToolTipService.SetToolTip(_open, name);
        Lift();
        bool plain = picture is null;
        if (ReferenceEquals(_shown, picture) && kind == _kind && once == _once)
        {
            return;
        }
        (_shown, _kind, _once) = (picture, kind, once);
        _picture.Background = plain
            ? Theme.Brush("CardBackgroundFillColorDefaultBrush")
            : new ImageBrush { ImageSource = picture, Stretch = Stretch.UniformToFill };
        _marks.Children.Clear();
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        if (plain)
        {
            FrameworkElement icon = FluentIcons.Make(
                kind == "audio" ? FluentIcons.Audio : FluentIcons.Document, 22, Theme.Brush("AccentTextFillColorPrimaryBrush"));
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            _marks.Children.Add(icon);
        }
        else if (kind == "video")
        {
            _marks.Children.Add(Disc(FluentIcons.Make(FluentIcons.Play, 11, white), 22, HorizontalAlignment.Center, VerticalAlignment.Center));
        }
        if (once)
        {
            _marks.Children.Add(Disc(FluentIcons.Make(FluentIcons.Once, 14, white), 18, HorizontalAlignment.Right, VerticalAlignment.Bottom));
        }
    }

    private static Border Disc(FrameworkElement icon, double size, HorizontalAlignment across, VerticalAlignment down)
    {
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        return new Border
        {
            Width = size,
            Height = size,
            Margin = new Thickness(4),
            CornerRadius = new CornerRadius(size / 2),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xA0, 0, 0, 0)),
            HorizontalAlignment = across,
            VerticalAlignment = down,
            Child = icon,
        };
    }
}
