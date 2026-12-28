using System.ComponentModel;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace WinZap;

/// <summary>
/// What a message answers, at the top of its bubble and as wide as it: a
/// faint ground in the colour of who is quoted, a short bar beside it as the
/// chat list's, a small picture (an album's first few, or a round mark for a
/// voice message, a file, a place) and the words. Set on a panel of the bubble's template
/// (local:Quotes.Message), which builds it; Message info's copy of the bubble
/// has the same. The bar above the message box is a <see cref="QuoteView"/> too.
/// </summary>
public sealed partial class Quotes : DependencyObject
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.RegisterAttached(
        "Message", typeof(MessageItem), typeof(Quotes),
        new PropertyMetadata(null, (element, args) => Fill(element, args.NewValue as MessageItem)));

    public static MessageItem? GetMessage(DependencyObject element) => (MessageItem?)element.GetValue(MessageProperty);

    public static void SetMessage(DependencyObject element, MessageItem? value) => element.SetValue(MessageProperty, value);

    /// <summary>What a panel shows now, so a reused one lets go of it.</summary>
    private static readonly DependencyProperty QuoteProperty = DependencyProperty.RegisterAttached(
        "Quote", typeof(object), typeof(Quotes), new PropertyMetadata(null));

    /// <summary>Set once a panel has its handlers.</summary>
    private static readonly DependencyProperty HookedProperty = DependencyProperty.RegisterAttached(
        "Hooked", typeof(object), typeof(Quotes), new PropertyMetadata(null));

    private static Quote? Shown(Panel panel) => panel.GetValue(QuoteProperty) as Quote;

    private static void Fill(DependencyObject element, MessageItem? message)
    {
        if (element is not Panel panel)
        {
            return;
        }
        Shown(panel)?.LetGo();
        Quote? quote = message is { QuoteShown: true } ? new Quote(panel, message) : null;
        panel.SetValue(QuoteProperty, quote);
        if (quote is null)
        {
            return;
        }
        quote.Follow();
        if (panel.GetValue(HookedProperty) is true)
        {
            return;
        }
        panel.SetValue(HookedProperty, true);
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
    }

    /// <summary>One message's quote, for as long as its panel shows it.</summary>
    private sealed class Quote(Panel panel, MessageItem message)
    {
        private bool _following;

        /// <summary>In the chat it is tagged, and a click goes to what it
        /// quotes; a copy elsewhere only shows it.</summary>
        private bool InChat => panel.Tag is "quote";

        /// <summary>While it is on screen.</summary>
        private QuoteView? _view;

        public void Follow()
        {
            if (_following)
            {
                return;
            }
            _following = true;
            message.PropertyChanged += Changed;
            _view = QuoteView.Take(() => InChat);
            panel.Children.Add(_view.Root);
            _view.Say(message.QuoteName, message.QuoteText);
            Colour();
            Picture();
        }

        public void LetGo()
        {
            if (!_following)
            {
                return;
            }
            _following = false;
            message.PropertyChanged -= Changed;
            panel.Children.Clear();
            _view?.PutBack();
            _view = null;
        }

        private void Changed(object? sender, PropertyChangedEventArgs change)
        {
            switch (change.PropertyName)
            {
                // Told of when the theme or the bubbles' colour changes.
                case nameof(MessageItem.QuoteAccentBrush):
                    Colour();
                    break;
                case nameof(MessageItem.QuotePicture) or nameof(MessageItem.QuotePictureVisibility) or nameof(MessageItem.QuotesOpened):
                    Picture();
                    break;
            }
        }

        /// <summary>In the chat a picture still on its way has its place kept,
        /// so the bubble doesn't change as it comes; a copy may never load one.</summary>
        private void Picture()
        {
            if (_view is not QuoteView view)
            {
                return;
            }
            if (message.QuotesAlbum && (InChat || message.QuotePictures.Any(picture => picture is not null)))
            {
                view.ShowPhotos(message.QuotePictures, message.QuotePhotosMore);
                return;
            }
            bool pictured = InChat ? message.QuotePictureVisibility == Visibility.Visible : message.QuotePicture is not null;
            view.Show(pictured, message.QuotePicture, message.QuotePictureStretch, message.QuoteIconGlyph, message.QuotesRound, message.QuotesOpened);
        }

        private void Colour()
        {
            if (_view is not QuoteView view)
            {
                return;
            }
            Brush? accent = message.QuoteAccentBrush;
            Brush? subtle = Cards.Subtle(message);
            if (!message.FromMe || !ReferenceEquals(accent, MessageItem.OwnBubbleTextBrush))
            {
                view.Colour(accent, subtle);
                return;
            }
            // On our own bubble in a colour chosen for it: a shade of that
            // colour, darker, or lighter where the bubble is light (but for
            // a pale one, on which that wouldn't show).
            double light = MessageItem.OwnBubbleBrush is SolidColorBrush own ? MessageItem.Lightness(own.Color) : 0;
            if (light > 205)
            {
                view.Colour(accent, subtle, Black, 0.08, 0.13);
            }
            else if (light > 150)
            {
                view.Colour(accent, subtle, White, 0.2, 0.3);
            }
            else
            {
                view.Colour(accent, subtle, Black, 0.14, 0.22);
            }
        }

        private static readonly SolidColorBrush Black = new(Microsoft.UI.Colors.Black);
        private static readonly SolidColorBrush White = new(Microsoft.UI.Colors.White);
    }
}

