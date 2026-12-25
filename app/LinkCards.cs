using System.ComponentModel;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace WinZap;

/// <summary>
/// A link's preview in its bubble, one with it rather than a box inside: the
/// picture to the bubble's edges (a small one beside the words), who posted
/// it and what they wrote. In the bubble's foot, beside the time, the site
/// with its mark. Set on two panels of the bubble's template
/// (local:LinkCards.Message and local:LinkCards.Foot), which build theirs
/// into them; the Links tab's rows have the same two. With the pointer over
/// either, the picture comes a little closer and an arrow says it opens.
/// </summary>
public sealed partial class LinkCards : DependencyObject
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.RegisterAttached(
        "Message", typeof(MessageItem), typeof(LinkCards),
        new PropertyMetadata(null, (element, args) => Fill(element, args.NewValue is MessageItem message ? new Card(message) : null)));

    public static MessageItem? GetMessage(DependencyObject element) => (MessageItem?)element.GetValue(MessageProperty);

    public static void SetMessage(DependencyObject element, MessageItem? value) => element.SetValue(MessageProperty, value);

    public static readonly DependencyProperty FootProperty = DependencyProperty.RegisterAttached(
        "Foot", typeof(MessageItem), typeof(LinkCards),
        new PropertyMetadata(null, (element, args) => Fill(element, args.NewValue is MessageItem message ? new Foot(message) : null)));

    public static MessageItem? GetFoot(DependencyObject element) => (MessageItem?)element.GetValue(FootProperty);

    public static void SetFoot(DependencyObject element, MessageItem? value) => element.SetValue(FootProperty, value);

    /// <summary>What a panel shows now, so a reused one lets go of it.</summary>
    private static readonly DependencyProperty PartProperty = DependencyProperty.RegisterAttached(
        "Part", typeof(object), typeof(LinkCards), new PropertyMetadata(null));

    /// <summary>Set once a panel has its handlers.</summary>
    private static readonly DependencyProperty HookedProperty = DependencyProperty.RegisterAttached(
        "Hooked", typeof(object), typeof(LinkCards), new PropertyMetadata(null));

    private static Part? Shown(Panel panel) => panel.GetValue(PartProperty) as Part;

    private static void Fill(DependencyObject element, Part? part)
    {
        if (element is not Panel panel)
        {
            return;
        }
        Shown(panel)?.LetGo();
        panel.Children.Clear();
        panel.SetValue(PartProperty, part);
        if (part is null)
        {
            return;
        }
        panel.Children.Add(part.Root);
        if (part.Address is string address)
        {
            ToolTipService.SetToolTip(panel, address);
        }
        else
        {
            panel.ClearValue(ToolTipService.ToolTipProperty);
        }
        part.Follow();
        if (panel.GetValue(HookedProperty) is true)
        {
            return;
        }
        panel.SetValue(HookedProperty, true);
        // Clicked anywhere on it, between its words too.
        panel.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        // Only while on screen: a bubble let go of stops listening.
        panel.Loaded += (_, _) => Shown(panel)?.Follow();
        panel.Unloaded += (_, _) =>
        {
            // Not of a row put back at once, which can hear of it late.
            if (!panel.IsLoaded)
            {
                Shown(panel)?.LetGo();
            }
        };
        panel.PointerEntered += (_, _) => Shown(panel)?.Point(true);
        panel.PointerExited += (_, _) => Shown(panel)?.Point(false);
        panel.PointerCanceled += (_, _) => Shown(panel)?.Point(false);
    }

    /// <summary>One of the two, for as long as its panel shows this message.</summary>
    private abstract class Part(MessageItem message)
    {
        private bool _following;

        protected MessageItem Message => message;

        public abstract FrameworkElement Root { get; }

        /// <summary>The whole address, for the tooltip: the bubble doesn't
        /// show a link's when the message is nothing else.</summary>
        public string? Address => message.LinkUri?.OriginalString;

        public void Follow()
        {
            if (_following)
            {
                return;
            }
            _following = true;
            message.PropertyChanged += Changed;
            Refresh();
        }

        public void LetGo()
        {
            if (!_following)
            {
                return;
            }
            Point(false);
            _following = false;
            message.PropertyChanged -= Changed;
        }

        public void Point(bool on) => message.LinkPointed = on;

        private void Changed(object? sender, PropertyChangedEventArgs change)
        {
            switch (change.PropertyName)
            {
                // The card's shade: told of when the theme or the bubbles' colour changes.
                case nameof(MessageItem.LinkCardBrush) or nameof(MessageItem.Picture) or nameof(MessageItem.LinkVideoVisibility):
                    Refresh();
                    break;
                case nameof(MessageItem.LinkPointed):
                    Pointed(message.LinkPointed);
                    break;
            }
        }

        /// <summary>The colours and the picture as they are now.</summary>
        protected abstract void Refresh();

        protected abstract void Pointed(bool on);
    }

    // --- the card ---------------------------------------------------------------------

    private sealed class Card : Part
    {
        private const double SmallSide = 76;

        private readonly bool _wide;
        private readonly Grid _frame;
        private readonly Image _picture;
        private readonly Border _shade;
        private readonly Border? _play;
        private readonly TextBlock _title;
        private readonly TextBlock _text;

        public override FrameworkElement Root { get; }

        public Card(MessageItem message) : base(message)
        {
            _wide = message.IsWideLinkPicture;
            // Centred, so what doesn't fit goes from both sides alike.
            _picture = new Image
            {
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(Motion.Slow) },
            };
            _shade = new Border
            {
                Background = new SolidColorBrush(Microsoft.UI.Colors.Black),
                Opacity = 0,
                OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) },
            };
            _frame = new Grid { CornerRadius = new CornerRadius(6) };
            _frame.Children.Add(_picture);
            _frame.Children.Add(_shade);
            (string title, string text) = message.LinkWords;
            _title = new TextBlock
            {
                Text = title,
                FontSize = 15,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                MaxLines = 2,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Visibility = title.Length > 0 ? Visibility.Visible : Visibility.Collapsed,
            };
            _text = new TextBlock
            {
                Text = text,
                FontSize = 14,
                MaxLines = 2,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed,
            };
            var words = new StackPanel { Spacing = 1 };
            words.Children.Add(_title);
            words.Children.Add(_text);
            var card = new Grid();
            if (_wide)
            {
                _frame.Height = message.LinkPictureHeight;
                _play = PlayBadge();
                _frame.Children.Add(_play);
                words.Margin = new Thickness(6, 7, 6, 0);
                card.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                card.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(words, 1);
            }
            else
            {
                _frame.Width = SmallSide;
                _frame.Height = SmallSide;
                _frame.Margin = new Thickness(6, 5, 5, 0);
                _frame.VerticalAlignment = VerticalAlignment.Top;
                words.Margin = new Thickness(6, 4, 6, 0);
                card.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                card.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(_frame, 1);
            }
            card.Children.Add(_frame);
            card.Children.Add(words);
            AutomationProperties.SetName(card, title.Length > 0 ? title : message.LinkDomain);
            Root = card;
        }

        protected override void Refresh()
        {
            // Behind a picture still on its way.
            _frame.Background = Message.LinkCardBrush;
            _picture.Source = Message.Picture;
            _title.Foreground = Cards.Words(Message);
            _text.Foreground = Cards.Subtle(Message);
            if (_play is not null)
            {
                _play.Visibility = Message.LinkVideoVisibility;
            }
            if (!_wide)
            {
                _frame.Visibility = Message.LinkSmallVisibility;
            }
        }

        protected override void Pointed(bool on)
        {
            _shade.Opacity = on ? 0.1 : 0;
            if (Motion.Enabled)
            {
                _picture.CenterPoint = new Vector3(_picture.ActualSize / 2, 0);
                _picture.Scale = on ? new Vector3(1.025f, 1.025f, 1) : Vector3.One;
            }
        }

        /// <summary>Over a video's picture: a rounded triangle on a disc the
        /// picture shows through, a fine ring round it.</summary>
        private static Border PlayBadge() => new()
        {
            Width = 52,
            Height = 52,
            CornerRadius = new CornerRadius(26),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x6B, 0, 0, 0)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = Drawn("M1.5,1.2 Q0,0.4 0,2 V18 Q0,19.6 1.5,18.8 L15,10.9 Q16.3,10 15,9.1 Z", 16, 20, 22,
                new SolidColorBrush(Microsoft.UI.Colors.White), new Thickness(4, 0, 0, 0)),
        };
    }

    // --- the foot ---------------------------------------------------------------------

    private sealed class Foot : Part
    {
        private readonly Path? _mark;
        private readonly TextBlock _name;
        private readonly Path _arrow;
        private readonly Viewbox _arrowBox;

        public override FrameworkElement Root { get; }

        public Foot(MessageItem message) : base(message)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            LinkSite? site = message.LinkSite;
            if (site is not null)
            {
                Viewbox mark = Drawn(site.Mark, 24, 24, 14, null, default);
                _mark = (Path)mark.Child;
                row.Children.Add(mark);
            }
            _name = new TextBlock
            {
                Text = site?.Name ?? "",
                TextWrapping = TextWrapping.NoWrap,
                VerticalAlignment = VerticalAlignment.Center,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            };
            row.Children.Add(_name);
            _arrowBox = Drawn(LinkSite.Arrow, 16, 16, 12, null, default);
            _arrow = (Path)_arrowBox.Child;
            _arrowBox.Opacity = 0;
            _arrowBox.Translation = Aside;
            _arrowBox.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) };
            _arrowBox.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) };
            row.Children.Add(_arrowBox);
            // An address without "https://" opens nothing.
            row.Visibility = site is null ? Visibility.Collapsed : Visibility.Visible;
            Root = row;
        }

        private static Vector3 Aside => new(-4, 0, 0);

        protected override void Refresh()
        {
            Brush? subtle = Cards.Subtle(Message);
            _name.Foreground = subtle;
            _arrow.Fill = subtle;
            if (_mark is not null)
            {
                _mark.Fill = subtle;
            }
        }

        protected override void Pointed(bool on)
        {
            _arrowBox.Opacity = on ? 1 : 0;
            _arrowBox.Translation = on || !Motion.Enabled ? Vector3.Zero : Aside;
        }
    }

    /// <summary>Path data drawn in a box of its own size, shown
    /// <paramref name="tall"/> high.</summary>
    private static Viewbox Drawn(string data, double boxWidth, double boxHeight, double tall, Brush? fill, Thickness margin) => new()
    {
        Width = tall * boxWidth / boxHeight,
        Height = tall,
        Margin = margin,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new Path
        {
            Width = boxWidth,
            Height = boxHeight,
            Fill = fill,
            Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), data),
        },
    };
}
