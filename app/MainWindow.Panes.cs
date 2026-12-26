using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// The panes beside the chat (the chat's info, Search messages, Starred
/// messages, Media, links and docs) share one place: one shows at a time.
/// And the small pieces they are built from.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Closes every side pane but <paramref name="keep"/>, and the
    /// Message info popup.</summary>
    private void CloseSidePanes(Border? keep = null)
    {
        if (!ReferenceEquals(keep, _detailsPanel) && _detailsFor is not null)
        {
            HideDetails();
        }
        if (!ReferenceEquals(keep, _findBar) && _findBar.Visibility == Visibility.Visible)
        {
            HideFind();
        }
        if (!ReferenceEquals(keep, _starredPane))
        {
            HideStarredPane(backToInfo: false);
        }
        if (!ReferenceEquals(keep, _mediaPane))
        {
            HideMediaPane(backToInfo: false);
        }
        if (_threadPane is not null && !ReferenceEquals(keep, _threadPane))
        {
            HideThreadPane();
        }
        HideMessageInfo();
    }

    /// <summary>How tall the top of every section in the left column is
    /// (Chats, Calls, Status, Communities, Settings and their pages), so
    /// their titles sit at one height whichever is open.</summary>
    internal const double SectionHeaderHeight = 64;

    /// <summary>How far from the column's left edge a section's title starts
    /// (the Chats header in MainWindow.xaml says the same).</summary>
    private const double SectionTitleLeft = 20;

    /// <summary>A section's top row, for its title and buttons, all centred
    /// down it; with a back
    /// button first (<paramref name="back"/>) it starts nearer the edge, so
    /// the button, not the title, takes the title's place.</summary>
    private static Grid SectionHeader(bool back = false) => new()
    {
        Height = SectionHeaderHeight,
        Padding = new Thickness(back ? 8 : SectionTitleLeft, 0, 12, 0),
        ColumnSpacing = 4,
    };

    /// <summary>A section's title, the same size everywhere.</summary>
    private static TextBlock SectionTitle(string text = "") => new()
    {
        Text = text,
        FontSize = 22,
        Style = Res<Style>("SubtitleTextBlockStyle"),
        VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.NoWrap,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    /// <summary>What a section makes a new one of (a call, a community):
    /// where New chat is in the chats' header, and as it.</summary>
    private static Button SectionAdd(string tip, Action click)
    {
        var add = new Button
        {
            Style = Res<Style>("AccentButtonStyle"),
            Width = 40,
            Height = 40,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(20),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new FontIcon { Glyph = "\uE710", FontSize = 16 },
        };
        ToolTipService.SetToolTip(add, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(add, tip);
        add.Click += (_, _) => click();
        return add;
    }

    /// <summary>A section page's back button, the same everywhere.</summary>
    private static Button SectionBack(string tip, Action back)
    {
        Button button = IconButton("\uE72B", tip, back, 16);
        button.Width = 40;
        button.Height = 40;
        button.Padding = new Thickness(0);
        return button;
    }

    /// <summary>A side pane's top: a close/back button and its title, aligned
    /// on a fixed square button so swapping × and ← never shifts the title.</summary>
    private static StackPanel PaneHeader(TextBlock title, string closeTip, Action close)
    {
        title.VerticalAlignment = VerticalAlignment.Center;
        title.Style = Res<Style>("BodyStrongTextBlockStyle");
        title.FontSize = 15;
        // Centre on cap height (ignoring descenders like g/ş/y) so the text
        // lines up optically with the 36×36 icon button beside it: Tight
        // trims both ends to the capitals (TrimToCapHeight trims only the
        // top, so the descenders' room below sat the text about 2px high).
        title.TextLineBounds = TextLineBounds.Tight;
        Button button = IconButton("\uE711", closeTip, close, 13);
        button.Width = 36;
        button.Height = 36;
        button.Padding = new Thickness(0);
        button.CornerRadius = new CornerRadius(6);
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Padding = new Thickness(8, 8, 16, 8) };
        header.Children.Add(button);
        header.Children.Add(title);
        return header;
    }

    /// <summary>A side pane, hidden until shown, in the column beside the chat.</summary>
    /// <summary>Every side pane is as wide, so going from one to another
    /// (the info to its media, and back) doesn't move the chat.</summary>
    private const double PaneWidth = 420;

    /// <summary>The chat is never squeezed narrower than this beside a pane:
    /// with less room the pane lies over the chat's right side instead, so
    /// opening it doesn't lay every message out again.</summary>
    private const double ChatMinBesidePane = 480;

    private readonly List<Border> _sidePanes = new();

    /// <summary>A side pane shown: placed (beside the chat or over it), then
    /// slid in. Beside the chat, the chat narrows first and the slide starts
    /// a moment after, so the two don't fight over the same frames.</summary>
    private void ShowSidePane(Border pane)
    {
        bool shown = pane.Visibility == Visibility.Visible && pane.Opacity > 0.99;
        bool docked = PlaceSidePane(pane);
        if (shown)
        {
            return;
        }
        if (docked && pane.Visibility != Visibility.Visible)
        {
            pane.Opacity = 0;
            pane.Visibility = Visibility.Visible;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Motion.SlideIn(pane));
            return;
        }
        Motion.SlideIn(pane);
    }

    /// <summary>Beside the chat when both fit, else over it; true when beside.</summary>
    private bool PlaceSidePane(Border pane)
    {
        double room = ChatView.ActualWidth - ChatView.ColumnDefinitions[0].ActualWidth;
        bool docked = room <= 0 || room - PaneWidth >= ChatMinBesidePane;
        if (docked)
        {
            Grid.SetColumn(pane, Grid.GetColumn(_infoPanel));
            pane.HorizontalAlignment = HorizontalAlignment.Stretch;
            pane.Width = PaneWidth;
            pane.Background = Res<Brush>("LayerFillColorDefaultBrush");
            pane.Translation = System.Numerics.Vector3.Zero;
            pane.Shadow = null;
            Canvas.SetZIndex(pane, 0);
        }
        else
        {
            Grid.SetColumn(pane, Grid.GetColumn(ChatColumn));
            pane.HorizontalAlignment = HorizontalAlignment.Right;
            pane.Width = Math.Min(PaneWidth, room);
            // Frosted Acrylic over the chat, raised, with a shadow onto it.
            pane.Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("SolidBackgroundFillColorBaseBrush");
            pane.Translation = new System.Numerics.Vector3(0, 0, 32);
            if (pane.Shadow is not ThemeShadow)
            {
                var shadow = new ThemeShadow();
                shadow.Receivers.Add(ChatColumn);
                pane.Shadow = shadow;
            }
            Canvas.SetZIndex(pane, 40);
        }
        return docked;
    }

    private Border SidePane(UIElement content)
    {
        var pane = new Border
        {
            Width = PaneWidth,
            Visibility = Visibility.Collapsed,
            Background = Res<Brush>("LayerFillColorDefaultBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1, 1, 0, 0),
            Child = content,
        };
        Grid.SetColumn(pane, Grid.GetColumn(_infoPanel));
        ChatView.Children.Add(pane);
        if (_sidePanes.Count == 0)
        {
            // The window resized: an open pane goes beside or over the chat
            // as the room now allows.
            ChatView.SizeChanged += (_, _) =>
            {
                foreach (Border open in _sidePanes.Where(open => open.Visibility == Visibility.Visible))
                {
                    PlaceSidePane(open);
                }
            };
        }
        _sidePanes.Add(pane);
        return pane;
    }
}
