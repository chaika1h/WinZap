using System.Security.Cryptography;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Security.Credentials.UI;
using Windows.System;

namespace WinZap;

/// <summary>
/// App lock, as WhatsApp's: a PIN locks WinZap instead of logging out, and
/// Windows Hello opens it too where that is wanted.
/// It locks when WinZap starts, from the chats' menu or Ctrl+Alt+L, and by
/// itself after a while away; no notifications show while it is locked.
/// </summary>
public sealed partial class MainWindow
{
    private Grid? _lockScreen;
    /// <summary>All of the lock's page but the light behind it.</summary>
    private Grid _lockInside = null!;
    private Microsoft.UI.Xaml.Shapes.Rectangle? _lockGlow;
    private Button? _lockLogout;
    private Padlock _padlock = null!;
    private LockEntry _lockEntry = null!;
    /// <summary>What was asked for while locked, done once it isn't: a
    /// notification that was clicked.</summary>
    private Action? _whenUnlocked;
    private bool _locked;
    private bool _loggingOutLocked;
    private long _lastActiveMs = Environment.TickCount64;
    private DispatcherTimer? _lockTimer;

    private static readonly (int Minutes, string Label)[] LockAfter =
        [(1, Strings.T("After 1 minute")), (15, Strings.T("After 15 minutes")), (60, Strings.T("After 1 hour")), (480, Strings.T("After 8 hours"))];

    private bool AppLockOn => _settings.AppLockHash.Length > 0;

