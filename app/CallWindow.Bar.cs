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
    /// <summary>One of the buttons between, and the space to the next.</summary>
    private const double SpareWidth = CallKey.Size;
    private const double BarSpacing = 4;

    /// <summary>A button that may give way.</summary>
    /// <param name="Sign">Its icon in the menu.</param>
    /// <param name="Fits">Whether this call has any use for it.</param>
    private sealed record Spare(CallKey Key, Func<string> Sign, Func<string> Words, Func<bool> Fits, Action Press);

    /// <summary>The first gives way last.</summary>
    private readonly List<Spare> _spares = new();
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = BarSpacing, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _micGroup = new() { Orientation = Orientation.Horizontal, Spacing = 1 };
    private StackPanel _between = null!;
    private CallKey _hand = null!;
    private CallKey _more = null!;

    /// <summary>The buttons in the bar's middle, in their order there.</summary>
    private StackPanel Between()
    {
        bool Several() => _group || _link;
        Flyout reactions = ReactionFlyout();
        CallKey share = ShareButton();
        var react = new CallKey(FluentIcons.Emoji, Strings.T("Reactions"));
        react.Button.Flyout = reactions;
        _hand = new CallKey(FluentIcons.Hand, Strings.T("Raise hand"), () => SetOwnHand(!_handRaised));
        var people = new CallKey(FluentIcons.People, Strings.T("Participants"), ToggleDrawer);
        var add = new CallKey(FluentIcons.PersonAdd, Strings.T("Add people"), AddPeople);
        var link = new CallKey(FluentIcons.Link, Strings.T("Copy call link"), CopyCallLink);
        var chat = new CallKey(FluentIcons.Chat, Strings.T("Message"), () => ChatPressed?.Invoke());
        var small = new CallKey(FluentIcons.PipIn, Strings.T("Compact mode"), () => SetCompact(true));
        _more = new CallKey(FluentIcons.More, Strings.T("More"));
        _more.Button.Flyout = MoreMenu();
        _more.Button.Visibility = Visibility.Collapsed;

        _spares.Add(new Spare(share, () => _sharing ? FluentIcons.ShareStop : FluentIcons.ShareScreen, () => ShareWords, () => _video && _state == "active", ToggleShare));
        _spares.Add(new Spare(_hand, () => _handRaised ? FluentIcons.HandUp : FluentIcons.Hand, () => _handRaised ? Strings.T("Lower hand") : Strings.T("Raise hand"), Several, () => SetOwnHand(!_handRaised)));
        _spares.Add(new Spare(people, () => FluentIcons.People, () => Strings.T("Participants"), Several, ToggleDrawer));
        _spares.Add(new Spare(small, () => FluentIcons.PipIn, () => Strings.T("Compact mode"), () => true, () => SetCompact(true)));
        // Direct 1:1 call reactions need whatsapp-rust 0.10; keep them to group and link calls until then.
        _spares.Add(new Spare(react, () => FluentIcons.Emoji, () => Strings.T("Reactions"), Several, () => reactions.ShowAt(_more.Button)));
        _spares.Add(new Spare(chat, () => FluentIcons.Chat, () => Strings.T("Message"), () => true, () => ChatPressed?.Invoke()));
        _spares.Add(new Spare(add, () => FluentIcons.PersonAdd, () => Strings.T("Add people"), () => true, AddPeople));
        _spares.Add(new Spare(link, () => FluentIcons.Link, () => Strings.T("Copy call link"), () => _link, CopyCallLink));

        _between = new StackPanel { Orientation = Orientation.Horizontal, Spacing = BarSpacing };
        foreach (CallKey key in new[] { share, react, _hand, people, add, link, chat, small, _more })
        {
            _between.Children.Add(key.Button);
        }
        return _between;
    }

    private void AddPeople()
    {
        // A person's call goes on as a group's, once they are in it.
        if (_group || _link || _state == "active")
        {
            AddPeoplePressed?.Invoke();
        }
        else
        {
            Notice(Strings.T("You can add people once the call is answered."), lasting: false);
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
                if (spare.Key.Button.Visibility == Visibility.Visible || !spare.Fits())
                {
                    continue;
                }
                var item = new MenuFlyoutItem
                {
                    Text = spare.Words(),
                    Icon = FluentIcons.ForMenu(spare.Sign()),
                    IsEnabled = spare.Key.Button.IsEnabled,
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
        if (_bar.ActualWidth > 0 && _micGroup.DesiredSize.Width > 0)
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
            Button button = spare.Key.Button;
            bool seen = spare.Fits() && left-- > 0;
            if (seen && button.Visibility != Visibility.Visible && _bar.ActualWidth > 0)
            {
                Motion.PopIn(button);
            }
            button.Visibility = seen ? Visibility.Visible : Visibility.Collapsed;
        }
        _more.Button.Visibility = shown < wanted ? Visibility.Visible : Visibility.Collapsed;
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
