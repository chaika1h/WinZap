using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace WinZap;

/// <summary>
/// Settings' Notifications page: a sample that changes as its settings do, when
/// notifications come, what of people's and groups' messages is told of and
/// with what sound, and the ringtone; and the sounds themselves. They are played from Windows' own
/// %SystemRoot%\Media (with Windows 11's calmer Media\dm\ versions in dark
/// mode), a user-picked custom audio file, or WinZap's built-in synthesized
/// fallback; Windows' own toast sound stays off, and nothing sounds while Do
/// Not Disturb is on.
/// </summary>
public sealed partial class MainWindow
{
    private const double MaxNotifySeconds = 10.0;
    private const double NotifyFadeSeconds = 1.5;

    private MediaPlayer? _soundPlayer;
    private DispatcherTimer? _soundCapTimer;
    private int _soundGen;
    private int _soundPlayingGen;
    private int _soundCapGen;
    private bool _soundFading;
    private DateTime _soundFadeStarted;
    private bool _soundPreviewing;
    private bool _soundUsedFile;
    private string _soundFallbackTone = "notify";
    private Action? _soundPreviewEnded;

    /// <summary>A notification's sound (or, chosen in Settings, its preview).</summary>
    private void PlayNotificationSound(string key, bool group = false, bool preview = false, Action? onEnded = null)
    {
        (bool silent, string? path) = Sounds.ResolveNotification(key, group);
        if (silent)
        {
            if (preview)
            {
                StopSoundPreview();
            }
            return;
        }
        PlaySoundOnPlayer(path, fallbackTone: "notify", preview, cap: true, onEnded);
    }

    /// <summary>Plays a single non-looping preview of an incoming call ringtone in Settings.</summary>
    private void PlayRingtonePreview(string key, Action? onEnded = null)
    {
        (bool silent, string? path) = Sounds.ResolveRingtone(key);
        if (silent)
        {
            StopSoundPreview();
            return;
        }
        PlaySoundOnPlayer(path, fallbackTone: "ring", preview: true, cap: false, onEnded);
    }

    private void PlaySoundOnPlayer(string? path, string fallbackTone, bool preview, bool cap, Action? onEnded = null)
    {
        int gen = ++_soundGen;
        CancelSoundCap();
        _soundFallbackTone = fallbackTone;
        _soundUsedFile = false;
        if (preview)
        {
            // Another's was heard till now: over with this one.
            Action? before = _soundPreviewing ? _soundPreviewEnded : null;
            _soundPreviewing = true;
            _soundPreviewEnded = onEnded;
            before?.Invoke();
        }
        else if (_soundPreviewing)
        {
            // A real notification arrived over an active preview: clear preview state cleanly.
            _soundPreviewing = false;
            Action? prior = _soundPreviewEnded;
            _soundPreviewEnded = null;
            prior?.Invoke();
        }
        try
        {
            EnsureSoundPlayer();
            _soundPlayer!.Pause();
            _soundPlayer.Source = null;
            _soundPlayer.Volume = 1.0;
            OnSpeaker(_soundPlayer);
            _soundPlayer.IsLoopingEnabled = false;
            if (path is not null && File.Exists(path))
            {
                _soundUsedFile = true;
                Volatile.Write(ref _soundPlayingGen, gen);
                _soundPlayer.Source = MediaSource.CreateFromUri(new Uri(path));
                _soundPlayer.Play();
                if (cap)
                {
                    StartSoundCap(gen);
                }
                return;
            }
            PlaySynthesizedSound(fallbackTone, gen);
        }
        catch (Exception)
        {
            FinishPreview(gen);
        }
    }

