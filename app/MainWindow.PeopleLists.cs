using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// What the windows that ask for people or chats share: the window itself
/// (<see cref="PeopleWindow"/>), the pictures in its rows, and who is in it.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Pictures in such a list that wait for an "avatar" event.</summary>
    private readonly Dictionary<string, List<PersonPicture>> _listFaces = new();
    /// <summary>The list they are of now: one that closes later than the next
    /// opens leaves that one's be.</summary>
    private object _listFacesOf = new();

    /// <summary>Another list of people opens: only its pictures are waited for.</summary>
    /// <returns>What it lets go of them with.</returns>
    private object OwnListFaces()
    {
        _listFaces.Clear();
        return _listFacesOf = new object();
    }

    private void LetGoOfListFaces(object list)
    {
        if (ReferenceEquals(_listFacesOf, list))
        {
            _listFaces.Clear();
        }
    }

    /// <summary>Asks for people or chats. Null when it was closed.</summary>
    /// <param name="shown">The window, for what is put in it to tell it of a
    /// change (<see cref="PeopleWindow.Check"/>).</param>
    private async Task<PeopleAnswer?> AskPeopleAsync(PeopleAsk ask, Action<PeopleWindow>? shown = null, Microsoft.UI.Xaml.XamlRoot? over = null)
    {
        object faces = OwnListFaces();
        var window = new PeopleWindow(over ?? Content.XamlRoot, ask, ShowListFace);
        shown?.Invoke(window);
        Action arrived = window.Fill;
        _contactsArrived = arrived;
        Engine.GetContacts();
        try
        {
            return await window.AskAsync();
        }
        finally
        {
            if (ReferenceEquals(_contactsArrived, arrived))
            {
                _contactsArrived = null;
            }
            LetGoOfListFaces(faces);
        }
    }

    /// <summary>Somebody's picture in a row: what is decoded already at once,
    /// what is on disk as soon as it is, and what isn't here asked for.</summary>
    private void ShowListFace(PersonPicture face, PersonRow row)
    {
        string id = row.Id;
        face.Tag = id;
        ImageSource? known = _pictureCache.GetValueOrDefault(id) ?? (id == _me ? _meAvatar.ProfilePicture : null);
        if (known is not null)
        {
            Faces.Fill(face, known);
            return;
        }
        string path = _allChats.FirstOrDefault(chat => chat.Id == id)?.AvatarPath ?? "";
        if (path.Length > 0 && File.Exists(path))
        {
            _ = ReadListFaceAsync(face, id, path, row.Group);
            return;
        }
        if (_noPicture.Contains(id))
        {
            Faces.ShowNone(face, row.Group);
            return;
        }
        if (!_listFaces.TryGetValue(id, out List<PersonPicture>? waiting))
        {
            _listFaces[id] = waiting = new List<PersonPicture>();
            Engine.GetAvatar(id);
        }
        if (!waiting.Contains(face))
        {
            waiting.Add(face);
        }
        _ = NoListFaceSoonAsync(face, id, row.Group);
    }

    private async Task ReadListFaceAsync(PersonPicture face, string id, string path, bool group)
    {
        ImageSource? picture = await Pictures.LoadReadyAsync(path, 224);
        if (picture is not null)
        {
            CachePicture(id, picture);
        }
        // The row may be another's by now.
        if (face.Tag as string != id)
        {
            return;
        }
        if (picture is null)
        {
            Faces.ShowNone(face, group);
            return;
        }
        Faces.Fill(face, picture);
        FadeIn(face);
    }

    private static async Task NoListFaceSoonAsync(PersonPicture face, string id, bool group)
    {
        await Task.Delay(350);
        if (face.Tag as string == id && Faces.Waits(face))
        {
            Faces.ShowNone(face, group);
        }
    }

    /// <summary>A picture asked for by a row has come, or there is none.</summary>
    private void ListFaceArrived(string id, string path)
    {
        if (!_listFaces.Remove(id, out List<PersonPicture>? waiting))
        {
            return;
        }
        bool group = id.EndsWith("@g.us", StringComparison.Ordinal);
        foreach (PersonPicture face in waiting.Where(face => face.Tag as string == id))
        {
            if (path.Length > 0)
            {
                _ = ReadListFaceAsync(face, id, path, group);
            }
            else
            {
                Faces.ShowNone(face, group);
            }
        }
    }

    // --- who is in it ---------------------------------------------------------

    private static readonly StringComparer NameOrder =
        StringComparer.Create(System.Globalization.CultureInfo.CurrentCulture, ignoreCase: true);

    /// <summary>What the search box finds: a part of a name, or of a number.</summary>
    private static bool Found(string query, string id, string name) => query.Length == 0
        || NameHas(name, query)
        || Phone.Holds(id, query);

    /// <summary>The address book by name, but for us and those in
    /// <paramref name="without"/>.</summary>
    private IEnumerable<PersonRow> ContactRows(string query, IReadOnlySet<string>? without = null) => _contacts
        .Where(contact => contact.Id != _me && without?.Contains(contact.Id) != true && Found(query, contact.Id, contact.Name))
        .OrderBy(contact => contact.Name, NameOrder)
        .Select(contact => new PersonRow(contact.Id, contact.Name));

    private static PersonRow ChatRow(ChatItem chat) =>
        new(chat.Id, chat.Name, chat.IsGroup, Under: chat.IsGroup ? Strings.T("Group") : "", Verified: chat.Verified);

    private static PersonRow Heading(string words) => new("", words, Heading: true);

    /// <summary>How many of the newest chats are over all the others.</summary>
    private const int RecentPeople = 4, RecentChats = 8;

    /// <summary>Everybody, to send something to: the newest chats, the other
    /// groups, then the other people by name, with a chat or without. Searched
    /// for, all in one: the chats, newest first, then the contacts.</summary>
    /// <param name="peopleOnly">No groups, and not ourselves.</param>
    /// <param name="without">Those who aren't asked for (they are there already).</param>
    private List<PersonRow> EveryoneRows(string query, bool peopleOnly = false, IReadOnlySet<string>? without = null)
    {
        List<ChatItem> chats = _allChats
            .Where(chat => !HiddenChat(chat.Id) && without?.Contains(chat.Id) != true && Found(query, chat.Id, chat.Name)
                && (!peopleOnly || (chat.Kind == "person" && !IsSelf(chat.Id))))
            .OrderByDescending(chat => chat.LastTs)
            .ToList();
        IEnumerable<PersonRow> contacts = ContactRows(query, chats.Select(chat => chat.Id).ToHashSet())
            .Where(contact => !HiddenChat(contact.Id) && without?.Contains(contact.Id) != true);
        if (query.Length > 0)
        {
            return chats.Select(ChatRow).Concat(contacts).ToList();
        }
        var rows = new List<PersonRow>();
        void Part(string words, IEnumerable<PersonRow> part)
        {
            int at = rows.Count;
            rows.AddRange(part);
            if (rows.Count > at)
            {
                rows.Insert(at, Heading(words));
            }
        }
        List<ChatItem> others = chats.Skip(RecentChats).ToList();
        Part(Strings.T("Recent chats"), chats.Take(RecentChats).Select(ChatRow));
        Part(Strings.T("Groups"), others.Where(chat => chat.IsGroup).Select(ChatRow));
        Part(Strings.T("Contacts"), others.Where(chat => !chat.IsGroup).Select(ChatRow).Concat(contacts).OrderBy(row => row.Name, NameOrder));
        return rows;
    }

    /// <summary>The address book: those written to last, then all the others
    /// under the letters their names begin with. Searched for, all in one.</summary>
    /// <param name="as">Each as it is to be shown (one in the group already).</param>
    /// <param name="recent">With those written to last over the others.</param>
    private List<PersonRow> PeopleRows(string query, Func<PersonRow, PersonRow>? @as = null, bool recent = true)
    {
        IEnumerable<PersonRow> people = ContactRows(query).Where(contact => !HiddenChat(contact.Id));
        if (@as is not null)
        {
            people = people.Select(@as);
        }
        if (query.Length > 0)
        {
            return people.ToList();
        }
        Dictionary<string, PersonRow> known = people.DistinctBy(person => person.Id).ToDictionary(person => person.Id);
        var rows = new List<PersonRow>();
        if (recent)
        {
            foreach (ChatItem chat in _allChats.Where(chat => chat.Kind == "person" && known.ContainsKey(chat.Id))
                .OrderByDescending(chat => chat.LastTs).Take(RecentPeople))
            {
                known.Remove(chat.Id, out PersonRow? row);
                rows.Add(row!);
            }
            if (rows.Count > 0)
            {
                rows.Insert(0, Heading(Strings.T("Recently messaged")));
            }
        }
        rows.AddRange(ByLetter(known.Values));
        return rows;
    }

    /// <summary>People by name, each letter over those whose names begin with
    /// it; those that begin with none (a number, an emoji) at the end.</summary>
    private static IEnumerable<PersonRow> ByLetter(IEnumerable<PersonRow> people)
    {
        System.Globalization.CompareInfo order = System.Globalization.CultureInfo.CurrentCulture.CompareInfo;
        string over = "";
        foreach ((string letter, PersonRow person) in people
            .Select(person => (Letter: FirstLetter(person.Name), Person: person))
            .OrderBy(one => one.Letter == NoLetter)
            .ThenBy(one => one.Person.Name, NameOrder))
        {
            // Á among the As, but Ç is a letter of its own where it is one.
            if (over.Length == 0 || order.Compare(letter, over, System.Globalization.CompareOptions.IgnoreNonSpace) != 0)
            {
                over = letter;
                yield return Heading(letter);
            }
            yield return person;
        }
    }

    private const string NoLetter = "#";

    private static string FirstLetter(string name)
    {
        foreach (System.Text.Rune rune in name.EnumerateRunes())
        {
            System.Globalization.UnicodeCategory kind = System.Text.Rune.GetUnicodeCategory(rune);
            // The marks that only say which way a name is written.
            if (System.Text.Rune.IsWhiteSpace(rune) || kind == System.Globalization.UnicodeCategory.Format)
            {
                continue;
            }
            return System.Text.Rune.IsLetter(rune) ? rune.ToString().ToUpper(System.Globalization.CultureInfo.CurrentCulture) : NoLetter;
        }
        return NoLetter;
    }
}
