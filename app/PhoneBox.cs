using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// A phone number being typed: its country over it, to be picked from a list,
/// and the number large under that, spaced as it is typed the way the
/// country's numbers are. One pasted with its country's code picks the country
/// itself. A tick says that it is a number.
/// </summary>
internal sealed class PhoneBox
{
    private const double CountryHeight = 40, NumberHeight = 52;
    /// <summary>Those of a list of countries that are seen at once.</summary>
    private const double ListHeight = 260, RowHeight = 38;

    /// <summary>Something else is typed, or picked.</summary>
    public event Action? Changed;
    /// <summary>Enter, on the number.</summary>
    public event Action? Entered;

    public Border View { get; }

    private readonly TextBox _box;
    private readonly TextBlock _flag, _name, _code;
    private readonly Button _country;
    private readonly Border _tick;
    private Land _land;
    private string _digits = "";
    private bool _trouble;

    public PhoneBox()
    {
        _land = Phone.Here;
        _flag = Flag(20);
        _name = InfoPieces.Words("", 14.5);
        _code = InfoPieces.Words("", 14.5, second: true);
        Grid country = InfoPieces.Columns(10, (_flag, false), (_name, true), (_code, false),
            (FluentIcons.MakeSmall(FluentIcons.Small.ChevronDown, 14, Theme.Brush("TextFillColorSecondaryBrush")), false));
        country.Padding = new Thickness(0);
        _country = InfoPieces.Quiet(country, CountryHeight, Strings.T("Country"), PickCountry);
        _country.Padding = new Thickness(9, 0, 9, 0);
        _country.Margin = new Thickness(3);
        _country.HorizontalAlignment = HorizontalAlignment.Stretch;
        _country.HorizontalContentAlignment = HorizontalAlignment.Stretch;

        _box = new TextBox
        {
            FontSize = 21,
            FontWeight = FontWeights.SemiBold,
            MinHeight = NumberHeight,
            Padding = new Thickness(13, 11, 4, 11),
            MaxLength = 24,
            PlaceholderForeground = Theme.Brush("TextFillColorTertiaryBrush"),
            InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.TelephoneNumber) } },
        };
        PanelSearch.Bare(_box);
        AutomationProperties.SetName(_box, Strings.T("Your phone number"));
        _tick = LinkCard.Tick(24);
        _tick.Margin = new Thickness(0, 0, 13, 0);
        _tick.Visibility = Visibility.Collapsed;

        var all = new Grid
        {
            RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = GridLength.Auto } },
        };
        var line = new Border { Height = 1, Background = PanelSearch.Line };
        Grid number = InfoPieces.TwoEnds(0, _box, _tick);
        Grid.SetRow(line, 1);
        Grid.SetRow(number, 2);
        all.Children.Add(_country);
        all.Children.Add(line);
        all.Children.Add(number);
        View = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = all };
        Light();

        _box.GotFocus += (_, _) => Light();
        _box.LostFocus += (_, _) => Light();
        _box.TextChanging += (_, _) => Typed();
        _box.KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Enter)
            {
                args.Handled = true;
                Entered?.Invoke();
            }
        };
        ShowCountry();
    }

    /// <summary>The number as WhatsApp needs it, its country's code first;
    /// empty when it is none.</summary>
    public string Number => Phone.Look(_land, _digits).Number;

    /// <summary>All of a number is typed, be it one or not.</summary>
    public bool Enough => Phone.Look(_land, _digits).Enough;

    /// <summary>A number put there, its country's code first.</summary>
    public void Put(string number)
    {
        _box.Text = "+" + number;
        // At once, not when the box says so.
        Typed();
    }

    /// <summary>The caret at its end; once it is on the window, when it has
    /// only just been put there.</summary>
    public void Focus()
    {
        if (_box.IsLoaded)
        {
            ToEnd();
            return;
        }
        void Loaded(object sender, RoutedEventArgs args)
        {
            _box.Loaded -= Loaded;
            ToEnd();
        }
        _box.Loaded += Loaded;

        void ToEnd()
        {
            _box.Focus(FocusState.Programmatic);
            _box.SelectionStart = _box.Text.Length;
        }
    }

    /// <summary>Whether it can be written in; not while it is asked about.</summary>
    public bool Open
    {
        set => _box.IsReadOnly = !(_country.IsEnabled = value);
    }

    /// <summary>What is there is said to be wrong.</summary>
    public bool Trouble
    {
        set
        {
            if (_trouble != value)
            {
                _trouble = value;
                Light();
                ShowTick();
            }
        }
    }

    private void Light()
    {
        PanelSearch.Light(View, _box.FocusState != FocusState.Unfocused);
        if (_trouble)
        {
            View.BorderBrush = InfoPieces.Danger;
        }
    }

    /// <summary>What was typed, spaced, with the caret after the same digit.</summary>
    private void Typed()
    {
        string text = _box.Text;
        (Land land, string? digits) = Phone.Taken(text, _land);
        if (digits is null)
        {
            // Its country's code isn't all there yet.
            Is("");
            return;
        }
        if (land != _land)
        {
            _land = land;
            ShowCountry();
        }
        string shown = Phone.Grouped(_land, digits);
        if (shown != text)
        {
            // From the end: what goes away (a country's code, a 0) is before it.
            int after = text[Math.Min(_box.SelectionStart, text.Length)..].Count(char.IsAsciiDigit);
            _box.Text = shown;
            int caret = shown.Length;
            for (; caret > 0 && after > 0; caret--)
            {
                after -= char.IsAsciiDigit(shown[caret - 1]) ? 1 : 0;
            }
            _box.SelectionStart = caret;
        }
        Is(digits);
    }

    private void Is(string digits)
    {
        bool other = digits != _digits;
        _digits = digits;
        ShowTick();
        if (other)
        {
            Trouble = false;
            Changed?.Invoke();
        }
    }

    private void ShowTick()
    {
        bool whole = !_trouble && Number.Length > 0;
        if (whole != (_tick.Visibility == Visibility.Visible))
        {
            _tick.Visibility = whole ? Visibility.Visible : Visibility.Collapsed;
            if (whole)
            {
                Motion.PopIn(_tick);
            }
        }
    }

    // --- its country --------------------------------------------------------------

    private static TextBlock Flag(double size) => new()
    {
        FontSize = size,
        FontFamily = Ui.Res<FontFamily>("EmojiFontFamily"),
        VerticalAlignment = VerticalAlignment.Center,
    };

    private void ShowCountry()
    {
        _flag.Text = _land.Flag;
        _name.Text = _land.Name;
        _code.Text = $"+{_land.Code}";
        _box.PlaceholderText = Phone.Example(_land);
        AutomationProperties.SetName(_country, $"{Strings.T("Country")}: {_land.Name}, +{_land.Code}");
    }

    private void Pick(Land land)
    {
        _land = land;
        ShowCountry();
        // Spaced as numbers are there.
        _box.Text = Phone.Grouped(land, _digits);
        ShowTick();
        Trouble = false;
        Changed?.Invoke();
        Focus();
    }

    private void PickCountry()
    {
        var search = new TextBox { PlaceholderText = Strings.T("Search countries") };
        AutomationProperties.SetName(search, search.PlaceholderText);
        Border field = PanelSearch.Field(search);
        field.Margin = new Thickness(8, 8, 8, 6);
        var rows = new RowList(marks: false, bare: true);
        rows.View.Padding = new Thickness(0, 0, 0, 6);
        rows.View.Height = ListHeight;
        TextBlock none = InfoPieces.Words(Strings.T("Nothing found."), 13, second: true);
        none.HorizontalAlignment = HorizontalAlignment.Center;
        none.Visibility = Visibility.Collapsed;
        var flyout = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft, FlyoutPresenterStyle = MainWindow.PanelSurface(8, 0) };
        flyout.Content = new StackPanel
        {
            Width = Math.Max(View.ActualWidth, 260),
            Children = { field, new Grid { Children = { rows.View, none } } },
        };
        Land[] found = [];
        Land? picked = null;
        void Take(Land land)
        {
            picked = land;
            flyout.Hide();
        }
        flyout.Closed += (_, _) =>
        {
            // Only now: closing, it gives the focus back to where it was.
            if (picked is not null)
            {
                Pick(picked);
            }
        };
        void Find()
        {
            string typed = search.Text.Trim();
            string code = typed.TrimStart('+');
            CompareInfo compare = CultureInfo.CurrentCulture.CompareInfo;
            const CompareOptions loosely = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
            found = typed.Length == 0
                // The one there is first, then all by name.
                ? Phone.Lands.OrderByDescending(land => land == _land).ToArray()
                : code.Length > 0 && code.All(char.IsAsciiDigit)
                    ? Phone.Lands.Where(land => $"{land.Code}".StartsWith(code, StringComparison.Ordinal)).OrderBy(land => land.Code).ToArray()
                    : Phone.Lands.Where(land => compare.IndexOf(land.Name, typed, loosely) >= 0)
                        .OrderByDescending(land => compare.IsPrefix(land.Name, typed, loosely)).ToArray();
            rows.Show(found.Select(land => new ListRow(land.Region, land.Region, () => Row(land), () => Take(land), $"{land.Name}, +{land.Code}")));
            none.Visibility = found.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        search.TextChanged += (_, _) => Find();
        search.KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Enter && found.Length > 0)
            {
                args.Handled = true;
                Take(found[0]);
            }
        };
        flyout.Opened += (_, _) => search.Focus(FocusState.Programmatic);
        Find();
        flyout.ShowAt(_country);
    }

    private static Grid Row(Land land)
    {
        TextBlock flag = Flag(18);
        flag.Text = land.Flag;
        Grid row = InfoPieces.Columns(11, (flag, false), (InfoPieces.Words(land.Name, 14), true), (InfoPieces.Words($"+{land.Code}", 14, second: true), false));
        row.Height = RowHeight;
        row.Padding = new Thickness(14, 0, 14, 0);
        return row;
    }
}
