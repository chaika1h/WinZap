using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// Our About, as WhatsApp now has it: an emoji and a short text, how long
/// it lasts, and a few ready-made ones to pick. Edited in a dialog opened
/// from the Profile page's About row.
/// </summary>
public sealed partial class MainWindow
{
    private bool _aboutLoaded;
    private string _aboutText = "";
    private string _aboutEmoji = "";
    /// <summary>When the about ends, in seconds since 1970; 0 when it stays.</summary>
    private long _aboutUntil;

    /// <summary>The Profile page's About row, while the page is open.</summary>
    private TextBlock? _aboutRowText;
    private TextBlock? _aboutRowEmoji;
    private TextBlock? _aboutRowUntil;

    private const int AboutMax = 139;

    /// <summary>WhatsApp's ready-made abouts.</summary>
    private static readonly (string Emoji, string Text)[] AboutPresets =
    [
        ("🟢", Strings.T("Available to chat")),
        ("⏰", Strings.T("Slow to reply")),
        ("🤣", Strings.T("With friends")),
        ("✈️", Strings.T("Traveling")),
        ("🔥", "Excited!"),
    ];

    /// <summary>How long it can last: label, seconds (0: until changed).</summary>
    private static readonly (string Label, long Seconds)[] AboutDurations =
    [
        ("Until I change it", 0),
        ("1 hour", 60 * 60),
        ("8 hours", 8 * 60 * 60),
        ("1 day", 24 * 60 * 60),
        ("1 week", 7 * 24 * 60 * 60),
    ];

    private static readonly string[] AboutEmojis =
    [
        "🙂", "😀", "😂", "🤣", "😍", "😎", "🤔", "😴", "🥳", "😇",
        "😢", "😡", "🤒", "🤯", "🥶", "🤗", "🙏", "👍", "💪", "👋",
        "❤️", "🔥", "✨", "🎉", "🎵", "📚", "💼", "💻", "🏠", "🏃",
        "🏋️", "⚽", "🎮", "🍕", "☕", "✈️", "🚗", "🌴", "🌙", "⏰",
        "🟢", "🔴", "🟡", "🔕", "📵", "🤫", "🎂", "🎓", "🏖️", "🌟",
    ];

