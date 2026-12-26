using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace WinZap;

/// <summary>
/// A sticker or a GIF clicked in a chat: it goes from its place there onto a
/// card over the chat, larger, on a ground lit by its own colours
/// (StickerGlow.cs), and back when the card closes. Who sent it and when
/// over it, its pack under it, then Reply, Forward, Save and the star, which
/// is the panel's: a favourite sticker. A GIF plays on it looped and silent,
/// with no video player's bar. WhatsApp fills the whole window for this; a
/// card is enough. A click beside it or Esc closes it.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>A sticker's side on the card, in a window with room for it.</summary>
    private const double CardSticker = 272;
    /// <summary>What of the card is neither the picture nor its pack's name.</summary>
    private const double CardRest = 138;

    // The card's own colours: a quiet ground for the light on it, and the
    // plate its buttons are on.
    private static readonly SolidColorBrush CardGround = Theme.Paired(
        Windows.UI.Color.FromArgb(0xFF, 0xF6, 0xF3, 0xF1), Windows.UI.Color.FromArgb(0xFF, 0x2B, 0x2A, 0x2A));
    private static readonly SolidColorBrush CardFoot = Theme.Paired(
        Windows.UI.Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF), Windows.UI.Color.FromArgb(0xF0, 0x23, 0x22, 0x22));

    private Grid? _stickerCard;
    private Border _stickerSmoke = null!;
    /// <summary>All of the card but the shade behind it. Its parts lie beside
    /// each other, not in each other, as each comes and goes by itself.</summary>
    private Grid _stickerBox = null!;
    private Border _stickerGround = null!;
    private Border _stickerGlow = null!;
    private readonly ImageBrush _stickerLight = new() { Stretch = Stretch.Fill };
    private Grid _stickerHead = null!;
    private StackPanel _stickerFoot = null!;
    private PersonPicture _stickerFace = null!;
    private TextBlock _stickerWho = null!;
    private TextBlock _stickerWhen = null!;
    private Image _stickerImage = null!;
    /// <summary>The picture's frame: a sticker's square, or a GIF's shape.</summary>
    private Grid _stickerPicture = null!;
    private Border _stickerClip = null!;
    /// <summary>A GIF, playing on the card.</summary>
    private GifFrames? _cardGif;
    private TextBlock _stickerPack = null!;
    private Button _stickerReply = null!;
    /// <summary>A sound sticker's mark, in the big sticker's corner.</summary>
    private Button _stickerSpeaker = null!;
    private SoundMark _cardMark = null!;
    private Button _stickerStar = null!;
    private Microsoft.UI.Xaml.Shapes.Path _stickerStarLine = null!;
    private MessageItem? _stickerFor;
    /// <summary>The sticker whose place in the chat is empty while it is here.</summary>
    private MessageItem? _stickerOnCard;
    private string _stickerHash = "";
    private bool _stickerFavorited;

    /// <summary>An animated sticker, playing on the card.</summary>
    private StickerAnimation? _stickerAnim;

    private void ShowStickerCard(MessageItem message)
    {
        _stickerCard ??= BuildStickerCard();
        // One still on its way back is back.
        Motion.Cancel(_stickerBox);
        PutStickerBack();
        StopStickerCardAnimation();
        StopCardGif();
        _stickerFor = message;
        bool gif = message.IsGif;
        SizeCardPicture(message);
        Faces.Show(_stickerFace,
            message.FromMe ? _me : message.SenderId.Length > 0 ? message.SenderId : message.Chat,
            message.FromMe ? _meName.Text : message.SenderName.Length > 0 ? message.SenderName : _open?.Name ?? "",
            message.FromMe ? _meAvatar.ProfilePicture : message.SenderAvatar ?? _open?.Avatar);
        _stickerWho.Text = message.FromMe ? Strings.T("You") : message.SenderName.Length > 0 ? message.SenderTitle : _open?.Name ?? "";
        _stickerWhen.Text = Strings.F($"{Format.DayLabel(message.Ts)} at {Format.Clock(message.Ts)}");
        _stickerImage.Source = message.Picture;
        Motion.Cancel(_stickerGlow);
        _stickerGlow.Opacity = 0;
        _stickerLight.ImageSource = null;
        _stickerPack.Visibility = Visibility.Collapsed;
        _stickerSpeaker.Visibility = message.IsSoundSticker ? Visibility.Visible : Visibility.Collapsed;
        _cardMark.Reset();
        UpdateCardSpeaker();
        // The open chat's colour, as chats open and change it.
        InChatColour(_stickerReply);
        _stickerHash = "";
        _stickerFavorited = false;
        ShowCardStar();
        // A GIF isn't one of the favourite stickers.
        _stickerStar.Visibility = gif ? Visibility.Collapsed : Visibility.Visible;
        if (gif && message.PreviewBytes is byte[] preview)
        {
            LightStickerCard(preview);
        }
        if (message.MediaPath.Length > 0 && File.Exists(message.MediaPath))
        {
            if (!ShowStickerFile(message.MediaPath))
            {
                DropStickerCard();
                MediaMessageTapped(message, AllChatMessages(), _open?.Name ?? "");
                return;
            }
        }
        else
        {
            Engine.GetMedia(message.Chat, message.Id);
        }
        if (!gif)
        {
            Engine.GetStickerInfo(message.Chat, message.Id);
        }
        _stickerCard.Visibility = Visibility.Visible;
        _stickerCard.IsHitTestVisible = true;
        MoveStickerCard(message, coming: true, () => { });
    }

    /// <summary>Closes the card; false when it wasn't open (for Esc).</summary>
    private bool CloseStickerCard()
    {
        if (_stickerCard is not { Visibility: Visibility.Visible } card || _stickerFor is not MessageItem message)
        {
            return false;
        }
        // Its sound, started here, goes with it.
        if (ReferenceEquals(_soundFor, message))
        {
            StopStickerSound();
        }
        _stickerFor = null;
        StopStickerCardAnimation();
        _cardGif?.Pause();
        // The chat can be clicked at once.
        card.IsHitTestVisible = false;
        MoveStickerCard(message, coming: false, () =>
        {
            card.Visibility = Visibility.Collapsed;
            PutStickerBack();
            StopCardGif();
            _stickerImage.Source = null;
        });
        ScheduleComposerFocusRestore();
        return true;
    }

    /// <summary>The card is gone at once: its chat is, or it can't show
    /// what it was opened for.</summary>
    private void DropStickerCard()
    {
        if (_stickerCard is not Grid card || (card.Visibility == Visibility.Collapsed && _stickerFor is null))
        {
            return;
        }
        if (_stickerFor is not null && ReferenceEquals(_soundFor, _stickerFor))
        {
            StopStickerSound();
        }
        _stickerFor = null;
        _cardMark.Rest();
        Motion.Cancel(_stickerBox);
        card.Visibility = Visibility.Collapsed;
        PutStickerBack();
        StopStickerCardAnimation();
        StopCardGif();
        _stickerImage.Source = null;
    }

    /// <summary>The card comes or goes: the picture from its place in the
    /// chat or back to it, the ground growing a little into place under it,
    /// the head and the buttons a moment behind (gone first). Closed part way
    /// in, each goes back from where it has got to. A picture whose place is
    /// out of sight fades with the rest. Then <paramref name="done"/>.</summary>
    private void MoveStickerCard(MessageItem message, bool coming, Action done)
    {
        if (!Motion.Enabled)
        {
            done();
            return;
        }
        // Where the picture rests is known once the card is laid out.
        _stickerCard!.UpdateLayout();
        var picture = (CompositeTransform)_stickerPicture.RenderTransform;
        var ground = (ScaleTransform)_stickerGround.RenderTransform;
        var foot = (TranslateTransform)_stickerFoot.RenderTransform;
        (double X, double Y, double Size) away = (0, 0, 0.94);
        bool flies = false;
        if (PlaceInChat(message) is Rect chat && _stickerPicture.ActualWidth > 0)
        {
            flies = true;
            // From the card's corner: what moves the picture isn't in it.
            Point card = _stickerBox.TransformToVisual(Root).TransformPoint(default);
            Vector3 at = _stickerPicture.ActualOffset;
            away = (
                chat.X + (chat.Width / 2) - (card.X + at.X + (_stickerPicture.ActualWidth / 2)),
                chat.Y + (chat.Height / 2) - (card.Y + at.Y + (_stickerPicture.ActualHeight / 2)),
                // A sticker stands in a square here, whatever its shape.
                (message.IsGif ? chat.Width : Math.Max(chat.Width, chat.Height)) / _stickerPicture.ActualWidth);
            if (coming && message.IsSticker)
            {
                message.OnCard = true;
                _stickerOnCard = message;
            }
        }
        var storyboard = new Storyboard();
        void Move(DependencyObject what, string property, double now, double gone, double rest, int comes, int goes) =>
            storyboard.Children.Add(Motion.Tween(what, property, coming ? gone : now, coming ? rest : gone,
                coming ? comes : goes, coming ? Motion.DecelerateMax : Motion.EasyEase));
        // As softly as behind a dialog.
        storyboard.Children.Add(Motion.Tween(_stickerSmoke, "Opacity", coming ? 0 : _stickerSmoke.Opacity, coming ? 1 : 0,
            coming ? Veil.Comes : Motion.Normal, Motion.EasyEase));
        Move(_stickerGround, "Opacity", _stickerGround.Opacity, 0, 1, 260, 150);
        Move(ground, "ScaleX", ground.ScaleX, 0.94, 1, 260, 150);
        Move(ground, "ScaleY", ground.ScaleY, 0.94, 1, 260, 150);
        Move(_stickerHead, "Opacity", _stickerHead.Opacity, 0, 1, 260, 90);
        Move(_stickerFoot, "Opacity", _stickerFoot.Opacity, 0, 1, 300, 90);
        Move(foot, "Y", foot.Y, 10, 0, 300, 90);
        Move(picture, "TranslateX", picture.TranslateX, away.X, 0, 340, 200);
        Move(picture, "TranslateY", picture.TranslateY, away.Y, 0, 340, 200);
        Move(picture, "ScaleX", picture.ScaleX, away.Size, 1, 340, 200);
        Move(picture, "ScaleY", picture.ScaleY, away.Size, 1, 340, 200);
        if (!flies)
        {
            Move(_stickerPicture, "Opacity", _stickerPicture.Opacity, 0, 1, 260, 150);
        }
        // Before Motion lets go of the storyboard: the card, back at its own
        // values, would show for a frame.
        storyboard.Completed += (_, _) => done();
        Motion.Play(_stickerBox, storyboard);
    }

    /// <summary>Where the message's picture is in the chat, on the window;
    /// null with less than half of it in view.</summary>
    private Rect? PlaceInChat(MessageItem message)
    {
        if (MessageList.ContainerFromItem(message) is not ListViewItem { IsLoaded: true } row)
        {
            return null;
        }
        FrameworkElement? picture = message.IsGif ? FindTagged(row, "picture")
            : FindTagged(row, "bubble") is FrameworkElement bubble ? Descendant<Image>(bubble) : null;
        if (picture is not { ActualWidth: > 0, ActualHeight: > 0 })
        {
            return null;
        }
        Rect On(FrameworkElement part) => part.TransformToVisual(Root).TransformBounds(new Rect(0, 0, part.ActualWidth, part.ActualHeight));
        Rect at = On(picture), list = On(MessageList);
        return Math.Min(at.Bottom, list.Bottom) - Math.Max(at.Top, list.Top) >= at.Height / 2 ? at : null;
    }

    /// <summary>The sticker is in its place in the chat again.</summary>
    private void PutStickerBack()
    {
        if (_stickerOnCard is MessageItem message)
        {
            _stickerOnCard = null;
            message.OnCard = false;
        }
    }

    private Grid BuildStickerCard()
    {
        _stickerSmoke = new Border { Background = Res<Brush>("SmokeFillColorDefaultBrush") };
        _stickerSmoke.Tapped += (_, _) => CloseStickerCard();

        // The ground: the sticker's light on it, the buttons' plate over
        // that. The light is a brush: a picture would ask for room of its
        // own, and the card grow as it comes.
        _stickerGlow = new Border { Background = _stickerLight, Opacity = 0 };
        _stickerGround = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = CardGround,
            BorderBrush = Res<Brush>("SurfaceStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = new Grid
            {
                Children =
                {
                    _stickerGlow,
                    new Border
                    {
                        Height = 60,
                        VerticalAlignment = VerticalAlignment.Bottom,
                        Background = CardFoot,
                        BorderBrush = Res<Brush>("DividerStrokeColorDefaultBrush"),
                        BorderThickness = new Thickness(0, 1, 0, 0),
                    },
                },
            },
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(),
            Shadow = new ThemeShadow(),
            Translation = new Vector3(0, 0, 64),
        };

        // Who and when, as WhatsApp's viewer heads it, and a close cross.
        _stickerFace = new PersonPicture { Width = 36, Height = 36 };
        _stickerWho = new TextBlock { Style = Res<Style>("BodyStrongTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis };
        _stickerWhen = new TextBlock { Style = Res<Style>("CaptionTextBlockStyle"), Foreground = Res<Brush>("TextFillColorSecondaryBrush") };
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(_stickerWho);
        names.Children.Add(_stickerWhen);
        _stickerHead = new Grid { ColumnSpacing = 10, Padding = new Thickness(16, 14, 10, 0) };
        _stickerHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _stickerHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _stickerHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _stickerHead.Children.Add(_stickerFace);
        Grid.SetColumn(names, 1);
        _stickerHead.Children.Add(names);
        Button close = IconButton("\uE711", Strings.T("Close (Esc)"), () => CloseStickerCard(), 12);
        Grid.SetColumn(close, 2);
        _stickerHead.Children.Add(close);

        _stickerImage = new Image { Stretch = Stretch.Uniform };
        // Pressed for its sound, as on the sticker in the chat; pressed
        // again, it stops. The mark is all there is to see of the button.
        _cardMark = new SoundMark(28);
        _stickerSpeaker = new Button
        {
            Width = 44,
            Height = 44,
            Padding = new Thickness(0),
            Margin = new Thickness(3),
            CornerRadius = new CornerRadius(22),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Content = _cardMark.View,
        };
        foreach (string state in new[] { "", "PointerOver", "Pressed" })
        {
            _stickerSpeaker.Resources["ButtonBackground" + state] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
        _cardMark.PressedBy(_stickerSpeaker);
        _stickerSpeaker.Click += (_, _) =>
        {
            if (_stickerFor is MessageItem message)
            {
                ToggleStickerSound(message);
            }
        };
        // A GIF's corners rounded as in its bubble; a sticker has none to round.
        _stickerClip = new Border { Child = _stickerImage };
        _stickerPicture = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 14, 0, 0),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new CompositeTransform(),
            Children = { _stickerClip, _stickerSpeaker },
        };
        // Over the head and the buttons on its way.
        Canvas.SetZIndex(_stickerPicture, 1);

        _stickerPack = new TextBlock
        {
            Margin = new Thickness(16, 8, 16, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            Style = Res<Style>("CaptionTextBlockStyle"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            Visibility = Visibility.Collapsed,
        };
        _stickerFoot = new StackPanel { RenderTransform = new TranslateTransform(), Children = { _stickerPack, CardButtons() } };

        _stickerBox = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _stickerGround, _stickerHead, _stickerPicture, _stickerFoot },
        };
        for (int row = 0; row < 3; row++)
        {
            _stickerBox.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        Grid.SetRowSpan(_stickerGround, 3);
        Grid.SetRow(_stickerPicture, 1);
        Grid.SetRow(_stickerFoot, 2);

        var card = new Grid { Visibility = Visibility.Collapsed };
        card.Children.Add(_stickerSmoke);
        card.Children.Add(_stickerBox);
        Grid.SetRowSpan(card, Math.Max(1, Root.RowDefinitions.Count));
        Grid.SetColumnSpan(card, Math.Max(1, Root.ColumnDefinitions.Count));
        Canvas.SetZIndex(card, 150);
        Root.Children.Add(card);
        return card;
    }

    /// <summary>Reply, Forward and Save, each with its word, and the star.</summary>
    private Grid CardButtons()
    {
        var words = new Grid { ColumnSpacing = 6 };
        Button Quiet(UIElement content, string tip, Action click)
        {
            var button = new Button
            {
                Height = 36,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                BorderThickness = new Thickness(0),
                Background = Res<Brush>("SubtleFillColorSecondaryBrush"),
                Content = content,
            };
            button.Resources["ButtonBackgroundPointerOver"] = Res<Brush>("ControlAltFillColorQuarternaryBrush");
            button.Resources["ButtonBackgroundPressed"] = Res<Brush>("SubtleFillColorTertiaryBrush");
            ToolTipService.SetToolTip(button, tip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tip);
            button.Click += (_, _) => click();
            return button;
        }
        Button Worded(string glyph, string word, string tip, Action<MessageItem> act)
        {
            var content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                Children =
                {
                    Glyphs.Fix(new FontIcon { Glyph = glyph, FontSize = 15 }),
                    new TextBlock { Text = word, VerticalAlignment = VerticalAlignment.Center },
                },
            };
            Button button = Quiet(content, tip, () =>
            {
                if (_stickerFor is MessageItem message)
                {
                    act(message);
                }
            });
            Grid.SetColumn(button, words.ColumnDefinitions.Count);
            words.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            words.Children.Add(button);
            return button;
        }
        _stickerReply = Worded("\uE97A", Strings.T("Reply"), Strings.T("Reply"), message =>
        {
            CloseStickerCard();
            StartReply(message);
        });
        _stickerReply.Style = Res<Style>("AccentButtonStyle");
        Worded(Glyphs.Forward, Strings.T("Forward"), Strings.T("Forward"), message =>
        {
            CloseStickerCard();
            _ = ForwardAsync(message);
        });
        Worded("\uE896", Strings.T("Save"), Strings.T("Save as"), message => WithMedia(message, path => SaveMediaAsAsync(message, path)));

        FrameworkElement star = PanelIcons.Make(PanelIcons.Star, 19, 1.7, out _stickerStarLine);
        star.RenderTransformOrigin = new Point(0.5, 0.5);
        star.RenderTransform = new ScaleTransform();
        _stickerStar = Quiet(star, "", () =>
        {
            if (_stickerHash.Length == 0)
            {
                return;
            }
            _stickerFavorited = !_stickerFavorited;
            SetStickerFavourite(_stickerHash, _stickerFavorited);
            ShowCardStar();
            if (_stickerFavorited)
            {
                Motion.Scale(star, 0.6, still: true);
                Motion.Spring(star, 1);
            }
            Toast(_stickerFavorited ? Strings.T("Added to favourites") : Strings.T("Removed from favourites"), ToastKind.Success);
        });
        _stickerStar.Width = 40;
        _stickerStar.Margin = new Thickness(6, 0, 0, 0);

        var row = new Grid { Height = 60, Margin = new Thickness(0, 14, 0, 0), Padding = new Thickness(12, 0, 12, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        words.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(words);
        Grid.SetColumn(_stickerStar, 1);
        row.Children.Add(_stickerStar);
        return row;
    }

    /// <summary>The star as the sticker is: filled in the chat's colour for a
    /// favourite; faint until that is known (StickerInfoArrived).</summary>
    private void ShowCardStar()
    {
        bool known = _stickerHash.Length > 0;
        _stickerStar.IsEnabled = known;
        _stickerStarLine.Opacity = known ? 1 : 0.4;
        _stickerStarLine.Stroke = _stickerFavorited ? ChatAccent.Fill : Res<Brush>("TextFillColorPrimaryBrush");
        _stickerStarLine.Fill = _stickerFavorited ? ChatAccent.Fill : null;
        string what = _stickerFavorited ? Strings.T("Remove from favourites") : Strings.T("Add to favourites");
        ToolTipService.SetToolTip(_stickerStar, what);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_stickerStar, what);
    }

    /// <summary>The sticker's file: drawn sharp, its light on the card's
    /// ground, and its pack named, as the file says (WhatsApp stickers carry
    /// it).</summary>
    /// <returns>False for a GIF that can't play here: the viewer plays it.</returns>
    private bool ShowStickerFile(string path)
    {
        if (_stickerFor is { IsGif: true })
        {
            return PlayGifOnCard(path);
        }
        byte[] file;
        try
        {
            file = File.ReadAllBytes(path);
        }
        catch (Exception)
        {
            return true;
        }
        PlayStickerOnCard(path);
        if (_stickerAnim is null)
        {
            SharpenCardSticker(file);
        }
        (string pack, string publisher) = StickerPack(file);
        if (pack.Length > 0 || publisher.Length > 0)
        {
            _stickerPack.Text = pack.Length > 0 && publisher.Length > 0 ? $"{pack} · {publisher}" : pack + publisher;
            _stickerPack.Visibility = Visibility.Visible;
        }
        LightStickerCard(file);
        return true;
    }

    /// <summary>The still sticker at the size it has here. Read first, then
    /// shown: until then the chat's own, as an empty picture would blink on
    /// its way over.</summary>
    private async void SharpenCardSticker(byte[] file)
    {
        MessageItem? shownFor = _stickerFor;
        try
        {
            var sharp = new BitmapImage { DecodePixelWidth = Math.Min(512, CardPixels()) };
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(file.AsBuffer());
            stream.Seek(0);
            await sharp.SetSourceAsync(stream);
            if (ReferenceEquals(_stickerFor, shownFor))
            {
                _stickerImage.Source = sharp;
            }
        }
        catch (Exception)
        {
            // Not a picture Windows can read: as it is in the chat.
        }
    }

    /// <summary>The sticker's side on the card, in the screen's pixels.</summary>
    private int CardPixels() => (int)Math.Ceiling(_stickerImage.Width * Math.Clamp(MessageItem.PixelsPerPoint, 1, 3));

    private async void LightStickerCard(byte[] picture)
    {
        MessageItem? litFor = _stickerFor;
        WriteableBitmap? glow = await StickerGlow.Of(picture, _stickerBox.Width, _stickerPicture.Height + CardRest);
        if (glow is not null && ReferenceEquals(_stickerFor, litFor))
        {
            _stickerLight.ImageSource = glow;
            Motion.Fade(_stickerGlow, Theme.Current == ElementTheme.Light ? 0.34 : 0.3, Motion.Normal, Motion.DecelerateMin);
        }
    }

    /// <summary>An animated sticker plays on the card (Windows shows only its
    /// first frame), starting again each time it ends while the card is open,
    /// as WhatsApp's full-size sticker does.</summary>
    private void PlayStickerOnCard(string path)
    {
        if (_stickerAnim?.Path == path || !StickerAnimation.IsAnimated(path))
        {
            return;
        }
        StopStickerCardAnimation();
        MessageItem? shownFor = _stickerFor;
        var anim = new StickerAnimation(path, CardPixels(), source =>
        {
            if (ReferenceEquals(_stickerFor, shownFor))
            {
                _stickerImage.Source = source;
            }
        });
        DateTime started = DateTime.UtcNow;
        anim.Ended += () =>
        {
            // Again, unless the card closed or moved on (or it ended at once:
            // a file that won't play isn't tried over and over).
            // Nor with the window away: again once it is back (ReplayCardSticker).
            if (ReferenceEquals(_stickerAnim, anim) && ReferenceEquals(_stickerFor, shownFor) && InFront
                && DateTime.UtcNow - started > TimeSpan.FromMilliseconds(200))
            {
                started = DateTime.UtcNow;
                anim.Play();
            }
        };
        _stickerAnim = anim;
        anim.Play();
    }

    /// <summary>WinZap in front again: the card's sticker goes on playing.</summary>
    private void ReplayCardSticker()
    {
        if (_stickerFor is not null)
        {
            _stickerAnim?.Play();
        }
    }

    /// <summary>The card's mark as its sticker's sound is: at rest, or playing.</summary>
    private void UpdateCardSpeaker()
    {
        if (_stickerCard is null || _stickerFor is not MessageItem message)
        {
            return;
        }
        _cardMark.Show(message);
        ToolTipService.SetToolTip(_stickerSpeaker, message.SoundTip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_stickerSpeaker, message.SoundTip);
    }

    /// <summary>The picture's frame for what the card shows: a sticker's
    /// square, or a GIF at its own shape, as large as the window allows.</summary>
    private void SizeCardPicture(MessageItem message)
    {
        if (!message.IsGif)
        {
            double side = Math.Clamp(Root.ActualHeight - 240, 160, CardSticker);
            _stickerBox.Width = 340;
            _stickerPicture.Width = _stickerPicture.Height = side;
            _stickerImage.Width = _stickerImage.Height = side;
            _stickerImage.Stretch = Stretch.Uniform;
            _stickerClip.CornerRadius = new CornerRadius(0);
            return;
        }
        const double widest = 386;
        double tallest = Math.Clamp(Root.ActualHeight - 260, 200, 440);
        double ratio = message.PictureWidth > 0 && message.PictureHeight > 0 ? message.PictureHeight / message.PictureWidth : 1;
        double width = widest;
        double height = width * ratio;
        if (height > tallest)
        {
            height = tallest;
            width = height / ratio;
        }
        _stickerBox.Width = widest + 34;
        _stickerPicture.Width = _stickerImage.Width = Math.Round(width);
        _stickerPicture.Height = _stickerImage.Height = Math.Round(height);
        _stickerImage.Stretch = Stretch.UniformToFill;
        _stickerClip.CornerRadius = new CornerRadius(6);
    }

    /// <summary>A GIF on the card: its preview at once, then it plays over
    /// it, looped, as long as the card is open.</summary>
    /// <returns>False when Win2D won't start.</returns>
    private bool PlayGifOnCard(string path)
    {
        if (_cardGif is not null)
        {
            _cardGif.Play();
            return true;
        }
        try
        {
            _cardGif = new GifFrames(path, _stickerImage);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void SetCardGifPaused(bool paused)
    {
        if (_cardGif is null)
        {
            return;
        }
        // The card fading away keeps its GIF still.
        if (paused || _stickerFor is null)
        {
            _cardGif.Pause();
        }
        else
        {
            _cardGif.Play();
        }
    }

    private void StopCardGif()
    {
        _cardGif?.Dispose();
        _cardGif = null;
    }

    private void StopStickerCardAnimation()
    {
        _stickerAnim?.Release();
        _stickerAnim = null;
    }

    private void StickerCardMediaArrived(string chat, string id, string path)
    {
        if (_stickerFor is MessageItem message && message.Chat == chat && message.Id == id && path.Length > 0
            && !ShowStickerFile(path))
        {
            CloseStickerCard();
            MediaMessageTapped(message, AllChatMessages(), _open?.Name ?? "");
        }
    }

    /// <summary>The "sticker_info" event: whether it is a favourite.</summary>
    private void StickerInfoArrived(JsonElement json)
    {
        if (_stickerFor is not MessageItem message || json.GetProperty("chat").GetString() != message.Chat
            || json.GetProperty("id").GetString() != message.Id)
        {
            return;
        }
        _stickerHash = json.GetProperty("hash").GetString() ?? "";
        _stickerFavorited = json.GetProperty("favorite").GetBoolean();
        ShowCardStar();
    }

    /// <summary>A WhatsApp sticker's pack and publisher, from the JSON its
    /// WebP file carries in its EXIF chunk; empty when it has none.</summary>
    private static (string Pack, string Publisher) StickerPack(byte[] file)
    {
        try
        {
            if (file.Length < 12 || System.Text.Encoding.ASCII.GetString(file, 8, 4) != "WEBP")
            {
                return ("", "");
            }
            for (int at = 12; at + 8 <= file.Length;)
            {
                string kind = System.Text.Encoding.ASCII.GetString(file, at, 4);
                int size = BitConverter.ToInt32(file, at + 4);
                if (size < 0 || at + 8 + size > file.Length)
                {
                    break;
                }
                if (kind == "EXIF")
                {
                    string text = System.Text.Encoding.UTF8.GetString(file, at + 8, size);
                    int open = text.IndexOf('{');
                    int end = text.LastIndexOf('}');
                    if (open >= 0 && end > open)
                    {
                        using JsonDocument json = JsonDocument.Parse(text[open..(end + 1)]);
                        string Get(string name) => json.RootElement.TryGetProperty(name, out JsonElement value) ? value.GetString() ?? "" : "";
                        return (Get("sticker-pack-name").Trim(), Get("sticker-pack-publisher").Trim());
                    }
                }
                at += 8 + size + (size & 1);
            }
        }
        catch (Exception)
        {
        }
        return ("", "");
    }
}
