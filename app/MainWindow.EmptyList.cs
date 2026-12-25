using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// What the chat list shows when a list has nothing in it: the list's sign on
/// our bubble, a line, a word more, and a way out ("View all chats", or to
/// the archive when the list's chats are all archived).
/// </summary>
public sealed partial class MainWindow
{
    private StackPanel? _emptyList;
    private Border _emptySign = null!;
    private TextBlock _emptyTitle = null!;
    private TextBlock _emptyLine = null!;
    private HyperlinkButton _emptyAction = null!;
    private Action? _emptyClick;
    /// <summary>The sign shown, so that it is drawn again only when it is
    /// another.</summary>
    private string _emptySignShown = "";

    private void BuildEmptyList()
    {
        _emptySign = new Border { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 20) };
        _emptyTitle = new TextBlock
        {
            FontSize = 22,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        _emptyLine = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        };
        _emptyAction = new HyperlinkButton
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 22, 0, 0),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        };
        _emptyAction.Click += (_, _) => _emptyClick?.Invoke();
        _emptyList = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(24, 24, 24, 60),
            MaxWidth = 320,
            Visibility = Visibility.Collapsed,
        };
        _emptyList.Children.Add(_emptySign);
        _emptyList.Children.Add(_emptyTitle);
        _emptyList.Children.Add(_emptyLine);
        _emptyList.Children.Add(_emptyAction);
        // Over the list, in its row (kept so as rows are added above it).
        Canvas.SetZIndex(_emptyList, 5);
        ChatListPane.Children.Add(_emptyList);
        // Searching hides the list, and this with it.
        ChatList.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => UpdateEmptyList());
    }

    /// <summary>Shown when the list on screen is empty, saying why.</summary>
    private void UpdateEmptyList()
    {
        if (_emptyList is null)
        {
            return;
        }
        bool empty = Chats.Count == 0 && ChatList.Visibility == Visibility.Visible
            // Before the first chats arrive, the loading screen says enough.
            && (_allChats.Count > 0 || _filter != "all" || _listMode != "chats");
        Grid.SetRow(_emptyList, Grid.GetRow(ChatList));
        _emptyList.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (!empty)
        {
            return;
        }
        void ShowAll()
        {
            _filter = "all";
            _keptInUnread = null;
            ApplyChatFilter(another: true);
            PlaceList(null);
        }
        void Show(string sign, string title, string line, string action, Action? click)
        {
            if (sign != _emptySignShown)
            {
                _emptySignShown = sign;
                _emptySign.Child = Logo.Picture(sign);
            }
            _emptyTitle.Text = Strings.T(title);
            _emptyLine.Text = Strings.T(line);
            _emptyLine.Visibility = line.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _emptyAction.Content = Strings.T(action);
            _emptyAction.Visibility = click is null ? Visibility.Collapsed : Visibility.Visible;
            _emptyClick = click;
        }
        if (_listMode == "locked")
        {
            Show(FluentIcons.Filled.Lock, "No locked chats", "", "", null);
            return;
        }
        if (_listMode == "archived")
        {
            Show(FluentIcons.Filled.Archive, "No archived chats", "Chats you archive stay here, out of the way.", "", null);
            return;
        }
        // Every chat that would be here is archived: say so, as WhatsApp does.
        bool allArchived = _filter != "all" && _allChats.Any(chat => chat.Archived && !chat.Locked && PassesFilter(chat));
        if (allArchived)
        {
            Show(FluentIcons.Filled.Archive, "All chats archived", "", "View archived chats", () => Select("archived"));
            return;
        }
        switch (_filter)
        {
            case "unread":
                Show(FluentIcons.Filled.ChatTick, "No unread chats", "You've seen it all.", "View all chats", ShowAll);
                break;
            case "favorites":
                Show(FluentIcons.Filled.Star, "No favorites yet", "Add chats to Favorites from their menu, to find them here quickly.", "View all chats", ShowAll);
                break;
            case "groups":
                Show(FluentIcons.Filled.People, "No group chats", "Groups you're in show here.", "View all chats", ShowAll);
                break;
            case "all":
                Show(FluentIcons.Filled.Chat, "No chats yet", "Start one with the + button above.", "", null);
                break;
            default:
                Show(FluentIcons.Filled.List, "No chats in this list", "Add chats to this list from their menu.", "View all chats", ShowAll);
                break;
        }
    }
}