    private void EnsureSoundPlayer()
    {
        if (_soundPlayer is not null)
        {
            return;
        }
        _soundPlayer = new MediaPlayer { AudioCategory = MediaPlayerAudioCategory.Alerts };
        // A notification's sound isn't media: no entry in Windows'
        // media controls, as a voice message gets.
        _soundPlayer.CommandManager.IsEnabled = false;
        _soundPlayer.MediaEnded += (_, _) =>
        {
            int finishedGen = Volatile.Read(ref _soundPlayingGen);
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_soundGen == finishedGen)
                {
                    CancelSoundCap();
                    FinishPreview(finishedGen);
                }
            });
        };
        _soundPlayer.MediaFailed += (_, _) =>
        {
            int failedGen = Volatile.Read(ref _soundPlayingGen);
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_soundGen != failedGen)
                {
                    return;
                }
                CancelSoundCap();
                if (_soundUsedFile)
                {
                    _soundUsedFile = false;
                    PlaySynthesizedSound(_soundFallbackTone, failedGen);
                    return;
                }
                FinishPreview(failedGen);
            });
        };
    }

    private async void PlaySynthesizedSound(string tone, int gen)
    {
        try
        {
            byte[] wave = Tones.Make(tone);
            var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(wave.AsBuffer());
            stream.Seek(0);
            if (_soundGen != gen || _soundPlayer is null)
            {
                return;
            }
            _soundPlayer.Volume = 1.0;
            OnSpeaker(_soundPlayer);
            _soundPlayer.IsLoopingEnabled = false;
            Volatile.Write(ref _soundPlayingGen, gen);
            _soundPlayer.Source = MediaSource.CreateFromStream(stream, "audio/wav");
            _soundPlayer.Play();
        }
        catch (Exception)
        {
            FinishPreview(gen);
        }
    }

    private void FinishPreview(int gen)
    {
        if (_soundGen == gen && _soundPreviewing)
        {
            _soundPreviewing = false;
            Action? finished = _soundPreviewEnded;
            _soundPreviewEnded = null;
            finished?.Invoke();
        }
    }

    /// <summary>Caps long message/group notification sounds at 10 seconds with a
    /// gentle fade-out over the last 1.5 seconds.</summary>
    private void StartSoundCap(int gen)
    {
        if (_soundCapTimer is null)
        {
            _soundCapTimer = new DispatcherTimer();
            _soundCapTimer.Tick += SoundCapTick;
        }
        _soundCapTimer.Stop();
        _soundCapGen = gen;
        _soundFading = false;
        _soundCapTimer.Interval = TimeSpan.FromSeconds(MaxNotifySeconds - NotifyFadeSeconds);
        _soundCapTimer.Start();
    }

    private void SoundCapTick(object? sender, object args)
    {
        if (_soundGen != _soundCapGen || _soundPlayer is null)
        {
            CancelSoundCap();
            return;
        }
        if (!_soundFading)
        {
            if (_soundPlayer.PlaybackSession.PlaybackState != MediaPlaybackState.Playing)
            {
                CancelSoundCap();
                return;
            }
            _soundFading = true;
            _soundFadeStarted = DateTime.UtcNow;
            _soundCapTimer!.Interval = TimeSpan.FromMilliseconds(50);
            return;
        }
        double progress = (DateTime.UtcNow - _soundFadeStarted).TotalSeconds / NotifyFadeSeconds;
        if (progress >= 1.0)
        {
            int gen = _soundCapGen;
            try
            {
                _soundPlayer.Volume = 0;
                _soundPlayer.Pause();
                _soundPlayer.Source = null;
            }
            catch (Exception)
            {
            }
            CancelSoundCap();
            FinishPreview(gen);
            return;
        }
        double left = 1.0 - progress;
        _soundPlayer.Volume = left * left;
    }

    private void CancelSoundCap()
    {
        _soundCapTimer?.Stop();
        _soundFading = false;
    }

    /// <summary>Stops an active Settings sound/ringtone preview without cutting off
    /// an ordinary incoming notification sound.</summary>
    private void StopSoundPreview()
    {
        if (!_soundPreviewing)
        {
            return;
        }
        _soundGen++;
        _soundUsedFile = false;
        _soundPreviewing = false;
        CancelSoundCap();
        Action? ended = _soundPreviewEnded;
        _soundPreviewEnded = null;
        try
        {
            _soundPlayer?.Pause();
            if (_soundPlayer is not null)
            {
                _soundPlayer.Source = null;
            }
        }
        catch (Exception)
        {
            // Already stopped.
        }
        ended?.Invoke();
    }

    /// <summary>No sound now: Windows has WinZap's notifications turned
    /// off, or holds banners back: Do not disturb (Windows 11's, or Focus
    /// assist before it), presenting, a full-screen game, video or Store
    /// app, the PC locked. The sound is WinZap's own (Windows plays only its
    /// own sounds for apps like it), so it keeps to what Windows does with
    /// the banner: none sounds that wouldn't show.</summary>
    private static bool QuietHours()
    {
        if (DoNotDisturb())
        {
            Notifier.Note("no sound: Do not disturb is on");
            return true;
        }
        try
        {
            if (Microsoft.Windows.AppNotifications.AppNotificationManager.Default.Setting
                != Microsoft.Windows.AppNotifications.AppNotificationSetting.Enabled)
            {
                return true;
            }
        }
        catch (Exception)
        {
            // Unknown: as allowed.
        }
        if (SHQueryUserNotificationState(out int state) == 0 && state is NotPresent or Busy or FullScreen or Presenting or QuietTime or StoreAppFullScreen)
        {
            Notifier.Note($"no sound: Windows' notification state {state}");
            return true;
        }
        return false;
    }

    private const int NotPresent = 1;
    private const int Busy = 2;
    private const int FullScreen = 3;
    private const int Presenting = 4;
    private const int QuietTime = 6;
    private const int StoreAppFullScreen = 7;

    [System.Runtime.InteropServices.LibraryImport("shell32.dll")]
    private static partial int SHQueryUserNotificationState(out int state);

    /// <summary>Windows' own record of Do not disturb (Focus assist before
    /// Windows 11): its quiet-hours profile, 0 when off, else priority-only
    /// or alarms-only. The state Windows' notification centre reads, as other
    /// apps read it too; the shell's notification state above doesn't
    /// reflect it. Unreadable: as off.</summary>
    private static unsafe bool DoNotDisturb()
    {
        try
        {
            ulong state = QuietHoursProfile;
            int profile = 0;
            uint size = sizeof(int);
            return NtQueryWnfStateData(&state, IntPtr.Zero, IntPtr.Zero, out _, &profile, ref size) == 0
                && size >= sizeof(int) && profile != 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>WNF_SHEL_QUIETHOURS_ACTIVE_PROFILE_CHANGED.</summary>
    private const ulong QuietHoursProfile = 0x0D83063EA3BF1C75;

    [System.Runtime.InteropServices.LibraryImport("ntdll.dll")]
    private static unsafe partial int NtQueryWnfStateData(ulong* stateName, IntPtr typeId, IntPtr explicitScope, out uint changeStamp, void* buffer, ref uint bufferSize);

    // --- the page ----------------------------------------------------------------------

    private void BuildNotificationsPage(SettingsPage page)
    {
        page.Body.Children.Add(SampleNotification(page));
        page.Card("notify",
            page.Pick("when", () => new[]
            {
                ("always", Strings.T("Always")), ("open", Strings.T("Only while WinZap is open")), ("never", Strings.T("Never")),
            }, () => _settings.NotificationBanner is "open" or "never" ? _settings.NotificationBanner : "always", when => _settings.NotificationBanner = when),
            page.Switch("badge", () => _settings.NotificationBadge != "never", on =>
            {
                _settings.NotificationBadge = on ? "always" : "never";
                UpdateBadges();
            }),
            page.Switch("preview", () => _settings.NotificationPreview, on => _settings.NotificationPreview = on),
            page.Switch("onphone", () => _settings.QuietWhilePhoneInUse, on => _settings.QuietWhilePhoneInUse = on));
        FrameworkElement what = WhatIsNotified(page);
        page.Card("what", what);
        page.Place("what", what);

        var ring = new SoundPlay(this, page, () => Sounds.NormalizeRingtoneKey(_settings.Ringtone), PlayRingtonePreview);
        void Ring(string key)
        {
            _settings.Ringtone = key;
            ring.Start();
        }
        page.Card("calls",
            page.Pick("ringtone", () => Sounds.RingtoneChoices(_settings.Ringtone).ToList(), () => Sounds.NormalizeRingtoneKey(_settings.Ringtone), Ring,
                after: ring.View, last: (Strings.T("Choose a file…"), () => _ = OwnSoundAsync(page, "ringtone", Ring))),
            page.Go("reminders", async () =>
            {
                await ShowRemindersDialogAsync();
                page.Ask();
            }, value: () =>
            {
                int waiting = _settings.Reminders.Count(reminder => !HiddenChat(reminder.ChatId));
                return waiting > 0 ? waiting.ToString() : "";
            }));
    }

    /// <summary>A notification as the settings under it make them.</summary>
    private Border SampleNotification(SettingsPage page)
    {
        string name = Strings.T("Alice");
        TextBlock from = InfoPieces.Words("", 14, strong: true), said = InfoPieces.Words("", 13.5, second: true);
        PersonPicture face = Faces.Make("sample", name, 40, null);
        FrameworkElement ours = Logo.Emblem(40);
        TextBlock now = InfoPieces.Words(Strings.T("now"), 12, second: true);
        Grid top = InfoPieces.TwoEnds(7, SettingsPage.Side(7, Logo.Emblem(14), InfoPieces.Words("WinZap", 12, second: true)), now);
        Grid who = InfoPieces.Columns(12, (new Grid { Children = { face, ours } }, false), (new StackPanel { Children = { from, said } }, true));
        who.Padding = new Thickness(0);
        var card = new Border
        {
            Width = 340,
            HorizontalAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(14, 10, 14, 13),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = Res<Microsoft.UI.Xaml.Media.Brush>("SurfaceStrokeColorFlyoutBrush"),
            Background = Res<Microsoft.UI.Xaml.Media.Brush>("SolidBackgroundFillColorTertiaryBrush"),
            Child = new StackPanel { Spacing = 9, Children = { top, who } },
        };
        page.Follow(() =>
        {
            // Without its words nothing says who it is from, either.
            bool whole = _settings.NotificationPreview;
            from.Text = whole ? name : "WinZap";
            said.Text = whole ? Strings.T("I sent the route for tomorrow, talk tonight") : Strings.T("New message");
            face.Visibility = whole ? Visibility.Visible : Visibility.Collapsed;
            ours.Visibility = whole ? Visibility.Collapsed : Visibility.Visible;
            // None of them come.
            card.Opacity = _settings.NotificationBanner == "never" ? 0.4 : 1;
        });
        card.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Normal) };
        var ground = new Border
        {
            Padding = new Thickness(0, 20, 0, 20),
            CornerRadius = new CornerRadius(8),
            Background = Res<Microsoft.UI.Xaml.Media.Brush>("SubtleFillColorSecondaryBrush"),
            Child = card,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ground, Strings.T("Preview"));
        return ground;
    }

    /// <summary>People's messages and groups', side by side: whether they are
    /// told of, their reactions, and with what sound.</summary>
    private Grid WhatIsNotified(SettingsPage page)
    {
        var table = new Grid
        {
            Margin = new Thickness(16, 0, 16, 4),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(4, GridUnitType.Star) },
                new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star) },
                new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star) },
            },
            RowDefinitions =
            {
                new RowDefinition { Height = new GridLength(26) },
                new RowDefinition { Height = new GridLength(44) },
                new RowDefinition { Height = new GridLength(44) },
                new RowDefinition { Height = new GridLength(44) },
            },
        };
        void Put(int row, int column, FrameworkElement part)
        {
            part.HorizontalAlignment = HorizontalAlignment.Left;
            part.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(part, row);
            Grid.SetColumn(part, column);
            table.Children.Add(part);
        }
        string people = Strings.T("People"), groups = Strings.T("Groups"), messages = Strings.T("Messages"), reactions = Strings.T("Reactions"), sound = Strings.T("Sound");
        Put(0, 1, InfoPieces.Words(people, 12.5, second: true));
        Put(0, 2, InfoPieces.Words(groups, 12.5, second: true));
        Put(1, 0, InfoPieces.Words(messages, 14));
        Put(2, 0, InfoPieces.Words(reactions, 14));
        Put(3, 0, InfoPieces.Words(sound, 14));
        Put(1, 1, page.Toggle($"{messages}, {people}", () => _settings.Notifications, on => _settings.Notifications = on));
        Put(1, 2, page.Toggle($"{messages}, {groups}", () => _settings.GroupNotifications, on => _settings.GroupNotifications = on));
        Put(2, 1, page.Toggle($"{reactions}, {people}", () => _settings.ReactionNotifications, on => _settings.ReactionNotifications = on));
        Put(2, 2, page.Toggle($"{reactions}, {groups}", () => _settings.GroupReactionNotifications, on => _settings.GroupReactionNotifications = on));
        ValuePick[] picks = { SoundOf(false), SoundOf(true) };
        // The names are cut where the columns end.
        table.SizeChanged += (_, args) =>
        {
            foreach (ValuePick pick in picks)
            {
                pick.Widest = (args.NewSize.Width * 5 / 14) - 84;
            }
        };
        return table;

        ValuePick SoundOf(bool group)
        {
            string Now() => !_settings.NotificationSound ? "none"
                : Sounds.NormalizeNotificationKey(group ? _settings.GroupSound : _settings.MessageSound, group);
            var play = new SoundPlay(this, page, Now, (key, ended) => PlayNotificationSound(key, group, preview: true, ended));
            void Set(string key)
            {
                SetNotificationSound(group, key);
                // Heard as it is chosen.
                play.Start();
            }
            ValuePick pick = page.Chooser($"{sound}, {(group ? groups : people)}", () => Sounds.NotificationChoices(group, group ? _settings.GroupSound : _settings.MessageSound).ToList(), Now, Set,
                (Strings.T("Choose a file…"), () => _ = OwnSoundAsync(page, group ? "group" : "message", Set)));
            Put(3, group ? 2 : 1, SettingsPage.Side(2, pick.View, play.View));
            return pick;
        }
    }

    /// <summary>People's sound or groups'; silent for both, no sound at all.</summary>
    private void SetNotificationSound(bool group, string key)
    {
        if (!_settings.NotificationSound && key != "none")
        {
            // Both were silent till now: the other one still is.
            _settings.NotificationSound = true;
            (_settings.MessageSound, _settings.GroupSound) = ("none", "none");
        }
        if (group)
        {
            _settings.GroupSound = key;
        }
        else
        {
            _settings.MessageSound = key;
        }
        if (_settings.NotificationSound
            && Sounds.NormalizeNotificationKey(_settings.MessageSound, group: false) == "none"
            && Sounds.NormalizeNotificationKey(_settings.GroupSound, group: true) == "none")
        {
            _settings.NotificationSound = false;
        }
        Notifier.Silent = !_settings.NotificationSound;
    }

    /// <summary>A sound of the user's own, from a file.</summary>
    private async Task OwnSoundAsync(SettingsPage page, string scope, Action<string> set)
    {
        if (await PickCustomSoundAsync(scope) is string picked)
        {
            set(picked);
            page.Changed();
        }
    }

    /// <summary>What plays the sound chosen beside it, and stops it.</summary>
    private sealed class SoundPlay
    {
        private readonly MainWindow _window;
        private readonly Func<string> _key;
        private readonly Action<string, Action> _play;
        private int _turn;
        private bool _playing;

        public Button View { get; }

        public SoundPlay(MainWindow window, SettingsPage page, Func<string> key, Action<string, Action> play)
        {
            _window = window;
            _key = key;
            _play = play;
            View = InfoPieces.Tool(FluentIcons.Play, Strings.T("Listen"), () =>
            {
                if (_playing)
                {
                    _window.StopSoundPreview();
                }
                else
                {
                    Start();
                }
            }, width: 30, height: 30, size: 16, second: true);
            page.Follow(Paint);
        }

        public void Start()
        {
            string key = _key();
            if (key == "none")
            {
                _window.StopSoundPreview();
                return;
            }
            int turn = ++_turn;
            _playing = true;
            _play(key, () =>
            {
                if (turn == _turn)
                {
                    _playing = false;
                    Paint();
                }
            });
            Paint();
        }

        private void Paint()
        {
            View.Opacity = _key() == "none" ? 0 : 1;
            View.IsHitTestVisible = View.IsTabStop = View.Opacity > 0;
            View.Content = FluentIcons.Make(_playing ? FluentIcons.Stop : FluentIcons.Play, 16, Res<Microsoft.UI.Xaml.Media.Brush>("TextFillColorSecondaryBrush"));
            string tip = Strings.T(_playing ? "Stop" : "Listen");
            ToolTipService.SetToolTip(View, tip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(View, tip);
        }
    }

    private async Task<string?> PickCustomSoundAsync(string scope)
    {
        StopSoundPreview();
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
        foreach (string ext in Sounds.CustomExtensions)
        {
            picker.FileTypeFilter.Add(ext);
        }
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        StorageFile? file = await picker.PickSingleFileAsync();
        if (file is null)
        {
            return null;
        }
        try
        {
            var info = new FileInfo(file.Path);
            if (info.Length == 0)
            {
                Toast(Strings.T("WinZap couldn't play this audio file."), ToastKind.Error);
                return null;
            }
            if (info.Length > Sounds.MaxCustomBytes)
            {
                Toast(Strings.T("Sound file is too large (max 20 MB)."), ToastKind.Error);
                return null;
            }
            if (!await ProbeSoundAsync(file.Path))
            {
                Toast(Strings.T("WinZap couldn't play this audio file."), ToastKind.Error);
                return null;
            }
            return Sounds.CopyCustom(scope, file.Path, file.Name);
        }
        catch (Exception error)
        {
            Toast(Strings.F($"Couldn't load the sound file: {error.Message}"), ToastKind.Error);
            return null;
        }
    }

    /// <summary>Verifies that Windows' MediaPlayer can open and decode an audio
    /// file before saving it as a notification sound or ringtone.</summary>
    private static async Task<bool> ProbeSoundAsync(string path)
    {
        using var player = new MediaPlayer { IsMuted = true, AutoPlay = false };
        player.CommandManager.IsEnabled = false;
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        player.MediaOpened += (_, _) => done.TrySetResult(true);
        player.MediaFailed += (_, _) => done.TrySetResult(false);
        MediaSource? source = null;
        try
        {
            source = MediaSource.CreateFromUri(new Uri(path));
            player.Source = source;
            Task completed = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            return completed == done.Task && await done.Task;
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            player.Source = null;
            source?.Dispose();
        }
    }
}
