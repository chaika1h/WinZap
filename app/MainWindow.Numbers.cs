using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using AutomationProperties = Microsoft.UI.Xaml.Automation.AutomationProperties;

namespace WinZap;

/// <summary>
/// A phone number typed: in the calls' search box, to write to it, or to save
/// it as a contact. While it is typed what it lacks is said, and once it is
/// whole, whose it is on WhatsApp.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Everybody asking about a number, for the answers.</summary>
    private readonly List<NumberAsk> _numberAsks = [];

    private NumberAsk NewNumberAsk(Action changed)
    {
        // A locked chat isn't told of: it is asked about as anybody's.
        var ask = new NumberAsk(() => _me, () => _online, id => _allChats.Any(chat => chat.Id == id) && !HiddenChat(id), changed);
        _numberAsks.Add(ask);
        return ask;
    }

    private void DropNumberAsk(NumberAsk ask)
    {
        ask.Forget();
        _numberAsks.Remove(ask);
    }

    /// <summary>The "number_checked" event.</summary>
    /// <returns>One of them had asked.</returns>
    private bool NumberAnswered(string number, string id)
    {
        bool asked = false;
        foreach (NumberAsk ask in _numberAsks.ToArray())
        {
            asked |= ask.Answered(number, id);
        }
        return asked;
    }

    /// <summary>In the address book, not only somebody we have a chat with.</summary>
    private bool IsSaved(string id) => _contacts.Any(contact => contact.Id == id);

    /// <summary>What somebody found is called: by us, or by themselves; just
    /// the number for a locked chat, which isn't told of.</summary>
    private string NumberName(string id) => HiddenChat(id)
        ? Phone.Format(id)
        : CallName(id, _contacts.FirstOrDefault(contact => contact.Id == id).Name ?? "");

    /// <summary>All that is said of a number, in words: as long as that is
    /// the same, what is shown of it stays.</summary>
    private string NumberLook(NumberAsk number) => number.Is == NumberIs.Found
        ? $"{number.Is} {number.Digits} {NumberName(number.Id)} {IsSaved(number.Id)}"
        : $"{number.Is} {number.Digits}";

    /// <summary>The address book or the chats came: those asking about a
    /// number look at who it is again.</summary>
    private void NumberNamesChanged()
    {
        foreach (NumberAsk ask in _numberAsks.ToArray())
        {
            ask.LookAgain();
        }
    }

    // --- what is said of it ---------------------------------------------------------

    /// <summary>What is known of the number so far, and once it is found, who
    /// it is and what can be done with it.</summary>
    /// <param name="then">Does what was clicked: at once, or once a dialog
    /// it is in has gone.</param>
    private FrameworkElement NumberAnswer(NumberAsk number, Action<Action> then) => number.Is == NumberIs.Found
        ? FoundCard(number.Id, then)
        : NumberHint(number);

    private string NumberSaid(NumberAsk number) => number.Is switch
    {
        NumberIs.Asked => Strings.T("Looking on WhatsApp…"),
        NumberIs.Nobody => Strings.F($"{Phone.Format("+" + number.Digits)} isn't on WhatsApp."),
        NumberIs.Offline => Strings.T("Not connected. Try again once WinZap is online."),
        _ when Phone.OwnCode(_me) is { Length: > 0 } code => Strings.F($"Type the whole number. Without a country code, {code} is put before it."),
        _ => Strings.T("Type the whole number, with its country code."),
    };

    private Grid NumberHint(NumberAsk number)
    {
        FrameworkElement mark = number.Is == NumberIs.Asked
            ? new ProgressRing { Width = 18, Height = 18, MinWidth = 0, MinHeight = 0 }
            : FluentIcons.Make(FluentIcons.Number, 18, Res<Brush>("TextFillColorSecondaryBrush"));
        TextBlock words = InfoPieces.Words(NumberSaid(number), 13.5, second: true);
        words.TextWrapping = TextWrapping.Wrap;
        words.LineHeight = 19;
        Grid hint = InfoPieces.Columns(12, (mark, false), (words, true));
        hint.VerticalAlignment = VerticalAlignment.Top;
        hint.MinHeight = 44;
        return hint;
    }

    /// <summary>Whose the number is: their face and name, and to write to
    /// them, call them, or save them.</summary>
    private Border FoundCard(string id, Action<Action> then)
    {
        string number = Phone.Format(id), name = NumberName(id);
        TextBlock line = InfoPieces.Words(name == number ? Strings.T("On WhatsApp") : number, 13, second: true);
        Grid who = InfoPieces.Person(CallAvatar(id, name, 46), InfoPieces.Words(name, 15.5, strong: true), line, null);
        who.Padding = new Thickness(4, 0, 4, 12);

        FrameworkElement Tile(string icon, string words, Action act) => new InfoTile(icon, words, () => then(act)).View;
        var tiles = new List<FrameworkElement> { Tile(FluentIcons.Chat, Strings.T("Message"), () => OpenChatById(id, name)) };
        if (Callable(id, "person"))
        {
            tiles.Add(Tile(FluentIcons.Call, Strings.T("Voice"), () => StartVoiceCall(id)));
            tiles.Add(Tile(FluentIcons.Video, Strings.T("Video", "call"), () => VideoCall(id)));
            if (!IsSaved(id))
            {
                tiles.Add(Tile(FluentIcons.PersonAdd, Strings.T("Save"), () => _ = AddContactAsync("+" + id.Split('@')[0])));
            }
        }
        Border card = InfoPieces.Card(new Thickness(12), who, InfoPieces.Tiles(tiles));
        card.VerticalAlignment = VerticalAlignment.Top;
        Motion.SlideUp(card);
        return card;
    }

    // --- its field ------------------------------------------------------------------

    private static TextBox PhoneBox(out Border field)
    {
        var box = new TextBox
        {
            PlaceholderText = Strings.T("Phone number"),
            InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.TelephoneNumber) } },
        };
        AutomationProperties.SetName(box, box.PlaceholderText);
        field = PanelSearch.Field(box, first: FluentIcons.Make(FluentIcons.Number, 17, Res<Brush>("TextFillColorSecondaryBrush")));
        return box;
    }

    /// <summary>A field with no icon in it.</summary>
    private static Border PlainField(TextBox box)
    {
        AutomationProperties.SetName(box, box.PlaceholderText);
        var nothing = new Grid();
        Border field = PanelSearch.Field(box, first: nothing);
        nothing.Margin = new Thickness(11, 0, 0, 0);
        return field;
    }

    // --- writing to it --------------------------------------------------------------

    /// <summary>Any number on WhatsApp, saved or not: who it is, and to write
    /// to them or call them.</summary>
    private async Task MessageNumberAsync()
    {
        ContentDialog? dialog = null;
        // Done once the dialog has gone: another one can open then.
        Action? next = null;
        void Then(Action act)
        {
            next = act;
            dialog!.Hide();
        }
        // As high as somebody found in it, so that the dialog stays as it is.
        var place = new Grid { MinHeight = 146 };
        NumberAsk number = null!;
        string look = "";
        void Show()
        {
            if (NumberLook(number) is var now && now != look)
            {
                look = now;
                place.Children.Clear();
                place.Children.Add(NumberAnswer(number, Then));
            }
        }
        number = NewNumberAsk(Show);
        TextBox box = PhoneBox(out Border field);
        box.TextChanged += (_, _) => number.Type(box.Text);
        box.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Enter && number.Is == NumberIs.Found)
            {
                string id = number.Id, name = NumberName(id);
                args.Handled = true;
                Then(() => OpenChatById(id, name));
            }
        };
        Show();
        // Whether it is somebody in the address book already.
        Engine.GetContacts();
        dialog = HeadedDialog.Make(Content.XamlRoot, Strings.T("To a number"), new StackPanel { Spacing = 14, Children = { field, place } });
        dialog.Opened += (_, _) => box.Focus(FocusState.Programmatic);
        await HeadedDialog.AskAsync(dialog);
        DropNumberAsk(number);
        next?.Invoke();
    }

    // --- saving it ------------------------------------------------------------------

    /// <summary>A number and a name, saved to the phone's address book (a
    /// contact card's own, to start with).</summary>
    private async Task AddContactAsync(string number = "", string name = "")
    {
        string[] names = name.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var first = new TextBox { PlaceholderText = Strings.T("First name"), Text = names.Length > 0 ? names[0] : "" };
        var last = new TextBox { PlaceholderText = Strings.T("Last name"), Text = names.Length > 1 ? names[1] : "" };
        TextBox phone = PhoneBox(out Border field);
        phone.Text = number;
        var place = new Grid { MinHeight = 44 };
        NumberAsk whose = null!;
        string look = "";
        void Show()
        {
            if (NumberLook(whose) is var now && now == look)
            {
                return;
            }
            look = now;
            place.Children.Clear();
            place.Children.Add(whose.Is == NumberIs.Found ? FoundLine(whose.Id) : NumberHint(whose));
            // What they call themselves, until something is written.
            if (whose.Is == NumberIs.Found && !HiddenChat(whose.Id) && first.Text.Length == 0 && last.Text.Length == 0
                && _allChats.FirstOrDefault(chat => chat.Id == whose.Id)?.Name.TrimStart('~') is { Length: > 0 } called && !called.StartsWith('+'))
            {
                string[] parts = called.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                first.Text = parts.Length > 0 ? parts[0] : "";
                last.Text = parts.Length > 1 ? parts[1] : "";
            }
        }
        whose = NewNumberAsk(Show);

        Grid both = InfoPieces.Tiles(new FrameworkElement[] { PlainField(first), PlainField(last) });
        ContentDialog dialog = HeadedDialog.Make(Content.XamlRoot, Strings.T("New contact"), new StackPanel { Spacing = 10, Children = { field, place, both } });
        dialog.PrimaryButtonText = Strings.T("Save");
        dialog.CloseButtonText = Strings.T("Cancel");
        dialog.DefaultButton = ContentDialogButton.Primary;
        void Check() => dialog.IsPrimaryButtonEnabled =
            (first.Text.Trim().Length > 0 || last.Text.Trim().Length > 0) && phone.Text.Count(char.IsAsciiDigit) >= 7;
        first.TextChanged += (_, _) => Check();
        last.TextChanged += (_, _) => Check();
        phone.TextChanged += (_, _) =>
        {
            whose.Type(phone.Text);
            Check();
        };
        whose.Type(number);
        Show();
        Check();
        dialog.Opened += (_, _) => (number.Length > 0 ? first : phone).Focus(FocusState.Programmatic);
        ContentDialogResult answer = await HeadedDialog.AskAsync(dialog);
        // As WhatsApp needs it, whichever way it was written.
        string digits = whose.Digits.Length > 0 ? "+" + whose.Digits : phone.Text;
        DropNumberAsk(whose);
        if (answer == ContentDialogResult.Primary)
        {
            Engine.SaveContact(digits, first.Text, last.Text);
        }
    }

    /// <summary>Whose the number is, in one line.</summary>
    private Grid FoundLine(string id)
    {
        string name = NumberName(id);
        FrameworkElement tick = FluentIcons.MakeSmall(FluentIcons.Small.Tick, 16, Res<Brush>("AccentTextFillColorPrimaryBrush"));
        Grid line = InfoPieces.Person(CallAvatar(id, name, 32), InfoPieces.Words(name, 14), InfoPieces.Words(Strings.T("On WhatsApp"), 12.5, second: true), tick);
        line.Height = 44;
        Motion.SlideUp(line);
        return line;
    }
}
