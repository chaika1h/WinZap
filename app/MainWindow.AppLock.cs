using System.Security.Cryptography;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;

namespace WinZap;

/// <summary>
/// App lock, as WhatsApp's: a password locks WinZap instead of logging out.
/// It locks when WinZap starts, from the chats' menu or Ctrl+Alt+L, and by
/// itself after a while away; no notifications show while it is locked.
/// </summary>
public sealed partial class MainWindow
{
    private Grid? _lockScreen;
    private bool _locked;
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
        ShutLockedChats();
        _lockScreen ??= BuildLockScreen();
        if (!Root.Children.Contains(_lockScreen))
        {
            Root.Children.Add(_lockScreen);
        }
        _lockScreen.Visibility = Visibility.Visible;
        SyncMicaOverlayBackdrop();
        if (FindAll<PasswordBox>(_lockScreen).FirstOrDefault() is PasswordBox box)
        {
            box.Password = "";
            DispatcherQueue.TryEnqueue(() => box.Focus(FocusState.Programmatic));
        }
    }

    private void UnlockApp()
    {
        _locked = false;
        _lastActiveMs = Environment.TickCount64;
        if (_lockScreen is not null)
        {
            _lockScreen.Visibility = Visibility.Collapsed;
        }
        SyncMicaOverlayBackdrop();
        CheckDueReminders();
    }

    private Grid BuildLockScreen()
    {
        var screen = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        Grid.SetRowSpan(screen, 99);
        Grid.SetColumnSpan(screen, 99);
        Canvas.SetZIndex(screen, 1000);
        var panel = new StackPanel { Spacing = 14, Width = 320, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(LockArt());
        panel.Children.Add(new TextBlock
        {
            Text = Strings.T("WinZap is locked"),
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        panel.Children.Add(new TextBlock
        {
            Text = Strings.T("Enter your password to unlock"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        });
        var password = new PasswordBox { PlaceholderText = Strings.T("Password") };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(password, Strings.T("Password"));
        var wrong = new TextBlock
        {
            Text = Strings.T("Incorrect password. Try again."),
            Foreground = Res<Brush>("SystemFillColorCriticalBrush"),
            Style = Res<Style>("CaptionTextBlockStyle"),
            Visibility = Visibility.Collapsed,
        };
        var unlock = new Button
        {
            Content = Strings.T("Unlock"),
            Style = Res<Style>("AccentButtonStyle"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 40,
            CornerRadius = new CornerRadius(20),
        };
        void Try()
        {
            if (PasswordMatches(password.Password))
            {
                wrong.Visibility = Visibility.Collapsed;
                password.Password = "";
                UnlockApp();
            }
            else
            {
                wrong.Visibility = Visibility.Visible;
                password.SelectAll();
            }
        }
        unlock.Click += (_, _) => Try();
        password.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter)
            {
                Try();
                args.Handled = true;
            }
        };
        panel.Children.Add(password);
        panel.Children.Add(wrong);
        panel.Children.Add(unlock);
        var logout = new HyperlinkButton { Content = Strings.T("Forgot your password? Log out"), HorizontalAlignment = HorizontalAlignment.Center };
        logout.Click += (_, _) => Logout_Click(this, new RoutedEventArgs());
        panel.Children.Add(logout);
        var card = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(32, 28, 32, 24),
            CornerRadius = new CornerRadius(12),
            Background = Res<Brush>("LayerFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = panel,
        };
        screen.Children.Add(card);
        return screen;
    }

    /// <summary>The logo with a padlock beside it, as WhatsApp's page has.</summary>
    private FrameworkElement LockArt()
    {
        var art = new Grid { Width = 112, Height = 80, HorizontalAlignment = HorizontalAlignment.Center };
        art.Children.Add(new Image
        {
            Source = new BitmapImage(new Uri(AssetPath("WinZap-256.png"))),
            Width = 72,
            Height = 72,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var lockBadge = new Border
        {
            Width = 40,
            Height = 40,
            CornerRadius = new CornerRadius(10),
            Background = Res<Brush>("AccentFillColorDefaultBrush"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = new FontIcon { Glyph = "", FontSize = 20, Foreground = Res<Brush>("TextOnAccentFillColorPrimaryBrush") },
        };
        art.Children.Add(lockBadge);
        return art;
    }

    // --- the settings page ------------------------------------------------------

    private void BuildAppLockPage(StackPanel body)
    {
        body.Spacing = 0;
        var art = LockArt();
        art.Margin = new Thickness(0, 8, 0, 20);
        body.Children.Add(art);
        body.Children.Add(new TextBlock
        {
            Text = Strings.T("Lock with a password"),
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(12, 0, 12, 8),
        });
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 12, 16), Foreground = Res<Brush>("TextFillColorSecondaryBrush") };
        text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = Strings.T("You can lock WinZap instead of logging out. This makes it easier to access again later. ") });
        var link = new Microsoft.UI.Xaml.Documents.Hyperlink { NavigateUri = new Uri(AppLockHelp), UnderlineStyle = Microsoft.UI.Xaml.Documents.UnderlineStyle.None };
        link.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = Strings.T("Learn more"), FontWeight = FontWeights.SemiBold });
        text.Inlines.Add(link);
        body.Children.Add(text);
        body.Children.Add(new Border { Height = 1, Margin = new Thickness(12, 0, 12, 8), Background = Res<Brush>("DividerStrokeColorDefaultBrush") });

        Grid enable = PrivacySwitch(Strings.T("Enable app lock"), "", null, AppLockOn, _ => { });
        var toggle = FindAll<ToggleSwitch>(enable).First();
        bool settingBack = false;
        toggle.Toggled += async (_, _) =>
        {
            if (settingBack)
            {
                settingBack = false;
                return;
            }
            bool done = toggle.IsOn ? await SetLockPasswordAsync() : await TurnOffLockAsync();
            if (!done)
            {
                settingBack = true;
                toggle.IsOn = !toggle.IsOn;
                return;
            }
            UpdateLockMenu();
            RefreshAppLockPage();
        };
        body.Children.Add(enable);
        if (AppLockOn)
        {
            var after = new ComboBox
            {
                Header = Strings.T("Lock automatically"),
                ItemsSource = LockAfter.Select(choice => choice.Label).ToList(),
                SelectedIndex = Math.Max(0, Array.FindIndex(LockAfter, choice => choice.Minutes == _settings.AppLockMinutes)),
                MinWidth = 220,
                Margin = new Thickness(12, 8, 12, 0),
            };
            after.SelectionChanged += (_, _) =>
            {
                _settings.AppLockMinutes = LockAfter[Math.Max(0, after.SelectedIndex)].Minutes;
                _settings.Save();
            };
            body.Children.Add(after);
            var change = new HyperlinkButton { Content = Strings.T("Change password"), Margin = new Thickness(4, 8, 0, 0) };
            change.Click += async (_, _) =>
            {
                if (await CheckPasswordAsync("Change password"))
                {
                    await SetLockPasswordAsync();
                }
            };
            body.Children.Add(change);
        }
        body.Children.Add(PrivacyNote(Strings.T("When app lock is enabled you can lock WinZap from the Chats menu, or with Ctrl+Alt+L.")));
        body.Children.Add(PrivacyNote(Strings.T("You won't get notifications when WinZap is locked. App lock will reset if you log out.")));
    }

    private void RefreshAppLockPage()
    {
        if (_settingsPage.Visibility == Visibility.Visible && _settingsPageTitle.Text == Strings.T("App lock"))
        {
            _settingsPageBody.Children.Clear();
            BuildAppLockPage(_settingsPageBody);
        }
    }

    /// <summary>A new password, typed twice: 6 to 128 characters, as WhatsApp asks.</summary>
    private async Task<bool> SetLockPasswordAsync()
    {
        var first = new PasswordBox { Header = Strings.T("Password"), PlaceholderText = Strings.T("At least 6 characters") };
        var second = new PasswordBox { Header = Strings.T("Confirm password") };
        var problem = new TextBlock { Style = Res<Style>("CaptionTextBlockStyle"), Foreground = Res<Brush>("TextFillColorSecondaryBrush"), TextWrapping = TextWrapping.Wrap };
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.T("Create a password"),
            Content = new StackPanel { Spacing = 12, Width = 340, Children = { first, second, problem } },
            PrimaryButtonText = Strings.T("OK"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        void Check()
        {
            string password = first.Password;
            string? why = password.Length < 6 ? Strings.T("Use at least 6 characters.")
                : password.Length > 128 ? Strings.T("Use at most 128 characters.")
                : second.Password.Length > 0 && second.Password != password ? Strings.T("The passwords don't match.")
                : null;
            problem.Text = password.Length == 0 ? Strings.T("You'll need it to unlock WinZap. If you forget it, you'll have to log out.") : why ?? "";
            dialog.IsPrimaryButtonEnabled = why is null && second.Password == password;
        }
        first.PasswordChanged += (_, _) => Check();
        second.PasswordChanged += (_, _) => Check();
        Check();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return false;
        }
        _settings.AppLockHash = HashPassword(first.Password);
        _settings.Save();
        Toast(Strings.T("App lock is on."), ToastKind.Success);
        return true;
    }

    private async Task<bool> TurnOffLockAsync()
    {
        if (!await CheckPasswordAsync(Strings.T("Turn off app lock")))
        {
            return false;
        }
        _settings.AppLockHash = "";
        _settings.Save();
        return true;
    }

    private async Task<bool> CheckPasswordAsync(string title)
    {
        var box = new PasswordBox { Header = Strings.T("Enter your password") };
        var wrong = new TextBlock { Text = Strings.T("Incorrect password."), Foreground = Res<Brush>("SystemFillColorCriticalBrush"), Visibility = Visibility.Collapsed };
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = title,
            Content = new StackPanel { Spacing = 8, Width = 320, Children = { box, wrong } },
            PrimaryButtonText = Strings.T("OK"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (!PasswordMatches(box.Password))
            {
                wrong.Visibility = Visibility.Visible;
                args.Cancel = true;
            }
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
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
            byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, 200_000, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(hash, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
