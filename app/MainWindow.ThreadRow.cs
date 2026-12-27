using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// A thread's messages without bubbles, read down as a page of comments is:
/// who and when on one line, the words under it, then what else they have (a
/// photo, a voice message that plays there, a file, reactions). The message
/// the thread started from is on a card of its own above them.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>A thread's pictures are no wider or taller than this.</summary>
    private const double ThreadPictureWidest = 240, ThreadPictureTallest = 180;

    /// <summary>Who wrote a message, as a thread names them: their id, for
    /// their picture, and their name.</summary>
    private (string Id, string Name) ThreadWriter(MessageItem item) => (
        item.FromMe ? _me : item.SenderId.Length > 0 ? item.SenderId : item.Chat,
        item.FromMe ? Strings.T("You") : item.SenderName.Length > 0 ? item.SenderName : _open?.Name ?? "");

    private PersonPicture ThreadFace(MessageItem item, double size)
    {
        (string id, string name) = ThreadWriter(item);
        return Picture(id, name, false, size);
    }

    private TextBlock ThreadName(MessageItem item, double size)
    {
        TextBlock name = InfoPieces.Words(ThreadWriter(item).Name, size, strong: true);
        if (!item.FromMe)
        {
            name.Foreground = item.SenderBrush;
        }
        return name;
    }

    /// <summary>When it was written, after its day when <paramref name="day"/>
    /// says one, and the ticks of ours.</summary>
    private static TextBlock ThreadTime(MessageItem item, out Action<string> day)
    {
        var time = new Run();
        var ticks = new Run { FontFamily = Res<FontFamily>("WinZapIcons") };
        TextBlock line = InfoPieces.Words("", 12, second: true);
        Brush? subtle = line.Foreground;
        line.Inlines.Add(time);
        line.Inlines.Add(ticks);
        string said = "";
        void Show()
        {
            time.Text = (said.Length > 0 ? said + " " : "") + item.Time;
            ticks.Text = item.HasReceipts ? item.TickGlyph : "";
            // The pill's grey is made for our bubble's ground; this is the pane's.
            ticks.Foreground = item.Status >= 3 ? item.PillTickBrush : subtle;
        }
        Show();
        WhileShown(line, item, name =>
        {
            if (name is "" or nameof(MessageItem.Time) or nameof(MessageItem.TickGlyph) or nameof(MessageItem.PillTickBrush))
            {
                Show();
            }
        });
        day = label =>
        {
            said = label;
            Show();
        };
        return line;
    }

    /// <summary>What a message says and shows, on the pane's own ground.</summary>
    private StackPanel ThreadBody(MessageItem item, double size)
    {
        var body = new StackPanel();
        Brush? ink = Res<Brush>("TextFillColorPrimaryBrush"), dim = Res<Brush>("TextFillColorSecondaryBrush");
        if (item.IsViewOnce)
        {
            body.Children.Add(OnceLine(item, dim));
        }
        else if (item.IsRevoked || item.IsSystem || item.IsWaiting)
        {
            body.Children.Add(new TextBlock { Text = item.Summary, FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = dim });
        }
        else if (item.BodyText.Length > 0 && !item.CardShown && !item.IsSticker)
        {
            var words = new TextBlock { FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = ink };
            RichBody.SetOnPane(words, true);
            RichBody.SetMessage(words, item);
            body.Children.Add(words);
        }
        FrameworkElement? shown = item.IsRevoked || item.IsViewOnce ? null
            : item.IsPicture || item.IsVideo ? ThreadPicture(item)
            : item.IsVoice ? ThreadVoice(item)
            : item.IsFile ? ThreadFile(item)
            : item.CardShown ? ThreadCard(item)
            : null;
        if (shown is not null)
        {
            shown.Margin = new Thickness(0, 5, 0, 2);
            shown.HorizontalAlignment = HorizontalAlignment.Left;
            body.Children.Add(shown);
        }
        if (!item.IsRevoked)
        {
            body.Children.Add(ThreadReactions(item));
        }
        return body;
    }

    /// <summary>A photo or video, which opens in the viewer; fetched, as in the
    /// chat, once it is near what is seen.</summary>
    private Grid ThreadPicture(MessageItem item)
    {
        Grid frame = InfoPicture(item, ThreadPictureWidest, ThreadPictureTallest, stamped: false);
        if (item.IsViewable)
        {
            Cursors.Clickable(frame);
            frame.Tapped += (_, args) =>
            {
                args.Handled = true;
                MediaMessageTapped(item, _threadItems, _open?.Name ?? "");
            };
        }
        void Near(FrameworkElement sender, EffectiveViewportChangedEventArgs view)
        {
            if (view.BringIntoViewDistanceY > 400)
            {
                return;
            }
            frame.EffectiveViewportChanged -= Near;
            if (item.MediaPath.Length > 0)
            {
                return;
            }
            if (AutoDownloads(item))
            {
                if (!item.MediaRequested)
                {
                    item.MediaRequested = true;
                    item.IsDownloading = true;
                    Engine.GetMedia(item.Chat, item.Id, auto: true);
                }
            }
            else if (item.IsVideo && !item.HasPreview && !item.ThumbRequested)
            {
                item.ThumbRequested = true;
                Engine.GetThumb(item.Chat, item.Id);
            }
        }
        frame.EffectiveViewportChanged += Near;
        return frame;
    }

    /// <summary>A voice message, played there: ours in our bubble's colour,
    /// which its waveform is drawn for.</summary>
    private Border ThreadVoice(MessageItem item)
    {
        Brush? subtle = item.FromMe ? MessageItem.OwnBubbleSubtleBrush : Res<Brush>("TextFillColorSecondaryBrush");
        Border play = VoicePlayButton(item, 30);
        var wave = new Grid { Height = Waveform.WaveformHeight, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        Waveform.SetMessage(wave, item);
        // Far in, where there is less room, it is drawn smaller.
        var fitted = new Viewbox { Child = wave, StretchDirection = StretchDirection.DownOnly, VerticalAlignment = VerticalAlignment.Center };
        TextBlock length = InfoPieces.Words(item.VoiceTime, 12);
        length.Foreground = subtle;
        WhileShown(length, item, name =>
        {
            if (name is "" or nameof(MessageItem.VoiceTime))
            {
                length.Text = item.VoiceTime;
            }
        });
        var line = new Grid { ColumnSpacing = 8, Children = { play, fitted, length } };
        foreach (GridLength width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
        {
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        }
        Grid.SetColumn(fitted, 1);
        Grid.SetColumn(length, 2);
        return new Border
        {
            MaxWidth = 320,
            Padding = new Thickness(7, 7, 12, 7),
            CornerRadius = new CornerRadius(8),
            Background = item.FromMe ? MessageItem.OwnBubbleBrush : Res<Brush>("SubtleFillColorSecondaryBrush"),
            Child = line,
        };
    }

    /// <summary>A document: its name and what it is; a click opens it.</summary>
    private Button ThreadFile(MessageItem item)
    {
        TextBlock name = InfoPieces.Words(item.FileName.Length > 0 ? item.FileName : Strings.T("File"), 14);
        TextBlock detail = InfoPieces.Words(item.FileDetail, 12, second: true);
        WhileShown(detail, item, changed =>
        {
            if (changed is "" or nameof(MessageItem.FileDetail))
            {
                detail.Text = item.FileDetail;
            }
        });
        var words = new StackPanel { Children = { name, detail } };
        Button row = InfoPieces.Row(
            InfoPieces.Columns(10, (FluentIcons.Make(FluentIcons.Document, 20), false), (words, true)),
            50, () => MediaMessageTapped(item, _threadItems, _open?.Name ?? ""));
        row.MaxWidth = 300;
        row.BorderThickness = new Thickness(1);
        row.BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, name.Text);
        return row;
    }

    /// <summary>A poll, a place, a contact, a call: its card as in the chat,
    /// only to be looked at, on a bubble's ground.</summary>
    private static Border ThreadCard(MessageItem item)
    {
        // No wider than in a small bubble, whatever its words; made smaller
        // still where there is less room than that.
        var card = new StackPanel { MaxWidth = 280, IsHitTestVisible = false };
        Cards.SetMessage(card, item);
        return new Border
        {
            Padding = new Thickness(10, 8, 10, 8),
            CornerRadius = new CornerRadius(8),
            Background = item.FromMe ? MessageItem.OwnBubbleBrush : MessageItem.IncomingBubbleBrush,
            Child = new Viewbox { Child = card, StretchDirection = StretchDirection.DownOnly },
        };
    }

    private Border ThreadReactions(MessageItem item)
    {
        TextBlock given = InfoPieces.Words(item.ReactionsText, 12);
        var chip = new Border
        {
            Height = 22,
            Margin = new Thickness(0, 5, 0, 2),
            Padding = new Thickness(8, 0, 8, 1),
            CornerRadius = new CornerRadius(11),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = Res<Brush>("SubtleFillColorSecondaryBrush"),
            Visibility = item.ReactionsVisibility,
            Child = given,
        };
        Cursors.Clickable(chip);
        chip.Tapped += (_, args) =>
        {
            args.Handled = true;
            ShowReactionDetails(item, chip);
        };
        // The words are told while the chip isn't there: it is what they bring.
        WhileShown(given, item, name =>
        {
            if (name is "" or nameof(MessageItem.ReactionsText))
            {
                given.Text = item.ReactionsText;
                chip.Visibility = item.ReactionsVisibility;
            }
        });
        return chip;
    }

    /// <summary>The message a thread started from.</summary>
    private Border ThreadStartCard(MessageItem item)
    {
        TextBlock time = ThreadTime(item, out Action<string> day);
        if (DayCalendar.LocalDay(item.Ts) != DateTime.Today)
        {
            day(Format.DayLabel(item.Ts));
        }
        var who = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { ThreadName(item, 14), time } };
        Button go = InfoPieces.Tool(FluentIcons.ToChat, Strings.T("Show in chat"), () => JumpToMessage(item.Id), 32, 32, 17, second: true);
        var top = new Grid { ColumnSpacing = 10, Children = { ThreadFace(item, 32), who, go } };
        foreach (GridLength width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
        {
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        }
        Grid.SetColumn(who, 1);
        Grid.SetColumn(go, 2);
        StackPanel body = ThreadBody(item, 15);
        body.Margin = new Thickness(0, 8, 0, 0);
        return InfoPieces.Card(new Thickness(12, 12, 10, 10), top, body);
    }

    /// <summary>The row whose buttons show.</summary>
    private ThreadRow? _threadPointed;

    /// <summary>One answer, kept as the thread is drawn again round it: its
    /// pictures aren't loaded anew, a voice message goes on playing.</summary>
    private sealed class ThreadRow
    {
        /// <summary>Its edge to its picture, from the left and from the top,
        /// and how wide that is.</summary>
        public const double Side = 6, Above = 8, Face = 24;

        private readonly MainWindow _window;
        private readonly Grid _all = new();
        private readonly Border _ground, _light;
        private readonly StackPanel _words;
        private readonly Action<string> _day;
        private Border? _tools;
        private FrameworkElement? _answers;
        private Button? _under;
        private bool _pointed, _held;

        public MessageItem Item { get; }

        /// <summary>A stop for the Tab key: its buttons come with the
        /// keyboard on it, as they do with the pointer.</summary>
        public ContentControl View { get; }

        public ThreadRow(MainWindow window, MessageItem item)
        {
            _window = window;
            Item = item;
            TextBlock name = window.ThreadName(item, 13), time = ThreadTime(item, out _day);
            // As wide as its words and no more: the time right after the name,
            // which is shortened when there isn't room for both.
            Grid top = InfoPieces.TwoEnds(7, name, time);
            top.HorizontalAlignment = HorizontalAlignment.Left;
            _words = new StackPanel { Children = { top, window.ThreadBody(item, 14) } };
            PersonPicture face = window.ThreadFace(item, Face);
            face.VerticalAlignment = VerticalAlignment.Top;
            var line = new Grid { ColumnSpacing = 10, Children = { face, _words } };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Face) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(_words, 1);
            _light = new Border { CornerRadius = new CornerRadius(8), Background = ChatAccent.Fill, Opacity = 0, IsHitTestVisible = false };
            _ground = new Border
            {
                Padding = new Thickness(Side, Above, Side, 7),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Child = line,
            };
            _all.Children.Add(_light);
            _all.Children.Add(_ground);
            View = new ContentControl
            {
                Content = _all,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                IsTabStop = true,
                UseSystemFocusVisuals = true,
                AllowFocusOnInteraction = false,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(View, $"{window.ThreadWriter(item).Name}, {Format.Clock(item.Ts)}: {item.Summary}");
            View.PointerEntered += (_, _) => Point(true);
            View.PointerExited += (_, _) => Point(false);
            View.GotFocus += (_, _) => Point(true);
            View.LostFocus += (_, _) => Point(false);
            // A finger doesn't hover: a touch brings them.
            View.Tapped += (_, args) => Point(_pointed || args.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse);
        }

        /// <summary>Where it stands now: the day, when the row above is of
        /// another; what it answers, when that isn't what it is drawn under.</summary>
        public void Place(string day, MessageItem? answers)
        {
            _day(day);
            if (_answers is not null)
            {
                _words.Children.Remove(_answers);
                _answers = null;
            }
            if (answers is not null)
            {
                _answers = AnswersLine(answers);
                _words.Children.Insert(1, _answers);
            }
        }

        /// <summary>Its replies folded away: who wrote them and how many they
        /// are, a click opening them again; none of that with no replies said.</summary>
        public Button? Fold(IReadOnlyList<MessageItem>? replies, Action open)
        {
            if (_under is not null)
            {
                _words.Children.Remove(_under);
                _under = null;
            }
            if (replies is null)
            {
                return null;
            }
            FrameworkElement[] faces = replies.DistinctBy(item => _window.ThreadWriter(item).Id).Take(3)
                .Select(item => (FrameworkElement)_window.ThreadFace(item, 18)).ToArray();
            string text = replies.Count == 1 ? Strings.T("1 reply") : Strings.F($"{replies.Count} replies");
            TextBlock words = InfoPieces.Words(text, 13, strong: true);
            words.Foreground = Item.AccentTextBrush;
            _under = InfoPieces.Quiet(
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { InfoPieces.Few(faces, 18), words } },
                30, null, open);
            _under.Padding = new Thickness(6, 0, 9, 0);
            _under.Margin = new Thickness(-6, 3, 0, 0);
            _under.HorizontalAlignment = HorizontalAlignment.Left;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_under, text);
            ToolTipService.SetToolTip(_under, Strings.T("Show replies"));
            _words.Children.Add(_under);
            return _under;
        }

        /// <summary>Pointed out for a moment: just sent, or what the thread
        /// was opened from.</summary>
        public async void Light()
        {
            Motion.Cancel(_light);
            _light.Opacity = 0.16;
            await Task.Delay(1100);
            Motion.Fade(_light, 0, Motion.Slow, Motion.EasyEase);
        }

        // --- its buttons ---------------------------------------------------------------

        private void Point(bool on)
        {
            _pointed = on;
            if (on)
            {
                // One at a time: a finger lifted from the last one said nothing.
                if (_window._threadPointed is ThreadRow last && !ReferenceEquals(last, this))
                {
                    last.Point(false);
                }
                _window._threadPointed = this;
            }
            Show();
        }

        private void Show()
        {
            bool on = _pointed || _held;
            _ground.Background = on ? Res<Brush>("SubtleFillColorSecondaryBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            if (on && _tools is null)
            {
                _tools = Tools();
                _all.Children.Add(_tools);
            }
            if (_tools is not null)
            {
                _tools.Opacity = on ? 1 : 0;
                _tools.IsHitTestVisible = on;
            }
        }

        private Border Tools()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            if (!Item.IsRevoked && _window.ThreadCanWrite)
            {
                row.Children.Add(InfoPieces.Tool(FluentIcons.Reply, Strings.T("Reply"), () => _window.ReplyInThread(Item), 28, 28, 16));
            }
            if (Item.CanReact)
            {
                Button react = null!;
                react = InfoPieces.Quiet(PanelIcons.Make(PanelIcons.Smile, 16), 28, Strings.T("React"), () => React(react));
                react.Width = 28;
                row.Children.Add(react);
            }
            row.Children.Add(InfoPieces.Tool(FluentIcons.ToChat, Strings.T("Show in chat"), () => _window.JumpToMessage(Item.Id), 28, 28, 16));
            return new Border
            {
                Padding = new Thickness(2),
                // Over the row's top edge, clear of its words.
                Margin = new Thickness(0, -14, 4, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(1),
                BorderBrush = Res<Brush>("SurfaceStrokeColorFlyoutBrush"),
                Background = Res<Brush>("SolidBackgroundFillColorQuarternaryBrush"),
                Child = row,
            };
        }

        /// <summary>The quick reactions over their button, which stays with them.</summary>
        private void React(FrameworkElement at)
        {
            var flyout = new Flyout { FlyoutPresenterStyle = ClearPresenter(), Placement = FlyoutPlacementMode.Top };
            flyout.Content = _window.ReactionPill(Item, () => flyout.Hide());
            _held = true;
            flyout.Closed += (_, _) =>
            {
                _held = false;
                Show();
            };
            flyout.ShowAt(at);
        }
    }
}
