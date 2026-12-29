using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Devices.Geolocation;
using Windows.System;

namespace WinZap;

/// <summary>
/// A place being picked to be sent: where we are, as Windows tells it, one in
/// a map's link or in coordinates that are pasted, or one that was sent
/// before. Once there is one, it is shown on a map, which goes with it, and
/// can be given a name and an address.
/// </summary>
internal sealed class PlaceMaker : IDisposable
{
    /// <summary>What was sent before is kept for so many.</summary>
    private const int Kept = 3;
    private const int LongestName = 100, LongestAddress = 200;
    /// <summary>The map's height, in the dialog's width (400).</summary>
    private const double MapHigh = 400.0 * MapPicture.High / MapPicture.Wide;
    /// <summary>A map that takes longer than this isn't waited for: the place
    /// goes without it.</summary>
    private const int MapWaitMs = 1500;
    /// <summary>So much at once was pasted, not typed: it is looked at now.</summary>
    private const int Pasted = 6;

    private readonly Settings _settings;
    private readonly Action _changed;
    private readonly TextBox _link, _name, _address;
    private readonly Border _addressField;
    private readonly TextBlock _note, _hereUnder, _where, _near;
    private readonly HyperlinkButton _allow;
    private readonly ProgressRing _hereRing, _linkRing;
    private readonly FrameworkElement _hereIcon;
    private readonly Button _here;
    private readonly StackPanel _asking, _chosen, _before, _beforeRows;
    private readonly Border _map;
    private readonly Image _picture;
    private readonly Button _whose;
    private readonly DispatcherTimer _typed = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private CancellationTokenSource? _following;
    private int _finding;
    private string _seen = "";

    public Grid View { get; }

    public TextBox First => _link;

    /// <summary>The place picked, or none yet.</summary>
    public MapSpot? Spot { get; private set; }

    public string Name => _name.Text.Trim();

    public string Address => _address.Text.Trim();

    /// <param name="changed">Told when a place is picked or let go.</param>
    public PlaceMaker(Settings settings, Action changed)
    {
        _settings = settings;
        _changed = changed;
        Brush? second = Theme.Brush("TextFillColorSecondaryBrush"), onAccent = Theme.Brush("TextOnAccentFillColorPrimaryBrush");

        // Where we are.
        _hereIcon = FluentIcons.Make(FluentIcons.Here, 19, onAccent);
        _hereRing = new ProgressRing { Width = 18, Height = 18, MinWidth = 0, MinHeight = 0, IsActive = false, Foreground = onAccent };
        var mark = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(18),
            Background = Theme.Brush("AccentFillColorDefaultBrush"),
            Child = new Grid { Children = { _hereIcon, _hereRing } },
        };
        _hereIcon.HorizontalAlignment = HorizontalAlignment.Center;
        _hereUnder = InfoPieces.Words("", 12.5, second: true);
        Grid here = InfoPieces.Columns(13, (mark, false),
            (new StackPanel { Spacing = 1, Children = { InfoPieces.Words(Strings.T("My location"), 14.5), _hereUnder } }, true));
        here.Padding = new Thickness(13, 0, 13, 0);
        _here = new Button
        {
            Height = 62,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Content = here,
        };
        AutomationProperties.SetName(_here, Strings.T("My location"));
        Cursors.Hand(_here);
        _here.Click += (_, _) => _ = FindAsync();

