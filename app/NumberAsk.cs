using Microsoft.UI.Xaml;

namespace WinZap;

/// <summary>What is known of a number being typed.</summary>
internal enum NumberIs
{
    /// <summary>Not all of it is there yet.</summary>
    Unfinished,
    /// <summary>Whole; whether WhatsApp knows it is being asked.</summary>
    Asked,
    Found,
    Nobody,
    /// <summary>Whole, and there is no connection to ask over.</summary>
    Offline,
}

/// <summary>
/// Whose a number is, asked of WhatsApp while it is typed: once it is whole
/// and the typing rests, and not at all when we have a chat with them. Used
/// wherever a number is written: the calls' search box, writing to a number,
/// and a new contact.
/// </summary>
/// <param name="online">Whether there is a connection to ask over.</param>
/// <param name="known">Whether an id is somebody we have a chat with.</param>
/// <param name="changed">Told each time something else is known.</param>
internal sealed class NumberAsk(Func<bool> online, Func<string, bool> known, Action changed)
{
    private const int RestMs = 500;
    /// <summary>The fewest digits a whole number has, its country's with them.</summary>
    public const int Shortest = 8;
    private DispatcherTimer? _rest;

    public NumberIs Is { get; private set; }

    /// <summary>The number as WhatsApp needs it, country code first; empty
    /// until it is whole.</summary>
    public string Digits { get; private set; } = "";

    /// <summary>Whose it is, once found.</summary>
    public string Id { get; private set; } = "";

    /// <param name="tell">Told of, when something else is known by it; not,
    /// when whoever types looks at it next anyway.</param>
    public void Type(string text, bool tell = true)
    {
        string digits = Phone.International(text) is { Length: >= Shortest } whole ? whole : "";
        if (digits != Digits)
        {
            Take(digits, tell);
        }
    }

    private void Take(string digits, bool tell = true)
    {
        _rest?.Stop();
        Digits = digits;
        string id = digits + "@s.whatsapp.net";
        Is = digits.Length == 0 ? NumberIs.Unfinished
            : known(id) ? NumberIs.Found
            : online() ? NumberIs.Asked
            : NumberIs.Offline;
        Id = Is == NumberIs.Found ? id : "";
        if (Is == NumberIs.Asked)
        {
            if (_rest is null)
            {
                _rest = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(RestMs) };
                _rest.Tick += (_, _) =>
                {
                    _rest.Stop();
                    Engine.CheckNumber(Digits);
                };
            }
            _rest.Start();
        }
        if (tell)
        {
            changed();
        }
    }

    /// <summary>WhatsApp's answer about a number.</summary>
    /// <param name="id">Whose it is, or empty.</param>
    /// <returns>It was this one that had asked.</returns>
    public bool Answered(string number, string id)
    {
        if (Is != NumberIs.Asked || number != Digits)
        {
            return false;
        }
        Is = id.Length > 0 ? NumberIs.Found : NumberIs.Nobody;
        Id = id;
        changed();
        return true;
    }

    /// <summary>The address book or the chats are others now: whoever was
    /// found may be saved since, or called something else.</summary>
    public void LookAgain()
    {
        if (Is == NumberIs.Found)
        {
            changed();
        }
    }

    /// <summary>The connection is back: what couldn't be asked is now, and
    /// what was asked over the last one again.</summary>
    public void Again()
    {
        if (Is is NumberIs.Offline or NumberIs.Asked)
        {
            Take(Digits);
        }
    }

    /// <summary>Nobody waits for the answer any more.</summary>
    public void Forget()
    {
        _rest?.Stop();
        Digits = Id = "";
        Is = NumberIs.Unfinished;
    }
}
