using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>Window cold-launch, system tray hide/restore with DWM cloaking and Fluent entrance motion, and sleep/wake network reconnect recovery.</summary>
public sealed partial class MainWindow
{
    // --- window, tray, and sleep/wake recovery --------------------------------

    private PowerWatch? _powerWatch;
    private HotKey? _hotKey;
    private bool _systemSuspended;
    private bool _engineConnected;
    private bool _engineDisconnected;
    private DispatcherTimer? _networkReconnectTimer;
    private DateTimeOffset _lastClockCheckUtc = DateTimeOffset.UtcNow;

    private bool _trayCloaked;
    private int _trayRevealGen;
    private EventHandler<object>? _trayRevealFrame;
    private DispatcherTimer? _trayRevealFallback;

    private void OnSystemSuspend()
    {
        _systemSuspended = true;
        _networkReconnectTimer?.Stop();
        Engine.Suspend();
    }

    private void OnSystemResume()
    {
        _systemSuspended = false;
        _lastClockCheckUtc = DateTimeOffset.UtcNow;
        if (!_settings.DndMode)
        {
            // Drop any half-open dead socket or pending backoff immediately on wake.
            Engine.Reconnect(force: true);
            // Follow-up nudge in case Wi-Fi takes a few seconds to finish re-associating
            // after wake (engine ignores this if the socket is already up or syncing).
            ScheduleNetworkReconnect(4000);
        }
        CheckDueReminders();
        CheckDueScheduledMessages();
    }