    /// <summary>Once, at start: the shortcut, the idle watch, and locked
    /// from the start when app lock is on.</summary>
    private void StartAppLock()
    {
        var shortcut = new KeyboardAccelerator { Key = VirtualKey.L, Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu };
        shortcut.Invoked += (_, args) =>
        {
            if (AppLockOn)
            {
                LockApp();
                args.Handled = true;
            }
        };
        Root.KeyboardAccelerators.Add(shortcut);
        // The lock covers the window but not its controls: the Tab key, or
        // code that puts the keyboard in the message box, would still reach
        // them. While locked it goes nowhere but the lock's own page.
        Root.GettingFocus += (_, args) =>
        {
            if (!_locked || _lockScreen is null || args.NewFocusedElement is not DependencyObject next || IsInside(next, _lockScreen))
            {
                return;
            }
            if (!args.TrySetNewFocusedElement(_lockEntry.Box))
            {
                args.TryCancel();
            }
            args.Handled = true;
        };
        Root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, _) => { if (AppLockOn) _lastActiveMs = Environment.TickCount64; }), true);
        Root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, _) => { if (AppLockOn) _lastActiveMs = Environment.TickCount64; }), true);
        _lockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _lockTimer.Tick += (_, _) =>
        {
            long limitMs = Math.Max(1, _settings.AppLockMinutes) * 60_000L;
            if (AppLockOn && !_locked && Environment.TickCount64 - _lastActiveMs > limitMs)
            {
                LockApp();
            }
        };
        UpdateLockMenu();
        _ = FindHelloAsync();
        if (AppLockOn)
        {
            LockApp();
        }
    }

    private void UpdateLockMenu()
    {
        LockMenuItem.Visibility = AppLockOn ? Visibility.Visible : Visibility.Collapsed;
        // Its clock runs only while there is a lock to close: off, WinZap
        // doesn't wake every 20 seconds for nothing.
        if (AppLockOn)
        {
            _lastActiveMs = Environment.TickCount64;
            _lockTimer?.Start();
        }
        else
        {
            _lockTimer?.Stop();
        }
    }

    private void Lock_Click(object sender, RoutedEventArgs e) => LockApp();

    private void LockApp()
    {
        if (_locked || !AppLockOn)
        {
            return;
        }
        _locked = true;
        _loggingOutLocked = false;
        HoldRecording();
        StopVoice(keepTime: true);
        StopNote();
        StopStickerSound();
        StopSoundPreview();
        HideToast();
        if (_callWindow is { Ended: true } endedCall)
        {
            endedCall.Dismiss();
        }
        else if (_callWindow is { Ended: false, Ringing: true } ringingCall)
        {
            StopTone();
            ringingCall.Dismiss();
        }
        CloseWhatIsOver();
        DropStickerCard();
        _pdfReader?.Hide(true);
        Engine.SetOnline(false);
        // What they said is on Windows' own list, and who wrote in the
        // taskbar's.
        Notifier.ClearMessages();
        _ = HideRemindersAsync();
        ClearTaskbarJumpList();
        ShutLockedChats();
        ShowLockScreen();
        UpdateBadges();
        LayOutSettings();
        SyncMicaOverlayBackdrop();
        Motion.FadeIn(_lockScreen!);
        _padlock.Shut();
    }

    /// <summary>The lock's page, made anew each time: with a PIN now, with
    /// Windows Hello, or in another colour.</summary>
    private void ShowLockScreen()
    {
        if (_lockScreen is not null)
        {
            Root.Children.Remove(_lockScreen);
        }
        _lockScreen = BuildLockScreen();
        Root.Children.Add(_lockScreen);
    }

    /// <summary>Refreshes the lock screen's glow brush when the theme or accent changes.</summary>
    private void ThemeLockScreen()
    {
        if (_lockGlow is not null)
        {
            Windows.UI.Color accent = (Theme.Brush("AccentFillColorDefaultBrush") as SolidColorBrush)?.Color
                ?? Windows.UI.Color.FromArgb(0xFF, 0x0B, 0x6F, 0x5E);
            _lockGlow.Fill = InfoGlow.Light(accent, 0x33);
        }
    }

    /// <summary>Keeps the lock screen up while logout clears the local archive and session.</summary>
    private void BeginLockedLogout()
    {
        _loggingOutLocked = true;
        if (_lockScreen is not null)
        {
            _lockEntry.Hold(true);
            _lockInside.IsHitTestVisible = false;
            if (_lockLogout is not null)
            {
                _lockLogout.IsEnabled = false;
            }
        }
    }

    /// <summary>Dialogs and menus are over everything in the window, the lock
    /// too: they close, and the camera with one that has it on. The Media
    /// window goes with them. (Locked as it starts, there is nothing in the window yet.)</summary>
    private void CloseWhatIsOver()
    {
        DropMediaWindow();
        if (Root.XamlRoot is not { } root)
        {
            return;
        }
        foreach (Microsoft.UI.Xaml.Controls.Primitives.Popup popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
        {
            if (popup.Child is ContentDialog dialog)
            {
                dialog.Hide();
            }
            else
            {
                popup.IsOpen = false;
            }
        }
    }

    private void UnlockApp(bool forLogout = false)
    {
        _locked = false;
        _loggingOutLocked = false;
        _lastActiveMs = Environment.TickCount64;
        if (_lockScreen is not null)
        {
            Root.Children.Remove(_lockScreen);
            _lockScreen = null;
            _lockGlow = null;
            _lockLogout = null;
        }
        LayOutSettings();
        _pdfReader?.Hide(false);
        SyncMicaOverlayBackdrop(forLogout ? 0 : Motion.Slow);
        UpdateBadges();
        if (forLogout)
        {
            _whenUnlocked = null;
            return;
        }
        if (_windowActive && AppWindow.IsVisible)
        {
            Engine.SetOnline(true);
            ReadOpenChat();
        }
        CheckDueReminders();
        ScheduleJumpListRefresh();
        TakeRecording();
        // What was asked for meanwhile.
        Action? then = _whenUnlocked;
        _whenUnlocked = null;
        then?.Invoke();
        RetryWaitingLink();
        RetryWaitingSendFiles();
        RetryPendingReminderJump();
    }

    private Grid BuildLockScreen()
    {
        _padlock = new Padlock(92);
        TextBlock title = InfoPieces.Words(Strings.T("WinZap is locked"), 24, strong: true);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.Margin = new Thickness(0, 22, 0, 24);
        StackPanel entry = LockForm(_settings.AppLockIsPin, 46, Strings.T("Unlock with Windows Hello"), OpenLock, out _lockEntry);
        // Locked as it starts, it isn't there to type in until now.
        _lockEntry.Box.Loaded += (_, _) => _lockEntry.Focus();
        Button logout = InfoPieces.Quiet(InfoPieces.Words(
            _settings.AppLockIsPin ? Strings.T("Forgot your PIN? Log out") : Strings.T("Forgot your password? Log out"), 13.5, second: true), 34, null,
            () => Logout_Click(this, new RoutedEventArgs()));
        logout.Padding = new Thickness(16, 0, 16, 0);
        logout.HorizontalAlignment = HorizontalAlignment.Center;
        logout.VerticalAlignment = VerticalAlignment.Bottom;
        logout.Margin = new Thickness(0, 0, 0, 24);
        _lockLogout = logout;
        _lockInside = new Grid
        {
            Children =
            {
                new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 40), Children = { _padlock.View, title, entry } },
                logout,
            },
        };
        Windows.UI.Color accent = (Theme.Brush("AccentFillColorDefaultBrush") as SolidColorBrush)?.Color ?? Windows.UI.Color.FromArgb(0xFF, 0x0B, 0x6F, 0x5E);
        _lockGlow = new Microsoft.UI.Xaml.Shapes.Rectangle { Fill = InfoGlow.Light(accent, 0x33), IsHitTestVisible = false };
        var screen = new Grid
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            TabFocusNavigation = KeyboardNavigationMode.Cycle,
            Children =
            {
                _lockGlow,
                _lockInside,
            },
        };
        Grid.SetRowSpan(screen, 99);
        Grid.SetColumnSpan(screen, 99);
        Canvas.SetZIndex(screen, 1000);
        return screen;
    }

    /// <summary>It was the right one: the padlock springs open, then the page goes.</summary>
    private async void OpenLock()
    {
        if (_loggingOutLocked)
        {
            return;
        }
        _padlock.Open();
        if (Motion.Enabled)
        {
            await Task.Delay(320);
            Motion.Fade(_lockInside, 0, Motion.Fast, Motion.EasyEase);
            await Task.Delay(Motion.Fast);
        }
        // Logged out meanwhile, it is open already.
        if (_locked && !_loggingOutLocked)
        {
            UnlockApp();
        }
    }

    // --- asking for it ------------------------------------------------------------

    /// <summary>Wrong ones taken before there is a wait, and the longest wait
    /// in seconds: the first is <see cref="FirstWait"/>, each after it twice
    /// the one before.</summary>
    private const int FreeMisses = 5, FirstWait = 30, LongestWait = 300;

    /// <summary>How long none is taken yet, in seconds.</summary>
    private int LockWait => (int)Math.Clamp(_settings.AppLockWaitsUntil - DateTimeOffset.UtcNow.ToUnixTimeSeconds(), 0, LongestWait);

    private void CountMiss()
    {
        _settings.AppLockMisses++;
        int over = _settings.AppLockMisses - FreeMisses;
        if (over >= 0)
        {
            _settings.AppLockWaitsUntil = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + Math.Min(FirstWait << Math.Min(over, 4), LongestWait);
        }
        _settings.Save();
    }

    private void ForgetMisses()
    {
        if (_settings.AppLockMisses > 0)
        {
            (_settings.AppLockMisses, _settings.AppLockWaitsUntil) = (0, 0);
            _settings.Save();
        }
    }

    /// <summary>What asks for the PIN, on the lock's page and in a dialog:
    /// the cells, a line for what is wrong, and Windows Hello.</summary>
    /// <param name="right">Done once it was given.</param>
    private StackPanel LockForm(bool pin, double cell, string hello, Action right, out LockEntry entry)
    {
        LockEntry its = entry = LockEntry.Make(pin, cell);
        TextBlock says = LockLine();
        var waits = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        void Wait()
        {
            int left = LockWait;
            its.Hold(left > 0);
            its.View.Opacity = left > 0 ? 0.4 : 1;
            if (left == 0)
            {
                waits.Stop();
                says.Text = "";
                return;
            }
            says.Foreground = Theme.Brush("TextFillColorSecondaryBrush");
            says.Text = Strings.F($"Try again in {left} seconds");
        }
        waits.Tick += (_, _) => Wait();
        void Right()
        {
            waits.Stop();
            ForgetMisses();
            its.Hold(true);
            its.View.Opacity = 1;
            says.Text = "";
            its.Accept();
            right();
        }
        its.Typed = () =>
        {
            if (LockWait == 0)
            {
                says.Text = "";
            }
        };
        its.Entered = async typed =>
        {
            if (LockWait > 0 || _loggingOutLocked)
            {
                return;
            }
            its.Hold(true);
            if (await Task.Run(() => PasswordMatches(typed)))
            {
                Right();
                return;
            }
            CountMiss();
            if (_locked)
            {
                _padlock.Refuse();
            }
            says.Foreground = InfoPieces.Danger;
            says.Text = pin ? Strings.T("Wrong PIN") : Strings.T("Incorrect password. Try again.");
            Motion.SlideUp(says, 4);
            await its.RefuseAsync();
            its.Hold(false);
            if (LockWait > 0)
            {
                Wait();
                waits.Start();
            }
        };
        var form = new StackPanel { Children = { its.View, says } };
        if (_settings.AppLockHello && _helloThere)
        {
            Button open = HelloButton(hello, async () =>
            {
                if (await HelloAsync())
                {
                    Right();
                }
                else
                {
                    its.Focus();
                }
            });
            open.Margin = new Thickness(0, 16, 0, 0);
            form.Children.Add(open);
        }
        form.Loaded += (_, _) =>
        {
            if (LockWait > 0)
            {
                Wait();
                waits.Start();
            }
        };
        form.Unloaded += (_, _) => waits.Stop();
        return form;
    }

    /// <summary>The line under the cells; its room is there before it.</summary>
    private static TextBlock LockLine()
    {
        TextBlock line = InfoPieces.Words("", 13.5);
        line.Height = 20;
        line.Margin = new Thickness(0, 14, 0, 0);
        line.HorizontalAlignment = HorizontalAlignment.Center;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(line, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        return line;
    }

    private static Button HelloButton(string words, Func<Task> press)
    {
        var button = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { FluentIcons.Sign(FluentIcons.Face, 20), new TextBlock { Text = words, VerticalAlignment = VerticalAlignment.Center } } },
            Height = 40,
            Padding = new Thickness(15, 0, 19, 0),
            CornerRadius = new CornerRadius(20),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        button.Click += async (_, _) =>
        {
            // Windows' own window is over it meanwhile, and there is one.
            button.IsEnabled = false;
            try
            {
                await press();
            }
            finally
            {
                button.IsEnabled = true;
            }
        };
        return button;
    }

    // --- Windows Hello ------------------------------------------------------------

    /// <summary>Set up in Windows, as far as it has said yet.</summary>
    private bool _helloThere;

    private async Task FindHelloAsync()
    {
        bool had = _helloThere;
        try
        {
            _helloThere = await UserConsentVerifier.CheckAvailabilityAsync() == UserConsentVerifierAvailability.Available;
        }
        catch (Exception)
        {
            _helloThere = false;
        }
        // Locked as WinZap starts, its page was there before Windows said so.
        if (_locked && !_loggingOutLocked && _helloThere && !had && _settings.AppLockHello && _lockEntry.Box.Password.Length == 0)
        {
            ShowLockScreen();
        }
    }

    private async Task<bool> HelloAsync()
    {
        try
        {
            return await UserConsentVerifierInterop.RequestVerificationForWindowAsync(
                WinRT.Interop.WindowNative.GetWindowHandle(this), Strings.T("Unlock WinZap")) == UserConsentVerificationResult.Verified;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // --- in Settings ------------------------------------------------------------

    /// <summary>The lock itself, and once it is on when it locks and its
    /// password.</summary>
    private FrameworkElement[] AppLockRows(SettingsPage page)
    {
        async void Turn(bool on)
        {
            // It asks for the password, a new one or the one there is.
            if (on ? await SetLockPasswordAsync() : await TurnOffLockAsync())
            {
                UpdateLockMenu();
            }
            page.Ask();
        }
        async void LookForHello()
        {
            await FindHelloAsync();
            page.Ask();
        }
        LookForHello();
        return
        [
            page.Switch("lock", () => AppLockOn, Turn),
            page.Only("lock", () => AppLockOn,
                page.Pick("lockafter", () => LockAfter.Select(choice => (choice.Minutes.ToString(), choice.Label)).ToList(),
                    () => _settings.AppLockMinutes.ToString(), minutes => _settings.AppLockMinutes = int.Parse(minutes)),
                page.Switch("lockhello", () => _settings.AppLockHello && _helloThere, on =>
                {
                    _settings.AppLockHello = on;
                    _settings.Save();
                }, able: () => _helloThere, under: () => _helloThere ? "" : Strings.T("Not set up in Windows")),
                page.Act("lockpassword", SettingsPage.Word(Strings.T("Change…"), async () =>
                {
                    if (await CheckPasswordAsync(Strings.T("Change the PIN")))
                    {
                        await SetLockPasswordAsync();
                    }
                }))),
        ];
    }

    /// <summary>A new PIN, typed twice.</summary>
    private async Task<bool> SetLockPasswordAsync()
    {
        await FindHelloAsync();
        string first = "", chosen = "";
        ContentDialog? dialog = null;
        LockEntry entry = LockEntry.Make(pin: true, 44);
        TextBlock says = LockLine();
        says.Foreground = InfoPieces.Danger;
        TextBlock ask = InfoPieces.Words("", 14.5);
        ask.HorizontalAlignment = HorizontalAlignment.Center;
        ask.Margin = new Thickness(0, 14, 0, 16);
        var steps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        for (int at = 0; at < 2; at++)
        {
            steps.Children.Add(new Border { Width = 18, Height = 4, CornerRadius = new CornerRadius(2) });
        }
        void Step(string typed)
        {
            first = typed;
            ask.Text = typed.Length > 0 ? Strings.T("Once more") : Strings.T("Enter 6 digits");
            for (int at = 0; at < 2; at++)
            {
                ((Border)steps.Children[at]).Background = Theme.Brush(at == 0 || typed.Length > 0 ? "AccentFillColorDefaultBrush" : "ControlStrongStrokeColorDefaultBrush");
            }
            entry.Clear();
            Motion.Turn(ask, typed.Length > 0 ? 1 : -1);
        }
        entry.Typed = () => says.Text = "";
        entry.Entered = async typed =>
        {
            entry.Hold(true);
            // Seen whole for a moment before the next step.
            await Task.Delay(170);
            if (first.Length == 0)
            {
                Step(typed);
            }
            else if (typed == first)
            {
                chosen = typed;
                entry.Accept();
                await Task.Delay(Motion.Enabled ? 420 : 0);
                dialog?.Hide();
                return;
            }
            else
            {
                await entry.RefuseAsync();
                Step("");
                says.Text = Strings.T("Those weren't the same. Start again");
            }
            entry.Hold(false);
            entry.Focus();
        };
        var body = new StackPanel { Children = { steps, ask, entry.View, says } };
        bool hello = _settings.AppLockHello || !AppLockOn;
        if (_helloThere)
        {
            var on = new ToggleSwitch { IsOn = hello, OnContent = "", OffContent = "", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
            on.Toggled += (_, _) => hello = on.IsOn;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(on, Strings.T("Unlock with Windows Hello"));
            Grid inside = InfoPieces.Columns(13, (FluentIcons.Make(FluentIcons.Face, 20, Res<Brush>("TextFillColorSecondaryBrush")), false),
                (InfoPieces.Words(Strings.T("Unlock with Windows Hello"), 14), true), (on, false));
            inside.Padding = new Thickness(12, 0, 0, 0);
            Button row = InfoPieces.Row(inside, 44, () => on.IsOn = !on.IsOn);
            row.IsTabStop = false;
            Border card = InfoPieces.Card(new Thickness(2), row);
            card.Margin = new Thickness(0, 14, 0, 0);
            body.Children.Add(card);
        }
        TextBlock warns = InfoPieces.Words(Strings.T("If you forget the PIN, you'll have to log out"), 13, second: true);
        warns.TextWrapping = TextWrapping.Wrap;
        warns.TextAlignment = TextAlignment.Center;
        warns.HorizontalAlignment = HorizontalAlignment.Center;
        warns.Margin = new Thickness(0, 14, 0, 0);
        body.Children.Add(warns);
        Step("");
        dialog = HeadedDialog.Make(Content.XamlRoot, Strings.T("Create a PIN"), body, 390);
        entry.FocusIn(dialog);
        await HeadedDialog.AskAsync(dialog);
        if (chosen.Length == 0)
        {
            return false;
        }
        _settings.AppLockHash = await Task.Run(() => HashPassword(chosen));
        _settings.AppLockIsPin = true;
        _settings.AppLockHello = hello && _helloThere;
        (_settings.AppLockMisses, _settings.AppLockWaitsUntil) = (0, 0);
        _settings.Save();
        Toast(Strings.T("App lock is on."), ToastKind.Success);
        return true;
    }

    private void DropLock()
    {
        (_settings.AppLockHash, _settings.AppLockIsPin, _settings.AppLockHello) = ("", false, false);
        (_settings.AppLockMisses, _settings.AppLockWaitsUntil) = (0, 0);
        _settings.RemindersShown.Clear();
        _settings.Save();
    }

    private async Task<bool> TurnOffLockAsync()
    {
        if (!await CheckPasswordAsync(Strings.T("Turn off app lock")))
        {
            return false;
        }
        DropLock();
        return true;
    }

    /// <summary>Asks for the PIN before something only its owner may do.</summary>
    private async Task<bool> CheckPasswordAsync(string title)
    {
        bool given = false;
        ContentDialog? dialog = null;
        StackPanel form = LockForm(_settings.AppLockIsPin, 44, "Windows Hello", async () =>
        {
            given = true;
            await Task.Delay(Motion.Enabled ? 380 : 0);
            dialog?.Hide();
        }, out LockEntry entry);
        dialog = HeadedDialog.Make(Content.XamlRoot, title, form, 390);
        entry.FocusIn(dialog);
        await HeadedDialog.AskAsync(dialog);
        return given;
    }

    private static string HashPassword(string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, 200_000, HashAlgorithmName.SHA256, 32);
        return Convert.ToBase64String(salt) + ":" + Convert.ToBase64String(hash);
    }

    private bool PasswordMatches(string password)
    {
        string[] parts = _settings.AppLockHash.Split(':');
        if (parts.Length != 2)
        {
            return false;
        }
        try
        {
            byte[] salt = Convert.FromBase64String(parts[0]);
            byte[] expected = Convert.FromBase64String(parts[1]);
            if (salt.Length == 0 || expected.Length == 0)
            {
                return false;
            }
            byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, 200_000, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(hash, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
