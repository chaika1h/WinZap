using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// Where the chat list stands: a button back to its top once it is scrolled
/// down, with how many chats have something new up there since; and its place
/// kept while another section has the list.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>So far down, the way back is worth a button.</summary>
    private const double FarDown = 260;

    private Grid _topPart = null!;
    private Button _topButton = null!;
    private TextBlock _topCount = null!;
    private bool _topShown;

    /// <summary>Chats written in while the list's top was out of sight.</summary>
    private readonly HashSet<ChatItem> _newAbove = new(ReferenceEqualityComparer.Instance);

    /// <summary>On its way to the top until then: what is put in order on the
    /// way leaves the list going there.</summary>
    private long _toTopUntil;

    private void BuildListTop()
    {
        _topCount = InfoPieces.Words("", 13, strong: true);
        _topButton = new Button
        {
            Height = 36,
            MinWidth = 36,
            Padding = new Thickness(9, 0, 9, 0),
            CornerRadius = new CornerRadius(18),
            Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("SolidBackgroundFillColorTertiaryBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            Shadow = new ThemeShadow(),
            Translation = new System.Numerics.Vector3(0, 0, 16),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                Children = { FluentIcons.Make(FluentIcons.ArrowUp, 17, Theme.Brush("AccentTextFillColorPrimaryBrush")), _topCount },
            },
        };
        ToolTipService.SetToolTip(_topButton, Strings.T("Go to the top"));
        _topButton.Click += (_, _) => ListToTop();
        // What moves and fades holds it: its shadow is its own.
        _topPart = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 16),
            Visibility = Visibility.Collapsed,
            Children = { _topButton },
        };
        Canvas.SetZIndex(_topPart, 4);
        Grid.SetRow(_topPart, Grid.GetRow(ChatList));
        ChatListPane.Children.Add(_topPart);

        // The title goes there too.
        ToolTipService.SetToolTip(ListTitle, Strings.T("Go to the top"));
        Cursors.Clickable(ListTitle).Tapped += (_, _) => ListToTop();

        ChatList.Loaded += (_, _) => WatchListScroll();
        ChatList.SizeChanged += (_, _) => WatchListScroll();
        ChatList.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => UpdateListTop());
    }

    private void WatchListScroll()
    {
        if (_chatScroll is null && Descendant<ScrollViewer>(ChatList) is ScrollViewer scroll)
        {
            _chatScroll = scroll;
            scroll.ViewChanged += (_, _) =>
            {
                DropQuick();
                UpdateListTop();
            };
        }
    }

    /// <summary>The button, and the line under the tabs, for where the list
    /// stands now.</summary>
    private void UpdateListTop()
    {
        if (_topPart is null)
        {
            return;
        }
        double down = _chatScroll?.VerticalOffset ?? 0;
        if (down <= 1)
        {
            _newAbove.Clear();
        }
        else if (_newAbove.Count > 0)
        {
            _newAbove.RemoveWhere(chat => !chat.IsNew);
        }
        bool listed = ChatList.Visibility == Visibility.Visible;
        _listTabs.Lined = !listed || down > 1;
        int fresh = _newAbove.Count;
        bool show = listed && (down > FarDown || (down > 1 && fresh > 0)) && Environment.TickCount64 >= _toTopUntil;
        if (show)
        {
            string told = fresh > 0 ? Strings.F($"{fresh} new") : "";
            if (_topCount.Text != told || AutomationProperties.GetName(_topButton).Length == 0)
            {
                _topCount.Text = told;
                _topCount.Visibility = told.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                AutomationProperties.SetName(_topButton, told.Length > 0 ? $"{Strings.T("Go to the top")}, {told}" : Strings.T("Go to the top"));
            }
        }
        if (show == _topShown)
        {
            return;
        }
        _topShown = show;
        if (show)
        {
            Motion.Cancel(_topPart);
            _topPart.Visibility = Visibility.Visible;
            Motion.SlideUp(_topPart, 12);
        }
        else
        {
            Motion.Leave(_topPart, 12);
        }
    }

    /// <summary>What was just written in, when the list's top can't be seen.</summary>
    private void CountAbove()
    {
        if (_risen.Count == 0 || AtListTop)
        {
            return;
        }
        foreach (ChatItem chat in _risen)
        {
            if (!chat.LastFromMe && !chat.Muted && chat.IsNew && Chats.Contains(chat))
            {
                _newAbove.Add(chat);
            }
        }
    }

    /// <summary>To the top, seen going there. From far down most of the way is
    /// gone at once: rows passed at that speed would only flash by unmade; the
    /// last screens glide.</summary>
    private void ListToTop()
    {
        if (ChatList.Visibility != Visibility.Visible)
        {
            _foundRows.ToTop();
            return;
        }
        if (_chatScroll is not ScrollViewer scroll || scroll.VerticalOffset < 0.5)
        {
            return;
        }
        _newAbove.Clear();
        if (!Motion.Enabled)
        {
            scroll.ChangeView(null, 0, null, true);
            return;
        }
        _toTopUntil = Environment.TickCount64 + 700;
        UpdateListTop();
        if (scroll.VerticalOffset <= scroll.ViewportHeight * 3)
        {
            scroll.ChangeView(null, 0, null, false);
            return;
        }
        scroll.ChangeView(null, scroll.ViewportHeight * 2, null, true);
        // Once the rows there are made.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => scroll.ChangeView(null, 0, null, false));
    }

    // --- its place in each section ------------------------------------------------------

    /// <summary>The first chat in view in each section that has the list, when
    /// that isn't its first.</summary>
    private readonly Dictionary<string, ChatItem> _listPlaces = new();

    /// <summary>Another section takes the list: where this one stood.</summary>
    private void KeepListPlace()
    {
        _listPlaces.Remove(_listMode);
        if (!AtListTop && ChatList.ItemsPanelRoot is ItemsStackPanel { FirstVisibleIndex: > 0 } panel && panel.FirstVisibleIndex < Chats.Count)
        {
            _listPlaces[_listMode] = Chats[panel.FirstVisibleIndex];
        }
    }

    /// <summary>Another list has been put in: at its top, or where it stood
    /// when it was last seen.</summary>
    private void PlaceList(ChatItem? first)
    {
        DropQuick();
        if (first is not null && Chats.Contains(first))
        {
            ChatList.ScrollIntoView(first, ScrollIntoViewAlignment.Leading);
        }
        else if (_chatScroll is { VerticalOffset: > 0 } scroll)
        {
            scroll.ChangeView(null, 0, null, true);
        }
    }
}