    /// <summary>Detects silent Modern Standby (S0ix) sleeps where Windows never delivered
    /// PBT_APMSUSPEND/PBT_APMRESUMEAUTOMATIC by watching for wall-clock jumps > 90 s.</summary>
    private void CheckClockJump()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        TimeSpan gap = now - _lastClockCheckUtc;
        _lastClockCheckUtc = now;
        if (gap > TimeSpan.FromSeconds(90) && !_quitting && !_systemSuspended)
        {
            OnSystemResume();
        }
    }

    private void OnNetworkRecovered()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_quitting || _systemSuspended || _settings.DndMode)
            {
                return;
            }
            LinkOnceBack();
            ScheduleNetworkReconnect(1200);
        });
    }

    private void ScheduleNetworkReconnect(int delayMs)
    {
        if (_settings.DndMode)
        {
            return;
        }
        if (_networkReconnectTimer is null)
        {
            _networkReconnectTimer = new DispatcherTimer();
            _networkReconnectTimer.Tick += (_, _) =>
            {
                _networkReconnectTimer.Stop();
                if (!_quitting && !_systemSuspended && !_settings.DndMode && !_engineConnected)
                {
                    Engine.Reconnect(force: false);
                }
            };
        }
        _networkReconnectTimer.Stop();
        _networkReconnectTimer.Interval = TimeSpan.FromMilliseconds(delayMs);
        _networkReconnectTimer.Start();
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    private const uint WM_NCMOUSEMOVE = 0x00A0;

    /// <summary>Out of sight, in the tray, with no title bar button left lit.</summary>
    private void HideWindow()
    {
        AppWindow.Hide();
        // Once hidden: no real move follows that would light it again.
        LeaveCaptionButtons();
    }

    /// <summary>The pointer is told gone from the title bar's buttons. A
    /// window hidden by its close button goes from under the pointer, and
    /// that button came back lit (red): Windows App SDK takes the leave it
    /// then hears for none, as the pointer is still where the button was.
    /// A move says itself where the pointer is, so one far off the window
    /// (and over no part of it) puts the button out.</summary>
    private void LeaveCaptionButtons()
    {
        const int Nowhere = 0, FarOff = unchecked((int)0x80008000);
        SendMessage(WinRT.Interop.WindowNative.GetWindowHandle(this), WM_NCMOUSEMOVE, Nowhere, FarOff);
    }

    /// <summary>Whether the system tray icon is ready so WinZap can start hidden.</summary>
    public bool CanHideToTray => _tray is not null;

    /// <summary>Started with Windows in the system tray: stays hidden until opened.</summary>
    public void StartHiddenInTray()
    {
        AppWindow.Hide();
        Engine.SetOnline(false);
        BackgroundSoon();
    }

    /// <summary>Cold launch: cloaks the window in DWM while Activate() and
    /// Maximize() complete off-screen (eliminating the windowed-to-maximized
    /// jump and any white Win32 frame), then reveals with Fluent entrance motion.</summary>
    public void ShowInitialWindow()
    {
        IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (!_trayCloaked)
        {
            _trayCloaked = true;
            Taskbar.SetCloak(hwnd, true);
        }
        Activate();
        if (_settingsUnreadable)
        {
            ShowError(Strings.T("WinZap's settings couldn't be read, so it starts afresh, without its app lock. The old ones are kept in its folder."));
        }
        if (!_placeRestored && _settings.WindowMaximized && Overlapped is Microsoft.UI.Windowing.OverlappedPresenter presenter)
        {
            _placeRestored = true;
            presenter.Maximize();
        }
        ScheduleTrayReveal(hwnd);
    }

    /// <summary>From the tray, a notification, or a second start. When restoring
    /// from hidden-in-tray, cloaks the HWND in DWM until WinUI 3 paints its first
    /// real Mica frame (eliminating the white Win32 surface flash), then uncloaks
    /// straight into a Fluent Decelerate entrance animation.</summary>
    public void ShowFromBackground()
    {
        IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        bool wasHidden = !AppWindow.IsVisible;
        if (wasHidden)
        {
            // Exit background efficiency mode first so CPU priority, wallpaper,
            // and the open chat begin restoring before the window is revealed.
            LeaveBackground();
            if (!_trayCloaked)
            {
                _trayCloaked = true;
                Taskbar.SetCloak(hwnd, true);
            }
        }
        AppWindow.Show();
        if (wasHidden)
        {
            // Nothing under the pointer kept lit from when it went.
            LeaveCaptionButtons();
        }
        Activate();
        Taskbar.BringToFront(hwnd, alreadyShown: wasHidden);
        // Hidden in the tray, the taskbar button went with its badge.
        Taskbar.Forget();
        UpdateBadges();
        CheckClockJump();
        if (_engineDisconnected && !_systemSuspended && !_settings.DndMode)
        {
            Engine.Reconnect(force: false);
        }
        if (wasHidden)
        {
            ScheduleTrayReveal(hwnd);
        }
    }

    private void ScheduleTrayReveal(IntPtr hwnd)
    {
        CancelPendingTrayReveal(uncloak: false);
        int gen = ++_trayRevealGen;
        int framesLeft = 3;
        _trayRevealFrame = (_, _) =>
        {
            if (gen != _trayRevealGen)
            {
                return;
            }
            if (--framesLeft > 0)
            {
                return;
            }
            CompleteTrayReveal(hwnd, gen);
        };
        CompositionTarget.Rendering += _trayRevealFrame;
        if (_trayRevealFallback is null)
        {
            _trayRevealFallback = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _trayRevealFallback.Tick += (_, _) =>
            {
                _trayRevealFallback.Stop();
                if (_trayCloaked)
                {
                    CompleteTrayReveal(WinRT.Interop.WindowNative.GetWindowHandle(this), _trayRevealGen);
                }
            };
        }
        _trayRevealFallback.Stop();
        _trayRevealFallback.Start();
    }

    private void CompleteTrayReveal(IntPtr hwnd, int gen)
    {
        if (gen != _trayRevealGen)
        {
            return;
        }
        CancelPendingTrayReveal(uncloak: false);
        PlayTrayReveal();
        if (_trayCloaked)
        {
            _trayCloaked = false;
            Taskbar.SetCloak(hwnd, false);
        }
    }

    private void CancelPendingTrayReveal(bool uncloak = true)
    {
        _trayRevealGen++;
        _trayRevealFallback?.Stop();
        if (_trayRevealFrame is not null)
        {
            CompositionTarget.Rendering -= _trayRevealFrame;
            _trayRevealFrame = null;
        }
        if (uncloak && _trayCloaked)
        {
            _trayCloaked = false;
            Taskbar.SetCloak(WinRT.Interop.WindowNative.GetWindowHandle(this), false);
        }
    }

    /// <summary>GPU-accelerated Windows 11 Fluent Entrance animation on the window
    /// content (cubic-bezier 0.1, 0.9, 0.2, 1.0): subtle 12px glide up, 0.985 -> 1.0
    /// centered scale, and 0.2 -> 1.0 opacity fade without touching Root.RenderTransform.</summary>
    private void PlayTrayReveal()
    {
        if (Content is not FrameworkElement target)
        {
            return;
        }
        try
        {
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(target, true);
            Microsoft.UI.Composition.Visual visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(target);
            Microsoft.UI.Composition.Compositor compositor = visual.Compositor;

            float cx = (float)(target.ActualWidth > 0 ? target.ActualWidth * 0.5 : 0);
            float cy = (float)(target.ActualHeight > 0 ? target.ActualHeight * 0.5 : 0);
            visual.CenterPoint = new System.Numerics.Vector3(cx, cy, 0f);

            Microsoft.UI.Composition.CubicBezierEasingFunction decelerate = compositor.CreateCubicBezierEasingFunction(
                new System.Numerics.Vector2(0.1f, 0.9f),
                new System.Numerics.Vector2(0.2f, 1.0f));

            Microsoft.UI.Composition.ScalarKeyFrameAnimation opacity = compositor.CreateScalarKeyFrameAnimation();
            opacity.InsertKeyFrame(0f, 0.2f);
            opacity.InsertKeyFrame(1f, 1f, decelerate);
            opacity.Duration = TimeSpan.FromMilliseconds(170);

            Microsoft.UI.Composition.Vector3KeyFrameAnimation scale = compositor.CreateVector3KeyFrameAnimation();
            scale.InsertKeyFrame(0f, new System.Numerics.Vector3(0.985f, 0.985f, 1f));
            scale.InsertKeyFrame(1f, new System.Numerics.Vector3(1f, 1f, 1f), decelerate);
            scale.Duration = TimeSpan.FromMilliseconds(220);

            Microsoft.UI.Composition.Vector3KeyFrameAnimation translate = compositor.CreateVector3KeyFrameAnimation();
            translate.InsertKeyFrame(0f, new System.Numerics.Vector3(0f, 12f, 0f));
            translate.InsertKeyFrame(1f, System.Numerics.Vector3.Zero, decelerate);
            translate.Duration = TimeSpan.FromMilliseconds(220);

            visual.StartAnimation(nameof(visual.Opacity), opacity);
            visual.StartAnimation(nameof(visual.Scale), scale);
            visual.StartAnimation("Translation", translate);
        }
        catch (Exception)
        {
            // Composition unavailable: window still uncloaks cleanly.
        }
    }

    /// <summary>Global hotkey pressed (default Ctrl+Alt+W): show WinZap if
    /// hidden, minimized, or behind another app; otherwise hide to tray or minimize.</summary>
    private void ToggleWindowFromHotKey()
    {
        if (_quitting)
        {
            return;
        }
        bool minimized = Overlapped is { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized };
        if (!AppWindow.IsVisible || minimized || !_windowActive)
        {
            ShowFromBackground();
            return;
        }
        SaveWindowPlace();
        if (_settings.CloseToTray && _tray is not null)
        {
            CancelPendingTrayReveal();
            HideWindow();
            Engine.SetOnline(false);
        }
        else
        {
            Overlapped?.Minimize();
        }
    }

    /// <summary>Ensures Explorer's "Send to -> WinZap" shortcut points to the current executable
    /// once per install/move without touching Settings from a background thread.</summary>
    public void SyncSendToOnStartup(string exe)
    {
        if (!_settings.SendToExplorer)
        {
            return;
        }
        if (SendTo.Exists && string.Equals(_settings.SendToRegisteredExe, exe, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        _ = Task.Run(() =>
        {
            if (SendTo.SetEnabled(true, exe))
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_settings.SendToExplorer)
                    {
                        _settings.SendToRegisteredExe = exe;
                        _settings.Save();
                    }
                });
            }
        });
    }

    private TrayMenuWindow? _trayMenu;
    private int _lastUnreadTrayCount;

    /// <summary>Opens the Windows 11 Fluent Acrylic tray menu at the cursor.</summary>
    private void ShowTrayMenu(int cursorX, int cursorY)
    {
        DispatcherQueue.TryEnqueue(() => ShowTrayMenuCore(cursorX, cursorY));
    }

    private void ShowTrayMenuCore(int cursorX, int cursorY)
    {
        if (_quitting)
        {
            return;
        }
        _trayMenu ??= new TrayMenuWindow();

        // Up to 3 newest unread non-locked, non-archived chats (hidden while App Lock is active).
        var unreadChats = new List<TrayUnreadChat>();
        if (!_locked)
        {
            foreach (ChatItem chat in _allChats
                .Where(c => !c.Archived && !c.Locked && !c.Muted && (c.Unread > 0 || c.MarkedUnread))
                .OrderByDescending(c => c.LastTs)
                .Take(3))
            {
                string preview = _settings.NotificationPreview
                    ? (chat.LastWriterText.Length > 0 ? chat.LastWriterText + chat.LastText : chat.LastText)
                    : Strings.T("New message");
                unreadChats.Add(new TrayUnreadChat(
                    chat.Id,
                    chat.Name,
                    preview,
                    chat.Unread,
                    chat.MarkedUnread,
                    chat.Mentioned,
                    chat.Verified,
                    chat.Avatar,
                    chat.IsGroup));
            }
        }

        bool visible = AppWindow is not null
            && AppWindow.IsVisible
            && Overlapped is not { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized };
        bool connecting = !_engineConnected && !_engineDisconnected;
        bool hasUnreadToClear = !_locked && UnreadChats().Count > 0;

        var state = new TrayMenuState(
            WindowVisible: visible,
            Locked: _locked,
            Connected: _engineConnected,
            Connecting: connecting,
            DndMode: _settings.DndMode,
            UnreadCount: _locked ? 0 : _lastUnreadTrayCount,
            NotificationsMuted: _settings.MuteAllNotifications,
            CanLock: AppLockOn && !_locked,
            GlobalHotKey: _settings.GlobalHotKey,
            UnreadChats: unreadChats,
            ToggleWindow: () =>
            {
                if (visible)
                {
                    HideToTray();
                }
                else
                {
                    ShowFromBackground();
                }
            },
            OpenQuickSwitch: () =>
            {
                if (_locked)
                {
                    return;
                }
                ShowFromBackground();
                _ = ShowQuickSwitcherAsync();
            },
            MarkAllRead: hasUnreadToClear ? MarkAllReadFromTray : null,
            ToggleMute: ToggleMuteNotificationsFromTray,
            ToggleDnd: ToggleDndMode,
            LockApp: () =>
            {
                LockApp();
            },
            OpenSettings: () =>
            {
                if (_locked)
                {
                    return;
                }
                ShowFromBackground();
                Select("profile");
                ShowPage("profile");
            },
            OpenChat: chatId =>
            {
                if (_locked)
                {
                    return;
                }
                ShowFromBackground();
                OpenChatById(chatId);
            },
            Quit: Quit);

        _trayMenu.ShowAt(cursorX, cursorY, state);
    }

    private void MarkAllReadFromTray()
    {
        foreach (ChatItem chat in UnreadChats())
        {
            Engine.MarkRead(chat.Id);
            Notifier.Remove(chat.Id);
        }
    }

    private void HideToTray()
    {
        if (_quitting)
        {
            return;
        }
        SaveWindowPlace();
        if (_tray is not null)
        {
            CancelPendingTrayReveal();
            HideWindow();
            Engine.SetOnline(false);
        }
        else
        {
            Overlapped?.Minimize();
        }
    }

    private void ToggleMuteNotificationsFromTray()
    {
        if (_locked)
        {
            return;
        }
        _settings.MuteAllNotifications = !_settings.MuteAllNotifications;
        _settings.Save();
        UpdateTrayStatus();
        if (AppWindow is not null && AppWindow.IsVisible)
        {
            Toast(Strings.T(_settings.MuteAllNotifications ? "Notifications muted" : "Notifications unmuted"));
        }
    }

    /// <summary>Updates the tray icon's unread dot and hover tooltip with
    /// connection state, mute status, and unread count.</summary>
    private void UpdateTrayStatus(int? unreadOverride = null)
    {
        if (unreadOverride.HasValue)
        {
            _lastUnreadTrayCount = unreadOverride.Value;
        }
        int unread = _locked ? 0 : _lastUnreadTrayCount;
        bool dot = !_locked && unread > 0 && _settings.NotificationBadge != "never";
        if (dot != _trayUnread)
        {
            _trayUnread = dot;
            _tray?.SetIcon(Theme.TrayLogo(dot));
        }

        string tip;
        if (_locked)
        {
            tip = Strings.T("WinZap is locked");
        }
        else if (_settings.DndMode)
        {
            tip = Strings.T("WinZap — Do Not Disturb");
        }
        else if (_engineDisconnected)
        {
            tip = Strings.T("WinZap — Offline");
        }
        else if (!_engineConnected)
        {
            tip = Strings.T("WinZap — Connecting…");
        }
        else if (unread > 0)
        {
            tip = unread == 1
                ? Strings.T("WinZap: 1 unread chat")
                : Strings.F($"WinZap: {unread} unread chats");
            if (_settings.MuteAllNotifications)
            {
                tip += " (" + Strings.T("Muted") + ")";
            }
        }
        else if (_settings.MuteAllNotifications)
        {
            tip = Strings.T("WinZap — Notifications muted");
        }
        else
        {
            tip = "WinZap";
        }
        _tray?.SetTip(tip);
    }

    private async void Quit()
    {
        if (_closing || !await MayCloseAsync())
        {
            return;
        }
        _closing = true;
        await HangUpAsync();
        CloseForGood();
    }

    private bool _closing;

    /// <summary>A call under way ends, and that is given a moment to get to
    /// the others: they would wait for us to come back otherwise.</summary>
    private async Task HangUpAsync()
    {
        if (_callWindow is not { Ended: false } window)
        {
            return;
        }
        StopTone();
        if (window.Ringing)
        {
            // Not declined: the phone rings on.
            window.Dismiss();
            return;
        }
        Engine.EndCall();
        window.End("ended", "");
        await Task.Delay(1000);
    }

    /// <summary>Whether WinZap may close: asked while a file is on its way,
    /// which would stop there. (Words go at the next start.)</summary>
    private async Task<bool> MayCloseAsync()
    {
        if (!_online || !_keptChats.Values.SelectMany(kept => kept.Messages).Concat(Messages)
            .SelectMany(message => message.IsAlbum ? message.AlbumItems : new[] { message })
            .Any(message => message.IsUploading))
        {
            return true;
        }
        ShowFromBackground();
        return await HeadedDialog.AskAsync(new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.T("A file is still being sent"),
            Content = Strings.T("It won't be, if WinZap closes now."),
            PrimaryButtonText = Strings.T("Quit"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        }) == ContentDialogResult.Primary;
    }

    private void CloseForGood()
    {
        // What is in the box stays as the open chat's draft.
        LeaveDraft();
        _quitting = true;
        CleanUp();
        Close();
        Application.Current.Exit();
    }

    private void CleanUp()
    {
        LeaveDraft();
        _quitting = true;
        WindowContext.Failed = null;
        // The camera, the microphone or a sound it has going.
        LeaveSettings();
        DropRecordings();
        StopTypingTimers();
        VoiceTranscriber.StopWorker();
        CancelPendingTrayReveal();
        DropStickerCard();
        DisposeStickerPlayer();
        StopReminders();
        StopScheduledMessages();
        StopUpdates();
        SaveWindowPlace();
        _networkReconnectTimer?.Stop();
        _trayMenu?.ForceClose();
        _trayMenu = null;
        _hotKey?.Dispose();
        _hotKey = null;
        _powerWatch?.Dispose();
        _powerWatch = null;
        _tray?.Dispose();
        _tray = null;
        Notifier.Unregister();
    }
}
