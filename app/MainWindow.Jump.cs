using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace WinZap;

/// <summary>
/// Going to a message far back in a chat (a search result, a quote, a day
/// in the calendar), as WhatsApp does: the chat opens on the stretch around
/// it, not on its whole history; scrolling up loads older messages, down
/// newer ones; the round button at the bottom goes back to the newest.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The list is an older stretch of the chat: there are newer
    /// messages after it, loaded on scrolling down.</summary>
    private bool _moreNewer;
    private bool _loadingNewer;
    /// <summary>Messages that came while an older stretch was shown.</summary>
    private int _newBelow;

    /// <summary>The jump that hid the list while it places it; -1: shown.</summary>
    private int _hiddenFor = -1;
    private Storyboard? _revealMotion;

    private Button _downButton = null!;
    private Border _downBadge = null!;
    private TextBlock _downCount = null!;
    private Storyboard? _downFadeMotion;
    private Button _mentionButton = null!;
    private Border _mentionBadge = null!;
    private TextBlock _mentionCount = null!;
    private Storyboard? _mentionFadeMotion;

    private Border _floatingDay = null!;
    private TextBlock _floatingDayText = null!;
    private DispatcherTimer? _floatingDayTimer;
    /// <summary>When the list last moved under it.</summary>
    private long _floatingDayAt;
    private Storyboard? _floatingDayMotion;
    private bool _floatingDayShown;

    /// <summary>Unread message ids in the open chat that mention us or @all (oldest first).</summary>
    private readonly List<string> _unreadMentions = new();

    private void BuildJump()
    {
        Brush? floatingBg = Res<Brush>("AcrylicInAppFillColorDefaultBrush")
            ?? Res<Brush>("SolidBackgroundFillColorTertiaryBrush");

        // WhatsApp's round button down to the newest messages, with how many
        // came meanwhile.
        _downButton = new Button
        {
            Width = 40,
            Height = 40,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(20),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 24, 16),
            Background = floatingBg,
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            Content = new FontIcon { Glyph = "", FontSize = 14 },
            Visibility = Visibility.Collapsed,
            Shadow = new ThemeShadow(),
            Translation = new System.Numerics.Vector3(0, 0, 16),
        };
        ToolTipService.SetToolTip(_downButton, Strings.T("Scroll to the newest messages"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_downButton, Strings.T("Scroll to the newest messages"));
        _downButton.Click += (_, _) => GoToLatest(scroll: true);
        _downCount = new TextBlock
        {
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Res<Brush>("TextOnAccentFillColorPrimaryBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _downBadge = new Border
        {
            MinWidth = 20,
            Height = 20,
            Padding = new Thickness(5, 1, 5, 0),
            CornerRadius = new CornerRadius(10),
            Background = ChatAccent.Fill,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 18, 46),
            IsHitTestVisible = false,
            Child = _downCount,
            Visibility = Visibility.Collapsed,
        };

        // Floating "@" button above the down button for jumping to unread mentions.
        _mentionButton = new Button
        {
            Width = 40,
            Height = 40,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(20),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 24, 68),
            Background = floatingBg,
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            Content = new TextBlock
            {
                Text = "@",
                FontSize = 16,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            },
            Visibility = Visibility.Collapsed,
            Shadow = new ThemeShadow(),
            Translation = new System.Numerics.Vector3(0, 0, 16),
        };
        ToolTipService.SetToolTip(_mentionButton, Strings.T("Jump to mention"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_mentionButton, Strings.T("Jump to mention"));
        _mentionButton.Click += (_, _) => JumpToNextMention();
        _mentionCount = new TextBlock
        {
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Res<Brush>("TextOnAccentFillColorPrimaryBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _mentionBadge = new Border
        {
            MinWidth = 20,
            Height = 20,
            Padding = new Thickness(5, 1, 5, 0),
            CornerRadius = new CornerRadius(10),
            Background = ChatAccent.Fill,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 18, 98),
            IsHitTestVisible = false,
            Child = _mentionCount,
            Visibility = Visibility.Collapsed,
        };

        // Sticky floating date pill at the top of the message list while scrolling,
        // so the reader always knows which day they are looking at.
        _floatingDayText = new TextBlock
        {
            Style = Res<Style>("CaptionTextBlockStyle"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        };
        _floatingDay = new Border
        {
            Padding = new Thickness(12, 4, 12, 5),
            CornerRadius = new CornerRadius(12),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 12, 0, 0),
            Background = floatingBg,
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Opacity = 0,
            Visibility = Visibility.Collapsed,
            Child = _floatingDayText,
        };

        int row = Grid.GetRow(MessageList);
        foreach (FrameworkElement element in new FrameworkElement[] { _downButton, _downBadge, _mentionButton, _mentionBadge })
        {
            Grid.SetRow(element, row);
            Canvas.SetZIndex(element, 10);
            ConversationView.Children.Add(element);
        }
        Grid.SetRow(_floatingDay, row);
        Canvas.SetZIndex(_floatingDay, 12);
        ConversationView.Children.Add(_floatingDay);
    }

    private static void FadeInFloating(UIElement element, ref Storyboard? motion)
    {
        motion?.Stop();
        element.Opacity = 1;
        var fade = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = TimeSpan.FromMilliseconds(130),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop,
        };
        Storyboard.SetTarget(fade, element);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var sb = new Storyboard();
        sb.Children.Add(fade);
        motion = sb;
        sb.Begin();
    }

    /// <summary>Updates the sticky floating date pill to reflect the top visible
    /// message while scrolling, fading it out shortly after scrolling stops.</summary>
    private const int FloatingDayMs = 1000;

    private void UpdateFloatingDay()
    {
        if (_floatingDay is null)
        {
            return;
        }
        if (!ReaderScrolling || _hiddenFor >= 0 || _open is null || Messages.Count == 0
            || MessageList.ItemsPanelRoot is not ItemsStackPanel panel
            || panel.FirstVisibleIndex < 0
            || panel.FirstVisibleIndex >= Messages.Count)
        {
            return;
        }
        MessageItem first = Messages[panel.FirstVisibleIndex];
        if (first.Ts <= 0)
        {
            HideFloatingDay(immediate: false);
            return;
        }
        // Avoid duplicating an inline day header already resting at the top edge.
        if (first.DayVisibility == Visibility.Visible
            && MessageList.ContainerFromItem(first) is ListViewItem row
            && TopOf(row) is double top
            && top >= -6)
        {
            HideFloatingDay(immediate: false);
            return;
        }
        string label = Format.DayLabel(first.Ts);
        if (_floatingDayText.Text != label)
        {
            _floatingDayText.Text = label;
        }
        if (!_floatingDayShown)
        {
            _floatingDayShown = true;
            _floatingDayMotion?.Stop();
            _floatingDay.Visibility = Visibility.Visible;
            _floatingDay.Opacity = 1;
            var fadeIn = new DoubleAnimation
            {
                From = 0,
                To = 1,
                Duration = TimeSpan.FromMilliseconds(110),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop,
            };
            Storyboard.SetTarget(fadeIn, _floatingDay);
            Storyboard.SetTargetProperty(fadeIn, "Opacity");
            var sb = new Storyboard();
            sb.Children.Add(fadeIn);
            _floatingDayMotion = sb;
            sb.Begin();
        }
        _floatingDayAt = Environment.TickCount64;
        if (_floatingDayTimer is null)
        {
            _floatingDayTimer = new DispatcherTimer();
            _floatingDayTimer.Tick += (_, _) =>
            {
                // Moved since: the rest of its second, rather than a timer
                // started again with every frame.
                long left = FloatingDayMs - (Environment.TickCount64 - _floatingDayAt);
                if (left > 30)
                {
                    _floatingDayTimer.Interval = TimeSpan.FromMilliseconds(left);
                    return;
                }
                _floatingDayTimer.Stop();
                HideFloatingDay(immediate: false);
            };
        }
        if (!_floatingDayTimer.IsEnabled)
        {
            _floatingDayTimer.Interval = TimeSpan.FromMilliseconds(FloatingDayMs);
            _floatingDayTimer.Start();
        }
    }

    private void HideFloatingDay(bool immediate = false)
    {
        _floatingDayTimer?.Stop();
        if (_floatingDay is null)
        {
            return;
        }
        if (immediate)
        {
            _floatingDayMotion?.Stop();
            _floatingDayMotion = null;
            _floatingDayShown = false;
            _floatingDay.Opacity = 0;
            _floatingDay.Visibility = Visibility.Collapsed;
            return;
        }
        if (!_floatingDayShown)
        {
            return;
        }
        _floatingDayShown = false;
        _floatingDayMotion?.Stop();
        double from = _floatingDay.Opacity;
        _floatingDay.Opacity = 0;
        var fadeOut = new DoubleAnimation
        {
            From = from,
            To = 0,
            Duration = TimeSpan.FromMilliseconds(180),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
            FillBehavior = FillBehavior.Stop,
        };
        Storyboard.SetTarget(fadeOut, _floatingDay);
        Storyboard.SetTargetProperty(fadeOut, "Opacity");
        var sb = new Storyboard();
        sb.Children.Add(fadeOut);
        sb.Completed += (_, _) =>
        {
            if (ReferenceEquals(_floatingDayMotion, sb))
            {
                _floatingDayMotion = null;
                if (!_floatingDayShown)
                {
                    _floatingDay.Visibility = Visibility.Collapsed;
                }
            }
        };
        _floatingDayMotion = sb;
        sb.Begin();
    }

    /// <summary>The button shows away from the newest messages.</summary>
    private void UpdateDownButton()
    {
        if (_downButton is null)
        {
            return;
        }
        bool atEnd = !_moreNewer && (_rowsHeld || _messageScroll is null
            || _messageScroll.ScrollableHeight - _messageScroll.VerticalOffset < 160);
        if (atEnd)
        {
            _newBelow = 0;
        }
        bool wasVisible = _downButton.Visibility == Visibility.Visible;
        bool show = !atEnd && _open is not null;
        _downButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show && !wasVisible)
        {
            FadeInFloating(_downButton, ref _downFadeMotion);
        }
        else if (!show)
        {
            _downFadeMotion?.Stop();
        }
        _downCount.Text = _newBelow > 99 ? "99+" : _newBelow.ToString();
        _downBadge.Visibility = _newBelow > 0 && show
            ? Visibility.Visible
            : Visibility.Collapsed;
        UpdateMentionButton();
    }

    /// <summary>Whether a message mentions the current user (directly or via @all in a group).</summary>
    private bool MentionsMe(MessageItem message)
    {
        if (message.FromMe || message.IsSystem)
        {
            return false;
        }
        if (message.Mentioned.Any(p => p.Id == _me || p.Name == "You"))
        {
            return true;
        }
        return message.Chat.EndsWith("@g.us", StringComparison.Ordinal)
            && RichBody.MentionsAll(message.BodyText);
    }

    /// <summary>Adds a message to the unread mention queue if it mentions us.</summary>
    private void TrackUnreadMention(MessageItem message)
    {
        if (message.Id.Length > 0 && MentionsMe(message) && !_unreadMentions.Contains(message.Id))
        {
            _unreadMentions.Add(message.Id);
        }
    }

    private void ClearUnreadMentions()
    {
        _unreadMentions.Clear();
        UpdateMentionButton();
    }

    /// <summary>Removes unread mentions once their rows are visible on screen.</summary>
    private void PruneVisibleMentions()
    {
        if (_hiddenFor >= 0 || _unreadMentions.Count == 0
            || MessageList.ItemsPanelRoot is not ItemsStackPanel panel
            || panel.FirstVisibleIndex < 0)
        {
            return;
        }
        int from = Math.Max(0, panel.FirstVisibleIndex);
        int to = Math.Min(Messages.Count - 1, panel.LastVisibleIndex);
        if (from > to)
        {
            return;
        }
        for (int index = from; index <= to; index++)
        {
            _unreadMentions.Remove(Messages[index].Id);
        }
    }

    private void UpdateMentionButton()
    {
        if (_mentionButton is null)
        {
            return;
        }
        PruneVisibleMentions();
        bool wasVisible = _mentionButton.Visibility == Visibility.Visible;
        bool show = _open is not null && _unreadMentions.Count > 0;
        _mentionButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        _mentionBadge.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show)
        {
            _mentionFadeMotion?.Stop();
            return;
        }
        if (!wasVisible)
        {
            FadeInFloating(_mentionButton, ref _mentionFadeMotion);
        }
        int count = _unreadMentions.Count;
        _mentionCount.Text = count > 99 ? "99+" : count.ToString();
        bool downVisible = _downButton.Visibility == Visibility.Visible;
        _mentionButton.Margin = new Thickness(0, 0, 24, downVisible ? 68 : 16);
        _mentionBadge.Margin = new Thickness(0, 0, 18, downVisible ? 98 : 46);
    }

    private void JumpToNextMention()
    {
        if (_open is null || _unreadMentions.Count == 0)
        {
            return;
        }
        string target = _unreadMentions[0];
        _unreadMentions.RemoveAt(0);
        UpdateMentionButton();
        JumpToMessage(target);
    }

    /// <summary>To the newest messages: loaded again when an older stretch is
    /// shown, else scrolled to (smoothly when <paramref name="scroll"/>).</summary>
    private void GoToLatest(bool scroll = false)
    {
        if (_open is null)
        {
            return;
        }
        if (_moreNewer)
        {
            _jumpGeneration++;
            _jumpTo = null;
            Engine.GetMessages(_open.Id);
            return;
        }
        StopWheelScroll();
        _stickToEnd = true;
        if (scroll && _messageScroll is not null)
        {
            GlideToEnd(_messageScroll);
        }
    }

    /// <summary>The list keeps to its newest message as messages come, or,
    /// over an older stretch, to what is on screen. The panel itself always
    /// keeps what is on screen (see MainWindow.StickToEnd.cs).</summary>
    private void SetScrollMode(bool keepLast)
    {
        if (MessageList.ItemsPanelRoot is ItemsStackPanel panel)
        {
            panel.ItemsUpdatingScrollMode = ItemsUpdatingScrollMode.KeepItemsInView;
        }
        _stickToEnd = keepLast;
    }

    private void HideMessages(int generation)
    {
        _revealMotion?.Stop();
        _hiddenFor = generation;
        MessageList.Opacity = 0;
    }

    /// <summary>Back in view, with a short fade, if this jump hid it.</summary>
    private void ShowMessages(int generation)
    {
        if (_hiddenFor != generation)
        {
            return;
        }
        _hiddenFor = -1;
        MessageList.Opacity = 1;
        // Not from nothing: the first frame would be an empty chat again.
        var fade = new DoubleAnimation
        {
            From = 0.3,
            To = 1,
            Duration = TimeSpan.FromMilliseconds(Motion.Fast),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            // Ends on the list's own value, so it can be hidden again later.
            FillBehavior = FillBehavior.Stop,
        };
        Storyboard.SetTarget(fade, MessageList);
        Storyboard.SetTargetProperty(fade, "Opacity");
        _revealMotion = new Storyboard();
        _revealMotion.Children.Add(fade);
        _revealMotion.Begin();
        UpdateMentionButton();
    }

    /// <summary>The "around" event: the stretch of the chat around a message
    /// jumped to; none when it isn't on this computer.</summary>
    private void AroundArrived(JsonElement json)
    {
        string id = json.GetProperty("id").GetString() ?? "";
        if (_open is null || json.GetProperty("chat").GetString() != _open.Id || id != _jumpTo)
        {
            // Another chat or another jump since.
            return;
        }
        List<JsonElement> found = json.GetProperty("messages").EnumerateArray().ToList();
        if (found.Count == 0)
        {
            if (_phoneRounds < PhoneRounds && !_phoneHasNone)
            {
                // Not here: the phone is asked for older messages until it
                // turns up.
                _phoneRounds++;
                _phoneAskedBefore = "";
                AskPhoneForOlder();
            }
            else
            {
                _jumpTo = null;
                _historyBanner.Visibility = Visibility.Collapsed;
                NotHere();
            }
            return;
        }
        _jumpTo = null;
        _phoneTimeout?.Stop();
        _historyBanner.Visibility = Visibility.Collapsed;
        // The ones already in the list are kept as they are.
        Dictionary<string, MessageItem> shown = new();
        foreach (MessageItem item in AllChatMessages())
        {
            shown.TryAdd(item.Id, item);
        }
        var fresh = new List<MessageItem>();
        var seen = new HashSet<string>();
        foreach (JsonElement message in found)
        {
            string messageId = message.GetProperty("id").GetString() ?? "";
            if (seen.Add(messageId))
            {
                fresh.Add(shown.TryGetValue(messageId, out MessageItem? kept) ? kept : MessageItem.From(message, _open.IsGroup, lazy: true));
            }
        }
        int generation = ++_jumpGeneration;
        HideMessages(generation);
        _moreOlder = json.GetProperty("older").GetBoolean();
        _moreNewer = json.GetProperty("newer").GetBoolean();
        if (!_moreOlder)
        {
            // From the chat's start: WhatsApp's encryption note over it.
            WithEncryptionNotice(fresh, shown);
        }
        fresh = GroupPhotoAlbums(fresh);
        _loadingOlder = false;
        _loadingNewer = false;
        _newBelow = 0;
        SetScrollMode(keepLast: false);
        Reconcile(Messages, fresh);
        ShowRows();
        UpdateDownButton();
        if (Messages.FirstOrDefault(message =>
            message.Id == id || (message.IsAlbum && message.AlbumItems.Any(child => child.Id == id))) is MessageItem target)
        {
            _ = ShowAndFlashAsync(target, generation, fresh: true);
        }
        else
        {
            ShowMessages(generation);
        }
    }

    /// <summary>Near the bottom of an older stretch: the messages after it.</summary>
    private void LoadNewer()
    {
        if (_open is null || !_moreNewer || _loadingNewer || Messages.Count == 0 || _jumpTo is not null
            || DateTime.UtcNow < _jumpSettleUntil)
        {
            return;
        }
        _loadingNewer = true;
        Engine.GetNewer(_open.Id, Messages[^1].Id);
    }

    /// <summary>The "newer" event: put in below, the view kept where it is.</summary>
    private void NewerArrived(JsonElement json)
    {
        if (_open is null || json.GetProperty("chat").GetString() != _open.Id || !_moreNewer)
        {
            return;
        }
        _loadingNewer = false;
        bool more = json.GetProperty("more").GetBoolean();
        var known = new HashSet<string>(Messages.Select(message => message.Id));
        foreach (JsonElement message in json.GetProperty("messages").EnumerateArray())
        {
            if (known.Add(message.GetProperty("id").GetString() ?? ""))
            {
                Messages.Add(MessageItem.From(message, _open.IsGroup, lazy: true));
            }
        }
        if (!more)
        {
            // Down to the newest: messages come in at the end again, and the
            // ones that came meanwhile are among these.
            _moreNewer = false;
            _newBelow = 0;
        }
        UpdateDownButton();
    }
}
