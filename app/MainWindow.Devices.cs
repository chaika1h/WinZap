using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Devices.Enumeration;

namespace WinZap;

/// <summary>
/// Settings' Video and audio page: the camera (and us in it), the microphone
/// (and whether it hears), the speakers (and how they sound), what draws the
/// picture of video calls, and the languages voice messages are turned into
/// text in.
/// </summary>
public sealed partial class MainWindow
{
    private DeviceInformation? _speaker;

    /// <summary>The chosen speakers, found again at the start (unplugged: Windows' default).</summary>
    private async Task LoadSpeakerAsync()
    {
        _speaker = null;
        if (_settings.Speaker.Length > 0)
        {
            try
            {
                _speaker = await DeviceInformation.CreateFromIdAsync(_settings.Speaker);
            }
            catch (Exception)
            {
                // Gone: Windows' default.
            }
        }
        OnSpeaker(_player);
        OnSpeaker(_notePlayer);
        OnSpeaker(_voicePlayer);
        if (_stickerPlayer is not null)
        {
            OnSpeaker(_stickerPlayer);
        }
    }

    /// <summary>A player on the chosen speakers.</summary>
    private void OnSpeaker(Windows.Media.Playback.MediaPlayer player)
    {
        try
        {
            player.AudioDevice = _speaker;
        }
        catch (Exception)
        {
            // Not that device: Windows' default.
        }
    }

    // --- the page ----------------------------------------------------------------------

    /// <summary>The microphone's level, while the page is open.</summary>
    private MicMeter? _micMeter;
    /// <summary>Closes the camera, while we see ourselves in it.</summary>
    private Action? _closeMirror;

    /// <summary>The page is seen, or no longer: the window went behind another
    /// or away, or a call wants the camera. The microphone is heard again when
    /// it is back; the camera, whose light says that it is on, only when it is
    /// asked for again.</summary>
    private void DevicesSeen(bool seen)
    {
        _micMeter?.Hear(seen);
        if (!seen)
        {
            _closeMirror?.Invoke();
        }
    }

    private void BuildDevicesPage(SettingsPage page)
    {
        FrameworkElement camera = CameraRow(page);
        page.Card("camera", camera);
        page.Place("camera", camera);

        bool heard = true;
        MicMeter meter = _micMeter = new MicMeter(() => _settings.Microphone, able =>
        {
            if (able != heard)
            {
                heard = able;
                page.Ask();
            }
        });
        meter.Hear(true);
        page.WhenLeft(() =>
        {
            meter.Hear(false);
            _micMeter = null;
        });
        ValuePick microphone = DevicePick(page, "microphone", DeviceClass.AudioCapture, () => _settings.Microphone, id =>
        {
            _settings.Microphone = id;
            meter.Hear(true);
        });
        ValuePick speaker = DevicePick(page, "speaker", DeviceClass.AudioRender, () => _settings.Speaker, id =>
        {
            _settings.Speaker = id;
            _ = LoadSpeakerAsync();
        });
        // Any sound will do: a message's own.
        var play = new SoundPlay(this, page, () => "default", (key, ended) => PlayNotificationSound(key, group: false, preview: true, ended));
        page.Card("sound",
            page.Row("microphone", SettingsPage.Side(14, meter.View, microphone.View),
                under: () => heard ? "" : Strings.T("It couldn't be used. In Windows' settings, Privacy & security > Microphone, allow desktop apps to use it.")).View,
            page.Row("speaker", SettingsPage.Side(4, speaker.View, play.View)).View);

        page.Card("videocalls", VideoCodecRows(page));

        List<FrameworkElement> languages = VoiceTranscriber.Packs
            .OrderBy(pack => pack.Name, StringComparer.CurrentCulture).Select(pack => TranscriptionRow(page, pack)).ToList();
        page.Place("transcribe", languages[0]);
        IReadOnlyList<(string Key, string Name)> where = new[]
        {
            ("", Strings.T("In chosen chats")), ("people", Strings.T("In personal chats")), ("all", Strings.T("In every chat")),
        };
        languages.Insert(0, page.Pick("autotext", () => where, () => _settings.TranscribeIn, TranscribeIn,
            under: () => _settings.TranscribeIn.Length > 0 && !VoiceTranscriber.IsReady
                ? Strings.T("It needs one of the languages below.")
                : ""));
        languages.Add(SettingsPage.Foot(Strings.T("Done on this computer.")));
        page.Card("transcribe", languages.ToArray());
    }

    /// <summary>The devices of a kind, Windows' own choice first, as they are
    /// plugged in and out while the page is open.</summary>
    private ValuePick DevicePick(SettingsPage page, string id, DeviceClass kind, Func<string> now, Action<string> choose)
    {
        IReadOnlyList<(string Key, string Name)> there = new[] { ("", Strings.T("Windows' default")) };
        ValuePick pick = page.Chooser(SettingsIndex.Of(id).Name, () => there,
            // One that was unplugged: Windows' choice does.
            () => there.Any(device => device.Key == now()) ? now() : "", choose);
        pick.Widest = 170;
        DeviceWatcher watcher = DeviceInformation.CreateWatcher(kind);
        // It tells of each of them as it starts; then of what comes and goes.
        bool counted = false;
        watcher.EnumerationCompleted += (_, _) =>
        {
            counted = true;
            Look();
        };
        watcher.Added += (_, _) => Look();
        watcher.Removed += (_, _) => Look();
        watcher.Updated += (_, _) => Look();
        watcher.Start();
        page.WhenLeft(() =>
        {
            if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
            {
                watcher.Stop();
            }
        });
        return pick;

        // Told on a thread of Windows' own.
        void Look()
        {
            if (counted)
            {
                DispatcherQueue.TryEnqueue(() => _ = LookAsync());
            }
        }

        async Task LookAsync()
        {
            try
            {
                DeviceInformationCollection devices = await DeviceInformation.FindAllAsync(kind);
                there = devices.Where(device => device.IsEnabled).Select(device => (device.Id, device.Name)).Prepend(("", Strings.T("Windows' default"))).ToList();
                pick.Show();
            }
            catch (Exception)
            {
                // As they were, then.
            }
        }
    }

