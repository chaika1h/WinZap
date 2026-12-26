using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// Updates (see Updater.cs): a look for a newer WinZap a little after it
/// starts and every few hours, the new installer downloaded and checked in
/// the background, and then an "Update" button beside the chat list's
/// title. Installing closes WinZap, which the installer opens again.
/// </summary>
public sealed partial class MainWindow
{
    private DispatcherTimer? _updateTimer;
    private CancellationTokenSource? _updateCancel;
    private bool _updateChecking;
    private bool _updateAsked;
    private UpdateManifest? _updateDownloading;
    private UpdateManifest? _updateReady;
    private string? _updateInstaller;
    /// <summary>When it was last looked, and this was the newest.</summary>
    private DateTime? _updateLookedAt;
    private Button? _updateButton;

    private void StartUpdates()
    {
        if (!Updater.Enabled)
        {
            return;
        }
        _ = TellFailedUpdateAsync();
        _updateCancel = new CancellationTokenSource();
        // Not while it starts up and catches up on messages.
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
        _updateTimer.Tick += (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromHours(4);
            _ = CheckForUpdatesAsync(userAsked: false);
        };
        _updateTimer.Start();
    }

    private bool _updateInstalling;

    // --- told once the window is looked at -------------------------------------

    private string? _updateNotice;

    /// <summary>Something about updates to be told, now or, with WinZap in
    /// the tray or behind other windows, when it is next in front.</summary>
    private void TellAboutUpdates(string notice)
    {
        _updateNotice = notice;
        TellUpdateNotice();
    }

    private void TellUpdateNotice()
    {
        if (_updateNotice is string notice && _windowActive && !WindowHidden)
        {
            _updateNotice = null;
            Toast(notice, ToastKind.Error);
        }
    }

    /// <summary>An update that couldn't be installed, which closed WinZap
    /// and brought the same version back: said, not left to be guessed.</summary>
    private async Task TellFailedUpdateAsync()
    {
        (string Version, string Error)? failure = await Task.Run(() =>
        {
            (string, string)? found = Updater.TakeFailure();
            Updater.CleanUp();
            return found;
        });
        if (failure is not (string version, string error))
        {
            return;
        }
        CrashLog.WriteMessage("update", $"WinZap {version} couldn't be installed: {error}");
        // Not over a window that is still coming up.
        await Task.Delay(TimeSpan.FromSeconds(3));
        if (!_quitting)
        {
            TellAboutUpdates(Strings.F($"WinZap {version} couldn't be installed. The version you had is still in place; crash.log says why."));
        }
    }

