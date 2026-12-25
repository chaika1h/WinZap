using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace WinZap;

/// <summary>
/// Answering in a thread without leaving it: a box along the thread pane's
/// foot. It answers the thread's newest message, or the one whose reply
/// button was clicked (named above the box, a cross going back to the
/// newest). What it sends is an ordinary WhatsApp reply, in the chat as any
/// other; the thread shows it where it went.
/// </summary>
public sealed partial class MainWindow
{
    private Grid BuildThreadComposer()
    {
        var foot = new Grid
        {
            Padding = new Thickness(12, 8, 12, 12),
            RowSpacing = 6,
            ColumnSpacing = 8,
            BorderThickness = new Thickness(0, 1, 0, 0),
            BorderBrush = Res<Brush>("DividerStrokeColorDefaultBrush"),
        };
        foot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        foot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // What it answers: "↪ Ali: see you at eight, then"; the cross, back to the newest.
        _threadAnswering = new Border { VerticalAlignment = VerticalAlignment.Center };
        foot.Children.Add(_threadAnswering);
        _threadAnsweringClear = IconButton("\uE711", Strings.T("Reply to the newest"), () =>
        {
            _threadReplyTo = null;
            ShowThreadAnswering();
            _threadBox.Focus(FocusState.Programmatic);
        }, 10);
        _threadAnsweringClear.Width = 24;
        _threadAnsweringClear.Height = 24;
        _threadAnsweringClear.Padding = new Thickness(0);
        _threadAnsweringClear.CornerRadius = new CornerRadius(4);
        _threadAnsweringClear.Visibility = Visibility.Collapsed;
        Grid.SetColumn(_threadAnsweringClear, 1);
        foot.Children.Add(_threadAnsweringClear);

        _threadBox = new TextBox
        {
            PlaceholderText = Strings.T("Reply in thread"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 120,
            FontSize = 15,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_threadBox, Strings.T("Reply in thread"));
        // Enter sends, Shift+Enter starts a new line, as in the chat's box.
        _threadBox.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != VirtualKey.Enter)
            {
                return;
            }
            bool shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (!shift)
            {
                args.Handled = true;
                SendInThread();
            }
        };
        Grid.SetRow(_threadBox, 1);
        foot.Children.Add(_threadBox);

        var send = new Button
        {
            Content = new FontIcon { Glyph = "\uE724", FontSize = 16 },
            Style = Res<Style>("AccentButtonStyle"),
            VerticalAlignment = VerticalAlignment.Bottom,
            AllowFocusOnInteraction = false,
        };
        ToolTipService.SetToolTip(send, Strings.T("Send (Enter)"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(send, Strings.T("Send"));
        send.Click += (_, _) => SendInThread();
        Grid.SetRow(send, 1);
        Grid.SetColumn(send, 1);
        foot.Children.Add(send);
        return foot;
    }

    /// <summary>What the box answers, named above it.</summary>
    private void ShowThreadAnswering()
    {
        MessageItem? target = _threadReplyTo ?? _threadNewest;
        _threadAnswering.Child = target is null ? null : AnswersLine(target, indent: false);
        _threadAnsweringClear.Visibility = _threadReplyTo is not null && !ReferenceEquals(_threadReplyTo, _threadNewest)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /// <summary>A row's reply button: the box answers that one.</summary>
    private void ReplyInThread(MessageItem item)
    {
        _threadReplyTo = item;
        ShowThreadAnswering();
        Motion.SlideUp(_threadAnswering, distance: 6, milliseconds: Motion.Fast);
        _threadBox.Focus(FocusState.Programmatic);
    }

    private void SendInThread()
    {
        string text = _threadBox.Text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        MessageItem? target = _threadReplyTo ?? _threadNewest;
        if (text.Length == 0 || target is null || _open is null || _open.Id != _threadChat)
        {
            return;
        }
        Engine.SendText(_threadChat, text, target.Id);
        _threadBox.Text = "";
        // The next one answers the newest again (this one, once it comes).
        _threadReplyTo = null;
        _threadFollowSent = true;
        _threadBox.Focus(FocusState.Programmatic);
    }

    /// <summary>"Today", "Yesterday", a date: once above the thread's first
    /// row, and where the day changes.</summary>
    private static FrameworkElement ThreadDay(string day) => new Border
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new Thickness(0, 8, 0, 4),
        Padding = new Thickness(10, 2, 10, 3),
        CornerRadius = new CornerRadius(10),
        Background = Res<Brush>("SubtleFillColorSecondaryBrush"),
        Child = new TextBlock
        {
            Text = day,
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        },
    };
}
