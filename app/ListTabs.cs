using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace WinZap;

/// <summary>
/// The tabs over the chat list: its filters and the user's own lists, or what
/// kind of thing is searched for; and in a message's info, how far it got with
/// whom. As many show as fit, in order, the picked one always among them; the
/// others are under the ▾ at the end.
/// </summary>
internal sealed class ListTabs
{
    /// <summary>A list's own name is cut there.</summary>
    private const double Widest = 160;
    private const double Side = 8;

    private readonly Action<string> _pick;
    private readonly Func<string, MenuFlyout?>? _menu;
    private readonly Grid _place;
    private readonly Border _line;
    private readonly Button _more;
    private List<(string Key, string Look, PanelTab Tab)> _tabs = new();
    private List<PanelTab> _shown = new();
    private PanelStrip? _strip;
    private string _picked = "";
    private bool _moreAlways;
    private readonly bool _tight, _exact;

    public Grid View { get; }

    /// <param name="pick">Told the key of the tab clicked.</param>
    /// <param name="more">Opens the ▾'s menu at it.</param>
    /// <param name="tight">Closer to each other, in a narrow box.</param>
    /// <param name="exact">Their numbers are told whole, however large.</param>
    /// <param name="menu">A right-clicked tab's menu, by its key; none for those without one.</param>
    public ListTabs(Action<string> pick, string moreTip, Action<FrameworkElement> more, bool tight = false, bool exact = false,
        Func<string, MenuFlyout?>? menu = null)
    {
        _menu = menu;
        _tight = tight;
        _exact = exact;
        _pick = pick;
        _place = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        _more = InfoPieces.Quiet(FluentIcons.MakeSmall(FluentIcons.Small.ChevronDown, 14, Theme.Brush("TextFillColorSecondaryBrush")),
            30, moreTip, () => { });
        _more.Width = 30;
        _more.HorizontalAlignment = HorizontalAlignment.Right;
        _more.VerticalAlignment = VerticalAlignment.Center;
        _more.Click += (_, _) => more(_more);
        _line = new Border
        {
            Height = 1,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = Theme.Brush("DividerStrokeColorDefaultBrush"),
            Opacity = 0,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) },
        };
        _place.Margin = new Thickness(Side, 0, 0, 0);
        _more.Margin = new Thickness(0, 0, 12, 0);
        View = new Grid { Height = 44, Children = { _place, _more, _line } };
        View.SizeChanged += (_, args) =>
        {
            if (args.NewSize.Width != args.PreviousSize.Width)
            {
                Fit();
            }
        };
    }

    /// <summary>A line under them: rows go by there.</summary>
    public bool Lined
    {
        set => _line.Opacity = value ? 1 : 0;
    }

    /// <summary>These tabs, each with how much is new in it.</summary>
    /// <param name="moreAlways">There is more under the ▾ than what doesn't fit.</param>
    public void Show(IEnumerable<(string Key, string Name, int Count)> tabs, string picked, bool moreAlways)
    {
        var known = _tabs.ToDictionary(tab => (tab.Key, tab.Look), tab => tab.Tab);
        _tabs = tabs.Select(tab =>
        {
            string count = tab.Count > 99 && !_exact ? "99+" : tab.Count > 0 ? tab.Count.ToString() : "", look = tab.Name + "\n" + count;
            return (tab.Key, look, known.GetValueOrDefault((tab.Key, look))
                ?? NewTab(tab.Key, tab.Name, count));
        }).ToList();
        _picked = picked;
        _moreAlways = moreAlways;
        Fit();
    }

    private PanelTab NewTab(string key, string name, string count)
    {
        var tab = new PanelTab(name, 0, () => _pick(key), words: name, count: count, widest: Widest, sides: _tight ? 16 : 24);
        if (_menu is not null)
        {
            tab.View.ContextRequested += (_, args) =>
            {
                if (_menu(key) is not { } menu)
                {
                    return;
                }
                args.Handled = true;
                if (args.TryGetPosition(tab.View, out Windows.Foundation.Point at))
                {
                    menu.ShowAt(tab.View, at);
                }
                else
                {
                    menu.ShowAt(tab.View);
                }
            };
        }
        return tab;
    }

    private void Fit()
    {
        double all = View.ActualWidth - Side - 8;
        if (all <= 0 || _tabs.Count == 0)
        {
            return;
        }
        bool more = _moreAlways || _tabs.Sum(tab => tab.Tab.Width) > all;
        _more.Visibility = more ? Visibility.Visible : Visibility.Collapsed;
        double room = all - (more ? 38 : 0);
        int picked = _tabs.FindIndex(tab => tab.Key == _picked);
        room -= picked >= 0 ? _tabs[picked].Tab.Width : 0;
        var shown = new List<PanelTab>();
        bool full = false;
        for (int index = 0; index < _tabs.Count; index++)
        {
            PanelTab tab = _tabs[index].Tab;
            if (index == picked)
            {
                shown.Add(tab);
            }
            else if (!full && tab.Width <= room)
            {
                room -= tab.Width;
                shown.Add(tab);
            }
            else
            {
                // The ones after one that doesn't fit go too, keeping the order.
                full = true;
            }
        }
        if (_strip is null || !shown.SequenceEqual(_shown))
        {
            _strip?.LetGo();
            _shown = shown;
            _strip = new PanelStrip(44, 0, shown, line: Theme.Brush("AccentFillColorDefaultBrush"));
            _place.Children.Clear();
            _place.Children.Add(_strip.View);
        }
        // Along the same tabs the line runs over to it.
        _strip.Mark(picked < 0 ? -1 : shown.IndexOf(_tabs[picked].Tab));
    }
}
