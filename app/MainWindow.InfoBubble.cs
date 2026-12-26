using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// A message drawn small, away from its chat: over its info, among the
/// starred ones, in a thread. A voice message can be played there.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>A message as a small bubble: the quote it answers, its photo
    /// or video, a voice message or file, its card, its text, its time and
    /// ticks (a starred one's time has its star, as in the chat).</summary>
    /// <param name="withQuote">Off where what it answers shows already (a thread).</param>
    /// <param name="tallest">How high its picture may be; 0, as high as it is.</param>
    private static FrameworkElement InfoBubble(MessageItem message, bool withQuote = true, double tallest = 0)
    {
        const double Widest = 280;
        // The colours of the bubble in the chat, not the accent's.
        bool mine = message.FromMe;
        Brush? fore = mine ? MessageItem.OwnBubbleTextBrush : Res<Brush>("TextFillColorPrimaryBrush");
        Brush? dim = mine ? MessageItem.OwnBubbleSubtleBrush : Res<Brush>("TextFillColorSecondaryBrush");
        var content = new StackPanel { Spacing = 4 };
        if (withQuote && message.QuoteId.Length > 0)
        {
            // To the bubble's edges, as in the chat (Quotes.cs).
            var quote = new Grid { Margin = message.IsMediaBubble ? default : new Thickness(-7, -5, -7, 2) };
            Quotes.SetMessage(quote, message);
            content.Children.Add(quote);
        }
        if (message.IsPicture || message.IsVideo)
        {
            Grid frame = InfoPicture(message, Widest, tallest, stamped: message.TimeOnPicture);
            content.Children.Add(frame);
            if (message.IsMediaBubble)
            {
                // No wider than the picture: a caption wraps to it.
                content.MaxWidth = frame.Width;
            }
        }
        else if (message.IsVoice || message.IsFile)
        {
            // A voice message or a file: its icon, name and length or size.
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new FontIcon { Glyph = message.IsVoice ? message.VoiceKindGlyph : message.FileGlyph, FontSize = 18, Foreground = fore });
            var text = new StackPanel();
            text.Children.Add(new TextBlock
            {
                Text = message.FileName.Length > 0 ? message.FileName : message.IsVoice ? Strings.T("Voice message") : Strings.T("File"),
                Foreground = fore,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Widest - 40,
            });
            string detail = message.IsVoice ? message.DurationText : message.FileDetail;
            if (detail.Length > 0)
            {
                text.Children.Add(new TextBlock { Text = detail, Style = Res<Style>("CaptionTextBlockStyle"), Foreground = dim });
            }
            row.Children.Add(text);
            content.Children.Add(row);
        }
        if (message.IsViewOnce)
        {
            content.Children.Add(OnceLine(message, dim));
        }
        if (message.CardShown)
        {
            // A call, a poll, a place...: its card, as in the chat, only to
            // be looked at (a click is for the row it stands in).
            var card = new StackPanel { IsHitTestVisible = false };
            Cards.SetMessage(card, message);
            content.Children.Add(card);
        }
        string body = message.IsRevoked || message.IsSystem ? message.Summary : message.BodyText;
        if (body.Length > 0 && !message.CardShown && !message.IsSticker && !message.IsViewOnce)
        {
            content.Children.Add(new TextBlock
            {
                Text = body,
                TextAlignment = TextAlignment.DetectFromContent,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 6,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = fore,
                Margin = message.IsMediaBubble ? message.CaptionMargin : default,
            });
        }
        if (!message.TimeOnPicture)
        {
            TextBlock stamp = TickShape.Stamp(message.Time, dim, message.Status >= 2, message.TickBrush, mine);
            stamp.HorizontalAlignment = HorizontalAlignment.Right;
            stamp.Margin = message.IsMediaBubble ? new Thickness(6, 0, 6, 3) : default;
            content.Children.Add(stamp);
        }
        return new Border
        {
            HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            MaxWidth = Widest + 20,
            Padding = message.IsMediaBubble ? message.BubblePadding : new Thickness(10, 8, 10, 6),
            Margin = new Thickness(0, 8, 0, 12),
            CornerRadius = new CornerRadius(8),
            Background = mine ? MessageItem.OwnBubbleBrush : MessageItem.IncomingBubbleBrush,
            Child = content,
        };
    }

    /// <summary>A view once message: its mark and what it is, or that it was opened.</summary>
    private static TextBlock OnceLine(MessageItem message, Brush? ink)
    {
        var once = new TextBlock { Foreground = ink, TextWrapping = TextWrapping.Wrap };
        once.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
        {
            Text = KindGlyphs.ViewOnce,
            FontFamily = Res<FontFamily>("WinZapIcons"),
        });
        once.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = message.Heard ? Strings.T("Opened") : Strings.T("View once message") });
        return once;
    }

    /// <summary>A photo, a sticker or a video's picture, as big as fits in
    /// <paramref name="widest"/> by <paramref name="tallest"/> (0, as high as it is).</summary>
    /// <param name="stamped">The time on it, as on a picture with no caption.</param>
    private static Grid InfoPicture(MessageItem message, double widest, double tallest, bool stamped)
    {
        // As big as fits, in the picture's own shape.
        double width = message.PictureWidth > 0 ? message.PictureWidth : widest;
        double height = message.PictureHeight > 0 ? message.PictureHeight : widest * 0.6;
        double scale = Math.Min(1, (message.IsSticker ? Math.Min(160, widest) : widest) / width);
        if (tallest > 0)
        {
            // No taller than asked (a thread's pictures, the talk around them first).
            scale = Math.Min(scale, tallest / height);
        }
        // A sticker stands on its own, as in the chat: no box behind it.
        var frame = new Grid
        {
            Width = width * scale,
            Height = height * scale,
            Background = message.IsSticker ? null : new SolidColorBrush(Windows.UI.Color.FromArgb(0x1F, 0, 0, 0)),
            CornerRadius = message.PictureCorner,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        // A picture still decoding (a preview, a video's frame) comes
        // in when ready, as in the chat.
        var image = new Image { Source = message.Picture, Stretch = message.IsSticker ? Stretch.Uniform : Stretch.UniformToFill };
        frame.Children.Add(image);
        FontIcon? play = null;
        // As in the chat: a shade along its foot, under the video's
        // length and, with no caption, the time on the picture.
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        if (stamped || (message.IsVideo && message.PictureShadeVisibility == Visibility.Visible))
        {
            frame.Children.Add(new Border { Height = 40, VerticalAlignment = VerticalAlignment.Bottom, Background = MessageItem.FootShade });
        }
        if (message.IsVideo)
        {
            play = new FontIcon
            {
                Glyph = "\uE768",
                FontSize = 28,
                Foreground = white,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = message.Unavailable.Length == 0 ? Visibility.Visible : Visibility.Collapsed,
            };
            frame.Children.Add(play);
            var length = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Margin = new Thickness(8, 0, 0, 5),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            length.Children.Add(new FontIcon { Glyph = "\uE714", FontSize = 12, Foreground = white });
            length.Children.Add(new TextBlock { Text = message.DurationText, Style = Res<Style>("CaptionTextBlockStyle"), Foreground = white });
            frame.Children.Add(length);
        }
        // Couldn't be downloaded: why, on its middle, as in the chat.
        var whyGlyph = new FontIcon { FontSize = 14, Foreground = white };
        var whyText = new TextBlock { Style = Res<Style>("CaptionTextBlockStyle"), Foreground = white };
        var whyRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        whyRow.Children.Add(whyGlyph);
        whyRow.Children.Add(whyText);
        var why = new Border
        {
            Padding = new Thickness(12, 6, 12, 6),
            CornerRadius = new CornerRadius(16),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0, 0, 0)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Child = whyRow,
        };
        frame.Children.Add(why);
        void ShowWhy()
        {
            whyGlyph.Glyph = message.UnavailableGlyph;
            whyText.Text = message.UnavailableText;
            why.Visibility = message.Unavailable.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (play is not null)
            {
                play.Visibility = message.Unavailable.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        ShowWhy();
        FollowMessage(message, image, ShowWhy);
        if (stamped)
        {
            TextBlock onPicture = TickShape.Stamp(message.Time, white, message.Status >= 2, message.PictureTickBrush, message.FromMe);
            onPicture.Margin = new Thickness(0, 0, 8, 5);
            onPicture.HorizontalAlignment = HorizontalAlignment.Right;
            onPicture.VerticalAlignment = VerticalAlignment.Bottom;
            frame.Children.Add(onPicture);
        }
        return frame;
    }

    /// <summary>The message's picture shown by <paramref name="image"/> as it
    /// changes, and <paramref name="unavailable"/> told when a download fails
    /// or comes, while the image is on screen.</summary>
    private static void FollowMessage(MessageItem message, Image image, Action unavailable)
    {
        WhileShown(image, message, name =>
        {
            if (name is "" or nameof(MessageItem.Picture))
            {
                image.Source = message.Picture;
            }
            if (name is nameof(MessageItem.Unavailable))
            {
                unavailable();
            }
        });
    }

    /// <summary>Tells <paramref name="changed"/> what changes on the message
    /// while <paramref name="element"/> is on screen, and "" as it comes there:
    /// what changed before.</summary>
    private static void WhileShown(FrameworkElement element, MessageItem message, Action<string> changed)
    {
        bool subscribed = false;
        void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs args) => changed(args.PropertyName ?? "");
        void Attach()
        {
            if (!subscribed)
            {
                message.PropertyChanged += Changed;
                subscribed = true;
            }
        }
        if (element.IsLoaded)
        {
            Attach();
        }
        element.Loaded += (_, _) =>
        {
            Attach();
            changed("");
        };
        element.Unloaded += (_, _) =>
        {
            // Not of one put back at once, which can hear of it late.
            if (subscribed && !element.IsLoaded)
            {
                message.PropertyChanged -= Changed;
                subscribed = false;
            }
        };
    }

    private (MessageItem Message, System.ComponentModel.PropertyChangedEventHandler Handler)? _infoVoiceWatch;

    /// <summary>The one in the info is listened to no longer.</summary>
    private void LetGoOfInfoVoice()
    {
        if (_infoVoiceWatch is { } old)
        {
            old.Message.PropertyChanged -= old.Handler;
            _infoVoiceWatch = null;
        }
    }

    /// <summary>A voice message in its info as in the chat: the picture, play,
    /// the waveform with its dot, the length and the time; it plays here.</summary>
    private FrameworkElement InfoVoice(MessageItem message)
    {
        LetGoOfInfoVoice();
        bool mine = message.FromMe;
        Brush? icon = message.VoiceIconBrush;
        Brush? subtle = mine ? MessageItem.OwnBubbleSubtleBrush : Res<Brush>("TextFillColorSecondaryBrush");
        var grid = new Grid { ColumnSpacing = 8, MinWidth = 280 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var face = new Grid { Width = 52, Height = 52, VerticalAlignment = VerticalAlignment.Center };
        face.Children.Add(Faces.Make(message.VoiceId, message.VoiceName, 52, message.VoiceAvatar));
        face.Children.Add(new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 0, -3, -1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = message.BubbleBackBrush,
            Child = new FontIcon { Glyph = message.VoiceKindGlyph, FontSize = 13, Foreground = icon },
        });
        grid.Children.Add(face);
        Border button = VoicePlayButton(message, 36);
        Grid.SetColumn(button, 1);
        grid.Children.Add(button);
        // The waveform level with the play button; the length and time hang below it.
        var right = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 18, 0, 0) };
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var wave = new Grid { Height = 28, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        Waveform.SetMessage(wave, message);
        right.Children.Add(wave);
        var bottom = new Grid();
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var length = new TextBlock { Text = message.VoiceTime, Style = Res<Style>("CaptionTextBlockStyle"), Foreground = subtle };
        bottom.Children.Add(length);
        var stamp = TickShape.Stamp(message.Time, subtle, message.Status >= 2, message.TickBrush, mine);
        Grid.SetColumn(stamp, 1);
        bottom.Children.Add(stamp);
        Grid.SetRow(bottom, 1);
        right.Children.Add(bottom);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        System.ComponentModel.PropertyChangedEventHandler handler = (_, change) =>
        {
            if (change.PropertyName == nameof(MessageItem.VoiceTime))
            {
                length.Text = message.VoiceTime;
            }
        };
        message.PropertyChanged += handler;
        _infoVoiceWatch = (message, handler);
        return new Border
        {
            HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Padding = new Thickness(8, 8, 10, 6),
            Margin = new Thickness(0, 8, 0, 12),
            CornerRadius = new CornerRadius(8),
            Background = mine ? MessageItem.OwnBubbleBrush : MessageItem.IncomingBubbleBrush,
            Child = grid,
        };
    }

    /// <summary>A voice message's play button, a circle this wide.</summary>
    private Border VoicePlayButton(MessageItem message, double wide)
    {
        Brush? icon = message.VoiceIconBrush;
        var play = new Microsoft.UI.Xaml.Shapes.Path
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Fill = icon,
            Stroke = icon,
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round,
        };
        void ShowGlyph() => play.Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry),
            message.VoicePlaying ? "M0,0 H2 V11 H0 Z M6,0 H8 V11 H6 Z" : "M2,0 L12,6 L2,12 Z");
        ShowGlyph();
        var button = new Border { Width = wide, Height = wide, CornerRadius = new CornerRadius(wide / 2), Background = message.VoiceControlFillBrush, BorderBrush = message.VoiceControlBorderBrush, BorderThickness = new Thickness(1), Child = play };
        Cursors.Clickable(button);
        button.Tapped += (_, args) =>
        {
            args.Handled = true;
            ToggleVoice(message);
        };
        WhileShown(button, message, name =>
        {
            if (name is "" or nameof(MessageItem.VoiceGlyph))
            {
                ShowGlyph();
            }
            if (name is nameof(MessageItem.VoiceGlyph))
            {
                Motion.PopIn(play);
            }
        });
        return button;
    }
}
