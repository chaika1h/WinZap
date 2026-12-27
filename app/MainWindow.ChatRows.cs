using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace WinZap;

/// <summary>
/// A row of the chat list beyond what its template shows: the heading over
/// the first pinned chat and over the first of the others, what can be done
/// with a chat at once while the pointer rests on it (read, pin, archive),
/// and its picture, asked for only once the list has come to rest.
/// </summary>
public sealed partial class MainWindow
{
    // --- its parts --------------------------------------------------------------------

    /// <summary>All of a row but the heading over it: what is lit, moved and
    /// clipped.</summary>
    private static Grid? BodyOf(ListViewItem row) => PartsOf(row)?.Children[1] as Grid;

    private static Grid? PartsOf(ListViewItem row)
    {
        if (VisualTreeHelper.GetChildrenCount(row) == 0)
        {
            row.ApplyTemplate();
        }
        return VisualTreeHelper.GetChildrenCount(row) > 0 && VisualTreeHelper.GetChild(row, 0) is Grid { Children.Count: 2 } whole ? whole : null;
    }

    /// <summary>The row something in it is of.</summary>
    private static ListViewItem? RowAround(DependencyObject? part)
    {
        for (; part is not null; part = VisualTreeHelper.GetParent(part))
        {
            if (part is ListViewItem row)
            {
                return row;
            }
        }
        return null;
    }

