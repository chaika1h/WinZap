using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// The filters above the chat list (All, Unread, Favorites, Groups and the
/// user's own lists, as on the phone), and putting chats into lists.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>all, unread, favorites, groups, or list:ID.</summary>
    private string _filter = "all";
    /// <summary>The tabs over the list: the filters, or while something is
    /// searched for, its kinds (MainWindow.SearchResults.cs).</summary>
    private ListTabs _listTabs = null!;
    /// <summary>The user's lists, as (id, name), in the phone's order.</summary>
    private List<(string Id, string Name)> _lists = new();

    private void BuildFilterBar()
    {
        _listTabs = new ListTabs(PickListTab, Strings.T("Lists"), ShowTabMenu, menu: OwnListMenu);
        // A row of its own between the list's header and the list.
        ChatListPane.RowDefinitions.Insert(1, new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(ChatList, 2);
        Grid.SetRow(_listTabs.View, 1);
        ChatListPane.Children.Add(_listTabs.View);
        ShowListTabs();
        BuildEmptyList();
        BuildListTop();
        BuildQuick();
    }

    /// <summary>The filters, in order: key and name.</summary>
    private List<(string Key, string Name)> FilterNames()
    {
        var names = new List<(string, string)>
        {
            ("all", Strings.T("All")),
            ("unread", Strings.T("Unread")),
            ("favorites", Strings.T("Favorites")),
            ("groups", Strings.T("Groups")),
        };
        names.AddRange(_lists.Select(list => ("list:" + list.Id, list.Name)));
        return names;
    }

    private void ShowListTabs()
    {
        bool searching = _searchBox is not null && SearchQuery.Length > 0;
        // The filters belong to the Chats list.
        _listTabs.View.Visibility = searching || _listMode == "chats" ? Visibility.Visible : Visibility.Collapsed;
        if (searching)
        {
            _listTabs.Show(FoundKinds.Select(kind => (kind.Key, Strings.T(kind.Name), 0)), _foundKind, moreAlways: false);
            return;
        }
        // Each with how many unread chats it holds, as WhatsApp's.
        List<ChatItem> unread = _allChats.Where(chat => !chat.Archived && !chat.Locked && chat.IsNew).ToList();
        _listTabs.Show(FilterNames().Select(filter => (filter.Key, filter.Name, filter.Key switch
        {
            "all" => 0,
            "unread" => unread.Count,
            "favorites" => unread.Count(chat => chat.Favorite),
            "groups" => unread.Count(chat => chat.IsGroup),
            _ => unread.Count(chat => chat.Lists.Contains(filter.Key[5..])),
        })), _filter, moreAlways: true);
    }

    private void PickListTab(string key)
    {
        if (key.StartsWith(FoundKindMark, StringComparison.Ordinal))
        {
            PickFoundKind(key);
        }
        else
        {
            SetFilter(key);
        }
    }

    /// <summary>Chooses a filter (from its tab or the ▾); the one there
    /// already goes back to the list's top.</summary>
    private void SetFilter(string key)
    {
        if (_filter == key)
        {
            ListToTop();
            return;
        }
        _filter = key;
        // A chat kept in Unread while it was read goes once that is left.
        _keptInUnread = null;
        ApplyChatFilter(another: true);
        PlaceList(null);
        Motion.TakePlace(ChatList);
    }

    /// <summary>The ▾'s menu, as WhatsApp's: every list, the chosen one
    /// ticked, then New list. The tick is the item's icon, in the column
    /// New list's + takes (a toggle's own tick sits in a column of its
    /// own before that one, leaving a gap).</summary>
    private void ShowTabMenu(FrameworkElement anchor)
    {
        var menu = WindowMenu(FlyoutPlacementMode.BottomEdgeAlignedRight);
        bool searching = SearchQuery.Length > 0;
        string picked = searching ? _foundKind : _filter;
        foreach ((string key, string name) in searching ? FoundKinds.Select(kind => (kind.Key, Strings.T(kind.Name))) : FilterNames())
        {
            var item = new MenuFlyoutItem
            {
                Text = name,
                Icon = picked == key ? new FontIcon { Glyph = "\uE73E" } : null,
            };
            item.Click += (_, _) => PickListTab(key);
            menu.Items.Add(item);
        }
        if (!searching)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem(Strings.T("New list"), "\uE710", () => _ = NewListAsync(null)));
            if (_lists.Count > 0)
            {
                menu.Items.Add(Each(Strings.T("Rename list"), "\uE8AC", RenameListAsync));
                menu.Items.Add(Each(Strings.T("Delete list"), "\uE74D", DeleteListAsync));
            }
        }
        menu.ShowAt(anchor);

        // The user's own lists beside it, to say which.
        MenuFlyoutSubItem Each(string text, string glyph, Func<string, string, Task> action)
        {
            MenuFlyoutSubItem sub = SubMenu(text, glyph);
            foreach ((string id, string name) in _lists)
            {
                var item = new MenuFlyoutItem { Text = name };
                item.Click += (_, _) => _ = action(id, name);
                sub.Items.Add(item);
            }
            return sub;
        }
    }

    /// <summary>A right-clicked tab's menu: only the user's own lists have one.</summary>
    private MenuFlyout? OwnListMenu(string key)
    {
        (string id, string name) = _lists.FirstOrDefault(list => "list:" + list.Id == key);
        if (id is null)
        {
            return null;
        }
        MenuFlyout menu = WindowMenu();
        menu.Items.Add(MenuItem(Strings.T("Rename list"), "\uE8AC", () => _ = RenameListAsync(id, name)));
        menu.Items.Add(MenuItem(Strings.T("Delete list"), "\uE74D", () => _ = DeleteListAsync(id, name)));
        return menu;
    }

    /// <summary>The chat opened from Unread, kept there while it is read.</summary>
    private ChatItem? _keptInUnread;

    /// <summary>Whether a chat in the Chats list passes the chosen filter.</summary>
    private bool PassesFilter(ChatItem chat) => _filter switch
    {
        "unread" => chat.IsNew || chat == _keptInUnread,
        "favorites" => chat.Favorite,
        "groups" => chat.IsGroup,
        _ when _filter.StartsWith("list:", StringComparison.Ordinal) => chat.Lists.Contains(_filter[5..]),
        _ => true,
    };

    /// <summary>The lists came with the chat list: new chips if they changed.</summary>
    private void SyncLists(JsonElement lists)
    {
        var latest = lists.EnumerateArray()
            .Select(list => (list.GetProperty("id").GetString() ?? "", list.GetProperty("name").GetString() ?? ""))
            .ToList();
        if (latest.SequenceEqual(_lists))
        {
            return;
        }
        _lists = latest;
        // A list that is gone cannot stay chosen.
        if (_filter.StartsWith("list:", StringComparison.Ordinal) && !_lists.Any(list => "list:" + list.Id == _filter))
        {
            _filter = "all";
        }
        ShowListTabs();
    }

    /// <summary>Asks for a name and makes the list; with a chat, puts it in.</summary>
    private async Task NewListAsync(ChatItem? chat)
    {
        if (await AskListNameAsync(Strings.T("New list"), Strings.T("Create"), "") is not { } name)
        {
            return;
        }
        _pendingListChat = chat?.Id;
        _pendingListName = name;
        Engine.CreateList(name);
    }

    private async Task RenameListAsync(string id, string before)
    {
        if (await AskListNameAsync(Strings.T("Rename list"), Strings.T("Save"), before) is { } name)
        {
            Engine.RenameList(id, name);
        }
    }

    /// <summary>A list's name, or null when it was left as it is.</summary>
    private async Task<string?> AskListNameAsync(string title, string button, string before)
    {
        var name = new TextBox { PlaceholderText = Strings.T("List name"), MaxLength = 30, Text = before };
        // To be typed over.
        name.Loaded += (_, _) => name.SelectAll();
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = title,
            Content = name,
            PrimaryButtonText = button,
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        bool New() => name.Text.Trim() is { Length: > 0 } text && text != before;
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = New();
        return await HeadedDialog.AskAsync(dialog) == ContentDialogResult.Primary && New() ? name.Text.Trim() : null;
    }

    private async Task DeleteListAsync(string id, string name)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.F($"Delete the list {name}?"),
            Content = Strings.T("Its chats stay where they are. The list is deleted on your phone too."),
            PrimaryButtonText = Strings.T("Delete list"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await HeadedDialog.AskAsync(dialog) == ContentDialogResult.Primary)
        {
            Engine.DeleteList(id);
        }
    }

    /// <summary>A chat to put into the list being made, once it exists.</summary>
    private string? _pendingListChat;
    private string? _pendingListName;

    /// <summary>The list made for a chat has arrived: put the chat in it.</summary>
    private void PlacePendingChat()
    {
        if (_pendingListChat is null || _pendingListName is null)
        {
            return;
        }
        (string Id, string Name) made = _lists.LastOrDefault(list => list.Name == _pendingListName);
        if (made.Id is null)
        {
            return;
        }
        Engine.SetListChat(made.Id, _pendingListChat, true);
        _pendingListChat = null;
        _pendingListName = null;
    }

    /// <summary>"Add to list": a check for each list, and a new one.</summary>
    private MenuFlyoutSubItem ListMenu(ChatItem chat)
    {
        var sub = SubMenu(Strings.T("Add to list"), "");
        foreach ((string id, string name) in _lists)
        {
            bool inList = chat.Lists.Contains(id);
            var item = new ToggleMenuFlyoutItem { Text = name, IsChecked = inList };
            item.Click += (_, _) => Engine.SetListChat(id, chat.Id, !inList);
            sub.Items.Add(item);
        }
        if (_lists.Count > 0)
        {
            sub.Items.Add(new MenuFlyoutSeparator());
        }
        sub.Items.Add(MenuItem(Strings.T("New list…"), "", () => _ = NewListAsync(chat)));
        return sub;
    }
}
