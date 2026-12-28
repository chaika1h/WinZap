using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>Outgoing and incoming typing/recording state (multi-typer per-sender tracking), online/last-seen presence, and the Fluent inline typing status strip above the composer.</summary>
public sealed partial class MainWindow
{
    // --- our own typing, as the others see it ----------------------------------

    private string? _typingSentTo;

    /// <summary>The words WinZap last put in the box itself.</summary>
    private string? _composerPlaced;
    private DateTime _typingSentAt;
    private DispatcherQueueTimer? _typingIdle;

    /// <summary>Typing in the message box: "typing…" for the others, said
    /// again every few seconds while it goes on, and "stopped" after five
    /// quiet ones, as WhatsApp does.</summary>
    private void OurTyping()
    {
        if (_open is null || IsSelf(_open.Id) || Composer.Text.Length == 0)
        {
            StopOurTyping();
            return;
        }
        // Words WinZap put in the box (a draft back, an edit's), not typed.
        if (Composer.Text == _composerPlaced)
        {
            return;
        }
        _composerPlaced = null;
        if (_typingSentTo != _open.Id || (DateTime.UtcNow - _typingSentAt).TotalSeconds > 8)
        {
            StopOurTyping();
            Engine.SendTyping(_open.Id, "typing");
            _typingSentTo = _open.Id;
            _typingSentAt = DateTime.UtcNow;
        }
        if (_typingIdle is null)
        {
            _typingIdle = DispatcherQueue.CreateTimer();
            _typingIdle.Interval = TimeSpan.FromSeconds(5);
            _typingIdle.IsRepeating = false;
            _typingIdle.Tick += (_, _) => StopOurTyping();
        }
        _typingIdle.Stop();
        _typingIdle.Start();
    }

    private void StopOurTyping()
    {
        _typingIdle?.Stop();
        if (_typingSentTo is string chat)
        {
            _typingSentTo = null;
            Engine.SendTyping(chat, "");
        }
    }

    private sealed class TypingEntry
    {
        public string Id { get; init; } = "";
        public string Name { get; set; } = "";
        public string State { get; set; } = "typing";
        public DateTime StartedAt { get; init; }
        public DateTime ExpiresAt { get; set; }
    }

    /// <summary>Active typers/recorders per chat, keyed by sender id (or chat id in DMs),
    /// so multiple people typing in a group never overwrite or cancel each other.</summary>
    private readonly Dictionary<string, Dictionary<string, TypingEntry>> _activeTypers = new();
    private DispatcherQueueTimer? _typingSweepTimer;

    private void EnsureTypingSweepRunning()
    {
        if (_quitting || _activeTypers.Count == 0)
        {
            return;
        }
        if (_typingSweepTimer is null)
        {
            _typingSweepTimer = DispatcherQueue.CreateTimer();
            _typingSweepTimer.Interval = TimeSpan.FromSeconds(1);
            _typingSweepTimer.IsRepeating = true;
            _typingSweepTimer.Tick += (_, _) => SweepExpiredTypers();
        }
        if (!_typingSweepTimer.IsRunning)
        {
            _typingSweepTimer.Start();
        }
    }

    private void SweepExpiredTypers()
    {
        if (_quitting)
        {
            _typingSweepTimer?.Stop();
            return;
        }
        DateTime now = DateTime.UtcNow;
        List<string>? affected = null;
        List<string>? emptyChats = null;
        foreach ((string chat, Dictionary<string, TypingEntry> typers) in _activeTypers)
        {
            List<string>? expiredKeys = null;
            foreach ((string key, TypingEntry entry) in typers)
            {
                if (entry.ExpiresAt <= now)
                {
                    expiredKeys ??= new List<string>();
                    expiredKeys.Add(key);
                }
            }
            if (expiredKeys is null)
            {
                continue;
            }
            foreach (string key in expiredKeys)
            {
                typers.Remove(key);
            }
            affected ??= new List<string>();
            affected.Add(chat);
            if (typers.Count == 0)
            {
                emptyChats ??= new List<string>();
                emptyChats.Add(chat);
            }
        }
        if (emptyChats is not null)
        {
            foreach (string chat in emptyChats)
            {
                _activeTypers.Remove(chat);
            }
        }
        if (affected is not null)
        {
            foreach (string chat in affected)
            {
                RefreshTyping(chat, animate: true);
            }
        }
        if (_activeTypers.Count == 0)
        {
            _typingSweepTimer?.Stop();
        }
    }

