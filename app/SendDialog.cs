using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace WinZap;

/// <summary>
/// The window something is made in to be sent: a photo, a place, a poll, an
/// event. Its title, the chat it goes to and a cross are in one line; under
/// what is made, what is still missing stands beside the buttons, so that one
/// that can't be pressed says why.
/// </summary>
internal sealed class SendDialog
{
    /// <summary>What a ContentDialog keeps clear round its content.</summary>
    private const double Padding = 24;
    private const double HeadHigh = 58, FootHigh = 66;
    /// <summary>What is left of the window round it, at the least, and how
    /// high it gets.</summary>
    private const double Round = 32, Highest = 720;

    private readonly XamlRoot _root;
    private readonly double _wide;
    private readonly ContentDialog _dialog;
    private readonly StackPanel _all;
    private readonly ScrollViewer _scroll;
    private readonly Border _foot;
    private readonly TextBlock _missing;
    private readonly Button _send;
    private readonly Func<string> _lacks;
    private bool _sent;

    /// <param name="to">The chat it goes to: its face and name.</param>
    /// <param name="lacks">What is missing before it can be sent, in a few
    /// words; empty, nothing is.</param>
    /// <param name="footed">With the buttons under it from the start.</param>
    public SendDialog(XamlRoot root, string title, FrameworkElement body, (FrameworkElement Face, string Name)? to, Func<string> lacks,
        double wide = 440, bool footed = true)
    {
        _root = root;
        _wide = wide;
        _lacks = lacks;
        TextBlock words = InfoPieces.Words(title, 20, strong: true);
        AutomationProperties.SetHeadingLevel(words, AutomationHeadingLevel.Level1);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        if (to is { } chat)
        {
            TextBlock name = InfoPieces.Words(chat.Name, 13, second: true);
            name.MaxWidth = 130;
            var whose = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center, Children = { chat.Face, name } };
            ToolTipService.SetToolTip(whose, chat.Name);
            right.Children.Add(whose);
        }
        right.Children.Add(InfoPieces.Tool(FluentIcons.Dismiss, Strings.T("Close"), Hide, width: 32, height: 32, size: 16, second: true));
        Grid head = InfoPieces.TwoEnds(12, words, right);
        head.Height = HeadHigh;
        head.Padding = new Thickness(HeadedDialog.Side, 0, 12, 0);

        body.Margin = new Thickness(HeadedDialog.Side, 4, HeadedDialog.Side, 16);
        _scroll = new ScrollViewer
        {
            Content = body,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        _missing = InfoPieces.Words("", 13, second: true);
        _missing.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(_missing, AutomationLiveSetting.Polite);
        Button cancel = Pressed(Strings.T("Cancel"), Hide);
        _send = Pressed(Strings.T("Send"), Send);
        _send.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        _foot = new Border
        {
            Height = FootHigh,
            Padding = new Thickness(HeadedDialog.Side, 0, HeadedDialog.Side, 0),
            BorderThickness = new Thickness(0, 1, 0, 0),
            // As a dialog's own row of buttons.
            BorderBrush = Theme.Brush("CardStrokeColorDefaultBrush"),
            Background = Theme.Brush("SolidBackgroundFillColorBaseBrush"),
            CornerRadius = new CornerRadius(0, 0, 7, 7),
            Child = InfoPieces.TwoEnds(12, _missing, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { cancel, _send } }),
            Visibility = footed ? Visibility.Visible : Visibility.Collapsed,
        };

        _all = new StackPanel { Margin = new Thickness(-Padding), Children = { head, _scroll, _foot } };
        _all.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter && Footed && args.OriginalSource is TextBox { AcceptsReturn: false })
            {
                args.Handled = true;
                Send();
            }
        };
        _dialog = new ContentDialog { XamlRoot = root, RequestedTheme = Theme.Current, Content = _all };
        _dialog.Resources["ContentDialogMaxWidth"] = wide + 2;
        _dialog.Resources["ContentDialogTitleMargin"] = new Thickness(0);
        AutomationProperties.SetName(_dialog, title);
        _dialog.Opened += (_, _) => First?.Focus(FocusState.Programmatic);
        Check();
    }

    /// <summary>What the keyboard is on as it opens.</summary>
    public Control? First { get; set; }

    /// <summary>Whether its buttons are there: there is something to send.</summary>
    public bool Footed
    {
        get => _foot.Visibility == Visibility.Visible;
        set
        {
            _foot.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            Fit();
        }
    }

    /// <summary>Something in it changed: can it be sent now?</summary>
    public void Check()
    {
        string lacks = _lacks();
        _missing.Text = lacks;
        _send.IsEnabled = lacks.Length == 0;
    }

    public void Hide() => _dialog.Hide();

    /// <summary>Shows it. True once it is to be sent.</summary>
    public async Task<bool> AskAsync()
    {
        void Resized(XamlRoot root, XamlRootChangedEventArgs args) => Fit();
        Fit();
        _root.Changed += Resized;
        try
        {
            await HeadedDialog.AskAsync(_dialog);
            return _sent;
        }
        finally
        {
            _root.Changed -= Resized;
        }
    }

    private void Send()
    {
        // The time may have passed since it was last looked at.
        Check();
        if (_send.IsEnabled)
        {
            _sent = true;
            Hide();
        }
    }

    private static Button Pressed(string text, Action click)
    {
        var button = new Button { Content = text, Height = 34, MinWidth = 88, VerticalAlignment = VerticalAlignment.Center };
        Cursors.Hand(button);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>As high as it needs, or as the window has room for: then what
    /// is made scrolls, under a head and over buttons that stay.</summary>
    private void Fit()
    {
        _all.Width = Math.Clamp(_root.Size.Width - Round, 320, _wide);
        _scroll.MaxHeight = Math.Max(120, Math.Min(Highest, _root.Size.Height - Round) - HeadHigh - (Footed ? FootHigh : 0));
    }
}