    /// <summary>A part of a row by its name in the template.</summary>
    private static FrameworkElement? Named(DependencyObject root, string name)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is FrameworkElement element && element.Name == name)
            {
                return element;
            }
            if (Named(child, name) is FrameworkElement inside)
            {
                return inside;
            }
        }
        return null;
    }

    /// <summary>A row about to show a chat.</summary>
    private void DressRow(ListViewItem row, ChatItem chat)
    {
        ShowHeading(row, chat.Heading);
        if (BodyOf(row)?.Children[0] is Border { Background: null } pick)
        {
            pick.Background = AccentTint.Row;
        }
        if (!chat.AvatarRequested || WantsCommunityFace(chat))
        {
            AskFacesSoon();
        }
    }

    // --- the headings -----------------------------------------------------------------

    /// <summary>Over the first row of a list with no headings: only a little
    /// room under the tabs.</summary>
    private const string NoHeading = " ";

    /// <summary>Over the pinned chats and over the others, when some are
    /// pinned; a list with none has no headings at all.</summary>
    private void PlaceHeadings()
    {
        bool pins = Chats.Count > 0 && Chats[0].Pinned;
        for (int index = 0; index < Chats.Count; index++)
        {
            ChatItem chat = Chats[index];
            string heading = !pins ? (index == 0 ? NoHeading : "")
                : index == 0 ? "Pinned chats"
                : !chat.Pinned && Chats[index - 1].Pinned ? "Recent chats"
                : "";
            if (chat.Heading == heading)
            {
                continue;
            }
            chat.Heading = heading;
            // One not made yet gets it as it is.
            if (ChatList.ContainerFromItem(chat) is ListViewItem row)
            {
                ShowHeading(row, heading);
            }
        }
    }

    private static void ShowHeading(ListViewItem row, string heading)
    {
        if (PartsOf(row)?.Children[0] is not Border place || (place.Tag as string ?? "") == heading)
        {
            return;
        }
        place.Tag = heading;
        place.Child = heading switch
        {
            "" => null,
            NoHeading => new Border { Height = 4 },
            _ => ListHeading(heading, heading == "Pinned chats" ? FluentIcons.Small.Pin : null),
        };
    }

    /// <summary>A small heading in the chat list or in what a search of it
    /// found, with what goes on its right.</summary>
    private static Grid ListHeading(string text, string? icon = null, FrameworkElement? right = null)
    {
        Brush? ink = Theme.Brush("TextFillColorSecondaryBrush");
        TextBlock words = InfoPieces.Words(Strings.T(text), 12.5, second: true, strong: true);
        AutomationProperties.SetHeadingLevel(words, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (icon is not null)
        {
            left.Children.Add(FluentIcons.MakeSmall(icon, 14, ink));
        }
        left.Children.Add(words);
        Grid heading = InfoPieces.TwoEnds(8, left, right ?? new Grid());
        heading.Height = 32;
        heading.Padding = new Thickness(20, 4, 20, 0);
        return heading;
    }

    // --- faces ------------------------------------------------------------------------

    private DispatcherTimer? _facesSoon;

    /// <summary>The faces of the rows made are asked for once the list has
    /// stood still a moment. Each one is an answer from the engine that the
    /// window has to take in: asked for as the rows went by, a list pulled far
    /// by its scroll bar had hundreds coming at once, and stuttered.</summary>
    private void AskFacesSoon()
    {
        if (_facesSoon is null)
        {
            _facesSoon = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
            _facesSoon.Tick += (_, _) =>
            {
                _facesSoon.Stop();
                AskFaces();
            };
        }
        _facesSoon.Stop();
        _facesSoon.Start();
    }

    /// <summary>A community's group: the community's picture, behind the
    /// group's, isn't here and wasn't asked for.</summary>
    private static bool WantsCommunityFace(ChatItem chat) =>
        chat.Community.Length > 0 && chat.CommunityAvatarPath.Length == 0 && !chat.CommunityAvatarRequested;

    private static void AskFace(ChatItem chat)
    {
        if (!chat.AvatarRequested)
        {
            chat.AvatarRequested = true;
            Engine.GetAvatar(chat.Id);
        }
    }

    private void AskFaces()
    {
        if (ChatList.ItemsPanelRoot is not ItemsStackPanel panel || panel.FirstCacheIndex < 0)
        {
            return;
        }
        int last = Math.Min(panel.LastCacheIndex, Chats.Count - 1);
        for (int index = panel.FirstCacheIndex; index <= last; index++)
        {
            ChatItem chat = Chats[index];
            AskFace(chat);
            if (WantsCommunityFace(chat))
            {
                chat.CommunityAvatarRequested = true;
                Engine.GetAvatar(chat.Community);
            }
        }
    }

    // --- what can be done at once --------------------------------------------------------

    /// <summary>The pointer rests on a row this long before its buttons come:
    /// on its way to somewhere else it changes nothing.</summary>
    private const int QuickRestMs = 150;

    private DispatcherTimer _quickRest = null!;
    /// <summary>The row the pointer is on, and the one with the buttons.</summary>
    private ListViewItem? _quickOver;
    private (Grid Content, StackPanel Tools, FrameworkElement[] Hidden, List<Action> Loose)? _quick;

    private void BuildQuick()
    {
        _quickRest = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(QuickRestMs) };
        _quickRest.Tick += (_, _) =>
        {
            _quickRest.Stop();
            ShowQuick();
        };
        // Told by the pointer's own moves only: rows going by under it, as the
        // list scrolls, bring nothing up.
        ChatList.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, args) =>
        {
            if (args.Pointer.PointerDeviceType == PointerDeviceType.Touch || args.GetCurrentPoint(null).Properties.IsLeftButtonPressed)
            {
                return;
            }
            ListViewItem? over = RowAround(args.OriginalSource as DependencyObject);
            if (ReferenceEquals(over, _quickOver))
            {
                return;
            }
            DropQuick();
            _quickOver = over;
            if (over is not null)
            {
                _quickRest.Start();
            }
        }), true);
        ChatList.PointerExited += (_, _) => DropQuick();
        ChatList.PointerCanceled += (_, _) => DropQuick();
    }

    /// <summary>Where the row the pointer is on, with its buttons or about to
    /// have them, is in the list; -1 for none.</summary>
    private int QuickIndex => _quickOver is not null && ChatList.ItemFromContainer(_quickOver) is ChatItem chat ? Chats.IndexOf(chat) : -1;

    private void ShowQuick()
    {
        if (_selectingChats || _rising || _quick is not null || _quickOver is not { ContentTemplateRoot: Grid content } row
            || ChatList.ItemFromContainer(row) is not ChatItem chat)
        {
            return;
        }
        Button Tool(string icon, string tip, Action click) => InfoPieces.Tool(icon, Strings.T(tip), () =>
        {
            DropQuick();
            click();
        }, width: 30, height: 30, size: 17, second: true);
        var tools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                chat.IsNew
                    ? Tool(FluentIcons.MailRead, "Mark as read", () => MarkChatRead(chat, true))
                    : Tool(FluentIcons.MailUnread, "Mark as unread", () => MarkChatRead(chat, false)),
                chat.Pinned
                    ? Tool(FluentIcons.PinOff, "Unpin chat", () => TogglePinChat(chat, false))
                    : Tool(FluentIcons.Pin, "Pin chat", () => TogglePinChat(chat, true)),
                chat.Archived
                    ? Tool(FluentIcons.Unarchive, "Unarchive chat", () => ArchiveChats(new[] { chat }, false))
                    : Tool(FluentIcons.Archive, "Archive chat", () => ArchiveChats(new[] { chat }, true)),
            },
        };
        foreach (Button tool in tools.Children.OfType<Button>())
        {
            tool.IsTabStop = false;
        }
        Grid.SetColumn(tools, 2);
        List<Action> loose = HoldLines(content, tools, chat);
        // In place of the time and the signs, which come back after.
        FrameworkElement[] hidden = new[] { Named(content, "When"), Named(content, "Marks") }.OfType<FrameworkElement>().ToArray();
        foreach (FrameworkElement part in hidden)
        {
            part.Visibility = Visibility.Collapsed;
        }
        content.Children.Add(tools);
        _quick = (content, tools, hidden, loose);
        Motion.FadeIn(tools);
    }

    /// <summary>A line with words written from right to left stays where it
    /// is, and goes under the buttons. Given less room, it was cut at its
    /// words' end, which is on the left, and all that was left of it moved.</summary>
    /// <returns>What lets go of them again.</returns>
    private static List<Action> HoldLines(Grid content, StackPanel tools, ChatItem chat)
    {
        var loose = new List<Action>();
        tools.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        foreach ((string name, string words) in new[] { ("NameLine", chat.Name), ("LastLine", chat.LastText), ("DraftLine", chat.DraftText) })
        {
            if (!TimeRoom.RightToLeft(words) || Named(content, name) is not TextBlock { Visibility: Visibility.Visible, ActualWidth: > 0 } line)
            {
                continue;
            }
            double wide = line.ActualWidth;
            double room = ((FrameworkElement)content.Children[1]).ActualWidth - content.ColumnSpacing - tools.DesiredSize.Width;
            if (room <= 0 || line.DesiredSize.Width <= room)
            {
                continue;
            }
            line.Width = wide;
            line.HorizontalAlignment = HorizontalAlignment.Left;
            // It fades out before them, where it is cut.
            object before = line.ReadLocalValue(TextBlock.ForegroundProperty);
            LinearGradientBrush? fading = line.Foreground is SolidColorBrush ink ? FadingOut(ink, (room - 28) / wide, room / wide) : null;
            if (fading is not null)
            {
                line.Foreground = fading;
            }
            loose.Add(() =>
            {
                line.ClearValue(FrameworkElement.WidthProperty);
                line.ClearValue(FrameworkElement.HorizontalAlignmentProperty);
                // Unless it was given another meanwhile (read, say).
                if (fading is null || !ReferenceEquals(line.Foreground, fading))
                {
                    return;
                }
                if (before == DependencyProperty.UnsetValue)
                {
                    line.ClearValue(TextBlock.ForegroundProperty);
                }
                else
                {
                    line.Foreground = (Brush)before;
                }
            });
        }
        return loose;
    }

    /// <summary>A colour that is gone from one point of a line to another
    /// (0 to 1 along it).</summary>
    private static LinearGradientBrush FadingOut(SolidColorBrush ink, double from, double to)
    {
        Windows.UI.Color none = ink.Color;
        none.A = 0;
        return new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
            Opacity = ink.Opacity,
            GradientStops =
            {
                new GradientStop { Color = ink.Color, Offset = Math.Clamp(from, 0, 1) },
                new GradientStop { Color = none, Offset = Math.Clamp(to, 0, 1) },
            },
        };
    }

    /// <summary>The row as it was: the pointer left it, the list moved under
    /// it, or it is to show another chat.</summary>
    private void DropQuick()
    {
        _quickRest?.Stop();
        _quickOver = null;
        if (_quick is not { } quick)
        {
            return;
        }
        _quick = null;
        Motion.Cancel(quick.Tools);
        quick.Content.Children.Remove(quick.Tools);
        foreach (FrameworkElement part in quick.Hidden)
        {
            part.Visibility = Visibility.Visible;
        }
        foreach (Action letGo in quick.Loose)
        {
            letGo();
        }
    }

    /// <summary>Read, or unread again, from the list; Windows' notice of a
    /// chat that is read goes with its number.</summary>
    private static void MarkChatRead(ChatItem chat, bool read)
    {
        Engine.MarkUnread(chat.Id, !read);
        if (read)
        {
            Notifier.Remove(chat.Id);
        }
    }

    // --- archiving -------------------------------------------------------------------------

    /// <summary>Into the archive or out of it, with a way back for a moment:
    /// the row is gone at once, and a click away from others.</summary>
    private void ArchiveChats(IReadOnlyList<ChatItem> chats, bool archive)
    {
        List<string> moved = chats.Where(chat => chat.Archived != archive).Select(chat => chat.Id).ToList();
        if (moved.Count == 0)
        {
            return;
        }
        foreach (string id in moved)
        {
            Engine.ArchiveChat(id, archive);
        }
        string told = moved.Count == 1
            ? Strings.T(archive ? "Chat archived" : "Chat unarchived")
            : archive ? Strings.F($"{moved.Count} chats archived") : Strings.F($"{moved.Count} chats unarchived");
        Toast(told, ToastKind.Success, Strings.T("Undo"), () =>
        {
            foreach (string id in moved)
            {
                Engine.ArchiveChat(id, !archive);
            }
        });
    }
}