    /// <summary>Stops typing timers and clears tracked entries without touching UI (safe during teardown).</summary>
    private void StopTypingTimers()
    {
        _typingSweepTimer?.Stop();
        _typingIdle?.Stop();
        _typingRoomKept?.Stop();
        _activeTypers.Clear();
    }

    /// <summary>The "typing" event: tracked per sender so multiple people typing
    /// in a group combine cleanly and each times out independently after 20s.</summary>
    private void OnTyping(JsonElement json)
    {
        if (_quitting)
        {
            return;
        }
        string chat = json.GetProperty("chat").GetString() ?? "";
        if (chat.Length == 0 || IsSelf(chat))
        {
            // Nobody types in our own chat but us.
            return;
        }
        string who = json.GetProperty("who").GetString() ?? "";
        string state = json.GetProperty("state").GetString() ?? "";
        string senderId = json.TryGetProperty("sender", out JsonElement sender) ? sender.GetString() ?? "" : "";
        bool isGroup = chat.EndsWith("@g.us", StringComparison.Ordinal);
        string key = isGroup && senderId.Length > 0 ? senderId : chat;

        if (state is not ("typing" or "recording"))
        {
            ClearTyper(chat, key);
            return;
        }

        if (!_activeTypers.TryGetValue(chat, out Dictionary<string, TypingEntry>? typers))
        {
            typers = new Dictionary<string, TypingEntry>(StringComparer.Ordinal);
            _activeTypers[chat] = typers;
        }
        DateTime expiresAt = DateTime.UtcNow.AddSeconds(20);
        if (typers.TryGetValue(key, out TypingEntry? existing))
        {
            if (who.Length > 0)
            {
                existing.Name = who;
            }
            existing.State = state;
            existing.ExpiresAt = expiresAt;
        }
        else
        {
            typers[key] = new TypingEntry
            {
                Id = senderId,
                Name = who,
                State = state,
                StartedAt = DateTime.UtcNow,
                ExpiresAt = expiresAt,
            };
        }
        EnsureTypingSweepRunning();
        RefreshTyping(chat, animate: true);
    }

    /// <summary>Clears one sender's typing state (when they stop, time out, or send a message).</summary>
    /// <param name="arrived">Their message is here, and takes the pill's place.</param>
    private void ClearTyper(string chat, string senderKey, bool arrived = false)
    {
        if (!_activeTypers.TryGetValue(chat, out Dictionary<string, TypingEntry>? typers))
        {
            return;
        }
        bool changed = false;
        if (!chat.EndsWith("@g.us", StringComparison.Ordinal))
        {
            // Direct chat: only the other person can be typing.
            changed = typers.Count > 0;
            _activeTypers.Remove(chat);
        }
        else if (typers.Remove(senderKey))
        {
            changed = true;
            if (typers.Count == 0)
            {
                _activeTypers.Remove(chat);
            }
        }
        if (_activeTypers.Count == 0)
        {
            _typingSweepTimer?.Stop();
        }
        if (changed)
        {
            RefreshTyping(chat, animate: !arrived, arrived);
        }
    }

    /// <summary>Stops all active typing timers (on logout).</summary>
    private void ClearAllTyping()
    {
        _typingSweepTimer?.Stop();
        _activeTypers.Clear();
        foreach (ChatItem item in _allChats)
        {
            item.Typing = "";
        }
        UpdateTypingBarForOpenChat(animate: false);
    }

    private List<TypingEntry> ActiveTypersFor(string chat)
    {
        if (!_activeTypers.TryGetValue(chat, out Dictionary<string, TypingEntry>? typers) || typers.Count == 0)
        {
            return [];
        }
        return typers.Values.OrderBy(entry => entry.StartedAt).ToList();
    }

