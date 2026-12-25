using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// An album's photo while messages are selected: picked, it steps back a
/// little, the chat's colour showing round it, and the checkbox on its corner
/// (the same one the rows have) is ticked, or shows a dash when only some of
/// what a "+N" tile stands for are. On a grid that holds the photo in a
/// border, by itself; the rest is made the first time it is asked for.
/// </summary>
public sealed partial class PhotoPick : DependencyObject
{
    /// <summary>A <see cref="Picked"/>, as its number.</summary>
    public static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(int), typeof(PhotoPick),
        new PropertyMetadata(0, (element, args) =>
        {
            if (element is not Grid host)
            {
                return;
            }
            if (host.GetValue(TileProperty) is not Tile tile)
            {
                tile = new Tile(host);
                host.SetValue(TileProperty, tile);
            }
            tile.Show((Picked)(int)args.NewValue);
        }));

    public static int GetState(DependencyObject element) => (int)element.GetValue(StateProperty);

    public static void SetState(DependencyObject element, int value) => element.SetValue(StateProperty, value);

    private static readonly DependencyProperty TileProperty = DependencyProperty.RegisterAttached(
        "Tile", typeof(object), typeof(PhotoPick), new PropertyMetadata(null));

    private sealed class Tile
    {
        /// <summary>How large a picked photo is, of its tile.</summary>
        private const double Back = 0.9;

        private readonly Grid _host;
        private readonly Border _face;
        private readonly Border _ground;
        private readonly Border _box;
        private readonly FontIcon _mark;
        private Picked _shown;

        public Tile(Grid host)
        {
            _host = host;
            _face = (Border)host.Children[0];
            _face.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
            _face.RenderTransform = new ScaleTransform();
            _ground = new Border { IsHitTestVisible = false, Background = ChatAccent.Fill, Opacity = 0.47 };
            _mark = new FontIcon { FontSize = 16, Foreground = Theme.Brush("TextOnAccentFillColorPrimaryBrush") };
            _box = new Border
            {
                Width = 20,
                Height = 20,
                Margin = new Thickness(0, 7, 7, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.White),
                CornerRadius = new CornerRadius(5),
                IsHitTestVisible = false,
                Child = _mark,
            };
        }

        public void Show(Picked state)
        {
            bool still = !Motion.Enabled || !_host.IsLoaded;
            bool was = _shown is Picked.Some or Picked.All;
            bool picked = state is Picked.Some or Picked.All;
            if (state == Picked.Off)
            {
                TakeBox(still);
            }
            else
            {
                _mark.Glyph = state == Picked.All ? PickRing.Tick : state == Picked.Some ? PickRing.Dash : "";
                _box.Background = picked ? ChatAccent.Fill : new SolidColorBrush(Windows.UI.Color.FromArgb(0x5C, 0, 0, 0));
                _box.BorderThickness = new Thickness(picked ? 0 : 1.5);
                if (_shown == Picked.Off)
                {
                    PutBox(still);
                }
            }
            if (picked != was)
            {
                Step(picked, still);
            }
            _shown = state;
        }

        private void PutBox(bool still)
        {
            if (!_host.Children.Contains(_box))
            {
                _box.Opacity = 0;
                _host.Children.Add(_box);
            }
            if (still)
            {
                Motion.Cancel(_box);
                _box.Opacity = 1;
            }
            else
            {
                Motion.Fade(_box, 1, Motion.Fast, Motion.EasyEase);
            }
        }

        private void TakeBox(bool still)
        {
            if (still)
            {
                Motion.Cancel(_box);
                _host.Children.Remove(_box);
            }
            else
            {
                Motion.Fade(_box, 0, Motion.Fast, Motion.EasyEase, () => _host.Children.Remove(_box));
            }
        }

        /// <summary>Back, over the chat's colour, or up to the tile's edges
        /// again, the colour then gone from behind it.</summary>
        private void Step(bool back, bool still)
        {
            if (back && !_host.Children.Contains(_ground))
            {
                _host.Children.Insert(0, _ground);
            }
            // Coming up it has the tile's own corners, so that it fills them
            // exactly once there, and only then none of its own.
            _face.CornerRadius = new CornerRadius(back ? 8 : 4);
            Motion.Scale(_face, back ? Back : 1, still, () =>
            {
                if (!back)
                {
                    _face.CornerRadius = default;
                    _host.Children.Remove(_ground);
                }
            });
        }
    }
}
