using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// Internal Do Not Disturb mode and unlimited local pinned chats.
/// DND pauses the WhatsApp connection via Engine.Suspend() and silences all
/// notifications while keeping the local SQLite chat archive completely readable.
/// Local pins allow pinning more than WhatsApp's 3-chat server limit on this PC.
/// </summary>
public sealed partial class MainWindow
{
    private const int WhatsAppPinLimit = 3;

    private Border? _dndBar;

    private void BuildDndBar()
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        row.Children.Add(new FontIcon
        {
            Glyph = "\uE708",
            FontSize = 14,
            Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var label = new TextBlock
        {
            Text = Strings.T("Do Not Disturb — paused"),
            Style = Res<Style>("CaptionTextBlockStyle"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(label, 1);
        row.Children.Add(label);

        var resume = new Button
        {
            Content = Strings.T("Resume"),
            Padding = new Thickness(10, 3, 10, 4),
            FontSize = 12,
            CornerRadius = new CornerRadius(12),
            VerticalAlignment = VerticalAlignment.Center,
        };
        resume.Click += (_, _) => SetDndMode(false);
        Grid.SetColumn(resume, 2);
        row.Children.Add(resume);

        _dndBar = new Border
        {
            Margin = new Thickness(12, 0, 12, 6),
            Padding = new Thickness(12, 6, 8, 6),
            CornerRadius = new CornerRadius(8),
            Background = Res<Brush>("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = row,
        };
        InsertListRow(Grid.GetRow(_searchField) + 1, _dndBar);
        Theme.Changed += UpdateDndUi;
        UpdateDndUi();
    }

    /// <summary>A call ended that was let go on with: the pause begins.</summary>
    private void PauseAfterCall()
    {
        if (_settings.DndMode && _callWindow is null or { Ended: true })
        {
            _networkReconnectTimer?.Stop();
            Engine.Suspend();
        }
    }

    private void Dnd_Click(object sender, RoutedEventArgs e) => ToggleDndMode();

    private void ToggleDndMode()
    {
        if (_locked)
        {
            return;
        }
        SetDndMode(!_settings.DndMode);
    }

    private void SetDndMode(bool enabled)
    {
        if (_settings.DndMode == enabled)
        {
            UpdateDndUi();
            return;
        }
        _settings.DndMode = enabled;
        _settings.Save();
        UpdateDndUi();
        UpdateTrayStatus();
        if (enabled)
        {
            _networkReconnectTimer?.Stop();
            if (_callWindow is { Ended: false, Ringing: true } ringing)
            {
                // Without a connection nobody would say that they gave up.
                StopTone();
                ringing.Dismiss();
            }
            if (_callWindow is { Ended: false })
            {
                // One being spoken in goes on, and the connection with it.
                return;
            }
            Engine.Suspend();
            if (AppWindow is not null && AppWindow.IsVisible)
            {
                Toast(Strings.T("Do Not Disturb on — connection paused"), ToastKind.Info);
            }
        }
        else
        {
            Engine.Reconnect(force: true);
            if (AppWindow is not null && AppWindow.IsVisible)
            {
                Toast(Strings.T("Do Not Disturb off — reconnecting"), ToastKind.Info);
            }
        }
    }

    private void UpdateDndUi()
    {
        bool on = _settings.DndMode;
        if (_dndBar is not null)
        {
            _dndBar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
        if (DndButton is not null)
        {
            if (DndButton.IsChecked != on)
            {
                DndButton.IsChecked = on;
            }
            string tip = on ? Strings.T("Do Not Disturb is on (click to resume)") : Strings.T("Do Not Disturb");
            ToolTipService.SetToolTip(DndButton, tip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(DndButton, tip);
        }
        if (on)
        {
            ConnectionText.Text = Strings.T("Do Not Disturb");
            ConnectionText.Visibility = Visibility.Visible;
        }
        else if (_engineConnected)
        {
            ConnectionText.Text = "";
            ConnectionText.Visibility = Visibility.Collapsed;
        }
    }

    private void ClearDndAndPinsOnLogout()
    {
        bool changed = false;
        if (_settings.DndMode)
        {
            _settings.DndMode = false;
            changed = true;
        }
        if (_settings.LocalPins.Count > 0)
        {
            _settings.LocalPins.Clear();
            changed = true;
        }
        if (changed)
        {
            _settings.Save();
        }
        UpdateDndUi();
    }

    // --- unlimited local pinned chats ----------------------------------------

    /// <summary>Applies saved local pins to the chat list, dropping any that are
    /// now server-pinned on WhatsApp to avoid duplicates.</summary>
    private void ApplyLocalPins()
    {
        bool changed = false;
        foreach (ChatItem chat in _allChats)
        {
            if (chat.ServerPinned && _settings.LocalPins.Remove(chat.Id))
            {
                changed = true;
            }
            chat.LocalPinned = !chat.ServerPinned && _settings.LocalPins.ContainsKey(chat.Id);
        }
        if (changed)
        {
            _settings.Save();
        }
    }

    /// <summary>Pins or unpins a chat: uses WhatsApp's synced pin up to the 3-chat
    /// server limit, and seamlessly pins locally beyond 3 so there is no cap.</summary>
    private void TogglePinChat(ChatItem chat, bool? desiredPin = null)
    {
        bool pin = desiredPin ?? !chat.Pinned;
        if (!pin)
        {
            if (chat.LocalPinned)
            {
                _settings.LocalPins.Remove(chat.Id);
                chat.LocalPinned = false;
                _settings.Save();
                ApplyChatFilter();
                ScheduleJumpListRefresh();
            }
            if (chat.ServerPinned)
            {
                Engine.PinChat(chat.Id, false);
            }
            return;
        }
        if (chat.Pinned)
        {
            return;
        }
        int serverPinned = _allChats.Count(c => c.ServerPinned && !c.Archived && !c.Locked);
        if (serverPinned < WhatsAppPinLimit)
        {
            Engine.PinChat(chat.Id, true);
        }
        else
        {
            _settings.LocalPins[chat.Id] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            chat.LocalPinned = true;
            _settings.Save();
            ApplyChatFilter();
            ScheduleJumpListRefresh();
            Toast(Strings.T("Pinned locally (WhatsApp syncs up to 3 chats)"), ToastKind.Info);
        }
    }
}
