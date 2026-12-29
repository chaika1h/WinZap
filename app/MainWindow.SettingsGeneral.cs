using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace WinZap;

/// <summary>
/// Settings' General page (starting and closing, the language, the size, what
/// WinZap does in Windows), its Shortcuts, and About WinZap: the version and
/// its updates, where to look when something goes wrong, and the terms.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The language asked for as WinZap started: another one shows
    /// the next time.</summary>
    private string _languageAtStart = "";

    private void BuildGeneralPage(SettingsPage page)
    {
        // Windows' own Startup apps page can switch WinZap off; then ours can't start it.
        static bool Blocked() => Startup.Enabled && Startup.BlockedByWindows;
        page.Card("start",
            page.Switch("startup", () => Startup.Enabled, on => Startup.SetEnabled(on, _settings.StartInTray), able: () => !Blocked()),
            page.Only("startup", Blocked, new SettingRow(Strings.T("Windows keeps WinZap from starting"),
                Strings.T("It is turned off in Windows' settings, under Apps > Startup."),
                SettingsPage.Word(Strings.T("Open settings"), () => _ = Launcher.LaunchUriAsync(new Uri("ms-settings:startupapps")))).View),
            page.Switch("hidden", () => _settings.StartInTray, on =>
            {
                _settings.StartInTray = on;
                Startup.SyncTrayFlag(on);
            }, able: () => Startup.Enabled && !Blocked()),
            page.Switch("tray", () => _settings.CloseToTray, on => _settings.CloseToTray = on),
            page.Switch("saver", () => _settings.BackgroundEfficiency, on =>
            {
                _settings.BackgroundEfficiency = on;
                if (!on)
                {
                    LeaveBackground();
                }
            }));
        page.Card("language",
            page.Pick("language",
                () => Strings.Languages.Select(choice => (choice.Code, choice.Code.Length == 0
                    ? Strings.F($"Same as Windows ({Strings.Name(Strings.SystemLanguage)})")
                    : choice.Name)).ToList(),
                () => _settings.Language,
                code => _settings.Language = code,
                under: () => _settings.Language == _languageAtStart ? "" : Strings.T("Changes the next time WinZap starts.")),
            SizeRow(page));
        page.Card("windows",
            page.Switch("sendto", () => _settings.SendToExplorer, ShowInSendTo),
            HotKeyRow(page));
    }

    /// <summary>WinZap in File Explorer's "Send to" menu, or not.</summary>
    private void ShowInSendTo(bool on)
    {
        _settings.SendToExplorer = on;
        string? exe = Environment.ProcessPath;
        _ = Task.Run(() =>
        {
            bool done = SendTo.SetEnabled(on, exe);
            DispatcherQueue.TryEnqueue(() =>
            {
                if (done)
                {
                    _settings.SendToRegisteredExe = on && exe is not null ? exe : "";
                    _settings.Save();
                }
                else
                {
                    Toast(Strings.T("Couldn't update File Explorer's Send to menu."), ToastKind.Error);
                }
            });
        });
    }

    /// <summary>How large everything is: as it is let go of, not all the way
    /// as it is dragged (it would run from under the pointer).</summary>
    private FrameworkElement SizeRow(SettingsPage page)
    {
        var slider = new Slider
        {
            Minimum = 0,
            Maximum = Scales.Length - 1,
            StepFrequency = 1,
            SmallChange = 1,
            LargeChange = 1,
            Width = 170,
            IsThumbToolTipEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, -6, 0, -6),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slider, SettingsIndex.Of("size").Name);
        TextBlock value = InfoPieces.Words("", 13);
        value.Width = 44;
        value.TextAlignment = TextAlignment.Right;
        int At() => Math.Max(0, Array.FindIndex(Scales, scale => Math.Abs(scale - _settings.Scale) < 0.001));
        int Now() => Math.Clamp((int)Math.Round(slider.Value), 0, Scales.Length - 1);
        void Say() => value.Text = Strings.F($"{Scales[Now()] * 100:0}%");
        void Use()
        {
            if (Now() != At())
            {
                _settings.Scale = Scales[Now()];
                page.Changed();
                ApplyScale(_settings.Scale);
            }
        }
        bool held = false;
        void LetGo()
        {
            if (held)
            {
                held = false;
                Use();
            }
        }
        slider.ValueChanged += (_, _) =>
        {
            Say();
            if (!held)
            {
                Use();
            }
        };
        slider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => held = true), true);
        slider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => LetGo()), true);
        slider.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => LetGo()), true);
        page.Follow(() =>
        {
            if (!held)
            {
                slider.Value = At();
                Say();
            }
        });
        return page.Row("size", SettingsPage.Side(10, InfoPieces.Words("A", 12), slider, InfoPieces.Words("A", 18), value)).View;
    }

    /// <summary>The keys that show and hide WinZap from anywhere: a click on
    /// them, and the next ones pressed take their place.</summary>
    private FrameworkElement HotKeyRow(SettingsPage page)
    {
        StackPanel keys = KeyCaps.Row(Array.Empty<string>());
        Button calm = null!;
        TextBlock words = InfoPieces.Words(Strings.T("Press the keys…"), 13);
        words.Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush");
        // It has the keyboard while it waits.
        Button hears = InfoPieces.Quiet(words, 32, null, () => { });
        hears.Padding = new Thickness(12, 0, 12, 0);
        hears.Background = AccentTint.Row;
        StackPanel waiting = null!;
        void Wait(bool on)
        {
            // Pressed while they are WinZap's, Windows would keep them to itself.
            _hotKey?.Apply(on ? "" : _settings.GlobalHotKey);
            calm.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            waiting.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (on)
            {
                Motion.FadeIn(waiting);
                hears.Focus(FocusState.Programmatic);
            }
        }
        void Take(string pressed)
        {
            if (_hotKey is not null && !_hotKey.Apply(pressed))
            {
                Toast(Strings.T("Another app already has that shortcut."), ToastKind.Error);
            }
            else
            {
                _settings.GlobalHotKey = pressed;
                page.Changed();
            }
            Wait(false);
        }
        // A button with a pencil: elsewhere (the shortcuts' page) keys drawn
        // like these can't be changed.
        calm = SettingsPage.Word("", () => Wait(true));
        calm.Content = SettingsPage.Side(8, keys, FluentIcons.Make(FluentIcons.Edit, 15, Res<Brush>("TextFillColorSecondaryBrush")));
        calm.Height = 36;
        calm.Padding = new Thickness(5, 0, 10, 0);
        ToolTipService.SetToolTip(calm, Strings.T("Change the shortcut"));
        waiting = SettingsPage.Side(8, hears, SettingsPage.Word(Strings.T("Turn off"), () => Take("")), SettingsPage.Word(Strings.T("Cancel"), () => Wait(false)));
        waiting.Visibility = Visibility.Collapsed;
        waiting.PreviewKeyDown += (_, args) =>
        {
            static bool Down(VirtualKey key) =>
                Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (args.Key == VirtualKey.Escape)
            {
                args.Handled = true;
                Wait(false);
                return;
            }
            uint with = (Down(VirtualKey.Control) ? HotKey.ModControl : 0) | (Down(VirtualKey.Menu) ? HotKey.ModAlt : 0) | (Down(VirtualKey.Shift) ? HotKey.ModShift : 0);
            if (with != 0 && HotKey.IsSupportedKey(args.Key))
            {
                args.Handled = true;
                Take(HotKey.Format(with, args.Key));
            }
        };
        page.WhenLeft(() =>
        {
            if (waiting.Visibility == Visibility.Visible)
            {
                _hotKey?.Apply(_settings.GlobalHotKey);
            }
        });
        page.Follow(() =>
        {
            string[] now = _settings.GlobalHotKey.Length > 0 ? _settings.GlobalHotKey.Split('+') : new[] { Strings.T("Off") };
            KeyCaps.Fill(keys, now);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(calm, $"{SettingsIndex.Of("hotkey").Name}: {string.Join(" + ", now)}");
        });
        return page.Row("hotkey", new Grid { Children = { calm, waiting } }).View;
    }

    // --- the shortcuts ---------------------------------------------------------------

    private void BuildKeysPage(SettingsPage page)
    {
        page.Card("around",
            page.Shortcut("k-switch", "Ctrl", "K"),
            page.Shortcut("k-new", "Ctrl", "N"),
            page.Shortcut("k-next", "Ctrl", "Tab"),
            page.Shortcut("k-before", "Ctrl", "Shift", "Tab"),
            page.Shortcut("k-nth", "Ctrl", "1–9"),
            page.Shortcut("k-close", "Esc"),
            page.Shortcut("k-lock", "Ctrl", "Alt", "L"),
            page.Shortcut("k-larger", "Ctrl", "+"),
            page.Shortcut("k-smaller", "Ctrl", "−"));
        page.Card("inchat",
            page.Shortcut("k-find", "Ctrl", "F"),
            page.Shortcut("k-unread", "Ctrl", "Shift", "U"),
            page.Shortcut("k-pin", "Ctrl", "Shift", "P"),
            page.Shortcut("k-reply", Strings.T("Double-click")),
            page.Shortcut("k-menu", Strings.T("Right-click")),
            page.Shortcut("k-scroll", Strings.T("Middle button")),
            page.Shortcut("k-pictures", "←", "→"));
        page.Card("writing",
            page.Shortcut("k-edit", "↑"),
            page.Shortcut("k-later", "Ctrl", "Shift", "Enter"),
            page.Shortcut("k-paste", "Ctrl", "V"),
            page.Shortcut("k-bold", "Ctrl", "B"),
            page.Shortcut("k-italic", "Ctrl", "I"),
            page.Shortcut("k-strike", "Ctrl", "Shift", "X"),
            page.Shortcut("k-mono", "Ctrl", "Shift", "M"));
    }

    // --- about -------------------------------------------------------------------------

    private void BuildAboutPage(SettingsPage page)
    {
        page.Body.Children.Add(VersionCard(page));
        void Site(string link) => _ = Launcher.LaunchUriAsync(new Uri(link));
        page.Card("trouble",
            page.Go("data", () => _ = Launcher.LaunchFolderPathAsync(App.DataDir), outside: true),
            page.Go("problem", () => Site("https://github.com/chaika1h/WinZap/issues"), outside: true),
            page.Go("help", () => Site("https://faq.whatsapp.com/"), outside: true),
            page.Go("contact", () => Site("https://www.whatsapp.com/contact/"), outside: true));
        page.Card("legal",
            page.Go("source", () => Site("https://github.com/chaika1h/WinZap"), outside: true),
            page.Go("licenses", () => _ = OpenLicensesAsync(), outside: true),
            page.Go("terms", () => Site("https://www.whatsapp.com/legal/"), outside: true));
        page.End(Strings.T("WinZap isn't made by or affiliated with WhatsApp."));
    }

    /// <summary>Which WinZap this is, whether there is a newer one, and the
    /// button that looks for it or puts it in.</summary>
    private Border VersionCard(SettingsPage page)
    {
        string version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "";
        TextBlock state = InfoPieces.Words("", 13, second: true);
        state.TextWrapping = TextWrapping.Wrap;
        state.LineHeight = 18;
        var words = new StackPanel { Spacing = 1, Children = { InfoPieces.Words($"WinZap {version}", 16, strong: true), state } };
        Button look = SettingsPage.Word(Strings.T("Check for updates"), () => _ = CheckForUpdatesAsync(userAsked: true));
        Button install = SettingsPage.Word(Strings.T("Restart and update"), () => _ = InstallUpdateAsync());
        install.Style = Res<Style>("AccentButtonStyle");
        page.Follow(() =>
        {
            bool ready = _updateReady is not null;
            install.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
            look.Visibility = ready || !Updater.Enabled ? Visibility.Collapsed : Visibility.Visible;
            look.IsEnabled = !_updateChecking;
            state.Text = !Updater.Enabled ? Strings.T("This copy of WinZap was built without updates.")
                : _updateReady is { } next ? Strings.F($"{next.Version.ToString(3)} is ready.")
                : _updateDownloading is { } coming ? Strings.F($"Downloading {coming.Version.ToString(3)}…")
                : _updateChecking ? Strings.T("Checking for updates…")
                : _updateLookedAt is { } when ? Strings.F($"Up to date, checked at {when:t}.")
                : "";
            state.Visibility = state.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        });
        Grid line = InfoPieces.Columns(16, (Logo.Emblem(48), false), (words, true), (SettingsPage.Side(0, look, install), false));
        line.Padding = new Thickness(0);
        Border card = InfoPieces.Card(new Thickness(16), line);
        page.Place("version", card);
        return card;
    }

    /// <summary>The licenses of all that comes with WinZap, in the program
    /// that opens text files: too long a text for a window of ours.</summary>
    private static async Task OpenLicensesAsync()
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", "THIRD-PARTY-NOTICES.txt");
            await Launcher.LaunchFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(path));
        }
        catch (Exception error)
        {
            CrashLog.Write("opening the licenses", error);
        }
    }
}
