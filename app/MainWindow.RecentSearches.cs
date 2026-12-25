using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace WinZap;

/// <summary>
/// Recent searches, as WhatsApp's: the chats opened from search results,
/// newest first, as round pictures under the tabs, as many as fit whole.
/// Clicking the empty box draws the strip out from under the tabs, the chats
/// below moving down with it as one piece. It goes back once something is typed, a chat is opened,
/// or the focus goes elsewhere.
/// Clear forgets them. A locked chat is never shown in it.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>How many recent searches are kept.</summary>
    private const int RecentSearchesKept = 8;

    /// <summary>The strip's frame (its height grows and shrinks, clipped),
    /// what is in it (fades and slides), and its row of chats.</summary>
    private Grid _recentSearches = null!;
    private StackPanel _recentBody = null!;
    private Grid _recentRow = null!;
    private Storyboard? _recentMotion;
    private bool _recentOpen;
    /// <summary>The strip's height with all of it out.</summary>
    private double _recentFull;
    /// <summary>What its tiles were made of, to make them only when that changes.</summary>
    private string _recentMade = "";

    /// <summary>Under the tabs, in a row of its own.</summary>
    private void BuildRecentSearches()
    {
        Button clear = InfoPieces.Small(InfoPieces.Words(Strings.T("Clear"), 12.5), () =>
        {
            _settings.RecentSearches.Clear();
            _settings.Save();
            HideRecentSearches();
        });
        ((TextBlock)clear.Content).Foreground = Theme.Brush("AccentTextFillColorPrimaryBrush");
        Grid heading = ListHeading("Recent searches", right: clear);
        heading.Padding = new Thickness(20, 4, 10, 0);

        _recentRow = new Grid { Margin = new Thickness(12, 0, 12, 0) };
        _recentBody = new StackPanel
        {
            Padding = new Thickness(0, 0, 0, 8),
            RenderTransform = new TranslateTransform(),
            Opacity = 0,
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = Theme.Brush("DividerStrokeColorDefaultBrush"),
            Children = { heading, _recentRow },
        };
        _recentSearches = new Grid { Height = 0, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Top };
        // A row as high as its content, whatever the strip's own height: laid
        // out in less, the content would be cut to its upper part.
        _recentSearches.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _recentSearches.Children.Add(_recentBody);
        // Only what fits in its height shows while it grows, and that is its
        // lower part: it hangs on the chats under it. Set as the height is,
        // so the two never part.
        _recentSearches.SizeChanged += (_, args) =>
        {
            _recentSearches.Clip = new RectangleGeometry { Rect = new Rect(0, 0, args.NewSize.Width, args.NewSize.Height) };
            ((TranslateTransform)_recentBody.RenderTransform).Y = Math.Min(0, args.NewSize.Height - _recentFull);
        };
        // Focus leaving the strip, and not for the box: it goes.
        _recentSearches.LostFocus += (_, _) => HideUnlessFocusedNearby();

        InsertListRow(Grid.GetRow(_listTabs.View) + 1, _recentSearches);
        // Wider or narrower, another number of them fits.
        ChatListPane.SizeChanged += (_, args) =>
        {
            if (_recentOpen && args.NewSize.Width != args.PreviousSize.Width)
            {
                FillRecentSearches();
            }
        };

        _searchBox.GotFocus += (_, _) => ShowRecentSearches();
        _searchBox.LostFocus += (_, _) => HideUnlessFocusedNearby();
    }

    /// <summary>A chat opened from the results: first among the recent searches.</summary>
    private void RememberSearch(string chat)
    {
        if (chat.Length == 0)
        {
            return;
        }
        _settings.RecentSearches.Remove(chat);
        _settings.RecentSearches.Insert(0, chat);
        if (_settings.RecentSearches.Count > RecentSearchesKept)
        {
            _settings.RecentSearches.RemoveRange(RecentSearchesKept, _settings.RecentSearches.Count - RecentSearchesKept);
        }
        _settings.Save();
    }

    /// <summary>Out, when the box is empty and there is something to show.</summary>
    private void ShowRecentSearches()
    {
        // Out already (focus back to the box from a chat in it): as it is.
        if (_recentOpen || SearchQuery.Length > 0)
        {
            return;
        }
        if (!FillRecentSearches())
        {
            HideRecentSearches();
            return;
        }
        AnimateRecentSearches(open: true);
    }

    /// <summary>The newest of them, as many as fit side by side.</summary>
    /// <returns>There are some.</returns>
    private bool FillRecentSearches()
    {
        int fit = Math.Clamp((int)((ChatListPane.ActualWidth - 24) / 68), 3, RecentSearchesKept);
        List<string> shown = _settings.RecentSearches.Where(id => !HiddenChat(id)).Take(fit).ToList();
        string made = fit + "\u0001" + string.Join('\u0001', shown.Select(id =>
            $"{id}\u0002{RecentName(id)}\u0002{_allChats.FirstOrDefault(chat => chat.Id == id)?.AvatarPath}"));
        if (made != _recentMade)
        {
            _recentMade = made;
            _recentRow.Children.Clear();
            _recentRow.ColumnDefinitions.Clear();
            for (int index = 0; index < fit; index++)
            {
                _recentRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }
            for (int index = 0; index < shown.Count; index++)
            {
                Button tile = RecentSearchTile(shown[index]);
                Grid.SetColumn(tile, index);
                _recentRow.Children.Add(tile);
            }
        }
        return shown.Count > 0;
    }

    private void HideRecentSearches()
    {
        if (_recentOpen)
        {
            AnimateRecentSearches(open: false);
        }
    }

    /// <summary>Focus went from the box or the strip: kept while it is in
    /// either of them (a chat in it being clicked), else the strip goes.</summary>
    private void HideUnlessFocusedNearby()
    {
        if (Content?.XamlRoot is not XamlRoot root || FocusManager.GetFocusedElement(root) is not DependencyObject focused)
        {
            HideRecentSearches();
            return;
        }
        for (DependencyObject? at = focused; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (ReferenceEquals(at, _recentSearches) || ReferenceEquals(at, _searchBox))
            {
                return;
            }
        }
        HideRecentSearches();
    }

    private string RecentName(string id) => _allChats.FirstOrDefault(chat => chat.Id == id)?.Name
        ?? _contacts.FirstOrDefault(contact => contact.Id == id).Name
        ?? Phone.Name(id);

    /// <summary>One recent search: its picture and name; clicked, its chat opens.</summary>
    private Button RecentSearchTile(string id)
    {
        string name = RecentName(id);
        PersonPicture picture = Picture(id, name, IsGroupId(id), 44);
        picture.HorizontalAlignment = HorizontalAlignment.Center;
        TextBlock words = InfoPieces.Words(IsGroupId(id) ? name : name.Split(' ')[0], 12);
        words.HorizontalAlignment = HorizontalAlignment.Center;
        Button tile = PanelTab.Quiet(new StackPanel { Spacing = 5, Children = { picture, words } }, 80, 8);
        tile.Padding = new Thickness(3, 0, 3, 0);
        tile.HorizontalAlignment = HorizontalAlignment.Stretch;
        tile.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        ToolTipService.SetToolTip(tile, name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, name);
        tile.Click += (_, _) =>
        {
            RememberSearch(id);
            HideRecentSearches();
            OpenChatById(id, name);
        };
        return tile;
    }

    /// <summary>The strip out to its content's height, or back to none, from
    /// wherever it is. It moves the whole list, a long way for something this
    /// size: on curves that set off and arrive softly. (On Fluent's sharpest,
    /// for small things, more than half of the way went by in one frame.)</summary>
    private void AnimateRecentSearches(bool open)
    {
        _recentOpen = open;
        double from = _recentSearches.ActualHeight, fromOpacity = _recentBody.Opacity;
        _recentMotion?.Stop();
        _recentMotion = null;
        if (open)
        {
            if (_recentSearches.Visibility == Visibility.Collapsed)
            {
                from = 0;
                fromOpacity = 0;
            }
            _recentSearches.Visibility = Visibility.Visible;
            _recentBody.Measure(new Size(Math.Max(1, ChatListPane.ActualWidth), double.PositiveInfinity));
            _recentFull = _recentBody.DesiredSize.Height;
        }
        double to = open ? _recentFull : 0;
        // Its own values where it ends; the motion runs over them.
        _recentSearches.Height = to;
        _recentBody.Opacity = open ? 1 : 0;
        if (!_uiSettings.AnimationsEnabled)
        {
            _recentSearches.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        var motion = new Storyboard();
        motion.Children.Add(open
            ? Motion.Tween(_recentSearches, "Height", from, to, Motion.Slow, Motion.DecelerateMin, layout: true)
            : Motion.Tween(_recentSearches, "Height", from, to, Motion.Normal, Motion.EasyEase, layout: true));
        motion.Children.Add(Motion.Tween(_recentBody, "Opacity", fromOpacity, open ? 1 : 0, open ? Motion.Normal : Motion.Fast, Motion.EasyEase));
        motion.Completed += (_, _) =>
        {
            motion.Stop();
            if (!ReferenceEquals(_recentMotion, motion))
            {
                return;
            }
            _recentMotion = null;
            if (!open)
            {
                _recentSearches.Visibility = Visibility.Collapsed;
            }
        };
        _recentMotion = motion;
        // Once the tiles, or the first results, are laid out.
        Motion.BeginAfterLayout(_recentSearches, motion, () => ReferenceEquals(_recentMotion, motion));
    }
}
