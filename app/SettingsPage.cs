using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// A page of Settings while it is open: its cards, one under the other, and
/// the rows on them. A row is told what it shows as something to ask for, not
/// as a value: after a change anywhere (another row, WhatsApp's answer, a
/// shortcut) all of them ask again, and only what is different moves.
/// </summary>
internal sealed class SettingsPage
{
    /// <summary>The cards' width, where there is room for it.</summary>
    public const double Wide = 620;

    private readonly Dictionary<string, SettingRow> _rows = new();
    private readonly List<Action> _asked = new();
    private readonly List<Action> _left = new();
    private readonly Action _changed;

    public string Key { get; }

    /// <summary>Its cards.</summary>
    public StackPanel Body { get; } = new() { Spacing = 12 };

    /// <summary>What stays over the cards as they scroll.</summary>
    public FrameworkElement? Stays { get; set; }

    /// <param name="changed">Told after a row changed its setting.</param>
    public SettingsPage(string key, Action changed)
    {
        Key = key;
        _changed = changed;
    }

    // --- what it shows ---------------------------------------------------------

    /// <summary>Asked now, and again each time something may have changed.</summary>
    public void Follow(Action ask)
    {
        _asked.Add(ask);
        ask();
    }

    /// <summary>All its rows show what is so now.</summary>
    public void Ask()
    {
        // One may end in the page being left.
        foreach (Action ask in _asked.ToList())
        {
            ask();
        }
    }

    /// <summary>Done when the page is left (a sound stops, the camera closes).</summary>
    public void WhenLeft(Action left) => _left.Add(left);

    public void Leave()
    {
        foreach (Action left in _left)
        {
            left();
        }
        _left.Clear();
        _asked.Clear();
    }

    /// <summary>A setting changed here: kept, and the rows that depend on it follow.</summary>
    public void Changed()
    {
        _changed();
        Ask();
    }

    /// <summary>The row of a setting, if it has one.</summary>
    public SettingRow? RowOf(string id) => _rows.GetValueOrDefault(Seen(id));

    /// <summary>Rows that are there only while something is so, and the
    /// setting that says whether it is.</summary>
    private readonly List<(FrameworkElement[] Rows, string Of, Func<bool> So)> _waiting = new();

    /// <summary>The setting itself, or when its row isn't there now the one it
    /// waits for: the app lock, for its password.</summary>
    private string Seen(string id) =>
        _rows.TryGetValue(id, out SettingRow? row) && _waiting.Find(wait => wait.Rows.Contains(row.View)) is { Of: { } of } hidden && !hidden.So() ? of : id;

    /// <summary>A part of a card that is a setting without being a row.</summary>
    private readonly Dictionary<string, FrameworkElement> _places = new();

    public void Place(string id, FrameworkElement part) => _places[id] = part;

    /// <summary>Where a setting is on the page.</summary>
    public FrameworkElement? PlaceOf(string id) => RowOf(id)?.View ?? _places.GetValueOrDefault(id);

    // --- cards -----------------------------------------------------------------

    /// <summary>A card with its title, by its name in <see cref="SettingsIndex"/>.</summary>
    public Border Card(string id, params FrameworkElement[] rows) => Titled(SettingsIndex.Card(Key, id), rows);

