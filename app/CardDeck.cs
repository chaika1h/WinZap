using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace WinZap;

/// <summary>
/// A business's cards to swipe through, under its message: each with its
/// picture, its words and its own buttons, as many beside each other as there
/// is room for. The arrows go one card along, a touchpad's sideways swipe as
/// far as it goes; the wheel goes on scrolling the chat. Set on a panel in the
/// bubble's template (local:CardDeck.Message).
/// </summary>
public sealed partial class CardDeck : DependencyObject
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.RegisterAttached(
        "Message", typeof(MessageItem), typeof(CardDeck), new PropertyMetadata(null, (element, args) =>
        {
            if (element is Panel panel)
            {
                panel.Children.Clear();
                if (args.NewValue is MessageItem { HasDeck: true } message)
                {
                    panel.Children.Add(new Deck(message).View);
                }
            }
        }));

    public static MessageItem? GetMessage(DependencyObject element) => (MessageItem?)element.GetValue(MessageProperty);

    public static void SetMessage(DependencyObject element, MessageItem? value) => element.SetValue(MessageProperty, value);

    private sealed class Deck
    {
        private const double CardWide = 236, Between = 8, PictureHigh = 144;
        /// <summary>It is never wider than this, however wide the chat.</summary>
        private const double Widest = 4 * CardWide + 3 * Between;

        private readonly int _count;
        private readonly Grid _window;
        private readonly StackPanel _strip = new() { Orientation = Orientation.Horizontal, Spacing = Between };
        private readonly TranslateTransform _move = new();
        private readonly Button _back, _on;
        private readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 4) };
        private Storyboard? _slide;
        private FrameworkElement? _row;
        /// <summary>How far along it is.</summary>
        private double _at;

        public StackPanel View { get; }

        public Deck(MessageItem message)
        {
            List<BusinessCard> cards = message.Business.Deck;
            _count = cards.Count;
            _strip.RenderTransform = _move;
            for (int index = 0; index < cards.Count; index++)
            {
                FrameworkElement card = Card(message, cards[index], index);
                int place = index;
                // A button of a card out of sight reached with Tab: that card.
                card.GotFocus += (_, _) => See(place);
                _strip.Children.Add(card);
                _dots.Children.Add(new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3) });
            }
            _window = new Grid { HorizontalAlignment = HorizontalAlignment.Left, Children = { _strip } };
            _window.SizeChanged += (_, args) => _window.Clip = new RectangleGeometry { Rect = new Rect(default, args.NewSize) };
            _back = Arrow(FluentIcons.Small.ChevronLeft, Strings.T("Previous card"), HorizontalAlignment.Left, -1);
            _on = Arrow(FluentIcons.Small.ChevronRight, Strings.T("Next card"), HorizontalAlignment.Right, 1);
            var stage = new Grid { HorizontalAlignment = HorizontalAlignment.Left, Children = { _window, _back, _on } };
            View = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, Children = { stage, _dots } };
            AutomationProperties.SetName(stage, Strings.T("Cards"));
            stage.PointerWheelChanged += (_, args) =>
            {
                Microsoft.UI.Input.PointerPointProperties wheel = args.GetCurrentPoint(stage).Properties;
                if (wheel.IsHorizontalMouseWheel)
                {
                    args.Handled = true;
                    Go(_at + wheel.MouseWheelDelta, glide: false);
                }
            };
            Fit();
            View.Loaded += (_, _) =>
            {
                _row = Ui.FindAncestor<ListViewItem>(View);
                if (_row is not null)
                {
                    _row.SizeChanged += RowSized;
                }
                Fit();
            };
            View.Unloaded += (_, _) =>
            {
                if (_row is not null && !View.IsLoaded)
                {
                    _row.SizeChanged -= RowSized;
                    _row = null;
                }
            };
        }

        private void RowSized(object sender, SizeChangedEventArgs args) => Fit();

        private double Whole => (_count * CardWide) + ((_count - 1) * Between);

        /// <summary>As wide as the chat has room for beside the message's edge.</summary>
        private void Fit()
        {
            double room = Widest;
            if (_row is { ActualWidth: > 0 } row)
            {
                double left = View.TransformToVisual(row).TransformPoint(default).X;
                room = Math.Max(CardWide, row.ActualWidth - left - 24);
            }
            _window.Width = Math.Min(Whole, Math.Min(room, Widest));
            Go(_at, glide: false);
        }

        private void Go(double to, bool glide)
        {
            double last = Math.Max(0, Whole - _window.Width);
            _at = Math.Clamp(to, 0, last);
            double from = _move.X;
            _slide?.Stop();
            _slide = null;
            _move.X = -_at;
            if (glide && Motion.Enabled && from != -_at)
            {
                _slide = new Storyboard();
                _slide.Children.Add(Motion.Tween(_move, "X", from, -_at, Motion.Slow, Motion.DecelerateMax));
                _slide.Begin();
            }
            bool all = last <= 0;
            _back.Visibility = _at > 1 ? Visibility.Visible : Visibility.Collapsed;
            _on.Visibility = _at < last - 1 ? Visibility.Visible : Visibility.Collapsed;
            _dots.Visibility = all ? Visibility.Collapsed : Visibility.Visible;
            // At the end the last ones are all in sight: the dot is the last one's.
            int first = _at >= last - 1 && _at > 1 ? _count - 1 : (int)Math.Round(_at / (CardWide + Between));
            for (int index = 0; index < _dots.Children.Count; index++)
            {
                var dot = (Border)_dots.Children[index];
                dot.Width = index == first ? 16 : 6;
                dot.Opacity = index == first ? 1 : 0.35;
                dot.Background = index == first ? ChatAccent.Fill : Theme.Brush("TextFillColorSecondaryBrush");
            }
        }

        /// <summary>One card along, to where one begins.</summary>
        private void Step(int way)
        {
            const double step = CardWide + Between;
            double place = _at / step;
            Go((way > 0 ? Math.Floor(place + 0.01) + 1 : Math.Ceiling(place - 0.01) - 1) * step, glide: true);
        }

        private void See(int card)
        {
            double left = card * (CardWide + Between);
            if (left < _at)
            {
                Go(left, glide: true);
            }
            else if (left + CardWide > _at + _window.Width)
            {
                Go(left + CardWide - _window.Width, glide: true);
            }
        }

        private Button Arrow(string icon, string name, HorizontalAlignment side, int way)
        {
            Button arrow = InfoPieces.Quiet(FluentIcons.MakeSmall(icon, 16), 36, name, () => Step(way));
            arrow.Width = 36;
            arrow.Margin = new Thickness(6, 0, 6, 0);
            arrow.CornerRadius = new CornerRadius(18);
            arrow.HorizontalAlignment = side;
            arrow.BorderThickness = new Thickness(1);
            arrow.BorderBrush = Theme.Brush("SurfaceStrokeColorFlyoutBrush");
            // Solid, over the cards' pictures.
            arrow.Background = Theme.Brush("SolidBackgroundFillColorQuarternaryBrush");
            arrow.Resources["ButtonBackgroundPointerOver"] = Theme.Brush("SolidBackgroundFillColorTertiaryBrush");
            arrow.Resources["ButtonBackgroundPressed"] = Theme.Brush("SolidBackgroundFillColorSecondaryBrush");
            return arrow;
        }

        private static FrameworkElement Card(MessageItem message, BusinessCard card, int place)
        {
            var inside = new Grid();
            foreach (GridLength height in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            {
                inside.RowDefinitions.Add(new RowDefinition { Height = height });
            }
            if (card.Media.Length > 0)
            {
                var picture = new ShopPicture(message, $"{message.Id}#{place}", card.Media == "video", card.Thumb, "", PictureHigh, new CornerRadius(7, 7, 0, 0));
                AutomationProperties.SetName(picture.View, card.Title.Length > 0 ? card.Title : card.Text);
                inside.Children.Add(picture.View);
            }
            var words = new StackPanel { Margin = new Thickness(12, 10, 12, 12) };
            if (card.Title.Length > 0)
            {
                TextBlock title = InfoPieces.Words(card.Title, 14, strong: true);
                title.TextWrapping = TextWrapping.Wrap;
                title.MaxLines = 2;
                words.Children.Add(title);
            }
            if (card.Price is Money price)
            {
                words.Children.Add(InfoPieces.Words(price.ToString(), 14, strong: true));
            }
            if (card.Text.Length > 0)
            {
                TextBlock text = InfoPieces.Words(card.Text, 13.5, second: card.Title.Length > 0);
                text.TextWrapping = TextWrapping.Wrap;
                text.MaxLines = 4;
                // All of it, when that is more.
                text.IsTextTrimmedChanged += (_, _) => ToolTipService.SetToolTip(text, text.IsTextTrimmed ? card.Text : null);
                words.Children.Add(text);
            }
            Grid.SetRow(words, 1);
            inside.Children.Add(words);
            var buttons = new StackPanel();
            foreach (BusinessButton button in card.Buttons)
            {
                buttons.Children.Add(BusinessButtons.Row(message, button, (uint)place));
            }
            Grid.SetRow(buttons, 2);
            inside.Children.Add(buttons);
            return new Border
            {
                Width = CardWide,
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                BorderBrush = Theme.Brush("CardStrokeColorDefaultBrush"),
                Background = MessageItem.IncomingBubbleBrush,
                Child = inside,
            };
        }
    }
}