    // About the key, without being asked: every few days at most.
    private void TellAboutUpdateKey(string notice)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (Math.Abs(now - _settings.UpdateKeyToldAt) < 3 * 24 * 60 * 60)
        {
            return;
        }
        _settings.UpdateKeyToldAt = now;
        _settings.Save();
        TellAboutUpdates(notice);
    }

    /// <summary>That the key built in runs out soon; empty when it doesn't.
    /// A version published with a new key in time brings that key along.</summary>
    private static string UpdateKeyEndsSoon()
    {
        if (Updater.KeyEnds is not DateOnly day || day > DateOnly.FromDateTime(DateTime.UtcNow).AddDays(14))
        {
            return "";
        }
        string when = day.ToString("d MMMM yyyy", System.Globalization.CultureInfo.CurrentCulture);
        return Strings.F($"WinZap's update key runs out on {when}: publish a version with a new key before then.");
    }

    private void StopUpdates()
    {
        _updateTimer?.Stop();
        _updateTimer = null;
        _updateCancel?.Cancel();
        _updateCancel?.Dispose();
        _updateCancel = null;
    }

    private async Task CheckForUpdatesAsync(bool userAsked)
    {
        if (!Updater.Enabled)
        {
            if (userAsked)
            {
                Toast(Strings.T("This copy of WinZap was built without updates."), ToastKind.Info);
            }
            return;
        }
        if (_quitting)
        {
            return;
        }
        if (_updateChecking)
        {
            // The one under way answers for this one too.
            _updateAsked |= userAsked;
            if (userAsked && _updateDownloading is UpdateManifest coming)
            {
                Toast(Strings.F($"Downloading WinZap {coming.Version.ToString(3)}…"), ToastKind.Info);
            }
            return;
        }
        _updateChecking = true;
        _updateAsked = userAsked;
        SettingsChanged();
        CancellationToken cancel = _updateCancel?.Token ?? CancellationToken.None;
        try
        {
            UpdateManifest? found = await Updater.FindAsync(cancel);
            if (found is null)
            {
                string ends = UpdateKeyEndsSoon();
                _updateLookedAt = DateTime.Now;
                // The page it was asked from says so itself.
                if (_updateAsked && ends.Length == 0 && _settingsPage?.Key == SettingsIndex.About)
                {
                    return;
                }
                if (_updateAsked)
                {
                    string newest = Strings.F($"You're up to date (WinZap {Updater.Current.ToString(3)}).");
                    Toast($"{newest} {ends}".TrimEnd(), ends.Length > 0 ? ToastKind.Info : ToastKind.Success);
                }
                else if (ends.Length > 0)
                {
                    TellAboutUpdateKey(ends);
                }
                return;
            }
            if (_updateReady is UpdateManifest ready && _updateInstaller is not null && found.Version <= ready.Version)
            {
                if (_updateAsked)
                {
                    ToastUpdateReady(ready);
                }
                return;
            }
            _updateDownloading = found;
            SettingsChanged();
            if (_updateAsked)
            {
                Toast(Strings.F($"Downloading WinZap {found.Version.ToString(3)}…"), ToastKind.Info);
            }
            string installer = await Updater.DownloadAsync(found, cancel);
            if (_quitting)
            {
                return;
            }
            _updateReady = found;
            _updateInstaller = installer;
            ShowUpdateButton(found);
            ToastUpdateReady(found);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }
        catch (UpdateKeyException error)
        {
            string refused = Strings.T("GitHub no longer takes WinZap's update key (it ran out or was revoked), so WinZap can't update itself. Install the next version by hand.");
            if (_updateAsked)
            {
                Toast(refused, ToastKind.Error);
            }
            else
            {
                CrashLog.WriteMessage("update", error.Message);
                TellAboutUpdateKey(refused);
            }
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException)
        {
            // Offline, GitHub slow, the disk full: tried again in a while.
            ToastUpdateFailed();
        }
        catch (Exception error)
        {
            // A release that isn't right (its signature, its checksum): worth a look.
            CrashLog.Write("update", error);
            ToastUpdateFailed();
        }
        finally
        {
            _updateChecking = false;
            _updateDownloading = null;
            _settingsNews.Visibility = _updateReady is null ? Visibility.Collapsed : Visibility.Visible;
            SettingsChanged();
        }
    }

    private void ToastUpdateFailed()
    {
        if (_updateAsked)
        {
            Toast(
                _updateDownloading is null
                    ? Strings.T("Couldn't check for updates right now.")
                    : Strings.T("The update couldn't be downloaded. WinZap tries again later."),
                ToastKind.Info);
        }
    }

    // Wherever WinZap is (Settings too), with the button that installs it.
    private void ToastUpdateReady(UpdateManifest update) =>
        Toast(
            Strings.F($"WinZap {update.Version.ToString(3)} is ready to install."),
            ToastKind.Info,
            Strings.T("Restart"),
            () => _ = InstallUpdateAsync());

    /// <summary>The "Update" button, beside the chat list's title.</summary>
    private void ShowUpdateButton(UpdateManifest update)
    {
        if (_updateButton is null)
        {
            if (ListTitle.Parent is not FrameworkElement { Parent: Grid header })
            {
                return;
            }
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            content.Children.Add(new FontIcon { Glyph = "\uE896", FontSize = 13 });
            content.Children.Add(new TextBlock { Text = Strings.T("Update"), FontSize = 12 });
            _updateButton = new Button
            {
                Content = content,
                Height = 30,
                MinHeight = 30,
                Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(15),
                VerticalAlignment = VerticalAlignment.Center,
                Style = Res<Style>("AccentButtonStyle"),
            };
            _updateButton.Click += (_, _) => OfferUpdate();
            // Its own column after the title, before the header's buttons.
            header.ColumnDefinitions.Insert(1, new ColumnDefinition { Width = GridLength.Auto });
            foreach (UIElement child in header.Children)
            {
                if (child is FrameworkElement element && Grid.GetColumn(element) >= 1)
                {
                    Grid.SetColumn(element, Grid.GetColumn(element) + 1);
                }
            }
            Grid.SetColumn(_updateButton, 1);
            header.Children.Add(_updateButton);
        }
        string tip = Strings.F($"WinZap {update.Version.ToString(3)} is ready to install.");
        ToolTipService.SetToolTip(_updateButton, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_updateButton, tip);
        _updateButton.Visibility = Visibility.Visible;
    }

    /// <summary>From the "Update" button: what's new, and the button that
    /// installs it.</summary>
    private void OfferUpdate()
    {
        if (_updateReady is not UpdateManifest update || _updateButton is null)
        {
            return;
        }
        var panel = new StackPanel { Spacing = 10, MaxWidth = 340 };
        panel.Children.Add(new TextBlock
        {
            Text = Strings.F($"WinZap {update.Version.ToString(3)} is ready to install."),
            Style = Res<Style>("BodyStrongTextBlockStyle"),
            TextWrapping = TextWrapping.Wrap,
        });
        if (!string.IsNullOrWhiteSpace(update.Notes))
        {
            panel.Children.Add(new ScrollViewer
            {
                MaxHeight = 220,
                Content = new TextBlock
                {
                    Text = update.Notes.Trim(),
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                    Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
                },
            });
        }
        panel.Children.Add(new TextBlock
        {
            Text = Strings.T("WinZap closes for a moment and opens again by itself."),
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
        });
        var install = new Button
        {
            Content = Strings.T("Restart and update"),
            Style = Res<Style>("AccentButtonStyle"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var flyout = new Flyout { Content = panel, Placement = FlyoutPlacementMode.Bottom };
        install.Click += (_, _) =>
        {
            flyout.Hide();
            _ = InstallUpdateAsync();
        };
        panel.Children.Add(install);
        flyout.ShowAt(_updateButton);
    }

    /// <summary>Runs the checked installer (quietly: it waits for this
    /// WinZap to close, installs over it and opens the new one), then quits.</summary>
    private async Task InstallUpdateAsync()
    {
        if (_updateInstalling || _quitting || _updateReady is not UpdateManifest update || _updateInstaller is not string installer)
        {
            return;
        }
        _updateInstalling = true;
        try
        {
            // Checked again off the UI thread: the file could have changed since it was
            // downloaded. Held meanwhile, so that it can't until it runs.
            using FileStream held = File.OpenRead(installer);
            bool intact = await Task.Run(() => Updater.IsIntact(update, installer));
            if (_quitting)
            {
                return;
            }
            if (!intact)
            {
                _updateReady = null;
                _updateInstaller = null;
                if (_updateButton is not null)
                {
                    _updateButton.Visibility = Visibility.Collapsed;
                }
                Toast(Strings.T("The downloaded update was damaged; it will be downloaded again."), ToastKind.Error);
                _ = CheckForUpdatesAsync(userAsked: false);
                return;
            }
            var start = new System.Diagnostics.ProcessStartInfo(installer)
            {
                UseShellExecute = false,
                WorkingDirectory = Updater.Folder,
            };
            start.ArgumentList.Add("--silent");
            start.ArgumentList.Add("--relaunch");
            start.ArgumentList.Add("--wait-pid");
            start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            using var process = System.Diagnostics.Process.Start(start);
        }
        catch (Exception error)
        {
            CrashLog.Write("update", error);
            Toast(Strings.T("The update couldn't be started."), ToastKind.Error);
            return;
        }
        finally
        {
            _updateInstalling = false;
        }
        Quit();
    }
}