    public Border Titled(string title, params FrameworkElement[] rows)
    {
        TextBlock head = InfoPieces.Words(title, 13, strong: true);
        head.Height = 36;
        head.Padding = new Thickness(0, 9, 0, 0);
        head.Margin = new Thickness(16, 0, 16, 0);
        AutomationProperties.SetHeadingLevel(head, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        var parts = new List<UIElement> { head };
        parts.AddRange(rows);
        Border card = InfoPieces.Card(new Thickness(0, 5, 0, 7), parts.ToArray());
        Body.Children.Add(card);
        return card;
    }

    /// <summary>A word under a card's rows.</summary>
    public static TextBlock Foot(string text)
    {
        TextBlock foot = InfoPieces.Words(text, 12.5, second: true);
        foot.TextWrapping = TextWrapping.Wrap;
        foot.TextTrimming = TextTrimming.None;
        foot.LineHeight = 17;
        foot.Margin = new Thickness(16, 6, 16, 6);
        return foot;
    }

    /// <summary>A word at the page's end.</summary>
    public void End(string text)
    {
        TextBlock end = Foot(text);
        end.Margin = new Thickness(16, 0, 16, 0);
        end.HorizontalAlignment = HorizontalAlignment.Center;
        end.TextAlignment = TextAlignment.Center;
        Body.Children.Add(end);
    }

    /// <summary>Rows that are there only while something is so; they come and
    /// go with their height.</summary>
    /// <param name="of">The setting they are there for.</param>
    public FrameworkElement Only(string of, Func<bool> so, params FrameworkElement[] rows)
    {
        _waiting.Add((rows, of, so));
        var inside = new StackPanel();
        foreach (FrameworkElement row in rows)
        {
            inside.Children.Add(row);
        }
        var fold = new Fold(inside);
        bool first = true;
        Follow(() =>
        {
            if (so())
            {
                fold.Open(first);
            }
            else
            {
                fold.Close(first);
            }
            first = false;
        });
        return fold.Room;
    }

    // --- rows ------------------------------------------------------------------

    private SettingRow Keep(string id, SettingRow row) => _rows[id] = row;

    /// <summary>A row with anything at its end.</summary>
    public SettingRow Row(string id, FrameworkElement? end, FrameworkElement? lead = null, Action? click = null, Func<string>? under = null)
    {
        SettingWords words = SettingsIndex.Of(id);
        var row = new SettingRow(words.Name, words.Under, end, lead, click);
        if (under is not null)
        {
            Follow(() => row.Under = under());
        }
        return Keep(id, row);
    }

    /// <summary>On or off.</summary>
    /// <param name="able">Whether it does anything now.</param>
    public FrameworkElement Switch(string id, Func<bool> now, Action<bool> set, Func<bool>? able = null, Func<string>? under = null)
    {
        ToggleSwitch toggle = Toggle(SettingsIndex.Of(id).Name, now, set);
        SettingRow row = Row(id, toggle, under: under);
        if (able is not null)
        {
            Follow(() => row.Able = toggle.IsEnabled = able());
        }
        return row.View;
    }

    /// <summary>The switch alone.</summary>
    public ToggleSwitch Toggle(string name, Func<bool> now, Action<bool> set)
    {
        var toggle = new ToggleSwitch
        {
            IsOn = now(),
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
            // Without the room WinUI keeps round it: for words after it, and
            // over and under it.
            Margin = new Thickness(0, -8, -12, -8),
        };
        AutomationProperties.SetName(toggle, name);
        toggle.Toggled += (_, _) =>
        {
            if (toggle.IsOn != now())
            {
                set(toggle.IsOn);
                Changed();
            }
        };
        Follow(() => toggle.IsOn = now());
        return toggle;
    }

    /// <summary>One of several, in a list that opens.</summary>
    /// <param name="after">Beside it: what plays the sound chosen.</param>
    public FrameworkElement Pick(string id, Func<IReadOnlyList<(string Key, string Name)>> choices, Func<string> now, Action<string> set,
        FrameworkElement? after = null, (string Words, Action Do)? last = null, Func<string>? under = null, string? opens = null)
    {
        ValuePick pick = Chooser(SettingsIndex.Of(id).Name, choices, now, set, last, opens);
        return Row(id, after is null ? pick.View : Side(4, pick.View, after), under: under).View;
    }

    public ValuePick Chooser(string name, Func<IReadOnlyList<(string Key, string Name)>> choices, Func<string> now, Action<string> set,
        (string Words, Action Do)? last = null, string? opens = null)
    {
        var pick = new ValuePick(name, choices, now, key =>
        {
            set(key);
            Changed();
        }, last, opens);
        Follow(pick.Show);
        return pick;
    }

    /// <summary>One of a few, all of them seen.</summary>
    public FrameworkElement Segments(string id, IReadOnlyList<string> names, Func<int> now, Action<int> set, Func<string>? under = null)
    {
        var pick = new SlidePick(SettingsIndex.Of(id).Name, names.Select(name => ("", name)).ToList(), which =>
        {
            set(which);
            Changed();
        }, high: 32, fit: true);
        Follow(() => pick.Show(Math.Max(0, now())));
        return Row(id, pick.View, under: under).View;
    }

    /// <summary>Some of several.</summary>
    public FrameworkElement Chips(string id, params (string Name, Func<bool> Now, Action<bool> Set)[] choices)
    {
        // On two lines where they don't fit on one.
        var row = new FlowRow();
        foreach ((string name, Func<bool> now, Action<bool> set) in choices)
        {
            var chip = new Chip(name, () =>
            {
                set(!now());
                Changed();
            });
            bool first = true;
            Follow(() =>
            {
                chip.Set(now(), still: first);
                first = false;
            });
            chip.View.Margin = new Thickness(0, 2, 0, 2);
            row.Children.Add(chip.View);
        }
        return Row(id, row).View;
    }

    /// <summary>What opens something: in WinZap (›), or outside it.</summary>
    public FrameworkElement Go(string id, Action click, bool outside = false, Func<string>? value = null)
    {
        Brush? ink = Theme.Brush("TextFillColorSecondaryBrush");
        FrameworkElement sign = outside ? FluentIcons.Make(FluentIcons.Outside, 16, ink) : FluentIcons.MakeSmall(FluentIcons.Small.ChevronRight, 14, ink);
        if (value is null)
        {
            return Row(id, sign, click: click).View;
        }
        TextBlock words = InfoPieces.Words("", 13.5, second: true);
        Follow(() => words.Text = value());
        return Row(id, Side(14, words, sign), click: click).View;
    }

    /// <summary>Something done here, by one button or two.</summary>
    public FrameworkElement Act(string id, params Button[] buttons) => Row(id, Side(8, buttons)).View;

    /// <summary>What opens in its place, under the row.</summary>
    /// <param name="mark">Before its value: the colour it is.</param>
    /// <param name="opened">Told as it opens.</param>
    public FrameworkElement Opens(string id, FrameworkElement inside, Func<string>? value = null, FrameworkElement? mark = null, Action? opened = null)
    {
        var turn = new RotateTransform();
        FrameworkElement chevron = FluentIcons.MakeSmall(FluentIcons.Small.ChevronDown, 13, Theme.Brush("TextFillColorSecondaryBrush"));
        chevron.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        chevron.RenderTransform = turn;
        TextBlock words = InfoPieces.Words("", 13.5, second: true);
        if (value is not null)
        {
            Follow(() => words.Text = value());
        }
        var fold = new Fold(inside);
        SettingRow row = null!;
        void Turn()
        {
            if (fold.IsOpen)
            {
                fold.Close();
            }
            else
            {
                opened?.Invoke();
                fold.Open();
            }
            Motion.Turn(turn, fold.IsOpen ? 180 : 0);
            Say();
        }
        void Say() => AutomationProperties.SetItemStatus(row.Button, Strings.T(fold.IsOpen ? "Expanded" : "Collapsed"));
        var end = new List<FrameworkElement>();
        if (mark is not null)
        {
            end.Add(mark);
        }
        if (value is not null)
        {
            end.Add(words);
        }
        end.Add(chevron);
        row = Row(id, Side(14, end.ToArray()), click: Turn);
        Say();
        return new StackPanel { Children = { row.View, fold.Room } };
    }

    /// <summary>What does something by the keyboard, and the keys.</summary>
    public FrameworkElement Shortcut(string id, params string[] keys) =>
        Keep(id, new SettingRow(SettingsIndex.Of(id).Name, "", KeyCaps.Row(keys), high: SettingRow.Slim)).View;

    // --- pieces ----------------------------------------------------------------

    public static StackPanel Side(double gap, params FrameworkElement[] parts)
    {
        var side = new StackPanel { Orientation = Orientation.Horizontal, Spacing = gap };
        foreach (FrameworkElement part in parts)
        {
            part.VerticalAlignment = VerticalAlignment.Center;
            side.Children.Add(part);
        }
        return side;
    }

    /// <summary>A button with a word, as high as what stands beside it.</summary>
    public static Button Word(string text, Action click, bool danger = false)
    {
        var button = new Button
        {
            Content = text,
            Height = 32,
            MinWidth = 0,
            Padding = new Thickness(14, 0, 14, 1),
            CornerRadius = new CornerRadius(6),
            FontSize = 13.5,
            FontWeight = FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (danger)
        {
            button.Foreground = InfoPieces.Danger;
            button.Resources["ButtonForegroundPointerOver"] = InfoPieces.Danger;
            button.Resources["ButtonForegroundPressed"] = InfoPieces.Danger;
        }
        button.Click += (_, _) => click();
        return Cursors.Hand(button);
    }

    /// <summary>What shows more of a card ("9 more chats"), as a link does.</summary>
    public static Button More(string text, Action click)
    {
        TextBlock words = InfoPieces.Words(text, 13);
        words.Foreground = Theme.Brush("AccentTextFillColorPrimaryBrush");
        Button more = InfoPieces.Small(words, click);
        more.Height = 32;
        more.Margin = new Thickness(6, 0, 6, 0);
        more.HorizontalAlignment = HorizontalAlignment.Left;
        return more;
    }
}