/// <summary>The look of a message quoted: its ground, bar, picture and words.
/// With the pointer over it the bar grows, the ground deepens and an arrow
/// by the name says a click goes there (where <paramref name="clicks"/>).</summary>
internal sealed class QuoteView
{
    /// <summary>The bar's height at rest (the chat list's), and how far from
    /// the top and bottom it stops when it grows.</summary>
    private const double BarRest = 18, BarInset = 7;
    private const double MarkSize = 17;

    /// <summary>The ring of the view once mark in eight dashes, in the units
    /// and the place of KindShapes'.</summary>
    private const string OpenedRing = "F1M968,-1664 C1086,-1685 1208,-1685 1326,-1664 C1365,-1657 1392,-1619 1385,-1579 C1377,-1539 1339,-1513 1300,-1520 C1199,-1539 1095,-1539 994,-1520 C955,-1513 917,-1539 909,-1579 C902,-1619 929,-1657 968,-1664 Z M1719,-1501 C1818,-1433 1904,-1347 1972,-1248 C1995,-1215 1987,-1170 1954,-1147 C1921,-1124 1875,-1132 1852,-1165 C1794,-1249 1720,-1323 1636,-1381 C1603,-1404 1595,-1450 1618,-1483 C1641,-1516 1686,-1524 1719,-1501 Z M2135,-855 C2156,-737 2156,-615 2135,-497 C2128,-458 2090,-431 2050,-438 C2010,-446 1984,-484 1991,-523 C2010,-624 2010,-728 1991,-829 C1984,-868 2010,-906 2050,-914 C2090,-921 2128,-894 2135,-855 Z M1972,-104 C1904,-5 1818,81 1719,149 C1686,172 1641,164 1618,131 C1595,98 1603,52 1636,29 C1720,-29 1794,-103 1852,-187 C1875,-220 1921,-228 1954,-205 C1987,-182 1995,-137 1972,-104 Z M1326,312 C1208,333 1086,333 968,312 C929,305 902,267 909,227 C917,187 955,161 994,168 C1095,187 1199,187 1300,168 C1339,161 1377,187 1385,227 C1392,267 1365,305 1326,312 Z M575,149 C476,81 390,-5 322,-104 C299,-137 307,-182 340,-205 C373,-228 419,-220 442,-187 C500,-103 574,-29 658,29 C691,52 699,98 676,131 C653,164 608,172 575,149 Z M159,-497 C138,-615 138,-737 159,-855 C166,-894 204,-921 244,-914 C284,-906 310,-868 303,-829 C284,-728 284,-624 303,-523 C310,-484 284,-446 244,-438 C204,-431 166,-458 159,-497 Z M322,-1248 C390,-1347 476,-1433 575,-1501 C608,-1524 653,-1516 676,-1483 C699,-1450 691,-1404 658,-1381 C574,-1323 500,-1249 442,-1165 C419,-1132 373,-1124 340,-1147 C307,-1170 299,-1215 322,-1248 Z";

    private const double RoundOver = 1.06;

