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
/// Settings, Notifications: when the banner and the taskbar badge show, a page
/// each for people's messages, groups' (notify, reactions, and sound), and
/// incoming call ringtones, plus previews. Sounds are played from Windows' own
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
    private void PlayNotificationSound(string key, bool group = false, bool preview = false)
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
        PlaySoundOnPlayer(path, fallbackTone: "notify", preview, cap: true);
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
            _soundPreviewing = true;
            _soundPreviewEnded = onEnded;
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

    private static string WhenLabel(string mode) => mode switch
    {
        "never" => Strings.T("Never"),
        "open" => Strings.T("Only while the app is open"),
        _ => Strings.T("Always"),
    };

    private void BuildNotificationsSection(StackPanel body)
    {
        body.Spacing = 2;
        body.Children.Add(PrivacyRow(Strings.T("Show notification banner"), WhenLabel(_settings.NotificationBanner),
            () => OpenNotifyPage(Strings.T("Show notification banner"), page => WhenChoices(page, "banner", _settings.NotificationBanner, true,
                mode => _settings.NotificationBanner = mode))));
        body.Children.Add(PrivacyRow(Strings.T("Show taskbar notification badge"), WhenLabel(_settings.NotificationBadge),
            () => OpenNotifyPage(Strings.T("Show taskbar notification badge"), page => WhenChoices(page, "badge", _settings.NotificationBadge, false,
                mode =>
                {
                    _settings.NotificationBadge = mode;
                    UpdateBadges();
                }))));
        body.Children.Add(Divider());
        body.Children.Add(PrivacyRow(Strings.T("Messages"), _settings.Notifications ? Strings.T("On") : Strings.T("Off"),
            () => OpenNotifyPage(Strings.T("Messages"), page => KindPage(page, group: false))));
        body.Children.Add(PrivacyRow(Strings.T("Groups"), _settings.GroupNotifications ? Strings.T("On") : Strings.T("Off"),
            () => OpenNotifyPage(Strings.T("Groups"), page => KindPage(page, group: true))));
        body.Children.Add(PrivacyRow(Strings.T("Ringtone"), Sounds.RingtoneName(_settings.Ringtone),
            () => OpenNotifyPage(Strings.T("Ringtone"), RingtonePage)));
        body.Children.Add(Divider());
        body.Children.Add(PrivacySwitch(Strings.T("Show previews"), Strings.T("Show message text inside new message notifications."), null,
            _settings.NotificationPreview, on => _settings.NotificationPreview = on));
        body.Children.Add(PrivacySwitch(Strings.T("Quiet while I'm using my phone"),
            Strings.T("Notifications wait a moment and don't come if you read the chat on your phone. For a minute after you use WhatsApp on your phone, they arrive without a banner or sound."), null,
            _settings.QuietWhilePhoneInUse, on => _settings.QuietWhilePhoneInUse = on));
        body.Children.Add(Note(Strings.T("Muted chats never notify. Windows' own notification settings and Do Not Disturb apply too.")));
    }

    /// <summary>A page of the notification settings, its back arrow to them.</summary>
    private void OpenNotifyPage(string title, Action<StackPanel> build) =>
        OpenSettingsPage(title, build, () => OpenSettingsPage(Strings.T("Notifications"), BuildNotificationsSection));

    /// <summary>Always, never, or only while the app is open.</summary>
    private void WhenChoices(StackPanel page, string group, string current, bool withOpen, Action<string> chosen)
    {
        page.Spacing = 2;
        var modes = withOpen ? new[] { "always", "never", "open" } : new[] { "always", "never" };
        foreach (string mode in modes)
        {
            string value = mode;
            page.Children.Add(ChoiceRow("notify-" + group, WhenLabel(mode), "", current == mode, () =>
            {
                chosen(value);
                _settings.Save();
            }));
        }
    }

    /// <summary>People's messages, or groups': notify, reactions, the sound.</summary>
    private void KindPage(StackPanel page, bool group)
    {
        page.Spacing = 2;
        page.Children.Add(PrivacySwitch(Strings.T("Show notifications"), "", null,
            group ? _settings.GroupNotifications : _settings.Notifications,
            on =>
            {
                if (group)
                {
                    _settings.GroupNotifications = on;
                }
                else
                {
                    _settings.Notifications = on;
                }
            }));
        page.Children.Add(PrivacySwitch(Strings.T("Show reaction notifications"), "", null,
            group ? _settings.GroupReactionNotifications : _settings.ReactionNotifications,
            on =>
            {
                if (group)
                {
                    _settings.GroupReactionNotifications = on;
                }
                else
                {
                    _settings.ReactionNotifications = on;
                }
            }));
        page.Children.Add(Divider());
        page.Children.Add(PrivacyHeading(Strings.T("Notification sound")));
        string current = !_settings.NotificationSound
            ? "none"
            : Sounds.NormalizeNotificationKey(group ? _settings.GroupSound : _settings.MessageSound, group);
        List<(string Key, string Name)> sounds = Sounds.NotificationChoices(group, current).ToList();
        int selected = sounds.FindIndex(sound => sound.Key == current);
        if (selected < 0)
        {
            selected = Math.Max(0, sounds.FindIndex(sound => sound.Key == "default"));
        }
        bool updating = false;
        var box = new ComboBox
        {
            ItemsSource = sounds.Select(sound => "♪  " + sound.Name).ToList(),
            SelectedIndex = selected,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, Strings.T("Notification sound"));
        Button replay = InfoPieces.Tool(FluentIcons.Play, Strings.T("Preview"),
            () => PlayNotificationSound(sounds[Math.Max(0, box.SelectedIndex)].Key, group, preview: true),
            width: 32, height: 32, size: 16);
        replay.IsEnabled = current != "none";
        void Apply(string key)
        {
            if (group)
            {
                _settings.GroupSound = key;
            }
            else
            {
                _settings.MessageSound = key;
            }
            if (key != "none")
            {
                _settings.NotificationSound = true;
            }
            else if (Sounds.NormalizeNotificationKey(_settings.MessageSound, group: false) == "none"
                && Sounds.NormalizeNotificationKey(_settings.GroupSound, group: true) == "none")
            {
                _settings.NotificationSound = false;
            }
            replay.IsEnabled = key != "none";
            Notifier.Silent = !_settings.NotificationSound;
            _settings.Save();
            // Heard as it is chosen.
            PlayNotificationSound(key, group, preview: true);
        }
        box.SelectionChanged += (_, _) =>
        {
            if (updating || box.SelectedIndex < 0 || box.SelectedIndex >= sounds.Count)
            {
                return;
            }
            Apply(sounds[box.SelectedIndex].Key);
        };
        Button custom = CustomSoundButton(async () =>
        {
            string? picked = await PickCustomSoundAsync(group ? "group" : "message");
            if (picked is null)
            {
                return;
            }
            sounds = Sounds.NotificationChoices(group, picked).ToList();
            updating = true;
            try
            {
                box.ItemsSource = sounds.Select(sound => "♪  " + sound.Name).ToList();
                box.SelectedIndex = Math.Max(0, sounds.FindIndex(sound => sound.Key == picked));
            }
            finally
            {
                updating = false;
            }
            Apply(picked);
        });
        page.Children.Add(SoundPickerRow(box, replay));
        page.Children.Add(custom);
        page.Children.Add(Note(Strings.T("Uses Windows' own sounds. In dark mode, Windows 11's softer dark-mode versions play when available.")));
    }

    /// <summary>Incoming call ringtone picker with single-play preview and Stop control.</summary>
    private void RingtonePage(StackPanel page)
    {
        page.Spacing = 2;
        page.Children.Add(PrivacyHeading(Strings.T("Incoming call ringtone")));
        string current = Sounds.NormalizeRingtoneKey(_settings.Ringtone);
        List<(string Key, string Name)> rings = Sounds.RingtoneChoices(current).ToList();
        int selected = Math.Max(0, rings.FindIndex(ring => ring.Key == current));
        bool updating = false;
        var box = new ComboBox
        {
            ItemsSource = rings.Select(ring => "♪  " + ring.Name).ToList(),
            SelectedIndex = selected,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, Strings.T("Incoming call ringtone"));

        bool playing = false;
        Button? toggle = null;
        void PaintToggle()
        {
            if (toggle is null || box.SelectedIndex < 0 || box.SelectedIndex >= rings.Count)
            {
                return;
            }
            string key = rings[box.SelectedIndex].Key;
            toggle.IsEnabled = key != "none";
            toggle.Content = FluentIcons.Make(playing ? FluentIcons.Pause : FluentIcons.Play, 16);
            string tip = Strings.T(playing ? "Stop" : "Preview");
            ToolTipService.SetToolTip(toggle, tip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, tip);
        }
        void StartPreview(string key)
        {
            if (key == "none")
            {
                StopSoundPreview();
                playing = false;
                PaintToggle();
                return;
            }
            playing = true;
            PaintToggle();
            PlayRingtonePreview(key, onEnded: () =>
            {
                playing = false;
                PaintToggle();
            });
        }
        toggle = InfoPieces.Tool(FluentIcons.Play, Strings.T("Preview"), () =>
        {
            if (playing)
            {
                StopSoundPreview();
            }
            else if (box.SelectedIndex >= 0 && box.SelectedIndex < rings.Count)
            {
                StartPreview(rings[box.SelectedIndex].Key);
            }
        }, width: 32, height: 32, size: 16);
        PaintToggle();

        box.SelectionChanged += (_, _) =>
        {
            if (updating || box.SelectedIndex < 0 || box.SelectedIndex >= rings.Count)
            {
                return;
            }
            string key = rings[box.SelectedIndex].Key;
            _settings.Ringtone = key;
            _settings.Save();
            StartPreview(key);
        };
        Button custom = CustomSoundButton(async () =>
        {
            string? picked = await PickCustomSoundAsync("ringtone");
            if (picked is null)
            {
                return;
            }
            rings = Sounds.RingtoneChoices(picked).ToList();
            updating = true;
            try
            {
                box.ItemsSource = rings.Select(ring => "♪  " + ring.Name).ToList();
                box.SelectedIndex = Math.Max(0, rings.FindIndex(ring => ring.Key == picked));
            }
            finally
            {
                updating = false;
            }
            _settings.Ringtone = picked;
            _settings.Save();
            StartPreview(picked);
        });
        page.Children.Add(SoundPickerRow(box, toggle));
        page.Children.Add(custom);
        page.Children.Add(Note(Strings.T("Plays Windows' own ringtones on your speakers. Falls back to WinZap's built-in ringtone if unavailable.")));
    }

    private Button CustomSoundButton(Func<Task> pick)
    {
        var button = new Button
        {
            Content = Strings.T("Choose custom sound…"),
            Margin = new Thickness(12, 8, 12, 0),
        };
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try
            {
                await pick();
            }
            finally
            {
                button.IsEnabled = true;
            }
        };
        return button;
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
            Toast(Strings.F($"Could not load sound file: {error.Message}"), ToastKind.Error);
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

    private static Grid SoundPickerRow(ComboBox box, Button preview)
    {
        var row = new Grid
        {
            ColumnSpacing = 8,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(12, 4, 12, 0),
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        box.VerticalAlignment = VerticalAlignment.Center;
        preview.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(preview, 1);
        row.Children.Add(box);
        row.Children.Add(preview);
        return row;
    }

    private static Border Divider() => new()
    {
        Height = 1,
        Margin = new Thickness(12, 8, 12, 8),
        Background = Res<Microsoft.UI.Xaml.Media.Brush>("DividerStrokeColorDefaultBrush"),
    };
}