        // A link, or coordinates.
        _link = new TextBox { PlaceholderText = Strings.T("Paste a map link or coordinates"), MaxLength = 2000 };
        AutomationProperties.SetName(_link, _link.PlaceholderText);
        _linkRing = new ProgressRing { Width = 14, Height = 14, MinWidth = 0, MinHeight = 0, IsActive = false, Margin = new Thickness(0, 0, 10, 0) };
        Border field = PanelSearch.Field(_link, _linkRing, FluentIcons.Make(FluentIcons.Link, 17, second));
        _note = InfoPieces.Words("", 12.5, second: true);
        _note.TextWrapping = TextWrapping.Wrap;
        _note.LineHeight = 17;
        _note.Margin = new Thickness(2, 0, 2, 0);
        AutomationProperties.SetLiveSetting(_note, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        _allow = new HyperlinkButton { Content = Strings.T("Open Windows' settings"), Padding = new Thickness(2, 2, 2, 3), FontSize = 12.5 };
        _allow.Click += (_, _) => _ = Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-location"));
        _typed.Tick += (_, _) => Look();
        _link.TextChanged += (_, _) => Written();
        _link.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter)
            {
                args.Handled = true;
                Look();
            }
        };
        // What a phone shares has the place's name in a line over its link,
        // and a text box of one line takes only the first.
        _link.Paste += (_, args) => _ = PasteAsync(args);

        // Those sent before.
        _beforeRows = new StackPanel { Margin = new Thickness(-8, 0, -8, 0) };
        TextBlock lately = InfoPieces.Words(Strings.T("Recently sent"), 12.5, second: true, strong: true);
        lately.Margin = new Thickness(0, 4, 0, 4);
        _before = new StackPanel { Children = { lately, _beforeRows } };
        FillBefore();

        _asking = new StackPanel { Spacing = 10, Children = { _here, new StackPanel { Spacing = 6, Children = { field, _note, _allow } }, _before } };

        // The one picked, on its map: a pin until that is here, or instead.
        FrameworkElement place = FluentIcons.Make(FluentIcons.Location, 28, Theme.Brush("AccentTextFillColorPrimaryBrush"));
        place.HorizontalAlignment = HorizontalAlignment.Center;
        _picture = new Image { Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed };
        // Over the words in the picture's corner.
        _whose = InfoPieces.Quiet(new Grid(), 22, null, () => _ = Launcher.LaunchUriAsync(new Uri("https://www.openstreetmap.org/copyright")));
        _whose.Width = 108;
        _whose.HorizontalAlignment = HorizontalAlignment.Right;
        _whose.VerticalAlignment = VerticalAlignment.Bottom;
        _whose.Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(_whose, MapPicture.Owner);
        _map = new Border
        {
            Height = MapHigh,
            CornerRadius = new CornerRadius(8),
            Background = Theme.Brush("SubtleFillColorSecondaryBrush"),
            Visibility = settings.MapPictures ? Visibility.Visible : Visibility.Collapsed,
            Child = new Grid { Children = { place, _picture, _whose } },
        };
        var pin = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(8),
            Background = Theme.Brush("SubtleFillColorSecondaryBrush"),
            Child = FluentIcons.Make(FluentIcons.Location, 20, Theme.Brush("AccentTextFillColorPrimaryBrush")),
        };
        _where = InfoPieces.Words("", 14.5);
        _near = InfoPieces.Words("", 12.5, second: true);
        var look = new HyperlinkButton { Content = Strings.T("See it on the map"), Padding = new Thickness(0, 1, 0, 1), BorderThickness = new Thickness(0), FontSize = 13 };
        look.Click += (_, _) =>
        {
            if (Spot is { } spot)
            {
                Cards.OpenPlace(spot.Page, spot.Pair);
            }
        };
        var other = new Button { Content = Strings.T("Change"), Height = 32 };
        Cursors.Hand(other);
        other.Click += (_, _) => LetGo();
        var said = new StackPanel { Children = { _where, _near, look } };
        // One pin is enough: the map has it, and leaves no room for another.
        Grid card = settings.MapPictures ? InfoPieces.Columns(12, (said, true), (other, false)) : InfoPieces.Columns(12, (pin, false), (said, true), (other, false));
        card.Padding = new Thickness(12);
        card.CornerRadius = new CornerRadius(8);
        card.BorderThickness = new Thickness(1);
        card.BorderBrush = Theme.Brush("CardStrokeColorDefaultBrush");
        card.Background = Theme.Brush("CardBackgroundFillColorDefaultBrush");
        _name = new TextBox { PlaceholderText = Strings.T("Name of the place (optional)"), MaxLength = LongestName };
        _address = new TextBox { PlaceholderText = Strings.T("Address or directions (optional)"), MaxLength = LongestAddress };
        _addressField = Plain(_address);
        _chosen = new StackPanel { Spacing = 10, Visibility = Visibility.Collapsed, Children = { _map, card, Plain(_name), _addressField } };

        View = new Grid { Children = { _asking, _chosen } };
        Finding(false);
        Say("");
    }

    private static Border Plain(TextBox box)
    {
        AutomationProperties.SetName(box, box.PlaceholderText);
        var nothing = new Grid();
        Border field = PanelSearch.Field(box, first: nothing);
        nothing.Margin = new Thickness(11, 0, 0, 0);
        return field;
    }

    // --- a link or coordinates ---------------------------------------------------

    private void Written()
    {
        string text = _link.Text;
        bool pasted = Math.Abs(text.Length - _seen.Length) >= Pasted;
        if (text == _seen)
        {
            return;
        }
        _seen = text;
        StopFollowing();
        Say("");
        _typed.Stop();
        if (text.Trim().Length == 0)
        {
            return;
        }
        if (pasted)
        {
            Look();
        }
        else
        {
            // "41.0082, 2" is a place too: not before the typing is over.
            _typed.Start();
        }
    }

    private async Task PasteAsync(TextControlPasteEventArgs args)
    {
        DataPackageView given = Clipboard.GetContent();
        if (!given.Contains(StandardDataFormats.Text))
        {
            return;
        }
        args.Handled = true;
        try
        {
            string text = (await given.GetTextAsync()).Trim();
            _link.SelectedText = string.Join(' ', text.Split((char[])['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            _link.Select(_link.SelectionStart + _link.SelectionLength, 0);
        }
        catch (Exception)
        {
            // Another app holds the clipboard.
        }
    }

    private void Look()
    {
        _typed.Stop();
        string text = _link.Text;
        if (MapLinks.Read(text) is { } spot)
        {
            Take(spot, spot.Name);
            AskAddress(spot, text);
        }
        else if (MapLinks.Leads(text))
        {
            _ = FollowAsync(text);
        }
        else if (text.Trim().Length > 0)
        {
            Say(Strings.T("No place was found in this. Coordinates also work, like 41.0082, 28.9784."), wrong: true);
        }
    }

    /// <summary>A short link says where it is only once it is followed.</summary>
    private async Task FollowAsync(string text)
    {
        StopFollowing();
        var mine = _following = new CancellationTokenSource();
        _linkRing.IsActive = true;
        Say(Strings.T("Finding the place the link is for…"));
        MapSpot? spot = null;
        try
        {
            spot = await MapLinks.FollowAsync(text, mine.Token);
        }
        catch (Exception error) when (error is System.Net.Http.HttpRequestException or OperationCanceledException or UriFormatException)
        {
            // Not reached, or not in time: as one with no place in it.
        }
        if (!ReferenceEquals(mine, _following))
        {
            return;
        }
        StopFollowing();
        if (spot is not null)
        {
            Take(spot, spot.Name);
            AskAddress(spot, text);
        }
        else
        {
            Say(Strings.T("No place was found through this link. In the map, right-click the place and copy the coordinates shown there."), wrong: true);
        }
    }

    private void StopFollowing()
    {
        _linkRing.IsActive = false;
        _following?.Cancel();
        _following = null;
    }

    private void Say(string text, bool wrong = false, bool allow = false)
    {
        _note.Text = text;
        _note.Foreground = wrong ? InfoPieces.Danger : Theme.Brush("TextFillColorSecondaryBrush");
        _note.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _allow.Visibility = allow ? Visibility.Visible : Visibility.Collapsed;
    }

    // --- where we are --------------------------------------------------------------

    private void Finding(bool on)
    {
        _hereRing.IsActive = on;
        _hereIcon.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        _hereUnder.Text = on ? Strings.T("Finding it…") : Strings.T("Approximate, found by Windows");
        _here.IsHitTestVisible = !on;
    }

    private async Task FindAsync()
    {
        if (_hereRing.IsActive)
        {
            return;
        }
        int mine = ++_finding;
        Finding(true);
        Say("");
        Geocoordinate? at = null;
        bool allowed = true;
        try
        {
            allowed = await Geolocator.RequestAccessAsync() == GeolocationAccessStatus.Allowed;
            if (allowed)
            {
                Geoposition found = await new Geolocator { DesiredAccuracy = PositionAccuracy.High }.GetGeopositionAsync(TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(20));
                at = found.Coordinate;
            }
        }
        catch (UnauthorizedAccessException)
        {
            allowed = false;
        }
        catch (Exception error)
        {
            CrashLog.Write("finding where we are", error);
        }
        if (mine != _finding)
        {
            // Another was picked meanwhile, or the window closed.
            return;
        }
        Finding(false);
        if (at is not null)
        {
            BasicGeoposition point = at.Point.Position;
            Take(new MapSpot(point.Latitude, point.Longitude), "", near: at.Accuracy);
        }
        else if (!allowed)
        {
            Say(Strings.T("Windows doesn't let WinZap know where you are. In Privacy & security > Location, turn on location and let desktop apps use it."), wrong: true, allow: true);
        }
        else
        {
            Say(Strings.T("Windows couldn't find where you are."), wrong: true);
        }
    }

    // --- sent before ----------------------------------------------------------------

    private void FillBefore()
    {
        _beforeRows.Children.Clear();
        foreach (SentPlace place in _settings.SentPlaces)
        {
            var spot = new MapSpot(place.Latitude, place.Longitude, Page: place.Page);
            string name = place.Name.Length > 0 ? place.Name : Shown(spot), under = place.Address.Length > 0 ? place.Address : place.Name.Length > 0 ? Shown(spot) : "";
            var words = new StackPanel { Spacing = 1, Margin = new Thickness(0, 0, 28, 0), Children = { InfoPieces.Words(name, 14) } };
            if (under.Length > 0)
            {
                words.Children.Add(InfoPieces.Words(under, 12.5, second: true));
            }
            Button row = InfoPieces.Row(InfoPieces.Columns(12, (FluentIcons.Make(FluentIcons.History, 18, Theme.Brush("TextFillColorSecondaryBrush")), false), (words, true)), 48,
                () => Take(spot, place.Name, place.Address));
            AutomationProperties.SetName(row, under.Length > 0 ? $"{name}, {under}" : name);
            Button drop = InfoPieces.Tool(FluentIcons.Dismiss, Strings.T("Remove from the list"), () =>
            {
                _settings.SentPlaces.Remove(place);
                _settings.Save();
                FillBefore();
            }, width: 28, height: 28, size: 13, second: true);
            drop.HorizontalAlignment = HorizontalAlignment.Right;
            drop.Margin = new Thickness(0, 0, 8, 0);
            drop.Opacity = 0;
            drop.GotFocus += (_, _) => drop.Opacity = 1;
            drop.LostFocus += (_, _) => drop.Opacity = 0;
            var both = new Grid { Children = { row, drop } };
            both.PointerEntered += (_, _) => drop.Opacity = 1;
            both.PointerExited += (_, _) => drop.Opacity = 0;
            _beforeRows.Children.Add(both);
        }
        _before.Visibility = _beforeRows.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>It was sent: the first of the list the next time.</summary>
    public void Keep()
    {
        if (Spot is not { } spot)
        {
            return;
        }
        _settings.SentPlaces.RemoveAll(place => new MapSpot(place.Latitude, place.Longitude).Pair == spot.Pair);
        _settings.SentPlaces.Insert(0, new SentPlace { Name = Name, Address = Address, Page = spot.Page, Latitude = spot.Latitude, Longitude = spot.Longitude });
        if (_settings.SentPlaces.Count > Kept)
        {
            _settings.SentPlaces.RemoveRange(Kept, _settings.SentPlaces.Count - Kept);
        }
        _settings.Save();
    }

    // --- its map ------------------------------------------------------------------------

    /// <summary>Which place this is, of all that were picked: what is asked
    /// about one can come after another was.</summary>
    private int _turn;
    private static int _turns;
    /// <summary>The map asked for last, once it is drawn; null in it when there is none.</summary>
    private TaskCompletionSource<byte[]?>? _drawn;

    private void AskMap(MapSpot spot, double near)
    {
        _picture.Visibility = _whose.Visibility = Visibility.Collapsed;
        _picture.Source = null;
        _drawn = null;
        if (_settings.MapPictures)
        {
            _drawn = new TaskCompletionSource<byte[]?>();
            Engine.GetMap(_turn, spot, MapPicture.Zoom(near));
        }
    }

    /// <summary>The "map" event.</summary>
    public async void MapArrived(System.Text.Json.JsonElement json)
    {
        if (_drawn is not { } drawn || json.GetProperty("id").GetInt32() != _turn)
        {
            return;
        }
        int mine = _turn;
        MapPicture.Piece[] pieces = MapPicture.Read(json.GetProperty("pieces"));
        byte[]? jpeg = pieces.Length > 0 ? await MapPicture.DrawAsync(pieces) : null;
        drawn.TrySetResult(jpeg);
        if (jpeg is null || mine != _turn)
        {
            return;
        }
        try
        {
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await stream.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(jpeg));
            stream.Seek(0);
            var picture = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            await picture.SetSourceAsync(stream);
            if (mine == _turn)
            {
                _picture.Source = picture;
                _picture.Visibility = _whose.Visibility = Visibility.Visible;
                Motion.FadeIn(_picture);
            }
        }
        catch (Exception error)
        {
            CrashLog.Write("showing a map", error);
        }
    }

    /// <summary>The map to go with the place, in base64: "" when there is none,
    /// or it isn't here in a moment.</summary>
    public async Task<string> MapAsync()
    {
        if (_drawn is not { Task: { } drawn })
        {
            return "";
        }
        await Task.WhenAny(drawn, Task.Delay(MapWaitMs));
        return drawn.IsCompletedSuccessfully && drawn.Result is { } jpeg ? Convert.ToBase64String(jpeg) : "";
    }

    // --- its address --------------------------------------------------------------------

    /// <summary>A business's is on its page, which the link pasted is of.</summary>
    private void AskAddress(MapSpot spot, string text)
    {
        if (spot.Page.Length > 0)
        {
            Engine.GetPlaceAddress(_turn, MapLinks.LinkIn(text), spot.Name);
        }
    }

    /// <summary>The "place_address" event: into the boxes nothing was written in.</summary>
    public void AddressArrived(System.Text.Json.JsonElement json)
    {
        if (Spot is null || json.GetProperty("id").GetInt32() != _turn)
        {
            return;
        }
        static string Cut(string text, int longest) => text.Length > longest ? text[..longest] : text;
        if (_name.Text.Length == 0)
        {
            _name.Text = Cut(json.GetProperty("name").GetString() ?? "", LongestName);
            _name.SelectionStart = _name.Text.Length;
        }
        if (_address.Text.Length == 0)
        {
            _address.Text = Cut(json.GetProperty("address").GetString() ?? "", LongestAddress);
            Motion.FadeIn(_addressField, 0.4);
        }
    }

    // --- the one picked ---------------------------------------------------------------

    /// <summary>"41.0082, 28.9784".</summary>
    private static string Shown(MapSpot spot) => spot.Pair.Replace(",", ", ", StringComparison.Ordinal);

    /// <param name="near">How far off it may be, in metres; 0, it is said exactly.</param>
    private void Take(MapSpot spot, string name, string address = "", double near = 0)
    {
        Quiet();
        Spot = spot;
        _turn = ++_turns;
        _where.Text = Shown(spot);
        _near.Text = near <= 0 ? "" : near < 1000 ? Strings.F($"May be off by {Math.Ceiling(near / 10) * 10:0} m")
            : Strings.F($"May be off by {(near / 1000).ToString("0.#", CultureInfo.CurrentCulture)} km");
        _near.Visibility = near > 0 ? Visibility.Visible : Visibility.Collapsed;
        _name.Text = name.Length > LongestName ? name[..LongestName] : name;
        _address.Text = address;
        AskMap(spot, near);
        _asking.Visibility = Visibility.Collapsed;
        _chosen.Visibility = Visibility.Visible;
        Motion.FadeIn(_chosen);
        View.UpdateLayout();
        _name.Focus(FocusState.Programmatic);
        _name.SelectionStart = _name.Text.Length;
        _changed();
    }

    /// <summary>Another place, then.</summary>
    private void LetGo()
    {
        Spot = null;
        _turn = ++_turns;
        _seen = "";
        _link.Text = "";
        Say("");
        _chosen.Visibility = Visibility.Collapsed;
        _asking.Visibility = Visibility.Visible;
        Motion.FadeIn(_asking);
        View.UpdateLayout();
        _link.Focus(FocusState.Programmatic);
        _changed();
    }

    /// <summary>Nothing is looked for any more.</summary>
    private void Quiet()
    {
        _typed.Stop();
        StopFollowing();
        _finding++;
        Finding(false);
    }

    public void Dispose() => Quiet();
}