    private readonly Border _ground;
    private readonly Border _bar;
    private readonly Border _picture;
    private readonly StackPanel _photos;
    private readonly Grid _mark;
    private readonly Border _markGround;
    private readonly Path _markShape;
    private string _markOf = "";
    private readonly TextBlock _name;
    private readonly FontIcon _arrow;
    private readonly TextBlock _text;
    private double _faint;
    private double _deep;
    private bool _pointed;

    private Func<bool> _clicks;

    public Grid Root { get; }

    // Rows come and go as a chat is scrolled, and the part of a row a quote
    // is in with them (x:Load): the views of those gone show the next ones,
    // rather than a score of elements made anew for every quote passed.
    private static readonly Stack<QuoteView> Spare = new();
    private const int SpareKept = 16;

    public static QuoteView Take(Func<bool> clicks)
    {
        if (!Spare.TryPop(out QuoteView? view))
        {
            return new QuoteView(clicks);
        }
        view._clicks = clicks;
        return view;
    }

    /// <summary>Out of its panel: for another quote.</summary>
    public void PutBack()
    {
        Rest();
        _clicks = () => false;
        // Its pictures aren't held on to.
        Show(false, null, Stretch.Uniform, "");
        _photos.Children.Clear();
        if (Spare.Count < SpareKept)
        {
            Spare.Push(this);
        }
    }

