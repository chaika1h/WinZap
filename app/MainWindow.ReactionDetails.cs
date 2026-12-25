using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// A reaction chip clicked: who reacted with what, as WhatsApp's panel has
/// it. Tabs along the top, All and one for each emoji with its count; each
/// person with their picture and emoji, ours first ("Click to remove").
/// Someone's emoji clicked gives ours the same (or takes it back, when it is
/// ours already); along the foot, the quick reactions and the full picker.
/// It stays open and follows the reactions as they change.
/// </summary>
public sealed partial class MainWindow
{
    private Flyout? _reactionsFlyout;
    private StackPanel _reactionsBody = null!;
    private MessageItem? _reactionsFor;
    /// <summary>The tab shown: an emoji, or empty for All.</summary>
    private string _reactionsTab = "";
    /// <summary>The pictures in the list, by who they are, for theirs arriving.</summary>
    private readonly List<(string Sender, PersonPicture Picture)> _reactorPictures = [];

    private void ShowReactionDetails(MessageItem message, FrameworkElement target)
    {
        if (message.Reactions.Count == 0)
        {
            return;
        }
        _reactionsFlyout?.Hide();
        _reactionsFor = message;
        _reactionsTab = "";
        _reactionsBody = new StackPanel { Width = 320 };
        var flyout = new Flyout { Content = _reactionsBody };
        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(8)));
        flyout.FlyoutPresenterStyle = style;
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_reactionsFlyout, flyout))
            {
                _reactionsFlyout = null;
                _reactionsFor = null;
                _reactorPictures.Clear();
            }
        };
        _reactionsFlyout = flyout;
        FillReactionDetails();
        flyout.ShowAt(target);
    }

    /// <summary>The "reactions" event for the message whose panel is open:
    /// drawn again as it is now, or put away when none are left.</summary>
    private void ReactionDetailsChanged(string chat, string id)
    {
        if (_reactionsFlyout is null || _reactionsFor is not MessageItem message || message.Chat != chat || message.Id != id)
        {
            return;
        }
        if (message.Reactions.Count == 0)
        {
            _reactionsFlyout.Hide();
            return;
        }
        FillReactionDetails();
    }

    private void FillReactionDetails()
    {
        if (_reactionsFor is not MessageItem message)
        {
            return;
        }
        _reactionsBody.Children.Clear();
        _reactorPictures.Clear();
        // Each emoji given, the most given first (the first given breaking a tie).
        var groups = message.Reactions
            .Select((reaction, order) => (Reaction: reaction, Order: order))
            .GroupBy(entry => entry.Reaction.Emoji)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Min(entry => entry.Order))
            .Select(group => (Emoji: group.Key, Count: group.Count()))
            .ToList();
        if (_reactionsTab.Length > 0 && !groups.Any(group => group.Emoji == _reactionsTab))
        {
            _reactionsTab = "";
        }

        // The tabs: All, then each emoji, its count beside it.
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Padding = new Thickness(8, 8, 8, 0) };
        tabs.Children.Add(ReactionTab("", Strings.F($"All {message.Reactions.Count}")));
        foreach ((string emoji, int count) in groups)
        {
            tabs.Children.Add(ReactionTab(emoji, $"{emoji} {count}"));
        }
        _reactionsBody.Children.Add(new ScrollViewer
        {
            Content = tabs,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Disabled,
        });
        _reactionsBody.Children.Add(new Border
        {
            Height = 1,
            Background = Res<Brush>("DividerStrokeColorDefaultBrush"),
        });

        // Who: ours first, then the newest first, as WhatsApp lists them.
        var list = new StackPanel { Spacing = 2, Padding = new Thickness(6, 6, 6, 6) };
        IEnumerable<Reaction> shown = message.Reactions
            .Where(reaction => _reactionsTab.Length == 0 || reaction.Emoji == _reactionsTab)
            .Reverse()
            .OrderByDescending(reaction => reaction.Mine);
        foreach (Reaction reaction in shown)
        {
            list.Children.Add(ReactorRow(message, reaction));
        }
        _reactionsBody.Children.Add(new ScrollViewer
        {
            Content = list,
            MaxHeight = 300,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });

        // Ours, from here: the quick ones and the full picker.
        if (CanReact(message))
        {
            _reactionsBody.Children.Add(new Border
            {
                Height = 1,
                Background = Res<Brush>("DividerStrokeColorDefaultBrush"),
            });
            StackPanel row = EmojiRow(message, () => { });
            row.HorizontalAlignment = HorizontalAlignment.Center;
            row.Margin = new Thickness(8, 6, 8, 8);
            var more = new Button
            {
                Content = new FontIcon { Glyph = "\uE710", FontSize = 14 },
                Padding = new Thickness(8, 4, 8, 4),
                MinWidth = 0,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Stretch,
                CornerRadius = new CornerRadius(999),
            };
            ToolTipService.SetToolTip(more, Strings.T("More reactions"));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(more, Strings.T("More reactions"));
            Cursors.Hand(more);
            MenuHover(more);
            more.CornerRadius = new CornerRadius(999);
            more.Click += (_, _) => ShowMoreReactions(message, more, () => { });
            row.Children.Add(more);
            _reactionsBody.Children.Add(row);
        }
    }

    /// <summary>A tab: its words, and under them while chosen, the accent's
    /// short bar, as Fluent's tabs show the one selected.</summary>
    private FrameworkElement ReactionTab(string emoji, string text)
    {
        bool chosen = _reactionsTab == emoji;
        var label = new TextBlock
        {
            Text = text,
            FontWeight = chosen ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            Foreground = Res<Brush>(chosen ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 6),
        };
        var bar = new Border
        {
            Width = 16,
            Height = 3,
            CornerRadius = new CornerRadius(1.5),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = _reactionsFor?.AccentFillBrush ?? Res<Brush>("AccentFillColorDefaultBrush"),
            Opacity = chosen ? 1 : 0,
        };
        var face = new Grid { Padding = new Thickness(10, 6, 10, 0), MinWidth = 44 };
        face.Children.Add(label);
        face.Children.Add(bar);
        var tab = new Button
        {
            Content = face,
            Padding = new Thickness(0),
            MinWidth = 0,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tab, text);
        Cursors.Hand(tab);
        MenuHover(tab);
        tab.Click += (_, _) =>
        {
            if (_reactionsTab == emoji)
            {
                return;
            }
            _reactionsTab = emoji;
            FillReactionDetails();
        };
        return tab;
    }

    /// <summary>One person's row: picture, name, and their emoji. Ours is
    /// taken back by a click on the row; someone else's emoji clicked gives
    /// ours the same.</summary>
    private FrameworkElement ReactorRow(MessageItem message, Reaction reaction)
    {
        var row = new Grid
        {
            ColumnSpacing = 12,
            Padding = new Thickness(8, 6, 6, 6),
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(ReactorPicture(reaction));

        var who = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        who.Children.Add(new TextBlock { Text = reaction.Name, TextTrimming = TextTrimming.CharacterEllipsis });
        bool removable = reaction.Mine && CanReact(message);
        if (removable)
        {
            who.Children.Add(new TextBlock
            {
                Text = Strings.T("Click to remove"),
                Style = Res<Style>("CaptionTextBlockStyle"),
                Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            });
        }
        Grid.SetColumn(who, 1);
        row.Children.Add(who);

        FrameworkElement emoji;
        if (reaction.Mine || !CanReact(message))
        {
            emoji = new TextBlock { Text = reaction.Emoji, FontSize = 20, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        }
        else
        {
            // Theirs: the same from us with a click (or ours taken back,
            // when we gave this one too).
            bool same = message.MyReaction == reaction.Emoji;
            var button = new Button
            {
                Content = new TextBlock { Text = reaction.Emoji, FontSize = 20 },
                Width = 40,
                Height = 40,
                Padding = new Thickness(0),
                MinWidth = 0,
                CornerRadius = new CornerRadius(999),
                BorderThickness = new Thickness(0),
                Background = same ? Res<Brush>("SubtleFillColorTertiaryBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                VerticalAlignment = VerticalAlignment.Center,
            };
            string tip = same ? Strings.T("Remove your reaction") : Strings.F($"React {reaction.Emoji}");
            ToolTipService.SetToolTip(button, tip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tip);
            Cursors.Hand(button);
            MenuHover(button);
            // An emoji: a round fill under it, not a row's.
            button.CornerRadius = new CornerRadius(999);
            string given = reaction.Emoji;
            button.Click += (_, _) => React(message, given);
            emoji = button;
        }
        Grid.SetColumn(emoji, 2);
        row.Children.Add(emoji);

        if (removable)
        {
            Cursors.Hand(row);
            row.PointerEntered += (_, _) => row.Background = Res<Brush>("SubtleFillColorSecondaryBrush");
            row.PointerExited += (_, _) => row.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            row.Tapped += (_, _) => Engine.React(message.Chat, message.Id, "");
        }
        return row;
    }

    /// <summary>Their picture: ours, the chat with them, or asked for (and
    /// put in when it comes, ReactorPictureArrived).</summary>
    private PersonPicture ReactorPicture(Reaction reaction)
    {
        string sender = reaction.Mine ? _me : reaction.Sender;
        PersonPicture picture = Faces.Make(sender.Length > 0 ? sender : reaction.Name, reaction.Mine ? _meName.Text : reaction.Name, 32);
        picture.VerticalAlignment = VerticalAlignment.Center;
        if (reaction.Mine)
        {
            picture.ProfilePicture = _meAvatar.ProfilePicture;
            return picture;
        }
        if (sender.Length == 0)
        {
            return picture;
        }
        ImageSource? known = _allChats.FirstOrDefault(chat => chat.Id == sender)?.Avatar;
        if (known is null && !_senderAvatars.TryGetValue(sender, out known))
        {
            _senderAvatars[sender] = null;
            Engine.GetAvatar(sender);
        }
        picture.ProfilePicture = known;
        _reactorPictures.Add((sender, picture));
        return picture;
    }

    /// <summary>Someone's picture came while their row is shown.</summary>
    private void ReactorPictureArrived(string id, ImageSource? picture)
    {
        foreach ((string sender, PersonPicture shown) in _reactorPictures)
        {
            if (sender == id && picture is not null)
            {
                shown.ProfilePicture = picture;
            }
        }
    }
}