    private static string FormatTypingText(bool isGroup, List<TypingEntry> entries)
    {
        if (entries.Count == 0)
        {
            return "";
        }
        bool allRecording = entries.All(entry => entry.State == "recording");
        if (entries.Count == 1)
        {
            TypingEntry one = entries[0];
            if (!isGroup || one.Name.Length == 0)
            {
                return allRecording ? Strings.T("recording audio…") : Strings.T("typing…");
            }
            return allRecording
                ? Strings.F($"{one.Name} is recording audio…")
                : Strings.F($"{one.Name} is typing…");
        }
        string first = entries[0].Name.Length > 0 ? entries[0].Name : Strings.T("Someone");
        string second = entries[1].Name.Length > 0 ? entries[1].Name : Strings.T("someone else");
        if (entries.Count == 2)
        {
            return allRecording
                ? Strings.F($"{first} and {second} are recording audio…")
                : Strings.F($"{first} and {second} are typing…");
        }
        int others = entries.Count - 2;
        if (others == 1)
        {
            return allRecording
                ? Strings.F($"{first}, {second} and 1 other are recording audio…")
                : Strings.F($"{first}, {second} and 1 other are typing…");
        }
        return allRecording
            ? Strings.F($"{first}, {second} and {others} others are recording audio…")
            : Strings.F($"{first}, {second} and {others} others are typing…");
    }

    private void RefreshTyping(string chat, bool animate, bool arrived = false)
    {
        bool isGroup = chat.EndsWith("@g.us", StringComparison.Ordinal);
        List<TypingEntry> entries = ActiveTypersFor(chat);
        string text = FormatTypingText(isGroup, entries);
        foreach (ChatItem item in _allChats.Where(item => item.Id == chat))
        {
            item.Typing = text;
        }
        if (_open?.Id == chat)
        {
            UpdateTypingBarForOpenChat(animate, arrived);
        }
    }

    /// <summary>Our own chat ("Message yourself").</summary>
    private bool IsSelf(string chat) =>
        (_me.Length > 0 && chat == _me) || (_open?.Id == chat ? _open.IsSelf : _allChats.Any(item => item.Id == chat && item.IsSelf));

    private void OnPresence(JsonElement json)
    {
        if (_open is null || _open.Id != json.GetProperty("id").GetString() || _open.IsGroup || IsSelf(_open.Id))
        {
            return;
        }
        if (json.GetProperty("online").GetBoolean())
        {
            SetSubtitle(Strings.T("online"));
            return;
        }
        if (json.TryGetProperty("last_seen", out JsonElement seen) && seen.ValueKind == JsonValueKind.Number)
        {
            DateTime when = DateTimeOffset.FromUnixTimeSeconds(seen.GetInt64()).LocalDateTime;
            string day = when.Date == DateTime.Today ? Strings.T("today")
                : when.Date == DateTime.Today.AddDays(-1) ? Strings.T("yesterday")
                : when.ToString("d");
            SetSubtitle(Strings.F($"last seen {day} at {when:t}"));
        }
    }

    // --- typing: Fluent inline status strip above the composer ------------------

    private Grid? _typingBar;
    private Border? _typingPill;
    private StackPanel? _typingAvatars;
    private StackPanel? _typingWave;
    private StackPanel? _typingSound;
    private TextBlock? _typingLabel;
    private readonly List<Microsoft.UI.Xaml.Shapes.Ellipse> _typingWaveDots = [];
    private readonly List<(string Id, PersonPicture Picture)> _typingAvatarControls = [];
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? _typingDots;
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? _typingSounds;
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? _typingSlide;
    private bool _typingShown;
    private bool _typingRecordingMode;

    /// <summary>How high each of the bars is, one moment after the other, in
    /// no order that is seen: speech, where the dots are a wave.</summary>
    private static readonly double[][] TypingSoundHeights =
    [
        [0.35, 0.7, 0.45, 0.9, 0.5, 0.3, 0.6, 0.4],
        [0.8, 0.4, 1, 0.55, 0.75, 1, 0.45, 0.65],
        [0.5, 0.95, 0.6, 0.35, 1, 0.6, 0.85, 0.3],
        [0.3, 0.55, 0.8, 0.5, 0.3, 0.75, 0.4, 0.6],
    ];

