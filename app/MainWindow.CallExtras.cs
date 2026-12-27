using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using AutomationProperties = Microsoft.UI.Xaml.Automation.AutomationProperties;

namespace WinZap;

/// <summary>
/// The Calls section's small windows: a call link (voice or video, to copy,
/// send or join, with approval or without), and that calls are scheduled on
/// the phone.
/// </summary>
public sealed partial class MainWindow
{
    private const string CaretShape = "M7 10l5 5 5-5z";

    // --- a call link ------------------------------------------------------------

    /// <summary>The open dialog's link kind, and what fills it in when the
    /// engine's "call_link" event comes.</summary>
    private string? _linkMediaAsked;
    private Action<string, string>? _linkArrived;

    private void ShowCallLinkDialog() => ShowCallLinkDialogFor(null);

    /// <summary>A call link; <paramref name="sendTo"/>: the group whose menu
    /// asked for it, where Send puts the link (else a chat is picked).</summary>
    private async void ShowCallLinkDialogFor(string? sendTo)
    {
        if (!_online)
        {
            Toast(Strings.T("Not connected. Try again once WinZap is online."), ToastKind.Error);
            return;
        }
        string media = "audio", url = "";
        // None could be made: Copy is Try again then.
        bool failed = false;
        ContentDialog dialog = null!;
        Brush? second = Res<Brush>("TextFillColorSecondaryBrush");

        TextBlock linkText = InfoPieces.Words("", 13.5);
        TextBlock copyWords = InfoPieces.Words(Strings.T("Copy"), 13);
        Button copy = InfoPieces.Quiet(copyWords, 28, Strings.T("Copy link"), () => { });
        copy.Padding = new Thickness(10, 0, 10, 0);
        Grid linkRow = InfoPieces.Columns(10, (FluentIcons.Make(FluentIcons.Link, 17, second), false), (linkText, true), (copy, false));
        linkRow.Padding = new Thickness(11, 0, 5, 0);
        var link = new Border
        {
            Height = 40,
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Background = PanelSearch.Ground,
            BorderBrush = PanelSearch.Line,
            Child = linkRow,
        };
        // Copied: said in the button for a moment.
        var said = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
        said.Tick += (_, _) =>
        {
            said.Stop();
            copyWords.Text = Strings.T("Copy");
        };
        copy.Click += (_, _) =>
        {
            if (failed)
            {
                Ask();
                return;
            }
            CopyText(url);
            copyWords.Text = Strings.T("Copied");
            Motion.FadeIn(copyWords, 0.3);
            said.Stop();
            said.Start();
        };

        TextBlock ask = InfoPieces.Words(Strings.T("Require approval to join"), 14);
        TextBlock always = InfoPieces.Words(Strings.T("People who don't have WhatsApp always need approval to join."), 12.5, second: true);
        always.TextWrapping = TextWrapping.Wrap;
        var approval = new ToggleSwitch { OnContent = "", OffContent = "", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(approval, ask.Text);
        Grid approve = InfoPieces.TwoEnds(16, new StackPanel { Spacing = 1, Children = { ask, always } }, approval);

        TextBlock told = InfoPieces.Words(Strings.T("Anyone who opens the link can join the call and see your name and picture."), 12.5, second: true);
        told.TextWrapping = TextWrapping.Wrap;
        Grid us = InfoPieces.Columns(12, (Faces.Make(_me, _meName.Text, 32, _meAvatar.ProfilePicture), false), (told, true));
        us.Padding = new Thickness(12, 10, 12, 10);
        us.CornerRadius = new CornerRadius(7);
        us.Background = Res<Brush>("SubtleFillColorSecondaryBrush");

        void Failed(bool now)
        {
            failed = now;
            said.Stop();
            copyWords.Text = Strings.T(now ? "Try again" : "Copy");
            string does = Strings.T(now ? "Try again" : "Copy link");
            ToolTipService.SetToolTip(copy, does);
            AutomationProperties.SetName(copy, does);
        }
        void Ask()
        {
            url = "";
            Failed(false);
            linkText.Text = Strings.T("Creating link…");
            linkText.Foreground = second;
            Ready(false);
            _linkMediaAsked = media;
            Engine.CreateCallLink(media);
        }
        var kind = new SlidePick(Strings.T("Call link"),
            new[] { (FluentIcons.Call, Strings.T("Voice")), (FluentIcons.Video, Strings.T("Video", "call")) },
            which =>
            {
                media = which == 1 ? "video" : "audio";
                Ask();
            });
        dialog = HeadedDialog.Make(Content.XamlRoot, Strings.T("Call link"),
            new StackPanel { Spacing = 14, Children = { kind.View, link, approve, us } });
        dialog.PrimaryButtonText = Strings.T("Join call");
        dialog.SecondaryButtonText = sendTo is null ? Strings.T("Send") : Strings.T("Send to this group");
        dialog.DefaultButton = ContentDialogButton.Secondary;
        dialog.Opened += (_, _) => kind.Focus();
        void Ready(bool ready) => dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = copy.IsEnabled = ready;
        _linkArrived = (made, _) =>
        {
            if (made.Length == 0)
            {
                linkText.Text = Strings.T("Couldn't create a call link");
                Failed(true);
                copy.IsEnabled = true;
                return;
            }
            url = made;
            // Its start is the same for them all: without it, more of it is seen.
            linkText.Text = made.Replace("https://", "", StringComparison.Ordinal);
            linkText.Foreground = Res<Brush>("TextFillColorPrimaryBrush");
            Motion.FadeIn(linkText);
            Ready(true);
        };
        Ask();
        ContentDialogResult answer = await HeadedDialog.AskAsync(dialog);
        said.Stop();
        _linkArrived = null;
        _linkMediaAsked = null;
        if (url.Length == 0)
        {
            return;
        }
        if (answer == ContentDialogResult.Primary)
        {
            JoinCallLink(url, media, approval.IsOn);
        }
        else if (answer == ContentDialogResult.Secondary)
        {
            await SendCallLinkAsync(url, sendTo);
        }
    }

    private async Task SendCallLinkAsync(string url, string? sendTo)
    {
        List<string>? chats = sendTo is not null
            ? [sendTo]
            : await PickChatsAsync(Strings.T("Send link"), count => count > 1 ? Strings.F($"Send to {count} chats") : Strings.T("Send"));
        if (chats is null)
        {
            return;
        }
        foreach (string chat in chats)
        {
            Engine.SendText(chat, url);
        }
        Toast(Strings.T("Link sent"), ToastKind.Success);
    }

    /// <summary>The "call_link" event: the link made for the open dialog.</summary>
    private void CallLinkArrived(JsonElement json)
    {
        string media = json.GetProperty("media").GetString() ?? "";
        if (_linkArrived is null || (media.Length > 0 && media != _linkMediaAsked))
        {
            return;
        }
        _linkArrived(json.GetProperty("url").GetString() ?? "", json.GetProperty("error").GetString() ?? "");
    }

    /// <summary>Joins a link's call, in a call window of its own; a video
    /// link's with our camera off, till it is turned on there.</summary>
    private void JoinCallLink(string url, string media, bool approval)
    {
        if (_callWindow is { Ended: false } open)
        {
            open.Open(activate: true);
            Toast(Strings.T("You're already in a call."));
            return;
        }
        if (media == "video" && !_settings.VideoCodec)
        {
            _ = WithVideoCodecAsync(() => JoinCallLink(url, media, approval));
            return;
        }
        OpenCallWindow(url, "", Strings.T("Call link"), incoming: false, video: media == "video");
        Engine.JoinCallLink(url, media, approval, _settings.Microphone, _settings.Speaker);
    }

    // --- Schedule call ------------------------------------------------------------

    /// <summary>Calls are scheduled on the phone: said in a small box by the
    /// button, a click anywhere else puts it away.</summary>
    private static void ShowScheduleNote(FrameworkElement at, FlyoutPlacementMode where)
    {
        var mark = new Grid { Width = 40, Height = 40, VerticalAlignment = VerticalAlignment.Top };
        mark.Children.Add(new Ellipse { Fill = Theme.Brush("AccentFillColorDefaultBrush"), Opacity = 0.14 });
        FrameworkElement icon = FluentIcons.Make(FluentIcons.CalendarPhone, 20, Theme.Brush("AccentTextFillColorPrimaryBrush"));
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        mark.Children.Add(icon);

        TextBlock title = InfoPieces.Words(Strings.T("Calls are scheduled on your phone"), 14, strong: true);
        TextBlock how = InfoPieces.Words(Strings.T("Open WhatsApp on your phone to schedule one. It will show up here too, in the chat you send it to."), 13, second: true);
        title.TextWrapping = how.TextWrapping = TextWrapping.Wrap;
        how.LineHeight = 18;
        var words = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Children = { title, how } };
        Grid.SetColumn(words, 1);

        var box = new Grid { Width = 316, ColumnSpacing = 14 };
        box.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        box.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        box.Children.Add(mark);
        box.Children.Add(words);
        new Flyout { Content = box, Placement = where, FlyoutPresenterStyle = PanelSurface(8, 16) }.ShowAt(at);
    }
}
