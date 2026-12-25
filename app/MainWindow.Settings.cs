using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace WinZap;

/// <summary>
/// Profile and settings, laid out as WhatsApp's: our name on top, a search,
/// our picture and about, then the sections (General, Profile, Account,
/// Privacy, Chats, Video and voice, Notifications, Keyboard shortcuts,
/// Help), each opening its own page, and Log out.
/// </summary>
public sealed partial class MainWindow
{
    private TextBlock _settingsTitle = null!;
    private Grid _settingsHeader = null!;
    private TextBox _settingsSearch = null!;
    private ScrollViewer _settingsScroll = null!;
    private StackPanel _settingsHome = null!;
    private readonly List<(FrameworkElement Row, string Words)> _settingsRows = [];

    // The open section's page, when one is open.
    private Grid _settingsPage = null!;
    private TextBlock _settingsPageTitle = null!;
    private StackPanel _settingsPageBody = null!;

    // What the Privacy page shows, as it arrives.
    private Dictionary<string, string> _privacy = new();

    // The Profile page's fields, kept so a saved change can show.
    private PersonPicture? _profilePicture;
    private Border? _settingsMeCard;
    private Button? _usernameCopyBtn;
    private TextBlock? _phoneRow;
    private Button? _phoneCopyBtn;

    private FrameworkElement BuildProfilePage()
    {
        _meAvatar = new PersonPicture { Width = 128, Height = 128, HorizontalAlignment = HorizontalAlignment.Center };
        _meName = new TextBlock
        {
            Style = Res<Style>("SubtitleTextBlockStyle"),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        _meNumber = new TextBlock { Foreground = Res<Brush>("TextFillColorSecondaryBrush") };
        _meAbout = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            Visibility = Visibility.Collapsed,
        };
        Notifier.Silent = !_settings.NotificationSound;
        // A saved-profile notice is green; what follows it is an error again.

        _settingsTitle = SectionTitle(Strings.T("Settings"));
        _settingsSearch = new TextBox { PlaceholderText = Strings.T("Search settings"), Margin = new Thickness(0, 0, 0, 12), HorizontalAlignment = HorizontalAlignment.Stretch };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_settingsSearch, Strings.T("Search settings"));
        _settingsSearch.TextChanged += (_, _) => FilterSettings(_settingsSearch.Text.Trim());