    private static Brush? AccentTypingBrush() =>
        Res<Brush>("AccentTextFillColorPrimaryBrush") ?? Res<Brush>("AccentFillColorDefaultBrush");

    private void BuildTypingBar()
    {
        if (_typingBar is not null)
        {
            return;
        }
        _typingAvatars = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };

        Brush? accent = AccentTypingBrush();
        _typingWave = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(1, 2, 1, 0),
        };
        _typingDots = new Microsoft.UI.Xaml.Media.Animation.Storyboard
        {
            RepeatBehavior = Microsoft.UI.Xaml.Media.Animation.RepeatBehavior.Forever,
        };
        for (int i = 0; i < 3; i++)
        {
            var lift = new TranslateTransform();
            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 4.5,
                Height = 4.5,
                Fill = accent,
                Opacity = 0.35,
                RenderTransform = lift,
            };
            _typingWaveDots.Add(dot);
            _typingWave.Children.Add(dot);

            var delay = TimeSpan.FromMilliseconds(i * 140);
            var cycle = TimeSpan.FromMilliseconds(1050);

            var opacityWave = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimationUsingKeyFrames
            {
                BeginTime = delay,
                Duration = cycle,
            };
            opacityWave.KeyFrames.Add(new Microsoft.UI.Xaml.Media.Animation.EasingDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 0.35 });
            opacityWave.KeyFrames.Add(new Microsoft.UI.Xaml.Media.Animation.EasingDoubleKeyFrame
            {
                KeyTime = TimeSpan.FromMilliseconds(220),
                Value = 1.0,
                EasingFunction = new Microsoft.UI.Xaml.Media.Animation.SineEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut },
            });
            opacityWave.KeyFrames.Add(new Microsoft.UI.Xaml.Media.Animation.EasingDoubleKeyFrame
            {
                KeyTime = TimeSpan.FromMilliseconds(480),
                Value = 0.35,
                EasingFunction = new Microsoft.UI.Xaml.Media.Animation.SineEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseIn },
            });
            opacityWave.KeyFrames.Add(new Microsoft.UI.Xaml.Media.Animation.EasingDoubleKeyFrame { KeyTime = cycle, Value = 0.35 });
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(opacityWave, dot);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(opacityWave, "Opacity");
            _typingDots.Children.Add(opacityWave);

            var yWave = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimationUsingKeyFrames
            {
                BeginTime = delay,
                Duration = cycle,
            };
            yWave.KeyFrames.Add(new Microsoft.UI.Xaml.Media.Animation.EasingDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 0 });
            yWave.KeyFrames.Add(new Microsoft.UI.Xaml.Media.Animation.EasingDoubleKeyFrame
            {
                KeyTime = TimeSpan.FromMilliseconds(220),
                Value = -2.5,
                EasingFunction = new Microsoft.UI.Xaml.Media.Animation.SineEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut },
            });
            yWave.KeyFrames.Add(new Microsoft.UI.Xaml.Media.Animation.EasingDoubleKeyFrame
            {
                KeyTime = TimeSpan.FromMilliseconds(480),
                Value = 0,
                EasingFunction = new Microsoft.UI.Xaml.Media.Animation.SineEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseIn },
            });
            yWave.KeyFrames.Add(new Microsoft.UI.Xaml.Media.Animation.EasingDoubleKeyFrame { KeyTime = cycle, Value = 0 });
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(yWave, lift);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(yWave, "Y");
            _typingDots.Children.Add(yWave);
        }

        // A sound's bars, for somebody who records.
        _typingSound = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(1, 0, 1, 0),
            Visibility = Visibility.Collapsed,
        };
        _typingSounds = new Microsoft.UI.Xaml.Media.Animation.Storyboard
        {
            RepeatBehavior = Microsoft.UI.Xaml.Media.Animation.RepeatBehavior.Forever,
        };
        foreach (double[] heights in TypingSoundHeights)
        {
            // Without motion they stand as they begin.
            var height = new ScaleTransform { ScaleY = heights[0] };
            _typingSound.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle
            {
                // Whole, as the space between is: all are as wide on the screen.
                Width = 2,
                Height = 13,
                RadiusX = 1,
                RadiusY = 1,
                Fill = accent,
                RenderTransform = height,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            });
            // And back to where it began, for the next round.
            _typingSounds.Children.Add(Motion.Along(height, "ScaleY", heights.Append(heights[0]), 150));
        }

        _typingLabel = new TextBlock
        {
            Style = Res<Style>("CaptionTextBlockStyle"),
            FontSize = 12,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 360,
        };

        var inner = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _typingAvatars, _typingWave, _typingSound, _typingLabel },
        };
        var typingShadow = new ThemeShadow();
        typingShadow.Receivers.Add(MessageList);
        _typingPill = new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(9, 5, 12, 5),
            Margin = new Thickness(16, 0, 16, 8),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Translation = new System.Numerics.Vector3(0, 0, 16),
            Shadow = typingShadow,
            Child = inner,
        };
        _typingBar = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Opacity = 0,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            RenderTransform = new TranslateTransform(),
            Children = { _typingPill },
        };
        Theme.Changed += () =>
        {
            Brush? nextAccent = AccentTypingBrush();
            foreach (Microsoft.UI.Xaml.Shapes.Ellipse dot in _typingWaveDots)
            {
                dot.Fill = nextAccent;
            }
            foreach (Microsoft.UI.Xaml.Shapes.Rectangle bar in _typingSound.Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>())
            {
                bar.Fill = nextAccent;
            }
            if (_typingPill is not null)
            {
                _typingPill.Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("CardBackgroundFillColorDefaultBrush");
            }
        };
        Grid.SetRow(_typingBar, Grid.GetRow(MessageList));
        Canvas.SetZIndex(_typingBar, 12);
        ConversationView.Children.Add(_typingBar);
    }

    /// <param name="arrived">What was typed is about to be added, and takes
    /// the room itself (TakeTypingRoom).</param>
    private void UpdateTypingBarForOpenChat(bool animate, bool arrived = false)
    {
        if (_typingBar is null || _typingPill is null || _typingLabel is null || _typingWave is null || _typingSound is null)
        {
            return;
        }
        List<TypingEntry> entries = _open is null || IsSelf(_open.Id) ? [] : ActiveTypersFor(_open.Id);
        if (_open is null || entries.Count == 0)
        {
            _typingText = "";
            if (animate || arrived)
            {
                LeaveTypingRoom();
            }
            else
            {
                MakeTypingRoom(wanted: false, still: true);
            }
            PlaceTyping(animate);
            return;
        }
        string text = _typingText = FormatTypingText(_open.IsGroup, entries);
        _typingLabel.Text = text;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_typingPill, text);

        bool recordingOnly = entries.All(entry => entry.State == "recording");
        _typingRecordingMode = recordingOnly;
        _typingWave.Visibility = recordingOnly ? Visibility.Collapsed : Visibility.Visible;
        _typingSound.Visibility = recordingOnly ? Visibility.Visible : Visibility.Collapsed;

        SyncTypingAvatars(_open.IsGroup ? entries : []);

        if (_typingShown)
        {
            // Already visible: make sure the active indicator animation matches mode.
            if (recordingOnly)
            {
                _typingDots?.Stop();
                if (Motion.Enabled)
                {
                    _typingSounds?.Begin();
                }
            }
            else
            {
                _typingSounds?.Stop();
                _typingDots?.Begin();
            }
        }
        MakeTypingRoom(wanted: true, still: !animate);
        PlaceTyping(animate);
    }

    /// <summary>Builds up to 3 overlapping circular mini avatars for active group typers.</summary>
    private void SyncTypingAvatars(List<TypingEntry> entries)
    {
        if (_typingAvatars is null)
        {
            return;
        }
        List<TypingEntry> shown = entries.Where(entry => entry.Id.Length > 0).Take(3).ToList();
        if (shown.Count == 0)
        {
            _typingAvatars.Visibility = Visibility.Collapsed;
            return;
        }
        // Only rebuild when the set/order of displayed sender IDs changes to avoid flicker.
        if (_typingAvatarControls.Count == shown.Count
            && _typingAvatarControls.Select(pair => pair.Id).SequenceEqual(shown.Select(entry => entry.Id)))
        {
            _typingAvatars.Visibility = Visibility.Visible;
            return;
        }
        _typingAvatars.Children.Clear();
        _typingAvatarControls.Clear();
        Brush? ringBrush = Res<Brush>("LayerFillColorDefaultBrush");
        for (int i = 0; i < shown.Count; i++)
        {
            TypingEntry entry = shown[i];
            ImageSource? picture = null;
            bool known = _senderAvatars.TryGetValue(entry.Id, out picture);
            if (!known)
            {
                _senderAvatars[entry.Id] = null;
                Engine.GetAvatar(entry.Id);
            }
            PersonPicture avatar = Faces.Make(entry.Id, entry.Name, 18, picture);
            var ring = new Border
            {
                Width = 20,
                Height = 20,
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                BorderBrush = ringBrush,
                Margin = new Thickness(i == 0 ? 0 : -6, 0, 0, 0),
                Child = avatar,
            };
            _typingAvatarControls.Add((entry.Id, avatar));
            _typingAvatars.Children.Add(ring);
        }
        _typingAvatars.Visibility = Visibility.Visible;
    }

    /// <summary>Updates any active typing avatar when its picture arrives from the engine.</summary>
    private void UpdateTypingAvatar(string id, ImageSource? picture)
    {
        foreach ((string avatarId, PersonPicture control) in _typingAvatarControls)
        {
            if (avatarId == id)
            {
                control.ProfilePicture = picture;
            }
        }
    }

    private void ClearTypingAvatars()
    {
        _typingAvatars?.Children.Clear();
        _typingAvatarControls.Clear();
    }

    private void AnimateTypingBar(bool on, bool animate)
    {
        if (_typingBar is null)
        {
            return;
        }
        if (on == _typingShown && animate)
        {
            return;
        }
        _typingShown = on;
        _typingSlide?.Stop();
        _typingSlide = null;

        if (on)
        {
            _typingBar.Visibility = Visibility.Visible;
            if (_typingRecordingMode)
            {
                _typingDots?.Stop();
                if (Motion.Enabled)
                {
                    _typingSounds?.Begin();
                }
            }
            else
            {
                _typingSounds?.Stop();
                _typingDots?.Begin();
            }
        }

        var move = (TranslateTransform)_typingBar.RenderTransform;
        if (!animate)
        {
            _typingBar.Opacity = on ? 1 : 0;
            move.Y = 0;
            if (!on)
            {
                _typingBar.Visibility = Visibility.Collapsed;
                _typingDots?.Stop();
                _typingSounds?.Stop();
            }
            return;
        }

        // Set final resting values before starting with FillBehavior.Stop so local properties stay unlocked.
        _typingBar.Opacity = on ? 1 : 0;
        move.Y = 0;

        var ease = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(160);
        Microsoft.UI.Xaml.Media.Animation.DoubleAnimation Anim(string property, double from, double to, DependencyObject target)
        {
            var animation = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
            {
                From = from,
                To = to,
                Duration = duration,
                EasingFunction = ease,
                FillBehavior = Microsoft.UI.Xaml.Media.Animation.FillBehavior.Stop,
            };
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animation, target);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animation, property);
            return animation;
        }

        var slide = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        slide.Children.Add(Anim("Opacity", on ? 0 : 1, on ? 1 : 0, _typingBar));
        slide.Children.Add(Anim("Y", on ? 10 : 0, on ? 0 : 10, move));
        slide.Completed += (_, _) =>
        {
            if (ReferenceEquals(_typingSlide, slide))
            {
                _typingSlide = null;
                if (!_typingShown)
                {
                    _typingBar.Visibility = Visibility.Collapsed;
                    _typingDots?.Stop();
                    _typingSounds?.Stop();
                }
            }
        };
        _typingSlide = slide;
        slide.Begin();
    }
}