    /// <summary>The camera: a dark picture until we ask to see ourselves in it.</summary>
    private FrameworkElement CameraRow(SettingsPage page)
    {
        var picture = new Grid();
        FrameworkElement sign = FluentIcons.Make(FluentIcons.Video, 26, new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xC8, 0xC8, 0xC8)));
        var ring = new ProgressRing { IsActive = false, Width = 24, Height = 24, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) };
        var dark = new Border
        {
            Width = 224,
            Height = 126,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x17, 0x17, 0x17)),
            Child = new Grid { CornerRadius = new CornerRadius(8), Children = { sign, ring, picture } },
        };
        Button see = null!;
        CameraView? seen = null;
        // Which opening it is: one that comes too late closes again.
        int turn = 0;
        void Close()
        {
            turn++;
            picture.Children.Clear();
            seen?.Dispose();
            seen = null;
            Say(opening: false);
        }
        void Say(bool opening)
        {
            ring.IsActive = opening;
            sign.Visibility = opening || seen is not null ? Visibility.Collapsed : Visibility.Visible;
            see.Content = opening || seen is not null ? Strings.T("Close") : Strings.T("Show my camera");
        }
        async void Open()
        {
            int mine = ++turn;
            Say(opening: true);
            try
            {
                CameraView? view = await CameraView.OpenAsync(_settings.Camera, CameraUse.Look, () => mine == turn, () =>
                {
                    Close();
                    Toast(Strings.T("The camera stopped. It may have been unplugged, or another app took it."), ToastKind.Error);
                });
                if (view is null)
                {
                    return;
                }
                seen = view;
                picture.Children.Add(view.Picture);
                Say(opening: false);
            }
            catch (Exception error)
            {
                if (mine == turn)
                {
                    Close();
                    Toast(await CallCamera.WhyAsync(error), ToastKind.Error);
                }
            }
        }
        see = SettingsPage.Word(Strings.T("Show my camera"), () =>
        {
            if (seen is not null || ring.IsActive)
            {
                Close();
            }
            else
            {
                Open();
            }
        });
        ValuePick pick = DevicePick(page, "camera", DeviceClass.VideoCapture, () => _settings.Camera, id =>
        {
            _settings.Camera = id;
            if (seen is not null || ring.IsActive)
            {
                Close();
                Open();
            }
        });
        _closeMirror = Close;
        page.WhenLeft(() =>
        {
            _closeMirror = null;
            Close();
        });
        pick.View.HorizontalAlignment = see.HorizontalAlignment = HorizontalAlignment.Left;
        var beside = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { pick.View, see } };
        Grid row = InfoPieces.Columns(16, (dark, false), (beside, true));
        row.Padding = new Thickness(16, 4, 16, 10);
        // In a narrow window the picture gives way, not the choice.
        row.SizeChanged += (_, args) =>
        {
            dark.Width = Math.Clamp(args.NewSize.Width - 250, 112, 224);
            dark.Height = dark.Width * 9 / 16;
        };
        return row;
    }

    /// <summary>A language voice messages are turned into text in: how large
    /// it is or how its download goes, and the button for it.</summary>
    private FrameworkElement TranscriptionRow(SettingsPage page, VoiceTranscriber.Pack pack)
    {
        Button button = null!;
        SettingRow row = null!;
        void Refresh()
        {
            bool installed = VoiceTranscriber.IsInstalled(pack);
            // The model of another language here can have this one in it too:
            // there is nothing more to download then.
            row.Under = installed ? $"{Strings.T("Downloaded")}, {Format.Size(pack.Size)}"
                : VoiceTranscriber.IsHere(pack) ? "" : Format.Size(pack.Size);
            string does = installed ? Strings.T("Remove") : Strings.T("Download");
            button.Content = does;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"{does}: {pack.Name}");
        }
        async void Do()
        {
            button.IsEnabled = false;
            string failed = "";
            try
            {
                if (VoiceTranscriber.IsInstalled(pack))
                {
                    await Task.Run(() => VoiceTranscriber.RemoveAsync(pack));
                }
                else
                {
                    await Task.Run(() => VoiceTranscriber.InstallAsync(new[] { pack },
                        text => DispatcherQueue.TryEnqueue(() => row.Under = text)));
                }
            }
            catch (Exception error)
            {
                CrashLog.Write("downloading or removing a transcription language", error);
                failed = Strings.T("Download failed. Try again.");
            }
            Refresh();
            if (failed.Length > 0)
            {
                row.Under = failed;
            }
            button.IsEnabled = true;
        }
        button = SettingsPage.Word("", Do);
        row = new SettingRow(pack.Name, "", button);
        // Downloaded, too, as transcribing by itself is turned on; while its
        // own button is at it, the row says how that goes.
        page.Follow(() =>
        {
            if (button.IsEnabled)
            {
                Refresh();
            }
        });
        return row.View;
    }
}
