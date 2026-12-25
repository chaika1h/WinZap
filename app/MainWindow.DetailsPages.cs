using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// Pages inside the info pane, opened from its rows as WhatsApp opens them:
/// Notification settings and Disappearing messages. The header's button
/// turns into a back arrow; it (or Esc) goes back to the info.
/// </summary>
public sealed partial class MainWindow
{
    private ChatItem? _detailsChat;
    private bool _detailsPageOpen;

    /// <summary>Each chat's disappearing messages, seconds (0 off): from its
    /// info, and from changes since, which win over an older info.</summary>
    private readonly Dictionary<string, uint> _ephemeral = new();
    private readonly Dictionary<string, uint> _ephemeralChanged = new();
    private TextBlock? _disappearingValue;

    private static readonly (string Label, uint Seconds)[] Timers =
    [
        (Strings.T("Off"), 0),
        (Strings.T("24 hours"), 24 * 60 * 60),
        (Strings.T("7 days"), 7 * 24 * 60 * 60),
        (Strings.T("90 days"), 90 * 24 * 60 * 60),
    ];

    private static string DisappearingText(uint seconds) => seconds switch
    {
        0 => Strings.T("Off"),
        _ when Timers.Any(timer => timer.Seconds == seconds) => Timers.First(timer => timer.Seconds == seconds).Label,
        >= 86_400 => Strings.F($"{seconds / 86_400} days"),
        _ => Strings.F($"{Math.Max(1, seconds / 3600)} hours"),
    };

    /// <summary>The info as it was when one of its pages took its place.</summary>
    private InfoSpot? _infoSpot;

    /// <summary>A page in place of the info, with a back arrow.</summary>
    private void ShowDetailsPage(string title, Action<StackPanel> build)
    {
        CancelReveal();
        if (!_detailsPageOpen)
        {
            _infoSpot = InfoSpotNow();
        }
        _detailsPageOpen = true;
        _detailsTitle.Text = title;
        HeadFor(page: true);
        LetGoOfInfo();
        _detailsBody.Children.Clear();
        _detailsBody.Spacing = 12;
        _detailsShown = null;
        build(_detailsBody);
        UpdateDetailsClose();
        _detailsScroll.ChangeView(null, 0, null, true);
        _detailsDrillDirection = 1;
        RevealDetails();
    }

    private void CloseDetailsPage()
    {
        _detailsPageOpen = false;
        InfoSpot? spot = _infoSpot;
        _infoSpot = null;
        if (spot is not null)
        {
            InfoBackTo(spot);
        }
    }

    // --- Notification settings -------------------------------------------------