        // Home: our picture, name and about in a clickable profile card, then the sections.
        _settingsHome = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Stretch };
        var me = new StackPanel { Spacing = 6 };
        me.Children.Add(_meAvatar);
        me.Children.Add(_meName);
        me.Children.Add(_meAbout);
        _settingsMeCard = new Border
        {
            Child = me,
            Padding = new Thickness(12),
            Margin = new Thickness(0, 4, 0, 12),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        _settingsMeCard.PointerEntered += (_, _) => _settingsMeCard.Background = Res<Brush>("SubtleFillColorSecondaryBrush");
        _settingsMeCard.PointerExited += (_, _) => _settingsMeCard.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Cursors.Clickable(_settingsMeCard);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_settingsMeCard, Strings.T("Profile"));
        _settingsMeCard.Tapped += (_, _) => OpenSettingsPage(Strings.T("Profile"), BuildProfileSection);
        _settingsHome.Children.Add(_settingsMeCard);
        // While older messages come from the phone, as WhatsApp: how far.
        AddSyncRow();
        SettingsRow("", Strings.T("General"), Strings.T("Start and close, language, text size"), "startup windows tray close size scale zoom language", () => OpenSettingsPage(Strings.T("General"), BuildGeneralSection));
        SettingsRow("", Strings.T("Profile"), Strings.T("Name, profile picture, about"), "name picture photo about status", () => OpenSettingsPage(Strings.T("Profile"), BuildProfileSection));
        SettingsRow("", Strings.T("Account"), Strings.T("Security notifications, account info"), "account security notifications code encryption request info report delete", () => OpenSettingsPage(Strings.T("Account"), BuildAccountSection));
        SettingsRow("", Strings.T("Privacy"), Strings.T("Blocked contacts, disappearing messages"), "privacy blocked last seen online read receipts groups status about picture timer disappearing calls app lock link previews ip unknown", () =>
        {
            // Fresh from WhatsApp each time; the page fills in as they come.
            Engine.GetPrivacy();
            Engine.GetBlocked();
            OpenSettingsPage(Strings.T("Privacy"), BuildPrivacySection);
        });
        SettingsRow("", Strings.T("Chats"), Strings.T("Theme, wallpaper, chat settings"), "chats theme dark light wallpaper doodles bubble color media download photos auto history quality hd spell emoji enter send giphy quick replies snippets slash", () => OpenSettingsPage(Strings.T("Chats"), BuildChatsSection));
        SettingsRow("\uEDA2", Strings.T("Storage and data"), Strings.T("Disk usage, cached media, database"), "storage data disk space cache clear media vacuum compact size", () =>
        {
            Engine.GetStorageStats();
            OpenSettingsPage(Strings.T("Storage and data"), BuildStorageSection);
        });
        SettingsRow("", Strings.T("Video and audio"), Strings.T("Camera, microphone and speakers"), "camera microphone speakers voice audio record video codec openh264 cisco", () => OpenSettingsPage(Strings.T("Video and audio"), BuildVoiceSection));
        SettingsRow("", Strings.T("Notifications"), Strings.T("Messages, groups, sounds"), "notifications sound preview banner badge reactions groups alert ringtone call zil", () => OpenSettingsPage(Strings.T("Notifications"), BuildNotificationsSection));
        SettingsRow("", Strings.T("Keyboard shortcuts"), Strings.T("Quick actions"), "keyboard shortcuts keys", () => OpenSettingsPage(Strings.T("Keyboard shortcuts"), BuildShortcutsSection));
        SettingsRow("", Strings.T("Help and feedback"), Strings.T("Help Center, contact us, privacy policy"), "help version logs folder problem feedback terms privacy contact faq license open source", () => OpenSettingsPage(Strings.T("Help and feedback"), BuildHelpSection));
        var logout = SettingsRow("", Strings.T("Log out"), "", "log out unlink", () => Logout_Click(this, new RoutedEventArgs()));
        foreach (TextBlock text in FindAll<TextBlock>(logout))
        {
            text.Foreground = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0xFF, 0xE8, 0x4A, 0x5F));
        }
        _settingsScroll = new ScrollViewer { Content = _settingsHome, Padding = new Thickness(0, 0, 16, 16) };

        // A section's own page, over the list, with a way back.
        _settingsPageTitle = SectionTitle();
        // A page's own button on the right of its title (Chat theme's reset).
        Grid pageHeader = SectionHeader(back: true);
        pageHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pageHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pageHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pageHeader.Children.Add(SectionBack(Strings.T("Back (Esc)"), () => CloseSettingsPage()));
        Grid.SetColumn(_settingsPageTitle, 1);
        pageHeader.Children.Add(_settingsPageTitle);
        _settingsPageAction = new Border { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_settingsPageAction, 2);
        pageHeader.Children.Add(_settingsPageAction);
        _settingsPageBody = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
        _settingsPage = new Grid { Visibility = Visibility.Collapsed };
        _settingsPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _settingsPage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _settingsPage.Children.Add(pageHeader);
        var pageScroll = new ScrollViewer { Content = _settingsPageBody, Padding = new Thickness(16, 0, 16, 16) };
        Grid.SetRow(pageScroll, 1);
        _settingsPage.Children.Add(pageScroll);

        // As WhatsApp: the sections in a column on the left, like the chat
        // list, and the open one beside it.
        var list = new Grid
        {
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(0, 0, 1, 0),
        };
        list.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        list.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        list.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        // The title where every section has it (as the Chats list's).
        _settingsHeader = SectionHeader();
        _settingsHeader.Children.Add(_settingsTitle);
        list.Children.Add(_settingsHeader);
        _settingsSearch.Margin = new Thickness(16, 0, 16, 12);
        _settingsScroll.Padding = new Thickness(16, 0, 16, 16);
        Grid.SetRow(_settingsSearch, 1);
        list.Children.Add(_settingsSearch);
        Grid.SetRow(_settingsScroll, 2);
        list.Children.Add(_settingsScroll);

        // A section opens in the same column, in place of the list, with a
        // way back; the space beside stays empty, as with no chat open.
        Grid.SetRowSpan(_settingsPage, 3);
        list.Children.Add(_settingsPage);
        // The same width as the chat list, resized with it.
        var layout = new Grid();
        layout.ColumnDefinitions.Add(ListColumn());
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(list);
        // Nothing is started from here; beside the chat theme pages it
        // shows the theme instead.
        FrameworkElement emblem = Logo.Emblem(64);
        emblem.HorizontalAlignment = HorizontalAlignment.Center;
        _settingsEmpty = Layer(emblem);
        _settingsSide = new Grid();
        _settingsSide.Children.Add(_settingsEmpty);
        Grid.SetColumn(_settingsSide, 1);
        layout.Children.Add(_settingsSide);
        AddListGrip(layout);
        return layout;
    }

    /// <summary>A section's row: its icon, name and what it holds.</summary>
    private FrameworkElement SettingsRow(string glyph, string title, string detail, string words, Action open)
    {
        Grid row = NavRow(glyph, title, detail, open);
        _settingsHome.Children.Add(row);
        _settingsRows.Add((row, $"{title} {detail} {words}".ToLowerInvariant()));
        return row;
    }

    /// <summary>A row that opens something: its icon, name and (if any)
    /// what it holds, lit under the pointer.</summary>
    private Grid NavRow(string glyph, string title, string detail, Action open)
    {
        var row = new Grid { ColumnSpacing = 20, Padding = new Thickness(12, 12, 12, 12), CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 20, VerticalAlignment = VerticalAlignment.Center });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, Style = Res<Style>("BodyStrongTextBlockStyle") });
        if (detail.Length > 0)
        {
            text.Children.Add(new TextBlock { Text = detail, Style = Res<Style>("CaptionTextBlockStyle"), Foreground = Res<Brush>("TextFillColorSecondaryBrush") });
        }
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        row.PointerEntered += (_, _) => row.Background = Res<Brush>("SubtleFillColorSecondaryBrush");
        row.PointerExited += (_, _) => row.Background = ReferenceEquals(row, _settingsSelected)
            ? Res<Brush>("SubtleFillColorSecondaryBrush")
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Cursors.Clickable(row);
        row.Tapped += (_, _) =>
        {
            int opened = _settingsPagesOpened;
            open();
            // Lit while the page it opened is; a row that only does something
            // (checks for updates, opens a link or a dialog) is lit only
            // under the pointer, as before the click.
            if (_settingsPagesOpened != opened)
            {
                SelectSettingsRow(row);
            }
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, title);
        return row;
    }

    private Grid? _settingsSelected;

    /// <summary>Pages opened so far: how a row knows its click opened one.</summary>
    private int _settingsPagesOpened;

    /// <summary>The open section's row stays lit, as the open chat's does.</summary>
    private void SelectSettingsRow(Grid? row)
    {
        if (_settingsSelected is not null)
        {
            _settingsSelected.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
        _settingsSelected = row;
        if (row is not null)
        {
            row.Background = Res<Brush>("SubtleFillColorSecondaryBrush");
        }
    }

    private void FilterSettings(string query)
    {
        query = query.ToLowerInvariant();
        if (_settingsMeCard is not null)
        {
            _settingsMeCard.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        foreach ((FrameworkElement row, string words) in _settingsRows)
        {
            row.Visibility = query.Length == 0 || query.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(words.Contains)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    /// <summary>Where Back goes from a page opened from another page (as
    /// Account's Security); null back to the list.</summary>
    private Action? _settingsUp;
    private bool _settingsNavigatingBack;

    private Border _settingsPageAction = null!;

    /// <summary>The open page's own button, right of its title.</summary>
    private void SetPageAction(string glyph, string tip, Action action) =>
        _settingsPageAction.Child = IconButton(glyph, tip, action, 16);

    private void OpenSettingsPage(string title, Action<StackPanel> build) => OpenSettingsPage(title, build, null);

    private void OpenSettingsPage(string title, Action<StackPanel> build, Action? up)
    {
        StopSoundPreview();
        _settingsPagesOpened++;
        _settingsUp = up;
        _settingsPageAction.Child = null;
        _settingsPageTitle.Text = title;
        ReleaseCanvases(_settingsPageBody);
        _settingsPageBody.Children.Clear();
        _settingsPageBody.Spacing = 12;
        _settingsLive = false;
        _settingsBuild = build;
        build(_settingsPageBody);
        ShowSettingsHome(false);
        UpdateSettingsSide();
        Motion.DrillIn(_settingsPage, back: _settingsNavigatingBack);
    }

    /// <summary>Back a page, or to the list; <paramref name="animate"/> off
    /// when the whole section is coming in (it has its own entrance, and the
    /// list sliding inside it as well looked unsteady).</summary>
    private void CloseSettingsPage(bool animate = true)
    {
        StopSoundPreview();
        if (_settingsUp is { } up)
        {
            _settingsNavigatingBack = true;
            try
            {
                up();
            }
            finally
            {
                _settingsNavigatingBack = false;
            }
            return;
        }
        // Only a page left shows the list coming back.
        bool fromPage = _settingsPage.Visibility == Visibility.Visible;
        ShowSettingsHome(true);
        if (animate && fromPage)
        {
            Motion.DrillIn(_settingsScroll, back: true);
        }
        _profilePicture = null;
        _aboutRowText = null;
        _aboutRowEmoji = null;
        _aboutRowUntil = null;
        _usernameRow = null;
        _usernameCopyBtn = null;
        _phoneRow = null;
        _phoneCopyBtn = null;
    }

    /// <summary>The list of sections, or (false) the open section's page.</summary>
    private void ShowSettingsHome(bool home)
    {
        if (home)
        {
            SelectSettingsRow(null);
        }
        Visibility list = home ? Visibility.Visible : Visibility.Collapsed;
        _settingsHeader.Visibility = list;
        _settingsSearch.Visibility = list;
        _settingsScroll.Visibility = list;
        _settingsPage.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        UpdateSettingsSide();
    }

    /// <summary>Esc on the settings page: back from a section.</summary>
    private bool SettingsBack()
    {
        if (_settingsPage is not { Visibility: Visibility.Visible }
            || _pages.GetValueOrDefault("profile") is not { Visibility: Visibility.Visible })
        {
            return false;
        }
        CloseSettingsPage();
        return true;
    }

    // --- the sections -----------------------------------------------------------

    private void BuildGeneralSection(StackPanel body)
    {
        // Windows' own Startup apps page can switch WinZap off; then ours can't start it.
        bool blocked = Startup.Enabled && Startup.BlockedByWindows;
        if (blocked)
        {
            var warning = new InfoBar
            {
                Title = Strings.T("Windows settings"),
                Message = Strings.T("Starting WinZap when you sign in is turned off in Windows' settings. Turn it on in Settings > Apps > Startup."),
                Severity = InfoBarSeverity.Warning,
                IsOpen = true,
                IsClosable = false,
            };
            var link = new HyperlinkButton { Content = Strings.T("Windows settings: Apps > Startup"), Padding = new Thickness(0) };
            link.Click += (_, _) => _ = Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:startupapps"));
            warning.ActionButton = link;
            body.Children.Add(warning);
        }
        body.Children.Add(SectionHeader(Strings.T("Start and close")));
        bool startupOn = Startup.Enabled;
        Grid startInTrayRow = SwitchRow(
            Strings.T("Start in the system tray"),
            Strings.T("Keep WinZap hidden in the tray when it starts with Windows"),
            _settings.StartInTray,
            on =>
            {
                _settings.StartInTray = on;
                Startup.SyncTrayFlag(on);
            },
            enabled: startupOn && !blocked);
        body.Children.Add(SwitchRow(
            Strings.T("Start WinZap when you sign in"),
            "",
            startupOn,
            on =>
            {
                Startup.SetEnabled(on, _settings.StartInTray);
                bool trayEnabled = on && !blocked;
                foreach (UIElement child in startInTrayRow.Children)
                {
                    if (child is ToggleSwitch sw)
                    {
                        sw.IsEnabled = trayEnabled;
                    }
                    else if (child is FrameworkElement fe)
                    {
                        fe.Opacity = trayEnabled ? 1 : 0.5;
                    }
                }
            },
            enabled: !blocked));
        body.Children.Add(startInTrayRow);
        body.Children.Add(SwitchRow(Strings.T("Close to the tray"),
            Strings.T("Keep WinZap running after its window is closed"), _settings.CloseToTray,
            on => _settings.CloseToTray = on));
        body.Children.Add(SwitchRow(Strings.T("Efficiency mode in the background"),
            Strings.T("In the tray or minimized, WinZap uses less memory and power. Notifications and read receipts keep coming."),
            _settings.BackgroundEfficiency,
            on =>
            {
                _settings.BackgroundEfficiency = on;
                if (!on)
                {
                    LeaveBackground();
                }
            }));

        body.Children.Add(SectionHeader(Strings.T("Shortcuts and Windows integration")));
        body.Children.Add(SwitchRow(
            Strings.T("Show in Explorer \"Send to\" menu"),
            Strings.T("Right-click any file in File Explorer and choose Send to > WinZap"),
            _settings.SendToExplorer,
            on =>
            {
                _settings.SendToExplorer = on;
                string? exe = Environment.ProcessPath;
                _ = Task.Run(() =>
                {
                    bool ok = SendTo.SetEnabled(on, exe);
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (ok)
                        {
                            _settings.SendToRegisteredExe = on && exe is not null ? exe : "";
                            _settings.Save();
                        }
                        else
                        {
                            Toast(Strings.T("Could not update Explorer's Send to menu."), ToastKind.Error);
                        }
                    });
                });
            }));

        var hotkeyValue = new TextBlock
        {
            Text = _settings.GlobalHotKey.Length > 0 ? _settings.GlobalHotKey : Strings.T("Off"),
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        };
        var hotkeyLabel = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        hotkeyLabel.Children.Add(new TextBlock { Text = Strings.T("Global show/hide shortcut") });
        hotkeyLabel.Children.Add(hotkeyValue);
        var hotkeyBtn = new Button { Content = Strings.T("Change"), VerticalAlignment = VerticalAlignment.Center };
        hotkeyBtn.Click += (_, _) => _ = EditGlobalHotKeyAsync(hotkeyValue);
        var hotkeyRow = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 4, 0, 4) };
        hotkeyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hotkeyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hotkeyRow.Children.Add(hotkeyLabel);
        Grid.SetColumn(hotkeyBtn, 1);
        hotkeyRow.Children.Add(hotkeyBtn);
        body.Children.Add(hotkeyRow);

        var remindersBtn = new Button
        {
            Content = _settings.Reminders.Count > 0
                ? Strings.F($"Upcoming reminders ({_settings.Reminders.Count})")
                : Strings.T("Upcoming reminders"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        remindersBtn.Click += (_, _) => _ = ShowRemindersDialogAsync();
        body.Children.Add(remindersBtn);

        body.Children.Add(SectionHeader(Strings.T("Language")));
        var language = new ComboBox
        {
            ItemsSource = Strings.Languages.Select(choice => choice.Code.Length == 0
                ? $"{Strings.T("System default")} ({Strings.Name(Strings.SystemLanguage)})"
                : choice.Name).ToList(),
            SelectedIndex = Math.Max(0, Array.FindIndex(Strings.Languages, choice => choice.Code == _settings.Language)),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        language.SelectionChanged += (_, _) =>
        {
            _settings.Language = Strings.Languages[Math.Max(0, language.SelectedIndex)].Code;
            _settings.Save();
            Toast(Strings.T("The language changes the next time WinZap starts."), ToastKind.Info);
        };
        body.Children.Add(language);

        body.Children.Add(SectionHeader(Strings.T("Text size")));
        ComboBox size = ScaleSetting();
        size.Header = null;
        size.Margin = new Thickness(0);
        size.HorizontalAlignment = HorizontalAlignment.Stretch;
        body.Children.Add(size);
        body.Children.Add(Note(Strings.T("Use Ctrl + and Ctrl - to make everything larger or smaller, Ctrl 0 to reset.")));
    }

    private async Task EditGlobalHotKeyAsync(TextBlock valueLabel)
    {
        string pending = _settings.GlobalHotKey;
        var preview = new TextBlock
        {
            Text = pending.Length > 0 ? pending : Strings.T("Off"),
            Style = Res<Style>("SubtitleTextBlockStyle"),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var box = new Border
        {
            Padding = new Thickness(16, 14, 16, 14),
            CornerRadius = new CornerRadius(8),
            Background = Res<Brush>("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("AccentFillColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = preview,
        };
        var hint = new TextBlock
        {
            Text = Strings.T("Press a key combination with Ctrl, Alt, or Shift (for example Ctrl+Alt+W)."),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        };
        var resetBtn = new Button { Content = Strings.T("Reset to Ctrl+Alt+W") };
        var clearBtn = new Button { Content = Strings.T("Turn off") };
        resetBtn.Click += (_, _) =>
        {
            pending = HotKey.DefaultSpec;
            preview.Text = pending;
        };
        clearBtn.Click += (_, _) =>
        {
            pending = "";
            preview.Text = Strings.T("Off");
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { resetBtn, clearBtn } };
        var panel = new StackPanel { Spacing = 12, Children = { hint, box, buttons } };

        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.T("Global show/hide shortcut"),
            Content = panel,
            PrimaryButtonText = Strings.T("Save"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.KeyDown += (_, args) =>
        {
            uint mods = 0;
            if ((Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0)
            {
                mods |= HotKey.ModControl;
            }
            if ((Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Menu) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0)
            {
                mods |= HotKey.ModAlt;
            }
            if ((Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0)
            {
                mods |= HotKey.ModShift;
            }
            if (mods != 0 && HotKey.IsSupportedKey(args.Key))
            {
                args.Handled = true;
                pending = HotKey.Format(mods, args.Key);
                preview.Text = pending;
            }
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }
        bool ok = _hotKey is null || _hotKey.Apply(pending);
        if (!ok)
        {
            // Restore previous shortcut if another app already owns the new one.
            _hotKey?.Apply(_settings.GlobalHotKey);
            Toast(Strings.T("That shortcut is already in use by another app."), ToastKind.Error);
            return;
        }
        _settings.GlobalHotKey = pending;
        _settings.Save();
        valueLabel.Text = pending.Length > 0 ? pending : Strings.T("Off");
        Toast(pending.Length > 0
            ? Strings.F($"Global shortcut set to {pending}")
            : Strings.T("Global shortcut turned off."), ToastKind.Success);
    }

    private TextBlock SectionHeader(string text) => new()
    {
        Text = text,
        Style = Res<Style>("BodyStrongTextBlockStyle"),
        Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        Margin = new Thickness(0, 12, 0, 0),
    };

    /// <summary>A setting as WhatsApp lays one out: its name and what it
    /// does on the left, the switch on the right.</summary>
    private Grid SwitchRow(string title, string detail, bool on, Action<bool> changed, bool enabled = true)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Opacity = enabled ? 1 : 0.5 };
        text.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        if (detail.Length > 0)
        {
            text.Children.Add(new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, Style = Res<Style>("CaptionTextBlockStyle"), Foreground = Res<Brush>("TextFillColorSecondaryBrush") });
        }
        row.Children.Add(text);
        var toggle = new ToggleSwitch { IsOn = on, OnContent = "", OffContent = "", MinWidth = 0, IsEnabled = enabled, VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, title);
        toggle.Toggled += (_, _) =>
        {
            changed(toggle.IsOn);
            _settings.Save();
        };
        Grid.SetColumn(toggle, 1);
        row.Children.Add(toggle);
        return row;
    }

    private void BuildProfileSection(StackPanel body)
    {
        // The picture (with a camera badge and menu), then About, Name,
        // Username and Phone, each with its own way to change or copy it.
        _profilePicture = new PersonPicture
        {
            Width = 180,
            Height = 180,
            ProfilePicture = _meAvatar.ProfilePicture,
            DisplayName = _meName.Text,
            Tag = _meAvatar.Tag,
        };
        Faces.SetId(_profilePicture, _me);
        var badge = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(18),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 6, 6),
            Background = Res<Brush>("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Child = new FontIcon
            {
                Glyph = "\uE722",
                FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var avatarHost = new Grid
        {
            Width = 180,
            Height = 180,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 12, 0, 16),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        avatarHost.Children.Add(_profilePicture);
        avatarHost.Children.Add(badge);
        Cursors.Clickable(avatarHost);
        ToolTipService.SetToolTip(avatarHost, Strings.T("Profile photo"));
        avatarHost.Tapped += (_, args) =>
        {
            args.Handled = true;
            PictureMenu().ShowAt(avatarHost, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions
            {
                Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom,
            });
        };
        body.Children.Add(avatarHost);
        WantHiRes(_me, _profilePicture);

        body.Children.Add(SectionHeader(Strings.T("About")));
        body.Children.Add(AboutRow());
        body.Children.Add(SectionHeader(Strings.T("Name")));
        body.Children.Add(EditableRow(_meName.Text, 25, Strings.T("Your name"), text =>
        {
            string trimmed = text.Trim();
            if (trimmed.Length > 0)
            {
                _meName.Text = trimmed;
                _meAvatar.DisplayName = trimmed;
                if (_profilePicture is not null)
                {
                    _profilePicture.DisplayName = trimmed;
                }
                Engine.SetName(trimmed);
            }
        }, allowEmpty: false));
        body.Children.Add(Note(Strings.T("People who don't have you in their contacts see this name.")));
        // The username, as WhatsApp lists it; set from the phone, since
        // changing it changes the account for good.
        body.Children.Add(SectionHeader(Strings.T("Username")));
        _usernameRow = new TextBlock { VerticalAlignment = VerticalAlignment.Center, IsTextSelectionEnabled = true };
        var username = new Grid { ColumnSpacing = 16 };
        username.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        username.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        username.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        username.Children.Add(new TextBlock { Text = "@", FontSize = 18, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(_usernameRow, 1);
        username.Children.Add(_usernameRow);
        _usernameCopyBtn = IconButton("\uE8C8", Strings.T("Copy"), () => CopyText("@" + _meUsername), 16);
        Grid.SetColumn(_usernameCopyBtn, 2);
        username.Children.Add(_usernameCopyBtn);
        body.Children.Add(username);
        body.Children.Add(Note(Strings.T("Set or change your username in WhatsApp on your phone: Settings > Profile > Username.")));
        UsernameChanged();
        body.Children.Add(SectionHeader(Strings.T("Phone")));
        var phone = new Grid { ColumnSpacing = 16 };
        phone.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        phone.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        phone.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        phone.Children.Add(new FontIcon { Glyph = "\uE717", FontSize = 18, VerticalAlignment = VerticalAlignment.Center });
        _phoneRow = new TextBlock { VerticalAlignment = VerticalAlignment.Center, IsTextSelectionEnabled = true };
        Grid.SetColumn(_phoneRow, 1);
        phone.Children.Add(_phoneRow);
        _phoneCopyBtn = IconButton("\uE8C8", Strings.T("Copy"), () => CopyText(_meNumber.Text.Replace(" ", "")), 16);
        Grid.SetColumn(_phoneCopyBtn, 2);
        phone.Children.Add(_phoneCopyBtn);
        body.Children.Add(phone);
        PhoneChanged();
    }

    private string _meUsername = "";
    private TextBlock? _usernameRow;

    private void UsernameChanged()
    {
        if (_usernameRow is null)
        {
            return;
        }
        bool has = _meUsername.Length > 0;
        _usernameRow.Text = has ? _meUsername : Strings.T("No username");
        _usernameRow.Opacity = has ? 1 : 0.6;
        if (_usernameCopyBtn is not null)
        {
            _usernameCopyBtn.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void PhoneChanged()
    {
        if (_phoneRow is null)
        {
            return;
        }
        bool has = _meNumber.Text.Length > 0;
        _phoneRow.Text = _meNumber.Text;
        if (_phoneCopyBtn is not null)
        {
            _phoneCopyBtn.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>What clicking our picture offers, as WhatsApp's menu.</summary>
    private MenuFlyout PictureMenu()
    {
        var menu = WindowMenu();
        bool has = _meAvatar.ProfilePicture is not null;
        void Add(string glyph, string text, Action click)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += (_, _) => click();
            menu.Items.Add(item);
        }
        if (has)
        {
            Add("\uE890", Strings.T("View photo"), () => ShowFullPicture(_me, _meName.Text, _meAvatar.ProfilePicture));
        }
        Add("\uE722", Strings.T("Take photo"), () => _ = TakePictureAsync());
        Add("\uE838", Strings.T("Upload photo"), () => _ = ChangePictureAsync());
        if (has)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            Add("\uE74D", Strings.T("Remove photo"), () =>
            {
                _hiResCache.Remove(_me);
                _meAvatar.ProfilePicture = null;
                _meAvatar.Tag = null;
                if (_profilePicture is not null)
                {
                    _profilePicture.ProfilePicture = null;
                    _profilePicture.Tag = null;
                }
                _ = NavAvatarAsync("");
                Engine.SetPicture(null);
            });
        }
        return menu;
    }

    /// <summary>A value with a pencil beside it; the pencil turns it into a
    /// box, saved with Enter or the tick, left alone with Esc.</summary>
    private Grid EditableRow(string value, int maxLength, string placeholder, Action<string> save, bool allowEmpty = true)
    {
        var row = new Grid { ColumnSpacing = 8, MinHeight = 40 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var shown = new TextBlock
        {
            Text = value.Length > 0 ? value : placeholder,
            Opacity = value.Length > 0 ? 1 : 0.6,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var box = new TextBox { Text = value, MaxLength = maxLength, Visibility = Visibility.Collapsed, PlaceholderText = placeholder, TextWrapping = TextWrapping.Wrap };
        row.Children.Add(shown);
        row.Children.Add(box);
        var editGlyph = new FontIcon { Glyph = "\uE70F", FontSize = 16 };
        var button = new Button { Content = editGlyph, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(button, Strings.T("Edit"));
        Grid.SetColumn(button, 1);
        row.Children.Add(button);
        bool editing = false;
        void Edit(bool on)
        {
            editing = on;
            shown.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            box.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            editGlyph.Glyph = on ? "\uE73E" : "\uE70F";
            ToolTipService.SetToolTip(button, Strings.T(on ? "Save" : "Edit"));
            if (on)
            {
                box.Text = value;
                box.Focus(FocusState.Programmatic);
                box.SelectAll();
            }
        }
        void Save()
        {
            string trimmed = box.Text.Trim();
            if (!allowEmpty && trimmed.Length == 0)
            {
                Edit(false);
                return;
            }
            value = trimmed;
            shown.Text = value.Length > 0 ? value : placeholder;
            shown.Opacity = value.Length > 0 ? 1 : 0.6;
            save(value);
            Edit(false);
        }
        button.Click += (_, _) =>
        {
            if (editing)
            {
                Save();
            }
            else
            {
                Edit(true);
            }
        };
        box.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Enter)
            {
                args.Handled = true;
                Save();
            }
            else if (args.Key == Windows.System.VirtualKey.Escape)
            {
                args.Handled = true;
                Edit(false);
            }
        };
        return row;
    }

    /// <summary>A picture, made square (its middle) and 640 pixels across,
    /// as WhatsApp keeps profile pictures, then sent.</summary>
    private async Task ChangePictureAsync()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary, ViewMode = PickerViewMode.Thumbnail };
        foreach (string type in new[] { ".jpg", ".jpeg", ".png", ".bmp", ".webp", ".heic", ".tif", ".tiff" })
        {
            picker.FileTypeFilter.Add(type);
        }
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        StorageFile? file = await picker.PickSingleFileAsync();
        if (file is not null)
        {
            await SendPictureAsync(file);
        }
    }

    /// <summary>The middle square of a picture, at most 640 pixels across,
    /// sent as our profile picture (or a group's icon when <paramref name="groupChat"/> is set).</summary>
    private Task SendPictureAsync(StorageFile file) => SendPictureForAsync(file, groupChat: null);

    private async Task SendPictureForAsync(StorageFile file, string? groupChat)
    {
        try
        {
            using IRandomAccessStream input = await file.OpenReadAsync();
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(input);
            uint side = Math.Min(decoder.OrientedPixelWidth, decoder.OrientedPixelHeight);
            uint scaled = Math.Min(side, 640);
            string output = Path.Combine(Path.GetTempPath(), groupChat is null ? "WinZap profile picture.jpg" : $"WinZap group icon {Guid.NewGuid():N}.jpg");
            StorageFile target = await StorageFile.GetFileFromPathAsync(await CreateEmpty(output));
            using (IRandomAccessStream stream = await target.OpenAsync(FileAccessMode.ReadWrite))
            {
                // Upright first, then scaled so the short side is 640, then its middle.
                SoftwareBitmap pixels = await decoder.GetSoftwareBitmapAsync(
                    BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, new BitmapTransform(),
                    ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
                BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream);
                encoder.SetSoftwareBitmap(pixels);
                uint width = (uint)((ulong)decoder.OrientedPixelWidth * scaled / side);
                uint height = (uint)((ulong)decoder.OrientedPixelHeight * scaled / side);
                encoder.BitmapTransform.ScaledWidth = width;
                encoder.BitmapTransform.ScaledHeight = height;
                encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
                encoder.BitmapTransform.Bounds = new BitmapBounds
                {
                    X = (width - scaled) / 2,
                    Y = (height - scaled) / 2,
                    Width = scaled,
                    Height = scaled,
                };
                await encoder.FlushAsync();
            }
            if (groupChat is not null)
            {
                Engine.SetGroupPicture(groupChat, output);
            }
            else
            {
                Engine.SetPicture(output);
            }
        }
        catch (Exception error)
        {
            Toast(Strings.T("That picture couldn't be used: ") + error.Message, ToastKind.Error);
        }
    }

    private void BuildShortcutsSection(StackPanel body)
    {
        (string Keys, string What)[] shortcuts =
        [
            ("Ctrl+F", Strings.T("Search the open chat")),
            ("Ctrl+K", Strings.T("Quick switch chat")),
            ("Ctrl+N", Strings.T("New chat")),
            ("Ctrl+Tab / Ctrl+Shift+Tab", Strings.T("Next / previous chat")),
            ("Ctrl+Shift+U", Strings.T("Mark open chat unread")),
            ("Ctrl+Shift+P", Strings.T("Pin or unpin open chat")),
            ("Ctrl+B / Ctrl+I", Strings.T("Bold / italic selected text")),
            ("Ctrl+Shift+X / Ctrl+Shift+M", Strings.T("Strikethrough / monospace selected text")),
            ("Esc", Strings.T("Close what is open: the viewer, a pane, a reply, then the chat")),
            ("Enter", Strings.T("Send")),
            (Strings.T("Double-click a message"), Strings.T("Reply to it")),
            (Strings.T("Right-click a message or chat"), Strings.T("Its menu")),
            (Strings.T("Middle-click in a chat"), Strings.T("Scroll fast; move the mouse away to go faster")),
            ("← and →", Strings.T("Previous and next in the media viewer")),
            ("Ctrl+V", Strings.T("Paste a picture to send it")),
        ];
        foreach ((string keys, string what) in shortcuts)
        {
            var row = new Grid { ColumnSpacing = 16 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new TextBlock { Text = keys, Style = Res<Style>("BodyStrongTextBlockStyle"), TextWrapping = TextWrapping.Wrap });
            var text = new TextBlock { Text = what, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            body.Children.Add(row);
        }
    }

    /// <summary>The "privacy", "blocked_people", "privacy_list" and "profile_saved" events.</summary>
    private void SettingsEvent(string type, JsonElement json)
    {
        switch (type)
        {
            case "privacy":
                _privacy = json.GetProperty("settings").EnumerateArray()
                    .Select(pair => (pair[0].GetString() ?? "", pair[1].GetString() ?? ""))
                    .GroupBy(pair => pair.Item1)
                    .ToDictionary(group => group.Key, group => group.Last().Item2);
                RefreshSettingsPage();
                break;
            case "blocked_people":
                _blocked = json.GetProperty("people").EnumerateArray()
                    .Select(person => (person.GetProperty("id").GetString() ?? "", person.GetProperty("name").GetString() ?? ""))
                    .ToList();
                _blockedKnown = true;
                RefreshSettingsPage();
                break;
            case "privacy_list":
                PrivacyListArrived(json);
                break;
            case "profile_saved":
                string what = json.GetProperty("what").GetString() ?? "";
                Toast(what switch { "name" => Strings.T("Name saved."), "about" => Strings.T("About saved."), _ => Strings.T("Profile picture saved.") }, ToastKind.Success);
                if (what == "picture" && _me.Length > 0)
                {
                    _hiResCache.Remove(_me);
                    _meAvatar.Tag = null;
                    if (_profilePicture is not null)
                    {
                        _profilePicture.Tag = null;
                    }
                }
                if (_me.Length > 0)
                {
                    Engine.GetAvatar(_me);
                }
                break;
        }
    }

    /// <summary>Our own picture arrived: the Settings card's, the Profile
    /// page's and the sidebar button's follow it, upgrading both large
    /// avatars to full resolution.</summary>
    private void SettingsAvatar(string path)
    {
        if (path.Length == 0)
        {
            _meAvatar.ProfilePicture = null;
            _meAvatar.Tag = null;
            if (_profilePicture is not null)
            {
                _profilePicture.ProfilePicture = null;
                _profilePicture.Tag = null;
            }
        }
        else
        {
            if (_meAvatar.Tag as string != "hires")
            {
                _meAvatar.ProfilePicture = Pictures.Load(path, 192);
            }
            WantHiRes(_me, _meAvatar);
            if (_profilePicture is not null)
            {
                if (_profilePicture.Tag as string != "hires")
                {
                    _profilePicture.ProfilePicture = Pictures.Load(path, 320);
                }
                WantHiRes(_me, _profilePicture);
            }
        }
        _ = NavAvatarAsync(path);
    }

    /// <summary>The "Profile and settings" button shows our picture, cut
    /// round as WhatsApp's; its gear stays when there is none.</summary>
    private async Task NavAvatarAsync(string path)
    {
        if (!_navItems.TryGetValue("profile", out NavigationViewItem? item))
        {
            return;
        }
        if (path.Length == 0 || !File.Exists(path))
        {
            item.Icon = new FontIcon { Glyph = "\uE77B" };
            return;
        }
        try
        {
            CanvasDevice device = CanvasDevice.GetSharedDevice();
            using CanvasBitmap picture = await CanvasBitmap.LoadAsync(device, path);
            const float side = 64;
            using var target = new CanvasRenderTarget(device, side, side, 96);
            using (CanvasDrawingSession draw = target.CreateDrawingSession())
            {
                draw.Clear(Microsoft.UI.Colors.Transparent);
                float scale = side / (float)Math.Min(picture.Size.Width, picture.Size.Height);
                using var brush = new CanvasImageBrush(device, picture)
                {
                    Transform = System.Numerics.Matrix3x2.CreateScale(scale)
                        * System.Numerics.Matrix3x2.CreateTranslation(
                            (side - (float)picture.Size.Width * scale) / 2,
                            (side - (float)picture.Size.Height * scale) / 2),
                };
                draw.FillEllipse(side / 2, side / 2, side / 2, side / 2, brush);
            }
            using var stream = new InMemoryRandomAccessStream();
            await target.SaveAsync(stream, CanvasBitmapFileFormat.Png);
            stream.Seek(0);
            var image = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            await image.SetSourceAsync(stream);
            item.Icon = new ImageIcon { Source = image, Width = 24, Height = 24 };
        }
        catch (Exception)
        {
            // The gear, then.
        }
    }

    private static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T self)
        {
            yield return self;
        }
        if (root is Microsoft.UI.Xaml.Controls.Panel panel)
        {
            foreach (UIElement child in panel.Children)
            {
                foreach (T found in FindAll<T>(child))
                {
                    yield return found;
                }
            }
        }
    }
}

/// <summary>Starting with Windows: the per-user Run key, as installers set it.</summary>
internal static class Startup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string TrayArg = "--tray";

    private static string BuildCommand(string path, bool startInTray) =>
        startInTray ? $"\"{path}\" {TrayArg}" : $"\"{path}\"";

    private static string ExtractExePath(string command)
    {
        string trimmed = command.Trim();
        if (trimmed.StartsWith('"'))
        {
            int end = trimmed.IndexOf('"', 1);
            return end > 1 ? trimmed[1..end] : trimmed.Trim('"');
        }
        int space = trimmed.IndexOf(' ');
        return space > 0 ? trimmed[..space] : trimmed;
    }

    /// <summary>Switched off on Windows' Startup apps page: its own
    /// record of the entry starts with an odd byte (3) when off.</summary>
    public static bool BlockedByWindows
    {
        get
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run");
            return key?.GetValue("WinZap") is byte[] { Length: > 0 } state && (state[0] & 1) == 1;
        }
    }

    /// <summary>An entry left by WinZap run from elsewhere points to the
    /// installed WinZap once there is one, or to this one when the old
    /// program is gone; a copy run from the dist folder doesn't take it.</summary>
    public static void FollowMove(bool startInTray = false)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue("WinZap") is not string old || Environment.ProcessPath is not string path)
            {
                return;
            }
            string oldPath = ExtractExePath(old);
            string targetPath = !string.Equals(oldPath, path, StringComparison.OrdinalIgnoreCase)
                && (Installed(path) || !File.Exists(oldPath))
                ? path
                : oldPath;
            string wanted = BuildCommand(targetPath, startInTray);
            if (!string.Equals(old, wanted, StringComparison.OrdinalIgnoreCase))
            {
                key.SetValue("WinZap", wanted);
            }
        }
        catch (Exception)
        {
            // The registry refused: the old entry stays.
        }
    }

    private static bool Installed(string path) => path.StartsWith(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "WinZap") + Path.DirectorySeparatorChar,
        StringComparison.OrdinalIgnoreCase);

    public static bool Enabled
    {
        get
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("WinZap") is string;
        }
        set => SetEnabled(value, startInTray: false);
    }

    public static void SetEnabled(bool enabled, bool startInTray)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled && Environment.ProcessPath is string path)
            {
                key.SetValue("WinZap", BuildCommand(path, startInTray));
            }
            else
            {
                key.DeleteValue("WinZap", throwOnMissingValue: false);
            }
        }
        catch (Exception)
        {
            // The registry refused.
        }
    }

    /// <summary>Updates the --tray argument on the existing Run entry without enabling startup if it is off.</summary>
    public static void SyncTrayFlag(bool startInTray)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue("WinZap") is string old)
            {
                string exe = ExtractExePath(old);
                if (exe.Length > 0)
                {
                    key.SetValue("WinZap", BuildCommand(exe, startInTray));
                }
            }
        }
        catch (Exception)
        {
            // The registry refused.
        }
    }
}
