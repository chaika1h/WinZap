using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// Cisco's OpenH264, which makes and reads a video call's picture. It isn't in
/// WinZap: the engine downloads it from Cisco, once, and Settings can turn it
/// off, with the words and the terms Cisco asks to be shown there.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The words its terms ask for where it is turned on and off, as
    /// they are there: never translated.</summary>
    private const string VideoCodecCredit = "OpenH264 Video Codec provided by Cisco Systems, Inc.";

    /// <summary>How it stands with it, as the engine last said: "off",
    /// "getting", "ready" or "failed" (it is tried again); "" till then.</summary>
    private string _videoCodec = "";

    /// <summary>What the window of the call under way was last told of it.</summary>
    private string _videoCodecTold = "";
    private bool _callHasVideo;

    /// <summary>Settings' line about it, while there is one.</summary>
    private Action? _videoCodecSaid;

    /// <summary>The "video_codec" event.</summary>
    private void VideoCodecArrived(JsonElement json)
    {
        _videoCodec = json.GetProperty("state").GetString() ?? "";
        _videoCodecSaid?.Invoke();
        TellOfVideoCodec();
    }

    /// <summary>Why a video call has no picture yet, in its window.</summary>
    private void TellOfVideoCodec()
    {
        string now = _callHasVideo ? _videoCodec : "";
        if (_callWindow is not { Ended: false, Ringing: false } window || now == _videoCodecTold)
        {
            return;
        }
        bool failed = _videoCodecTold == "failed";
        _videoCodecTold = now;
        switch (now)
        {
            case "getting":
                window.Notice(Strings.T("Downloading what video calls need. The picture starts by itself in a moment."), lasting: false);
                break;
            case "failed":
                window.Notice(Strings.T("What video calls need couldn't be downloaded from Cisco. You can go on talking; it will be tried again."));
                break;
            case "ready" when failed:
                window.Notice("");
                break;
        }
    }

    /// <summary>Does <paramref name="then"/> once it is on: turned off, it is
    /// asked whether to turn it on.</summary>
    private async Task WithVideoCodecAsync(Action then)
    {
        if (await VideoCodecOnAsync())
        {
            then();
        }
    }

    private async Task<bool> VideoCodecOnAsync()
    {
        if (_settings.VideoCodec)
        {
            return true;
        }
        ShowFromBackground();
        var ask = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.T("Turn on video calls?"),
            Content = new TextBlock
            {
                Text = Strings.T("The picture of video calls needs OpenH264, which is turned off in Settings › Video and audio. WinZap downloads it from Cisco (about 450 KB)."),
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = Strings.T("Turn on"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await HeadedDialog.AskAsync(ask) != ContentDialogResult.Primary)
        {
            return false;
        }
        TurnVideoCodec(true);
        return true;
    }

    private void TurnVideoCodec(bool on)
    {
        _settings.VideoCodec = on;
        _settings.Save();
        Engine.SetVideoCodec(on);
    }

    /// <summary>Settings' part of it: on or off, how it stands with it, what
    /// it is for, and its terms.</summary>
    private StackPanel VideoCodecBox()
    {
        var row = new Grid { ColumnSpacing = 12, MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 300 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var state = new TextBlock
        {
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
        };
        row.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children = { new TextBlock { Text = VideoCodecCredit, TextWrapping = TextWrapping.Wrap }, state },
        });
        var toggle = new ToggleSwitch
        {
            IsOn = _settings.VideoCodec,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(toggle, VideoCodecCredit);
        toggle.Toggled += (_, _) =>
        {
            if (toggle.IsOn != _settings.VideoCodec)
            {
                TurnVideoCodec(toggle.IsOn);
            }
        };
        Grid.SetColumn(toggle, 1);
        row.Children.Add(toggle);

        void Say()
        {
            state.Text = _videoCodec switch
            {
                "off" => Strings.T("Off: calls have voice only"),
                "getting" => Strings.T("Downloading…"),
                "ready" => Strings.T("Downloaded"),
                "failed" => Strings.T("Couldn't be downloaded. It will be tried again."),
                _ => "",
            };
            toggle.IsOn = _settings.VideoCodec;
        }

        _videoCodecSaid = Say;
        Say();
        var terms = new HyperlinkButton { Content = Strings.T("License terms"), Padding = new Thickness(0, 2, 0, 2) };
        terms.Click += (_, _) => _ = ShowTermsAsync("OpenH264", "OpenH264-LICENSE.txt");
        return new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = Strings.T("Video calls"), Style = Res<Style>("BodyStrongTextBlockStyle") },
                row,
                Note(Strings.T("Makes and reads the picture of video calls. WinZap downloads it once from Cisco's server (about 450 KB). Turned off, it is deleted.")),
                terms,
            },
        };
    }

    /// <summary>The terms of something WinZap uses, as they were written
    /// (a file among <c>Assets</c>).</summary>
    private async Task ShowTermsAsync(string title, string file)
    {
        string words;
        try
        {
            words = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Assets", file));
        }
        catch (Exception error)
        {
            CrashLog.Write($"reading {file}", error);
            return;
        }
        var body = new ScrollViewer
        {
            MaxHeight = 420,
            Padding = new Thickness(0, 0, 16, 0),
            Content = new TextBlock { Text = words, FontSize = 12, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
        };
        await HeadedDialog.AskAsync(HeadedDialog.Make(Content.XamlRoot, title, body, wide: 560));
    }
}