    private void ShowNotificationsPage(string chat, bool muted) => ShowDetailsPage(Strings.T("Notification settings"), body =>
    {
        body.Children.Add(PageHeading(Strings.T("Messages")));
        // Mute: turned on, WhatsApp's dialog asks for how long.
        body.Children.Add(CardRow("", Strings.T("Mute notifications"), null, MuteSwitch(chat, muted)));
        body.Children.Add(Hint(Strings.T("Muted chats don't notify you. Turn this off to hear from them again.")));

        body.Children.Add(PageHeading(Strings.T("Notification sound")));
        string[] sounds = [Strings.T("Default"), Strings.T("None")];
        var sound = new ComboBox
        {
            ItemsSource = sounds.ToList(),
            SelectedIndex = _settings.SilentChats.Contains(chat) ? 1 : 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        sound.SelectionChanged += (_, _) =>
        {
            _settings.SilentChats.Remove(chat);
            if (sound.SelectedIndex == 1)
            {
                _settings.SilentChats.Add(chat);
            }
            _settings.Save();
        };
        body.Children.Add(sound);
        body.Children.Add(Hint(Strings.T("Windows' own notification sound plays unless this is None, or sounds are off in Settings > Notifications.")));
    });

    private TextBlock PageHeading(string text) => new()
    {
        Text = text,
        Style = Res<Style>("BodyStrongTextBlockStyle"),
        Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        Margin = new Thickness(0, 12, 0, 0),
    };

    // --- Disappearing messages -------------------------------------------------

    private void ShowDisappearingPage(string chat) => ShowDetailsPage(Strings.T("Disappearing messages"), body =>
    {
        // A picture, as WhatsApp's page has: the timer on an accent disc.
        var disc = new Border
        {
            Width = 112,
            Height = 112,
            CornerRadius = new CornerRadius(56),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 16, 0, 8),
            Background = Res<Brush>("AccentFillColorDefaultBrush"),
            Child = new FontIcon { Glyph = "", FontSize = 52, Foreground = Res<Brush>("TextOnAccentFillColorPrimaryBrush") },
        };
        body.Children.Add(disc);
        body.Children.Add(new TextBlock
        {
            Text = Strings.T("Make messages in this chat disappear"),
            Style = Res<Style>("BodyStrongTextBlockStyle"),
            TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(new TextBlock
        {
            Text = Strings.T("For more privacy and storage, all new messages will disappear from this chat for everyone after the selected duration, except when kept. Anyone in the chat can change this setting."),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        });
        uint current = _ephemeralChanged.TryGetValue(chat, out uint changed) ? changed : _ephemeral.GetValueOrDefault(chat);
        var choices = new RadioButtons { Margin = new Thickness(0, 8, 0, 0) };
        foreach ((string label, uint seconds) in Timers)
        {
            choices.Items.Add(new RadioButton { Content = label, Tag = seconds, MinHeight = 44 });
        }
        choices.SelectedIndex = Math.Max(0, Array.FindIndex(Timers, timer => timer.Seconds == current));
        choices.SelectionChanged += (_, _) =>
        {
            if (choices.SelectedItem is RadioButton { Tag: uint seconds } && seconds != current)
            {
                current = seconds;
                Engine.SetDisappearing(chat, seconds);
            }
        };
        body.Children.Add(choices);
        // As WhatsApp's page ends: where the timer for new chats is set.
        TextBlock footer = Hint("");
        footer.Margin = new Thickness(0, 8, 0, 0);
        string[] around = Strings.T("You can update your {0} in Settings.").Split("{0}");
        var link = new Hyperlink { UnderlineStyle = UnderlineStyle.None, Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush") };
        link.Inlines.Add(new Run { Text = Strings.T("default message timer") });
        link.Click += (_, _) =>
        {
            Engine.GetPrivacy();
            Select("profile");
            ShowPage("profile");
            OpenPrivacyPage(Strings.T("Default message timer"), BuildTimerPage);
        };
        footer.Inlines.Add(new Run { Text = around[0] });
        footer.Inlines.Add(link);
        footer.Inlines.Add(new Run { Text = around.Length > 1 ? around[1] : "" });
        body.Children.Add(footer);
    });

    /// <summary>A chat's "turned on disappearing messages" line, clicked: its
    /// info, at the page that changes the timer.</summary>
    private void ChangeTimerFromNotice(string chat)
    {
        if (_allChats.FirstOrDefault(candidate => candidate.Id == chat) is not ChatItem item)
        {
            return;
        }
        // Known from the chat list before the info has come.
        if (!_ephemeral.ContainsKey(chat))
        {
            _ephemeral[chat] = item.Ephemeral;
        }
        ShowDetails(item);
        ShowDisappearingPage(chat);
    }

    /// <summary>The "disappearing" event: changed here, on the phone, or by
    /// someone in the chat.</summary>
    private void DisappearingArrived(JsonElement json)
    {
        string chat = json.GetProperty("chat").GetString() ?? "";
        uint seconds = json.GetProperty("seconds").GetUInt32();
        bool was = _ephemeralChanged.TryGetValue(chat, out uint before) ? before > 0 : _ephemeral.GetValueOrDefault(chat) > 0;
        _ephemeralChanged[chat] = seconds;
        if (chat == _detailsFor && _disappearingValue is not null && !_detailsPageOpen)
        {
            _disappearingValue.Text = DisappearingText(seconds);
        }
        if (chat == _open?.Id && (seconds > 0) != was)
        {
            Toast(seconds > 0 ? Strings.F($"Disappearing messages turned on: {DisappearingText(seconds)}") : Strings.T("Disappearing messages turned off"),
                ToastKind.Info);
        }
    }
}
