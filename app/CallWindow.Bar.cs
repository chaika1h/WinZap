using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace WinZap;

/// <summary>
/// The buttons under a call. The microphone, the camera and hanging up are
/// always there; what is between them is there as far as the window is wide,
/// and the rest under "More".
/// </summary>
internal sealed partial class CallWindow
{
    private const string MoreGlyph = "\uE712";
    /// <summary>One of the buttons between, and the space to the next.</summary>
    private const double SpareWidth = 40;
    private const double BarSpacing = 4;

    /// <summary>A button that may give way.</summary>
    /// <param name="Sign">Its sign in the menu: a glyph, or a shape.</param>
    /// <param name="Fits">Whether this call has any use for it.</param>
    private sealed record Spare(ButtonBase Button, string Sign, Func<string> Words, Func<bool> Fits, Action Press);

    /// <summary>The first gives way last.</summary>
    private readonly List<Spare> _spares = new();
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = BarSpacing, VerticalAlignment = VerticalAlignment.Center };
    private StackPanel _between = null!;
    private ToggleButton _handButton = null!;
    private Button _more = null!;

    /// <summary>The buttons in the bar's middle, in their order there.</summary>
    private StackPanel Between()
    {
        bool Several() => _group || _link;
        ToggleButton share = ShareButton();
        Flyout reactions = ReactionFlyout();
        Button react = IconButton(EmojiGlyph, Strings.T("Reactions"), () => { });
        react.Flyout = reactions;
        _handButton = new ToggleButton
        {
            Content = new TextBlock { Text = "✋", FontSize = 15, VerticalAlignment = VerticalAlignment.Center },
            Width = SpareWidth,
            Height = 40,
            Padding = new Thickness(0),
        };
        Tip(_handButton, Strings.T("Raise hand"));
        _handButton.Checked += (_, _) => SetOwnHand(true);
        _handButton.Unchecked += (_, _) => SetOwnHand(false);
        Button people = IconButton(PeopleGlyph, Strings.T("Participants"), ToggleDrawer);
        Button add = IconButton(AddPersonGlyph, Strings.T("Add people"), AddPeople);
        Button link = IconButton(LinkGlyph, Strings.T("Copy call link"), CopyCallLink);
        Button chat = IconButton(ChatGlyph, Strings.T("Message"), () => ChatPressed?.Invoke());
        Button small = IconButton(CompactGlyph, Strings.T("Compact mode"), () => SetCompact(true));
        _more = IconButton(MoreGlyph, Strings.T("More"), () => { });
        _more.Flyout = MoreMenu();
        _more.Visibility = Visibility.Collapsed;

        _spares.Add(new Spare(share, ShareShape, () => ShareWords, () => _video, ToggleShare));
        _spares.Add(new Spare(_handButton, "\uE7C9", () => Strings.T("Raise hand"), Several, () => _handButton.IsChecked = !_handRaised));
        _spares.Add(new Spare(people, PeopleGlyph, () => Strings.T("Participants"), Several, ToggleDrawer));
        _spares.Add(new Spare(small, CompactGlyph, () => Strings.T("Compact mode"), () => true, () => SetCompact(true)));
        // Direct 1:1 call reactions need whatsapp-rust 0.10; keep them to group and link calls until then.
        _spares.Add(new Spare(react, EmojiGlyph, () => Strings.T("Reactions"), Several, () => reactions.ShowAt(_more)));
        _spares.Add(new Spare(chat, ChatGlyph, () => Strings.T("Message"), () => true, () => ChatPressed?.Invoke()));
        _spares.Add(new Spare(add, AddPersonGlyph, () => Strings.T("Add people"), () => true, AddPeople));
        _spares.Add(new Spare(link, LinkGlyph, () => Strings.T("Copy call link"), () => _link, CopyCallLink));

        _between = new StackPanel { Orientation = Orientation.Horizontal, Spacing = BarSpacing, Resources = Xaml.Load<ResourceDictionary>(SubtleButtons) };
        foreach (ButtonBase button in new ButtonBase[] { share, react, _handButton, people, add, link, chat, small, _more })
        {
            _between.Children.Add(button);
        }
        return _between;
    }

    private void AddPeople()
    {
        if (_group || _link)
        {
            AddPeoplePressed?.Invoke();
        }
        else
        {
            Notice(Strings.T("People can be added to group calls. Start one from a group."), lasting: false);
        }
    }

    /// <summary>The buttons that gave way, by their names.</summary>
    private MenuFlyout MoreMenu()
    {
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.Top, AreOpenCloseAnimationsEnabled = false };
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            foreach (Spare spare in _spares)
            {
                if (spare.Button.Visibility == Visibility.Visible || !spare.Fits())
                {
                    continue;
                }
                var item = new MenuFlyoutItem
                {
                    Text = spare.Words(),
                    Icon = spare.Sign.Length == 1
                        ? new FontIcon { Glyph = spare.Sign }
                        : new PathIcon { Data = Ui.ShapeOf(spare.Sign), Width = 20, Height = 20 },
                    IsEnabled = spare.Button.IsEnabled,
                };
                // Once the menu is gone: what it opens may be in its place.
                item.Click += (_, _) => DispatcherQueue.TryEnqueue(() => spare.Press());
                menu.Items.Add(item);
            }
        };
        menu.Opened += (_, _) =>
        {
            ThemePopup();
            Motion.MenuIn(menu);
        };
        return menu;
    }

    /// <summary>As many of the buttons as there is room for. Told whenever
    /// the window's width, or what the bar holds, changes.</summary>
    private void FitBar()
    {
        int wanted = _spares.Count(spare => spare.Fits());
        int shown = wanted;
        // Before it is first laid out nothing is known of any width.
        if (_bar.ActualWidth > 0 && _mic.DesiredSize.Width > 0)
        {
            double around = _controls.Padding.Left + _controls.Padding.Right + _controls.BorderThickness.Left + _controls.BorderThickness.Right;
            double others = _buttons.Children
                .Where(child => child != _between && child.Visibility == Visibility.Visible)
                .Sum(child => child.DesiredSize.Width + BarSpacing);
            shown = BarFit.Shown(_bar.ActualWidth - around - others, wanted, SpareWidth, BarSpacing);
        }
        int left = shown;
        foreach (Spare spare in _spares)
        {
            spare.Button.Visibility = spare.Fits() && left-- > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        _more.Visibility = shown < wanted ? Visibility.Visible : Visibility.Collapsed;
        FitAbout();
    }
}

/// <summary>How many buttons of a row are shown.</summary>
internal static class BarFit
{
    /// <summary>All that are wanted, when they fit; else as many as leave
    /// room for the one that holds the rest.</summary>
    public static int Shown(double room, int wanted, double each, double spacing)
    {
        int fit = Math.Max(0, (int)Math.Floor((room + spacing) / (each + spacing)));
        return fit >= wanted ? wanted : Math.Max(0, fit - 1);
    }
}
