using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Devices.Enumeration;

namespace WinZap;

/// <summary>
/// Settings, as WhatsApp's has them too: a row on top while older messages
/// sync from the phone, how far along; Video and audio (the camera, the
/// microphone, the speakers); and Help and feedback.
/// </summary>
public sealed partial class MainWindow
{
    // --- older messages syncing --------------------------------------------------------

    private Grid? _syncRow;
    private TextBlock? _syncRowText;
    /// <summary>How far the phone's history has come; -1 while it isn't coming.</summary>
    private int _syncPercent = -1;

    /// <summary>The row on top of the list, hidden until history comes.</summary>
    private void AddSyncRow()
    {
        _syncRow = NavRow("", Strings.T("Syncing older messages"), " ", () => _ = SyncInfoAsync());
        _settingsHome.Children.Add(_syncRow);
        _syncRowText = FindAll<TextBlock>(_syncRow).Skip(1).FirstOrDefault();
        ShowSyncRow();
    }

    /// <summary>The history's progress (or, with -1, that it stopped).</summary>
    private void SyncRowProgress(int percent)
    {
        _syncPercent = percent is >= 0 and < 100 ? percent : -1;
        ShowSyncRow();
    }

    private void ShowSyncRow()
    {
        if (_quitting || _syncRow is null)
        {
            return;
        }
        try
        {
            _syncRow.Visibility = _syncPercent >= 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_syncRowText is not null && _syncPercent >= 0)
            {
                _syncRowText.Text = Strings.F($"{_syncPercent}% complete");
            }
        }
        catch (System.Runtime.InteropServices.COMException)
        {
        }
    }

    /// <summary>As WhatsApp explains it.</summary>
    private async Task SyncInfoAsync()
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.T("Syncing older messages"),
            Content = new TextBlock
            {
                Text = Strings.T("Keep WhatsApp open on your phone while older messages sync. Check your phone to see your full chat history."),
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = Strings.T("OK"),
            DefaultButton = ContentDialogButton.Primary,
        };
        await dialog.ShowAsync();
    }

    // --- video and audio ---------------------------------------------------------------

    private DeviceInformation? _speaker;

    /// <summary>The chosen speakers, found again at the start (unplugged: Windows' default).</summary>
    private async Task LoadSpeakerAsync()
    {
        _speaker = null;
        if (_settings.Speaker.Length > 0)
        {
            try
            {
                _speaker = await DeviceInformation.CreateFromIdAsync(_settings.Speaker);
            }
            catch (Exception)
            {
                // Gone: Windows' default.
            }
        }
        OnSpeaker(_player);
        OnSpeaker(_notePlayer);
        OnSpeaker(_voicePlayer);
        if (_stickerPlayer is not null)
        {
            OnSpeaker(_stickerPlayer);
        }
    }

    /// <summary>A player on the chosen speakers.</summary>
    private void OnSpeaker(Windows.Media.Playback.MediaPlayer player)
    {
        try
        {
            player.AudioDevice = _speaker;
        }
        catch (Exception)
        {
            // Not that device: Windows' default.
        }
    }

    /// <summary>As WhatsApp's: the camera, the microphone, the speakers.</summary>
    private void BuildVoiceSection(StackPanel body)
    {
        body.Spacing = 16;
        body.Children.Add(DeviceBox(Strings.T("Camera"), Strings.T("For video calls and taking photos."), DeviceClass.VideoCapture,
            _settings.Camera, id => _settings.Camera = id));
        body.Children.Add(DeviceBox(Strings.T("Microphone"), Strings.T("For calls and voice messages."), DeviceClass.AudioCapture,
            _settings.Microphone, id => _settings.Microphone = id));
        body.Children.Add(DeviceBox(Strings.T("Speakers"), Strings.T("For calls, voice messages and notification sounds."), DeviceClass.AudioRender,
            _settings.Speaker, id =>
            {
                _settings.Speaker = id;
                _ = LoadSpeakerAsync();
            }));

        body.Children.Add(VideoCodecBox());

        // The languages voice messages are transcribed in, each downloaded or not.
        var transcription = new StackPanel { Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        transcription.Children.Add(new TextBlock
        {
            Text = Strings.T("Voice message transcription"),
            Style = Res<Style>("BodyStrongTextBlockStyle"),
        });
        foreach (VoiceTranscriber.Pack pack in VoiceTranscriber.Packs)
        {
            transcription.Children.Add(TranscriptionLanguageRow(pack));
        }
        transcription.Children.Add(Note(Strings.T("Voice messages and round video messages are transcribed on this PC, without the internet. With both languages, the one spoken is found by itself.")));
        transcription.Children.Add(Note(Strings.T("To have a chat's voice messages transcribed as they come, choose \"Transcribe voice messages\" in the chat's menu.")));
        body.Children.Add(transcription);
    }

    /// <summary>A language voice messages are transcribed in: its name, how a
    /// download goes, and the button that downloads or removes it.</summary>
    private Grid TranscriptionLanguageRow(VoiceTranscriber.Pack pack)
    {
        var row = new Grid { ColumnSpacing = 12, MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 300 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = pack.Name });
        var status = new TextBlock
        {
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
        };
        words.Children.Add(status);
        row.Children.Add(words);
        var button = new Button { VerticalAlignment = VerticalAlignment.Center, MinWidth = 96 };
        Grid.SetColumn(button, 1);
        row.Children.Add(button);

        void Refresh()
        {
            bool installed = VoiceTranscriber.IsInstalled(pack);
            status.Text = installed ? Strings.T("Downloaded") : Format.Size(pack.Size);
            string action = installed ? Strings.T("Remove") : Strings.T("Download");
            button.Content = action;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"{action}: {pack.Name}");
        }

        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            string failed = "";
            try
            {
                if (VoiceTranscriber.IsInstalled(pack))
                {
                    await Task.Run(() => VoiceTranscriber.RemoveAsync(pack));
                }
                else
                {
                    await Task.Run(() => VoiceTranscriber.InstallAsync(new[] { pack },
                        text => DispatcherQueue.TryEnqueue(() => status.Text = text)));
                }
            }
            catch (Exception error)
            {
                CrashLog.Write("downloading or removing a transcription language", error);
                failed = Strings.T("Download failed. Try again.");
            }
            Refresh();
            if (failed.Length > 0)
            {
                status.Text = failed;
            }
            button.IsEnabled = true;
        };
        Refresh();
        return row;
    }

    /// <summary>A heading, the devices of a kind (Windows' default first), and what it is for.</summary>
    private StackPanel DeviceBox(string heading, string about, DeviceClass kind, string current, Action<string> chosen)
    {
        var box = new ComboBox { MinWidth = 300, HorizontalAlignment = HorizontalAlignment.Left };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, heading);
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = heading, Style = Res<Style>("BodyStrongTextBlockStyle") });
        panel.Children.Add(box);
        panel.Children.Add(Note(about));
        _ = FillDevicesAsync(box, kind, current, chosen);
        return panel;
    }

    private async Task FillDevicesAsync(ComboBox box, DeviceClass kind, string current, Action<string> chosen)
    {
        var choices = new List<(string Id, string Name)> { ("", Strings.T("Windows' default")) };
        try
        {
            DeviceInformationCollection devices = await DeviceInformation.FindAllAsync(kind);
            choices.AddRange(devices.Where(device => device.IsEnabled).Select(device => (device.Id, device.Name)));
        }
        catch (Exception)
        {
            // Only the default, then.
        }
        box.ItemsSource = choices.Select(choice => choice.Name).ToList();
        box.SelectedIndex = Math.Max(0, choices.FindIndex(choice => choice.Id == current));
        box.SelectionChanged += (_, _) =>
        {
            chosen(choices[Math.Max(0, box.SelectedIndex)].Id);
            _settings.Save();
        };
    }

    // --- help and feedback ---------------------------------------------------------------

    private void BuildHelpSection(StackPanel body)
    {
        body.Spacing = 2;
        body.Children.Add(HelpRow("", Strings.T("Help Center"), Strings.T("Frequently asked questions"), "https://faq.whatsapp.com/"));
        body.Children.Add(HelpRow("", Strings.T("Contact us"), Strings.T("WhatsApp's support, for WhatsApp itself"), "https://www.whatsapp.com/contact/"));
        body.Children.Add(HelpRow("", Strings.T("Terms and Privacy Policy"), "", "https://www.whatsapp.com/legal/"));
        body.Children.Add(new Border
        {
            Height = 1,
            Margin = new Thickness(12, 10, 12, 10),
            Background = Res<Microsoft.UI.Xaml.Media.Brush>("DividerStrokeColorDefaultBrush"),
        });
        // WinZap's own: what it is, and where to look when something goes wrong.
        string version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "";
        body.Children.Add(NavRow("\uE895", Strings.T("Check for updates"), Strings.T("Look for a newer WinZap and install it"),
            () => _ = CheckForUpdatesAsync(userAsked: true)));
        body.Children.Add(NavRow("", Strings.T("Open the data folder"), Strings.T("engine.log, crash.log and links.log say what happened when something goes wrong."),
            () => _ = Windows.System.Launcher.LaunchFolderPathAsync(App.DataDir)));
        body.Children.Add(NavRow("\uE8A5", Strings.T("Open source licenses"), Strings.T("What WinZap is made with, and on what terms"),
            () => _ = OpenLicensesAsync()));
        var about = Note(Strings.T("A WhatsApp client for Windows, built on the whatsapp-rust library. It isn't made by or connected with WhatsApp."));
        about.Margin = new Thickness(12, 12, 12, 0);
        body.Children.Add(about);
        body.Children.Add(new TextBlock
        {
            Text = Strings.F($"WinZap {version}"),
            Margin = new Thickness(12, 8, 12, 0),
            Foreground = Res<Microsoft.UI.Xaml.Media.Brush>("TextFillColorSecondaryBrush"),
            Style = Res<Style>("CaptionTextBlockStyle"),
        });
    }

    /// <summary>The licenses of all that comes with WinZap, in the program
    /// that opens text files: too long a text for a window of ours.</summary>
    private static async Task OpenLicensesAsync()
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", "THIRD-PARTY-NOTICES.txt");
            await Windows.System.Launcher.LaunchFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(path));
        }
        catch (Exception error)
        {
            CrashLog.Write("opening the licenses", error);
        }
    }

    /// <summary>A row that opens one of WhatsApp's pages in the browser.</summary>
    private Grid HelpRow(string glyph, string title, string detail, string link) =>
        NavRow(glyph, title, detail, () => _ = Windows.System.Launcher.LaunchUriAsync(new Uri(link)));
}
