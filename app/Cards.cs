using System.ComponentModel;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// A message's card, as WhatsApp shows one in its bubble: a location's map
/// with its place (a click opens it in Maps), a contact's picture and name
/// with Message and Add contact, a poll's question with its options to vote
/// in, each with how many picked it, and who did. Set on a panel in the
/// bubble's template (local:Cards.Message), which builds the card into it;
/// a poll's card is built again as its votes change.
/// </summary>
public sealed partial class Cards : DependencyObject
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.RegisterAttached(
        "Message", typeof(MessageItem), typeof(Cards), new PropertyMetadata(null, OnMessageChanged));

    public static MessageItem? GetMessage(DependencyObject element) => (MessageItem?)element.GetValue(MessageProperty);

    public static void SetMessage(DependencyObject element, MessageItem? value) => element.SetValue(MessageProperty, value);

    /// <summary>Our vote in a poll: the options picked now (none takes it back).</summary>
    public static event Action<MessageItem, List<string>>? Voted;

    /// <summary>Our answer to an event: "going", "maybe" or "not_going".</summary>
    public static event Action<MessageItem, string>? Answered;

    /// <summary>A link WinZap opens itself (a contact's chat, "wa.me/…").</summary>
    public static event Action<string>? OpenLink;

    /// <summary>A contact's number and name, to add to the address book.</summary>
    public static event Action<string, string>? AddContact;

    /// <summary>A missed call called back: the chat, a person's or a group's.</summary>
    public static event Action<string>? CallBack;

    /// <summary>What a panel listens to, so a reused one stops listening.</summary>
    private static readonly DependencyProperty WatchProperty = DependencyProperty.RegisterAttached(
        "Watch", typeof(object), typeof(Cards), new PropertyMetadata(null));

    private static void OnMessageChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not Panel panel)
        {
            return;
        }
        Unwatch(panel);
        panel.Children.Clear();
        if (args.NewValue is not MessageItem message)
        {
            return;
        }
        Build(panel, message);
        if (panel.GetValue(HookedProperty) is not true)
        {
            // Only while on screen: a bubble let go of stops listening.
            panel.SetValue(HookedProperty, true);
            panel.Loaded += (_, _) =>
            {
                // Back on screen: built again, for votes that came meanwhile.
                if (panel.GetValue(WatchProperty) is null && GetMessage(panel) is MessageItem shown)
                {
                    panel.Children.Clear();
                    Build(panel, shown);
                }
                Watch(panel);
            };
            panel.Unloaded += (_, _) => Unwatch(panel);
        }
        Watch(panel);
    }

    /// <summary>Set once a panel has its Loaded and Unloaded handlers.</summary>
    private static readonly DependencyProperty HookedProperty = DependencyProperty.RegisterAttached(
        "Hooked", typeof(object), typeof(Cards), new PropertyMetadata(null));

    /// <summary>Follows the panel's message: its votes or a call's colours
    /// (the card again) and a location's map as it decodes.</summary>
    private static void Watch(Panel panel)
    {
        if (GetMessage(panel) is not MessageItem message || panel.GetValue(WatchProperty) is not null)
        {
            return;
        }
        PropertyChangedEventHandler handler = (_, change) =>
        {
            // A call's card has the bubble's own shades, which a theme changes.
            if (change.PropertyName == nameof(MessageItem.Votes)
                || (message.Kind == "call" && change.PropertyName == nameof(MessageItem.DocCardBrush)))
            {
                panel.Children.Clear();
                Build(panel, message);
            }
            else if (change.PropertyName == nameof(MessageItem.OrderLines) && panel.Children is [FrameworkElement { Tag: OrderView order }])
            {
                order.Show();
            }
            else if (change.PropertyName == nameof(MessageItem.Picture) && panel.Children is [FrameworkElement { Tag: Image map }])
            {
                map.Source = message.Picture;
            }
        };
        message.PropertyChanged += handler;
        panel.SetValue(WatchProperty, new Watching(message, handler));
    }

    private static void Unwatch(Panel panel)
    {
        if (panel.GetValue(WatchProperty) is Watching watching)
        {
            watching.Message.PropertyChanged -= watching.Handler;
            panel.ClearValue(WatchProperty);
        }
    }

    private sealed record Watching(MessageItem Message, PropertyChangedEventHandler Handler);

    private static void Build(Panel panel, MessageItem message)
    {
        switch (message.Kind)
        {
            case "location":
                panel.Children.Add(LocationCard(message));
                break;
            case "contact":
                panel.Children.Add(ContactCard(message));
                break;
            case "poll":
                panel.Children.Add(PollCard(message));
                break;
            case "event":
                panel.Children.Add(EventCard(message));
                break;
            case "call":
                panel.Children.Add(CallCard(message));
                break;
            case "product" when message.Business.Product is ProductPart product:
                panel.Children.Add(ProductCard(message, product));
                break;
            case "order" when message.Business.Order is OrderPart order:
                panel.Children.Add(new OrderView(message, order).View);
                break;
            case "phone" when message.Business.Phone is PhonePart part:
                panel.Children.Add(PhoneCard(message, part));
                break;
        }
    }

    internal static Brush? Subtle(MessageItem message) =>
        message.FromMe ? MessageItem.OwnSubtle : Theme.Brush("TextFillColorSecondaryBrush");

    internal static Brush? Words(MessageItem message) =>
        message.FromMe ? MessageItem.OwnText : Theme.Brush("TextFillColorPrimaryBrush");

    // --- a location ----------------------------------------------------------------

    /// <summary>The map (its preview, or a pin when it came without one), then
    /// the place's name and address; "Live location" when it is one. A
    /// click opens it on the map, on its own page there when it has one.</summary>
    private static FrameworkElement LocationCard(MessageItem message)
    {
        var card = new StackPanel { Width = 280, Spacing = 2 };
        var map = new Grid { Height = 150, Background = Theme.Brush("SubtleFillColorSecondaryBrush") };
        map.Children.Add(new FontIcon { Glyph = "", FontSize = 36, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xE5, 0x39, 0x35)) });
        var picture = new Image { Stretch = Stretch.UniformToFill, Source = message.Picture };
        // The map's preview decodes after the card is built: its Image is
        // found here when it does.
        card.Tag = picture;
        map.Children.Add(picture);
        card.Children.Add(new Border { CornerRadius = new CornerRadius(6), Child = map });
        var lines = new StackPanel { Margin = new Thickness(6, 4, 6, 0) };
        string[] place = message.Caption.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (message.Duration == 1)
        {
            lines.Children.Add(new TextBlock { Text = Strings.T("Live location"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Words(message) });
        }
        for (int index = 0; index < place.Length; index++)
        {
            lines.Children.Add(new TextBlock
            {
                Text = place[index],
                TextWrapping = TextWrapping.Wrap,
                FontWeight = index == 0 && message.Duration != 1 ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                Foreground = index == 0 && message.Duration != 1 ? Words(message) : Subtle(message),
                Style = index == 0 && message.Duration != 1 ? null : (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            });
        }
        if (lines.Children.Count > 0)
        {
            card.Children.Add(lines);
        }
        if (Coordinates(message.FileName) is string where)
        {
            Cursors.Clickable(map);
            ToolTipService.SetToolTip(map, Strings.T("Open in Maps"));
            map.Tapped += (_, args) =>
            {
                args.Handled = true;
                Engine.GetPlace(message.Chat, message.Id, where);
            };
        }
        return card;
    }

    /// <summary>A place on the map: its page, or the point where it is when it
    /// has none. Not looked for by its name, which may be anything ("Home").</summary>
    /// <param name="page">Opened only when it is a map's (<see cref="MapLinks.Page"/>).</param>
    /// <param name="where">"lat,long".</param>
    internal static void OpenPlace(string page, string where) =>
        _ = Windows.System.Launcher.LaunchUriAsync(MapLinks.Page(page)
            ?? new Uri("https://www.google.com/maps/search/?api=1&query=" + Uri.EscapeDataString(where)));

    /// <summary>"lat,long", when the location has them.</summary>
    private static string? Coordinates(string text) =>
        text.Split(',') is [string lat, string lng] && double.TryParse(lat, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)
            && double.TryParse(lng, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)
            ? text
            : null;

    // --- a contact -----------------------------------------------------------------

    /// <summary>One person in a contact's card: their name, their WhatsApp
    /// number (when the card says it) and the number shown.</summary>
    private sealed record Person(string Name, string WhatsApp, string Phone);

    /// <summary>What a card's person is told apart by, for their picture's
    /// colour: their number on WhatsApp, as in their chat, else their name.</summary>
    private static string FaceOf(Person person) => person.WhatsApp.Length > 0 ? person.WhatsApp : person.Name;

    [GeneratedRegex(@"waid=(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex WaId();

    /// <summary>The people in a contact message's vCards.</summary>
    private static List<Person> People(MessageItem message)
    {
        var people = new List<Person>();
        foreach (string card in message.Caption.Split('\u001e', StringSplitOptions.RemoveEmptyEntries))
        {
            string name = "";
            string whatsApp = "";
            string phone = "";
            foreach (string line in card.Split('\n'))
            {
                string trimmed = line.Trim('\r', ' ');
                if (trimmed.StartsWith("FN:", StringComparison.OrdinalIgnoreCase))
                {
                    name = trimmed[3..];
                }
                else if (trimmed.StartsWith("TEL", StringComparison.OrdinalIgnoreCase) && phone.Length == 0)
                {
                    phone = trimmed[(trimmed.LastIndexOf(':') + 1)..];
                    if (WaId().Match(trimmed) is { Success: true } wa)
                    {
                        whatsApp = wa.Groups[1].Value;
                    }
                }
            }
            if (whatsApp.Length == 0)
            {
                whatsApp = new string(phone.Where(char.IsAsciiDigit).ToArray());
            }
            people.Add(new Person(name.Length > 0 ? name : phone, whatsApp, phone));
        }
        if (people.Count == 0)
        {
            string said = message.Text.StartsWith("\U0001F464 ", StringComparison.Ordinal) ? message.Text[3..] : message.Text;
            people.Add(new Person(said, "", ""));
        }
        return people;
    }

    /// <summary>The person's picture and name ("and 2 other contacts" for
    /// more), then Message and Add contact under a line; View all for more.</summary>
    private static FrameworkElement ContactCard(MessageItem message)
    {
        List<Person> people = People(message);
        Person first = people[0];
        var card = new StackPanel { MinWidth = 240, Spacing = 8 };
        var top = new Grid { ColumnSpacing = 12 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.Children.Add(Faces.Make(FaceOf(first), first.Name, 44));
        var name = new TextBlock
        {
            Text = people.Count == 1 ? first.Name : Strings.F($"{first.Name} and {people.Count - 1} other contacts"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Words(message),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(name, 1);
        top.Children.Add(name);
        card.Children.Add(top);
        card.Children.Add(new Border { Height = 1, Margin = new Thickness(-12, 0, -12, 0), Background = Theme.Brush("DividerStrokeColorDefaultBrush") });
        var buttons = new Grid();
        if (people.Count == 1)
        {
            buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (first.WhatsApp.Length > 0)
            {
                buttons.Children.Add(CardButton(Strings.T("Message"), message, () => OpenLink?.Invoke("https://wa.me/" + first.WhatsApp)));
                FrameworkElement add = CardButton(Strings.T("Add contact"), message, () => AddContact?.Invoke("+" + first.WhatsApp, first.Name));
                Grid.SetColumn(add, 1);
                buttons.Children.Add(add);
            }
        }
        else
        {
            FrameworkElement all = CardButton(Strings.T("View all"), message, () => { });
            if (all is Button button)
            {
                button.Flyout = AllPeople(people);
            }
            buttons.Children.Add(all);
        }
        if (buttons.Children.Count > 0)
        {
            card.Children.Add(buttons);
        }
        return card;
    }

    private static FrameworkElement CardButton(string text, MessageItem message, Action click)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = message.FromMe ? MessageItem.OwnText : Theme.Brush("AccentTextFillColorPrimaryBrush") },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        Cursors.Hand(button);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>Every person in the card, each with Message.</summary>
    private static Flyout AllPeople(List<Person> people)
    {
        var list = new StackPanel { Spacing = 6, MinWidth = 260 };
        var flyout = new Flyout { Content = new ScrollViewer { Content = list, MaxHeight = 420 } };
        foreach (Person person in people)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(Faces.Make(FaceOf(person), person.Name, 36));
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(new TextBlock { Text = person.Name, TextTrimming = TextTrimming.CharacterEllipsis });
            words.Children.Add(new TextBlock { Text = person.Phone, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], Foreground = Theme.Brush("TextFillColorSecondaryBrush") });
            Grid.SetColumn(words, 1);
            row.Children.Add(words);
            if (person.WhatsApp.Length > 0)
            {
                var open = new Button { Content = Strings.T("Message") };
                Cursors.Hand(open);
                string number = person.WhatsApp;
                open.Click += (_, _) =>
                {
                    flyout.Hide();
                    OpenLink?.Invoke("https://wa.me/" + number);
                };
                Grid.SetColumn(open, 2);
                row.Children.Add(open);
            }
            list.Children.Add(row);
        }
        return flyout;
    }

    // --- a poll --------------------------------------------------------------------

    /// <summary>As WhatsApp's: the question, "Select one" (or more), then each
    /// option with its tick, how many picked it and a bar of its share; a
    /// click on one votes (or takes it back), and View votes says who.</summary>
    private static FrameworkElement PollCard(MessageItem message)
    {
        var card = new StackPanel { MinWidth = 280, Spacing = 4 };
        card.Children.Add(new TextBlock { Text = message.PollQuestion, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Words(message), TextWrapping = TextWrapping.Wrap });
        bool many = message.Duration != 1;
        card.Children.Add(new TextBlock
        {
            Text = many ? Strings.T("Select one or more") : Strings.T("Select one"),
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = Subtle(message),
            Margin = new Thickness(0, 0, 0, 4),
        });
        List<(string Option, List<string> Voters, bool Mine)> tally = message.PollTally();
        // Each bar is the share of everyone who voted, as WhatsApp's.
        int voters = Math.Max(1, tally.SelectMany(option => option.Voters).Distinct().Count());
        // On our own bubble, which may be of the accent itself, its words' colour.
        Brush? tick = message.FromMe ? Words(message) : ChatAccent.Fill;
        Brush? onTick = message.FromMe ? message.BubbleBackBrush : Theme.Brush("TextOnAccentFillColorPrimaryBrush");
        foreach ((string option, List<string> picked, bool mine) in tally)
        {
            var row = new Grid { ColumnSpacing = 10, RowSpacing = 4, Padding = new Thickness(0, 4, 0, 4), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var box = new Border
            {
                Width = 20,
                Height = 20,
                CornerRadius = new CornerRadius(many ? 4 : 10),
                BorderThickness = new Thickness(mine ? 0 : 2),
                BorderBrush = Subtle(message),
                Background = mine ? tick : null,
                VerticalAlignment = VerticalAlignment.Center,
                Child = mine ? new FontIcon { Glyph = "", FontSize = 12, Foreground = onTick } : null,
            };
            row.Children.Add(box);
            var name = new TextBlock { Text = option, TextWrapping = TextWrapping.Wrap, Foreground = Words(message), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(name, 1);
            row.Children.Add(name);
            var count = new TextBlock { Text = picked.Count > 0 ? picked.Count.ToString(System.Globalization.CultureInfo.CurrentCulture) : "", Foreground = Subtle(message), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(count, 2);
            row.Children.Add(count);
            var bar = new ProgressBar { Minimum = 0, Maximum = voters, Value = picked.Count, Foreground = tick, Background = Theme.Brush("ControlStrongFillColorDisabledBrush") };
            Grid.SetRow(bar, 1);
            Grid.SetColumn(bar, 1);
            Grid.SetColumnSpan(bar, 2);
            row.Children.Add(bar);
            Cursors.Clickable(row);
            row.Tapped += (_, args) =>
            {
                args.Handled = true;
                var chosen = tally.Where(other => other.Mine).Select(other => other.Option).ToList();
                if (mine)
                {
                    chosen.Remove(option);
                }
                else if (many)
                {
                    chosen.Add(option);
                }
                else
                {
                    chosen = [option];
                }
                Voted?.Invoke(message, chosen);
            };
            card.Children.Add(row);
        }
        card.Children.Add(new Border { Height = 1, Margin = new Thickness(-12, 6, -12, 0), Background = Theme.Brush("DividerStrokeColorDefaultBrush") });
        var view = new Button
        {
            Content = new TextBlock { Text = Strings.T("View votes"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = message.FromMe ? MessageItem.OwnText : Theme.Brush("AccentTextFillColorPrimaryBrush") },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Flyout = Votes(message.PollQuestion, tally, option => option),
        };
        Cursors.Hand(view);
        card.Children.Add(view);
        return card;
    }

    /// <summary>Who picked each option, as WhatsApp's View votes (an
    /// event's answers, named by <paramref name="named"/>).</summary>
    private static Flyout Votes(string question, List<(string Option, List<string> Voters, bool Mine)> tally, Func<string, string> named)
    {
        var list = new StackPanel { Spacing = 10, MinWidth = 280, MaxWidth = 360 };
        list.Children.Add(new TextBlock { Text = question, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextWrapping = TextWrapping.Wrap });
        foreach ((string option, List<string> voters, _) in tally)
        {
            var section = new StackPanel { Spacing = 4 };
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(new TextBlock { Text = named(option), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            var count = new TextBlock
            {
                Text = voters.Count == 1 ? Strings.T("1 vote") : Strings.F($"{voters.Count} votes"),
                Foreground = Theme.Brush("TextFillColorSecondaryBrush"),
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            };
            Grid.SetColumn(count, 1);
            head.Children.Add(count);
            section.Children.Add(head);
            foreach (string voter in voters)
            {
                var person = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                person.Children.Add(Faces.Make(voter, Strings.Us(voter), 24));
                person.Children.Add(new TextBlock { Text = Strings.Us(voter), VerticalAlignment = VerticalAlignment.Center });
                section.Children.Add(person);
            }
            list.Children.Add(section);
        }
        return new Flyout { Content = new ScrollViewer { Content = list, MaxHeight = 480 } };
    }

    // --- an event ------------------------------------------------------------------

    /// <summary>An answer as the card says it.</summary>
    private static string AnswerName(string answer) => answer switch
    {
        "going" => Strings.T("Going"),
        "maybe" => Strings.T("Maybe"),
        _ => Strings.T("Not going"),
    };

    /// <summary>As WhatsApp's: the calendar's mark and the event's name, when
    /// it is, where (a click opens Maps), its call link and what it is
    /// about; then how many are going, Going, Maybe and Not going (ours
    /// ticked) and View responses. Canceled, it says so and takes none.</summary>
    private static FrameworkElement EventCard(MessageItem message)
    {
        string[] fields = message.Caption.Split('\u001f');
        string Field(int index) => index < fields.Length ? fields[index] : "";
        string name = message.Text.Split('\n')[0];
        if (name.StartsWith("\U0001F4C5 ", StringComparison.Ordinal))
        {
            name = name[3..];
        }
        bool canceled = message.Duration == 1;
        var card = new StackPanel { MinWidth = 280, MaxWidth = 360, Spacing = 6 };
        var top = new Grid { ColumnSpacing = 10 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.Children.Add(new Border
        {
            Width = 40,
            Height = 40,
            CornerRadius = new CornerRadius(8),
            Background = Theme.Brush("SubtleFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new FontIcon { Glyph = "\uE787", FontSize = 20, Foreground = Words(message) },
        });
        var heading = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        heading.Children.Add(new TextBlock
        {
            Text = name,
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Words(message),
            TextWrapping = TextWrapping.Wrap,
            TextDecorations = canceled ? Windows.UI.Text.TextDecorations.Strikethrough : Windows.UI.Text.TextDecorations.None,
        });
        if (canceled)
        {
            heading.Children.Add(new TextBlock
            {
                Text = Strings.T("Canceled"),
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xE5, 0x39, 0x35)),
            });
        }
        Grid.SetColumn(heading, 1);
        top.Children.Add(heading);
        card.Children.Add(top);
        long eventStart = long.TryParse(Field(0), out long parsedStart) ? parsedStart : 0;
        long eventEnd = long.TryParse(Field(1), out long parsedEnd) ? parsedEnd : 0;
        if (eventStart > 0)
        {
            card.Children.Add(EventLine("\uE823", When(eventStart, eventEnd), message));
        }
        string place = string.Join(", ", new[] { Field(2), Field(3) }.Where(part => part.Length > 0));
        if (place.Length > 0)
        {
            FrameworkElement line = EventLine("\uE707", place, message);
            if (Coordinates(message.FileName) is string where)
            {
                Cursors.Clickable(line);
                ToolTipService.SetToolTip(line, Strings.T("Open in Maps"));
                line.Tapped += (_, args) =>
                {
                    args.Handled = true;
                    Engine.GetPlace(message.Chat, message.Id, where);
                };
            }
            card.Children.Add(line);
        }
        if (Field(4) is { Length: > 0 } link && Uri.TryCreate(link, UriKind.Absolute, out Uri? call))
        {
            FrameworkElement line = EventLine("\uE71B", Strings.T("Join call"), message);
            Cursors.Clickable(line);
            // Where it leads, by the name computers know it by: one made to
            // look like another in letters of some other script shows as it is.
            string leads = $"{call.Scheme}://{call.IdnHost}{call.PathAndQuery}";
            ToolTipService.SetToolTip(line, leads.Length > 160 ? leads[..160] + "…" : leads);
            line.Tapped += (_, args) =>
            {
                args.Handled = true;
                ExternalLinks.Open(call);
            };
            card.Children.Add(line);
        }
        string description = Field(5);
        if (description.Length > 0)
        {
            card.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Foreground = Words(message), Margin = new Thickness(0, 2, 0, 0) });
        }
        if (canceled)
        {
            return card;
        }
        if (eventStart > 0)
        {
            FrameworkElement calLine = EventLine("\uE787", Strings.T("Add to calendar"), message);
            Cursors.Clickable(calLine);
            calLine.Tapped += (_, args) =>
            {
                args.Handled = true;
                _ = ExportEventIcsAsync(message.Id, name, eventStart, eventEnd, place, description);
            };
            card.Children.Add(calLine);
        }
        List<(string Option, List<string> Voters, bool Mine)> tally = message.PollTally();
        if (tally.Count == 0)
        {
            tally = new[] { "going", "maybe", "not_going" }.Select(answer => (answer, new List<string>(), false)).ToList();
        }
        int going = tally.FirstOrDefault(answer => answer.Option == "going").Voters?.Count ?? 0;
        card.Children.Add(new Border { Height = 1, Margin = new Thickness(-12, 4, -12, 0), Background = Theme.Brush("DividerStrokeColorDefaultBrush") });
        var summary = new Grid();
        summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        summary.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        summary.Children.Add(new TextBlock
        {
            Text = going == 1 ? Strings.T("1 going") : Strings.F($"{going} going"),
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = Subtle(message),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var responses = new Button
        {
            Content = new TextBlock { Text = Strings.T("View responses"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = message.FromMe ? MessageItem.OwnText : Theme.Brush("AccentTextFillColorPrimaryBrush") },
            Padding = new Thickness(6, 2, 6, 3),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Flyout = Votes(name, tally, AnswerName),
        };
        Cursors.Hand(responses);
        Grid.SetColumn(responses, 1);
        summary.Children.Add(responses);
        card.Children.Add(summary);
        var answers = new Grid { ColumnSpacing = 6 };
        for (int index = 0; index < tally.Count; index++)
        {
            (string answer, _, bool mine) = tally[index];
            answers.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            if (mine)
            {
                content.Children.Add(new FontIcon { Glyph = "\uE73E", FontSize = 12 });
            }
            content.Children.Add(new TextBlock { Text = AnswerName(answer), FontWeight = mine ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal });
            var button = new Button { Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(6, 5, 6, 6) };
            Cursors.Hand(button);
            button.Click += (_, _) =>
            {
                if (!mine)
                {
                    Answered?.Invoke(message, answer);
                }
            };
            Grid.SetColumn(button, index);
            answers.Children.Add(button);
        }
        card.Children.Add(answers);
        return card;
    }

    private static string IcsEscape(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace(";", "\\;", StringComparison.Ordinal)
        .Replace(",", "\\,", StringComparison.Ordinal)
        .Replace("\r\n", "\\n", StringComparison.Ordinal)
        .Replace("\r", "\\n", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal);

    private static async Task ExportEventIcsAsync(string id, string title, long start, long end, string location, string description)
    {
        try
        {
            DateTimeOffset from = DateTimeOffset.FromUnixTimeSeconds(start);
            DateTimeOffset to = end > start ? DateTimeOffset.FromUnixTimeSeconds(end) : from.AddHours(1);
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("BEGIN:VCALENDAR");
            sb.AppendLine("VERSION:2.0");
            sb.AppendLine("PRODID:-//WinZap//WhatsApp Event//EN");
            sb.AppendLine("BEGIN:VEVENT");
            sb.AppendLine($"UID:{id}@winzap");
            sb.AppendLine($"DTSTAMP:{DateTimeOffset.UtcNow:yyyyMMdd'T'HHmmss'Z'}");
            sb.AppendLine($"DTSTART:{from.ToUniversalTime():yyyyMMdd'T'HHmmss'Z'}");
            sb.AppendLine($"DTEND:{to.ToUniversalTime():yyyyMMdd'T'HHmmss'Z'}");
            sb.AppendLine($"SUMMARY:{IcsEscape(title)}");
            if (location.Length > 0)
            {
                sb.AppendLine($"LOCATION:{IcsEscape(location)}");
            }
            if (description.Length > 0)
            {
                sb.AppendLine($"DESCRIPTION:{IcsEscape(description)}");
            }
            sb.AppendLine("END:VEVENT");
            sb.AppendLine("END:VCALENDAR");
            // In a folder of its own: the name is seen by the calendar it opens in.
            string folder = Path.Combine(Path.GetTempPath(), $"WinZap event {Guid.NewGuid():N}");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, FileNames.Safe(title.Replace('.', ' '), "event", longest: 40) + ".ics");
            await File.WriteAllTextAsync(path, sb.ToString());
            Windows.Storage.StorageFile file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            await Windows.System.Launcher.LaunchFileAsync(file);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>A line of an event's card: its mark and its words.</summary>
    private static FrameworkElement EventLine(string glyph, string text, MessageItem message)
    {
        var line = new Grid { ColumnSpacing = 8, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14, Foreground = Subtle(message), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) });
        var words = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Subtle(message) };
        Grid.SetColumn(words, 1);
        line.Children.Add(words);
        return line;
    }

    /// <summary>When an event is, in the language in use: its day and start,
    /// and its end (only the time, on the same day).</summary>
    private static string When(long start, long end)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        DateTime from = DateTimeOffset.FromUnixTimeSeconds(start).LocalDateTime;
        string said = $"{from.ToString(Strings.Dates("dddd, d MMMM yyyy"), culture)}, {from.ToString("t", culture)}";
        if (end > start)
        {
            DateTime to = DateTimeOffset.FromUnixTimeSeconds(end).LocalDateTime;
            string ends = to.ToString("t", culture);
            said += " – " + (to.Date == from.Date ? ends : $"{to.ToString(Strings.Dates("d MMMM yyyy"), culture)}, {ends}");
        }
        return said;
    }

    // --- a call --------------------------------------------------------------------

    /// <summary>A card like a view once message's: the call's mark on a round
    /// tint, what it was, and under that which way it went (an arrow, as in
    /// Calls) and what came of it: how long it was, "No answer" for ours
    /// nobody took, "Missed" in red for theirs, which can be called back. A
    /// group's says how many were in it too. Its voice chat, which rings
    /// nobody, is a wave with only how long and how many: never missed.</summary>
    private static FrameworkElement CallCard(MessageItem message)
    {
        bool video = message.FileName == "video";
        bool voiceChat = message.IsVoiceChat;
        bool group = message.Chat.EndsWith("@g.us", StringComparison.Ordinal);
        bool unanswered = message.Caption == "missed";
        bool missed = unanswered && !message.FromMe;
        Brush? red = Theme.Brush("SystemFillColorCriticalBrush");
        Brush? mark = missed ? red : message.DocButtonBrush;
        Brush? dim = missed ? red : Subtle(message);
        string length = Format.CallLength(message.Duration);
        string joined = group && message.Joined > 1 ? Strings.F($"{message.Joined} joined")
            : voiceChat && message.Joined == 1 ? Strings.T("No one joined") : "";
        string outcome = missed ? Strings.T("Missed")
            : unanswered ? Strings.T("No answer")
            : length.Length > 0 ? length
            : voiceChat ? ""
            : message.FromMe ? Strings.T("Outgoing") : Strings.T("Incoming");
        // What a missed group call was without us: its length, its people.
        string rest = string.Join(" · ", new[] { missed && group ? length : "", joined }.Where(part => part.Length > 0));

        var card = new Grid
        {
            ColumnSpacing = 12,
            MinWidth = 236,
            Margin = new Thickness(0, 2, 0, 2),
            Padding = new Thickness(10, 9, 10, 9),
            Background = message.DocCardBrush,
            BorderBrush = message.VoiceControlBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
        };
        card.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        card.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        card.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tile = new Grid { Width = 36, Height = 36, VerticalAlignment = VerticalAlignment.Center };
        tile.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Fill = mark, Opacity = 0.15 });
        tile.Children.Add(voiceChat
            ? new TextBlock
            {
                Text = "\U0001F44B",
                FontSize = 20,
                FontFamily = Res<FontFamily>("EmojiFontFamily") ?? new FontFamily("Segoe UI Emoji"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            }
            : new FontIcon { Glyph = video ? "\uE714" : "\uE717", FontSize = 16, Foreground = mark });
        card.Children.Add(tile);

        var under = new Grid { ColumnSpacing = 4 };
        under.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        under.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (!voiceChat)
        {
            under.Children.Add(FluentIcons.MakeSmall(message.FromMe ? FluentIcons.Small.Out : FluentIcons.Small.In, 12, dim));
        }
        var line = new TextBlock
        {
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Subtle(message),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        };
        // Only "Missed" itself in red.
        line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = outcome, Foreground = dim });
        line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = outcome.Length > 0 && rest.Length > 0 ? " · " + rest : rest });
        Grid.SetColumn(line, voiceChat ? 0 : 1);
        Grid.SetColumnSpan(line, voiceChat ? 2 : 1);
        under.Children.Add(line);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock
        {
            Text = voiceChat ? Strings.T("Voice chat") : video ? Strings.T("Video call") : Strings.T("Voice call"),
            Style = Res<Style>("BodyStrongTextBlockStyle"),
            Foreground = Words(message),
        });
        // Nothing known of a voice chat but that it was: its name alone.
        if (outcome.Length + rest.Length > 0)
        {
            words.Children.Add(under);
        }
        Grid.SetColumn(words, 1);
        card.Children.Add(words);

        // By voice only, as WinZap calls; a person or a group, as it can.
        if (missed && !video && (group || message.Chat.EndsWith("@s.whatsapp.net", StringComparison.Ordinal)))
        {
            Button back = CallBackButton(message);
            Grid.SetColumn(back, 2);
            card.Children.Add(back);
        }
        return card;
    }

    /// <summary>Round, at the card's end, as a document's Save as.</summary>
    private static Button CallBackButton(MessageItem message)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = "\uE717", FontSize = 14, Foreground = message.DocButtonBrush },
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(16),
            Background = Theme.Brush("SubtleFillColorSecondaryBrush"),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        button.Resources["ButtonBackgroundPointerOver"] = Theme.Brush("ControlAltFillColorQuarternaryBrush");
        button.Resources["ButtonBackgroundPressed"] = Theme.Brush("SubtleFillColorTertiaryBrush");
        string tip = Strings.T("Call back");
        ToolTipService.SetToolTip(button, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tip);
        Cursors.Hand(button);
        button.Click += (_, _) => CallBack?.Invoke(message.Chat);
        return button;
    }
}