    public QuoteView(Func<bool> clicks)
    {
        _clicks = clicks;
        _ground = new Border { CornerRadius = new CornerRadius(6) };
        _bar = new Border
        {
            Width = 3,
            Height = BarRest,
            Margin = new Thickness(5, 0, 0, 0),
            CornerRadius = new CornerRadius(1.5),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _picture = new Border
        {
            Width = 38,
            Height = 38,
            Margin = new Thickness(0, 0, 9, 0),
            CornerRadius = new CornerRadius(4),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        _photos = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        _markGround = new Border { CornerRadius = new CornerRadius(17), Opacity = 0.16 };
        // A shape, not a letter of the font: in the very middle (KindShapes).
        _markShape = new Path
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _mark = new Grid
        {
            Width = 34,
            Height = 34,
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        _mark.Children.Add(_markGround);
        _mark.Children.Add(_markShape);
        _name = new TextBlock
        {
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _arrow = new FontIcon
        {
            Glyph = "\uE74A",
            FontSize = 10,
            Margin = new Thickness(5, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0,
            Translation = Below,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) },
            TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) },
        };
        // As wide as its words and no more, so the arrow is right after the name.
        var title = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.Children.Add(_name);
        Grid.SetColumn(_arrow, 1);
        title.Children.Add(_arrow);
        _text = new TextBlock
        {
            FontSize = 13,
            MaxLines = 2,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(title);
        words.Children.Add(_text);
        var line = new Grid { Padding = new Thickness(15, 7, 14, 7) };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.Children.Add(_picture);
        line.Children.Add(_photos);
        line.Children.Add(_mark);
        Grid.SetColumn(words, 1);
        line.Children.Add(words);
        // Clicked anywhere on it, between its words too.
        Root = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        Root.Children.Add(_ground);
        Root.Children.Add(_bar);
        Root.Children.Add(line);
        Root.PointerEntered += (_, _) => Point(_clicks());
        Root.PointerExited += (_, _) => Point(false);
        Root.PointerCanceled += (_, _) => Point(false);
    }

    private static Vector3 Below => new(0, 4, 0);

    public void Say(string name, string text)
    {
        _name.Text = name;
        _text.Text = text;
        AutomationProperties.SetName(Root, $"{name}: {text}");
    }

    /// <summary>The picture, its place kept while it is on its way; without
    /// one, the icon of what it is in a round mark; a text has neither.</summary>
    /// <param name="round">Of a round video message: the picture is one too.
    /// It is a square with the circle in it from edge to edge and black
    /// around, so it is a little larger than its place: no dark rim is left.</param>
    /// <param name="opened">Of a view once message already opened: its mark is
    /// the ring in dashes, as on its own card.</param>
    public void Show(bool pictured, ImageSource? picture, Stretch stretch, string glyph, bool round = false, bool opened = false)
    {
        _photos.Visibility = Visibility.Collapsed;
        _picture.Visibility = pictured ? Visibility.Visible : Visibility.Collapsed;
        _picture.CornerRadius = new CornerRadius(round ? _picture.Width / 2 : 4);
        _picture.Background = pictured ? Filled(picture, stretch) : null;
        if (round && _picture.Background is ImageBrush drawn)
        {
            drawn.RelativeTransform = new ScaleTransform { CenterX = 0.5, CenterY = 0.5, ScaleX = RoundOver, ScaleY = RoundOver };
        }
        string mark = opened ? OpenedRing : glyph;
        if (!pictured && glyph.Length > 0 && mark != _markOf)
        {
            _markOf = mark;
            var shape = Ui.ShapeOf(opened ? OpenedRing : KindShapes.Of(glyph));
            _markShape.Data = shape;
            _markShape.Width = shape.Bounds.Width * MarkSize / KindShapes.Em;
            _markShape.Height = shape.Bounds.Height * MarkSize / KindShapes.Em;
        }
        _mark.Visibility = !pictured && glyph.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>An album's first photos, side by side, the album's whole
    /// strip rounded; over the last, how many <paramref name="more"/> it has.</summary>
    public void ShowPhotos(IReadOnlyList<ImageSource?> pictures, int more)
    {
        Show(false, null, Stretch.UniformToFill, "");
        if (_photos.Children.Count != pictures.Count)
        {
            _photos.Children.Clear();
            for (int at = 0; at < pictures.Count; at++)
            {
                double left = at == 0 ? 4 : 1.5, right = at == pictures.Count - 1 ? 4 : 1.5;
                _photos.Children.Add(new Border { Width = 27, Height = 38, CornerRadius = new CornerRadius(left, right, right, left) });
            }
        }
        for (int at = 0; at < pictures.Count; at++)
        {
            var photo = (Border)_photos.Children[at];
            photo.Background = Filled(pictures[at], Stretch.UniformToFill);
            photo.Child = more == 0 || at < pictures.Count - 1 ? null : new Border
            {
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0, 0, 0)),
                CornerRadius = photo.CornerRadius,
                Child = new TextBlock
                {
                    Text = $"+{more}",
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
        }
        _photos.Visibility = Visibility.Visible;
    }

    /// <summary>A picture's ground: it, or its place while it is on its way.</summary>
    private static Brush? Filled(ImageSource? picture, Stretch stretch) => picture is null
        ? Theme.Brush("SubtleFillColorSecondaryBrush")
        : new ImageBrush { ImageSource = picture, Stretch = stretch };

    /// <summary>The colours: the quoted person's for the bar, the name and
    /// the mark, and faint behind it all unless <paramref name="ground"/> is.</summary>
    public void Colour(Brush? accent, Brush? subtle, Brush? ground = null, double faint = 0.09, double deep = 0.15)
    {
        (_faint, _deep) = (faint, deep);
        // At once: with its transition a new quote came in solid (black on
        // our own bubble) and faded to this.
        _ground.OpacityTransition = null;
        _ground.Background = ground ?? accent;
        _ground.Opacity = _pointed ? deep : faint;
        _bar.Background = accent;
        _name.Foreground = accent;
        _arrow.Foreground = accent;
        _markGround.Background = accent;
        _markShape.Fill = accent;
        _text.Foreground = subtle;
    }

    /// <summary>As without the pointer, at once: it leaves the screen.</summary>
    public void Rest()
    {
        Point(false);
        Motion.Cancel(_bar);
    }

    private void Point(bool on)
    {
        if (_pointed == on)
        {
            return;
        }
        _pointed = on;
        _ground.OpacityTransition ??= new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) };
        _ground.Opacity = on ? _deep : _faint;
        _arrow.Opacity = on ? 1 : 0;
        _arrow.Translation = on || !Motion.Enabled ? Vector3.Zero : Below;
        double from = _bar.ActualHeight;
        double to = on ? Math.Max(BarRest, Root.ActualHeight - (2 * BarInset)) : BarRest;
        Motion.Cancel(_bar);
        _bar.Height = to;
        if (!Motion.Enabled || from <= 0 || from == to)
        {
            return;
        }
        // Its height, not its scale: that would stretch the round ends.
        var storyboard = new Storyboard();
        storyboard.Children.Add(Motion.Tween(_bar, "Height", from, to, Motion.Normal, Motion.DecelerateMax, layout: true));
        Motion.Play(_bar, storyboard);
    }
}