    /// <summary>The About row on the Profile page: the emoji (a smiley when
    /// there is none), the text, a pencil, and how long it lasts.</summary>
    private FrameworkElement AboutRow()
    {
        var panel = new StackPanel { Spacing = 4 };
        var row = new Grid { ColumnSpacing = 12, MinHeight = 40, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _aboutRowEmoji = new TextBlock { FontSize = 20, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(_aboutRowEmoji);
        _aboutRowText = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_aboutRowText, 1);
        row.Children.Add(_aboutRowText);
        Button edit = IconButton("", Strings.T("Edit"), () => _ = EditAboutAsync(), 16);
        Grid.SetColumn(edit, 2);
        row.Children.Add(edit);
        Cursors.Clickable(row);
        row.Tapped += (_, args) =>
        {
            if (args.OriginalSource is not Button)
            {
                _ = EditAboutAsync();
            }
        };
        panel.Children.Add(row);
        _aboutRowUntil = new TextBlock
        {
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        };
        panel.Children.Add(_aboutRowUntil);
        AboutChanged();
        return panel;
    }

    /// <summary>Our about changed (or arrived): the Settings card and Profile page follow.</summary>
    private void AboutChanged()
    {
        if (_meAbout is not null)
        {
            _meAbout.Text = _aboutEmoji.Length > 0 ? $"{_aboutEmoji} {_aboutText}".Trim() : _aboutText;
            _meAbout.Visibility = _meAbout.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        if (_aboutRowText is null || _aboutRowEmoji is null || _aboutRowUntil is null)
        {
            return;
        }
        bool empty = _aboutText.Length == 0 && _aboutEmoji.Length == 0;
        _aboutRowEmoji.Text = _aboutEmoji.Length > 0 ? _aboutEmoji : "☺";
        _aboutRowEmoji.Opacity = _aboutEmoji.Length > 0 ? 1 : 0.6;
        _aboutRowText.Text = empty ? Strings.T("What's happening?") : _aboutText;
        _aboutRowText.Opacity = _aboutText.Length > 0 ? 1 : 0.6;
        _aboutRowUntil.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        _aboutRowUntil.Text = _aboutUntil > 0
            ? Strings.T("Ends") + ": " + EndsText(DateTimeOffset.FromUnixTimeSeconds(_aboutUntil).LocalDateTime)
            : Strings.T("Until I change it");
    }

    private static string EndsText(DateTime when) =>
        when.Date == DateTime.Today ? when.ToString("t")
        : when.Date == DateTime.Today.AddDays(1) ? $"{Strings.T("Tomorrow")}, {when:t}"
        : $"{when:dddd}, {when:t}";

    /// <summary>The About dialog, as WhatsApp's: the emoji and text, who
    /// sees it, how long it lasts, the ready-made ones, and save.</summary>
    private bool _aboutEditing;

    private async Task EditAboutAsync()
    {
        // Clicked twice quickly: one box is enough (only one can be open).
        if (_aboutEditing || DialogOpen())
        {
            return;
        }
        _aboutEditing = true;
        try
        {
            await EditAboutOnceAsync();
        }
        finally
        {
            _aboutEditing = false;
        }
    }

    /// <summary>Whether a dialog is on screen already: WinUI shows only one at a time.</summary>
    private bool DialogOpen() => Content.XamlRoot is not null
        && VisualTreeHelper.GetOpenPopupsForXamlRoot(Content.XamlRoot).Any(popup => popup.Child is ContentDialog);

    private async Task EditAboutOnceAsync()
    {
        string emoji = _aboutEmoji;
        var emojiButton = new Button
        {
            Content = new TextBlock { Text = emoji.Length > 0 ? emoji : "☺", FontSize = 20 },
            Width = 48,
            Height = 48,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Top,
        };
        ToolTipService.SetToolTip(emojiButton, Strings.T("Emoji"));
        void SetEmoji(string value)
        {
            emoji = value;
            ((TextBlock)emojiButton.Content).Text = value.Length > 0 ? value : "☺";
            ((TextBlock)emojiButton.Content).Opacity = value.Length > 0 ? 1 : 0.6;
        }
        SetEmoji(emoji);
        var pickerFlyout = new Flyout();
        var pickerSearch = new TextBox { PlaceholderText = Strings.T("Search emoji") };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pickerSearch, Strings.T("Search emoji"));
        var picker = new GridView { Width = 336, MaxHeight = 260, SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true };
        void FillAboutEmojis(string query)
        {
            picker.Items.Clear();
            IEnumerable<string> choices;
            if (_emojiCodes.Count == 0)
            {
                choices = AboutEmojis.Select(PreferredEmoji);
            }
            else if (string.IsNullOrWhiteSpace(query))
            {
                var seen = new HashSet<string>();
                choices = AboutEmojis
                    .Concat(_settings.RecentEmoji)
                    .Concat(_emojiCodes.Select(e => e.Emoji))
                    .Select(PreferredEmoji)
                    .Where(seen.Add)
                    .Take(240);
            }
            else
            {
                choices = EmojisFor(query)
                    .Select(found => PreferredEmoji(found.Emoji))
                    .Distinct()
                    .Take(160);
            }
            foreach (string choice in choices)
            {
                picker.Items.Add(new TextBlock { Text = choice, FontSize = 22, Width = 32, TextAlignment = TextAlignment.Center });
            }
        }
        pickerSearch.TextChanged += (_, _) => FillAboutEmojis(pickerSearch.Text);
        FillAboutEmojis("");
        var pickerPanel = new StackPanel { Spacing = 8, Width = 336 };
        pickerPanel.Children.Add(pickerSearch);
        pickerPanel.Children.Add(picker);
        var noEmoji = new HyperlinkButton { Content = Strings.T("No emoji") };
        noEmoji.Click += (_, _) =>
        {
            SetEmoji("");
            pickerFlyout.Hide();
        };
        pickerPanel.Children.Add(noEmoji);
        pickerFlyout.Content = pickerPanel;
        pickerFlyout.Opened += (_, _) => pickerSearch.Focus(FocusState.Programmatic);
        picker.ItemClick += (_, args) =>
        {
            SetEmoji(((TextBlock)args.ClickedItem).Text);
            pickerFlyout.Hide();
        };
        emojiButton.Flyout = pickerFlyout;

        var box = new TextBox
        {
            Text = _aboutText,
            PlaceholderText = Strings.T("What's happening?"),
            MaxLength = Math.Max(AboutMax, _aboutText.Length),
        };
        var count = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        };
        void Count() => count.Text = $"{box.Text.Length}/{AboutMax}";
        box.TextChanged += (_, _) => Count();
        Count();
        var field = new StackPanel { Spacing = 4 };
        field.Children.Add(box);
        field.Children.Add(count);
        var top = new Grid { ColumnSpacing = 8 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.Children.Add(emojiButton);
        Grid.SetColumn(field, 1);
        top.Children.Add(field);

        // Who sees it: the About privacy setting, changed on the Privacy page.
        string who = _privacy.GetValueOrDefault("status", "") switch
        {
            "contacts" => Strings.T("My contacts"),
            "contact_blacklist" => Strings.T("My contacts except…"),
            "none" => Strings.T("Nobody"),
            "all" => Strings.T("Everyone"),
            _ => "",
        };
        var privacy = new HyperlinkButton
        {
            Content = who.Length > 0 ? $"{Strings.T("Who can see it")}: {who}" : Strings.T("Who can see it"),
            Padding = new Thickness(0),
        };

        int current = 0;
        if (_aboutUntil > 0)
        {
            long left = _aboutUntil - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            int fits = Array.FindIndex(AboutDurations, d => d.Seconds > 0 && d.Seconds >= left);
            current = fits < 0 ? AboutDurations.Length - 1 : fits;
        }
        var duration = new ComboBox
        {
            Header = Strings.T("Duration"),
            ItemsSource = AboutDurations.Select(d => Strings.T(d.Label)).ToList(),
            SelectedIndex = current,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var ends = new TextBlock
        {
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        };
        void Ends()
        {
            long seconds = AboutDurations[Math.Max(0, duration.SelectedIndex)].Seconds;
            ends.Text = seconds > 0 ? Strings.T("Ends") + ": " + EndsText(DateTime.Now.AddSeconds(seconds)) : "";
            ends.Visibility = seconds > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        duration.SelectionChanged += (_, _) => Ends();
        Ends();

        var presets = new StackPanel { Spacing = 2, Margin = new Thickness(0, 8, 0, 0) };
        foreach ((string presetEmoji, string presetText) in AboutPresets)
        {
            var preset = new Grid { ColumnSpacing = 16, Padding = new Thickness(8), CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            preset.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            preset.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            preset.Children.Add(new TextBlock { Text = presetEmoji, FontSize = 18 });
            var label = new TextBlock { Text = Strings.T(presetText), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(label, 1);
            preset.Children.Add(label);
            preset.PointerEntered += (_, _) => preset.Background = Res<Brush>("SubtleFillColorSecondaryBrush");
            preset.PointerExited += (_, _) => preset.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            Cursors.Clickable(preset);
            preset.Tapped += (_, _) =>
            {
                SetEmoji(presetEmoji);
                box.Text = Strings.T(presetText);
                box.Focus(FocusState.Programmatic);
                box.SelectionStart = box.Text.Length;
            };
            presets.Children.Add(preset);
        }

        var content = new StackPanel { Spacing = 12, MinWidth = 380 };
        content.Children.Add(top);
        content.Children.Add(privacy);
        content.Children.Add(duration);
        content.Children.Add(ends);
        content.Children.Add(new MenuFlyoutSeparator());
        content.Children.Add(presets);
        var dialog = new ContentDialog
        {
            Title = Strings.T("About"),
            Content = new ScrollViewer { Content = content, MaxHeight = 560 },
            PrimaryButtonText = Strings.T("Save"),
            SecondaryButtonText = _aboutText.Length > 0 || _aboutEmoji.Length > 0 ? Strings.T("Clear") : "",
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Theme.Current,
        };
        privacy.Click += (_, _) =>
        {
            dialog.Hide();
            OpenSettingsPage(Strings.T("Privacy"), BuildPrivacySection);
        };
        if (_privacy.Count == 0)
        {
            Engine.GetPrivacy();
        }
        ContentDialogResult result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            long seconds = AboutDurations[Math.Max(0, duration.SelectedIndex)].Seconds;
            Engine.SetAbout(box.Text.Trim(), emoji, seconds > 0 ? seconds : null);
            _aboutText = box.Text.Trim();
            _aboutEmoji = emoji;
            _aboutUntil = seconds > 0 ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() + seconds : 0;
            AboutChanged();
        }
        else if (result == ContentDialogResult.Secondary)
        {
            Engine.SetAbout("", "", null);
            _aboutText = "";
            _aboutEmoji = "";
            _aboutUntil = 0;
            AboutChanged();
        }
    }
}
