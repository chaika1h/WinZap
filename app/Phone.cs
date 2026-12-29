using System.Text.RegularExpressions;
using PhoneNumbers;

namespace WinZap;

/// <summary>Phone numbers as WhatsApp writes them: "+90 555 123 45 67",
/// each country's own grouping (Google's libphonenumber).</summary>
internal static partial class Phone
{
    private static readonly PhoneNumberUtil Util = PhoneNumberUtil.GetInstance();

    private static string _own = "";
    /// <summary>Our country, its code ("90"), and what is dialled before a
    /// number inside it ("0" in most, "8" in Russia, nothing in Italy).</summary>
    private static string? _region;
    private static string _code = "", _trunk = "";

    /// <summary>Our own number or id: a number typed without a country code
    /// is one of our country. Empty until it is known.</summary>
    public static string Own
    {
        get => _own;
        set
        {
            if (value == _own)
            {
                return;
            }
            _own = value;
            int? country = Country(value);
            _region = country is int code ? Util.GetRegionCodeForCountryCode(code) : null;
            _code = country?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
            _trunk = _region is null ? "" : Util.GetNddPrefixForRegion(_region, true) ?? "";
        }
    }

    /// <summary>A number ("+905551234567", or an id "905551234567@s.whatsapp.net")
    /// spaced out; anything that isn't one comes back as it was.</summary>
    public static string Format(string number)
    {
        string digits = number.Split('@')[0].Trim();
        if (digits.StartsWith('+'))
        {
            digits = digits[1..];
        }
        if (digits.Length < 6 || !digits.All(char.IsAsciiDigit)
            || (number.Contains('@') && !number.EndsWith("@s.whatsapp.net")))
        {
            return number;
        }
        try
        {
            return Util.Format(Util.Parse("+" + digits, null), PhoneNumberFormat.INTERNATIONAL);
        }
        catch (NumberParseException)
        {
            return number;
        }
    }

    /// <summary>A number typed as people type them ("0555 123 45 67",
    /// "+90 555…", "0090…") as WhatsApp needs it: country code and number,
    /// digits only. Without a "+", it is read as a number of our own
    /// country (<see cref="Own"/>). Null when it can't be a phone number.</summary>
    public static string? International(string typed)
    {
        string text = typed.Trim();
        if (text.StartsWith("00", StringComparison.Ordinal))
        {
            text = "+" + text[2..];
        }
        try
        {
            string? region = null;
            if (!text.StartsWith('+'))
            {
                if (_region is null)
                {
                    return null;
                }
                region = _region;
            }
            PhoneNumber number = Util.Parse(text, region);
            if (!Util.IsPossibleNumber(number))
            {
                return null;
            }
            return $"{number.CountryCode}{Util.GetNationalSignificantNumber(number)}";
        }
        catch (NumberParseException)
        {
            return null;
        }
    }

    /// <summary>The country code of a number or an id; null when it isn't one.</summary>
    private static int? Country(string number)
    {
        string digits = number.Split('@')[0].TrimStart('+');
        if (digits.Length < 6 || !digits.All(char.IsAsciiDigit))
        {
            return null;
        }
        try
        {
            return Util.Parse("+" + digits, null).CountryCode;
        }
        catch (NumberParseException)
        {
            return null;
        }
    }

    /// <summary>What a number typed without a country code gets put before it
    /// ("+90"), from ours; "" when ours isn't known.</summary>
    public static string OwnCode => _code.Length > 0 ? "+" + _code : "";

    // --- a number of a country that is picked ---------------------------------

    private static Land[]? _lands;

    /// <summary>Every country there are numbers in, by its name.</summary>
    public static IReadOnlyList<Land> Lands => _lands ??= AllLands();

    private static Land[] AllLands()
    {
        // By what their flags are called in WinZap's language ("bayrak:
        // Almanya"): Windows only has a country's name in its own.
        Dictionary<string, string> flags = EmojiSearch.Lines(EmojiSearch.NamesFile(Strings.Current))
            .GroupBy(line => line.Key).ToDictionary(line => line.Key, line => line.First().Name);
        return Util.GetSupportedRegions()
            .Select(region => new Land(region, region, Util.GetCountryCodeForRegion(region)))
            .Select(land => flags.TryGetValue(land.Flag, out string? called) ? land with { Name = called[(called.IndexOf(':') + 1)..].Trim() } : land)
            .OrderBy(land => land.Name, StringComparer.CurrentCulture)
            .ToArray();
    }

    private static Land? LandOf(string? region) => Lands.FirstOrDefault(land => land.Region == region);

    /// <summary>The country Windows is set to, before our own number is known.</summary>
    public static Land Here => LandOf(System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName) ?? LandOf("US")!;

    /// <summary>What was typed or pasted as a number of a country: its digits
    /// there, without the 0 that is dialled before them, and the country, which
    /// is another when the number says so itself ("+49 …"). No digits (null)
    /// while its country can't be told yet ("+4").</summary>
    public static (Land Land, string? Digits) Taken(string typed, Land land)
    {
        string text = typed.Trim();
        // A single leading "0" may be the start of an international "00…" prefix:
        // leave it untouched until the next digit arrives.
        if (text == "0")
        {
            return (land, null);
        }
        bool international = text.StartsWith('+') || text.StartsWith("00", StringComparison.Ordinal);
        if (text.StartsWith("00", StringComparison.Ordinal))
        {
            text = "+" + text[2..];
        }
        string digits = string.Concat(text.Where(char.IsAsciiDigit));
        if (text.StartsWith('+'))
        {
            // No country's code begins another's.
            int length = Enumerable.Range(1, Math.Min(3, digits.Length)).FirstOrDefault(length => Lands.Any(of => of.Code == Code(digits, length)));
            if (length == 0)
            {
                return (land, null);
            }
            int code = Code(digits, length);
            string? region = code == land.Code ? land.Region : Util.GetRegionCodeForCountryCode(code);
            try
            {
                // Several share one: whose it is, once there is enough of it.
                region = Util.GetRegionCodeForNumber(Util.Parse("+" + digits, null)) ?? region;
            }
            catch (NumberParseException)
            {
            }
            land = LandOf(region) ?? land;
            digits = digits[length..];
        }
        if (Util.GetNddPrefixForRegion(land.Region, true) is { Length: > 0 } ndd
            && digits.StartsWith(ndd, StringComparison.Ordinal))
        {
            if (ndd == "0")
            {
                digits = digits[1..];
            }
            else if (!international && digits.Length >= 11)
            {
                // Regions with non-zero trunk prefixes (e.g. "8" in RU/KZ/BY) can also
                // have local area codes starting with that digit, so only strip when a
                // full national number with prefix is entered without a country code.
                digits = digits[ndd.Length..];
            }
        }
        return (land, digits);

        static int Code(string digits, int length) => int.Parse(digits.AsSpan(0, length), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The digits of a number of a country as far as they are typed,
    /// spaced as its numbers are, without the country's code.</summary>
    public static string Grouped(Land land, string digits)
    {
        if (digits.Length == 0)
        {
            return "";
        }
        AsYouTypeFormatter typed = Util.GetAsYouTypeFormatter(land.Region);
        string code = $"+{land.Code}", shown = "";
        foreach (char sign in code + digits)
        {
            shown = typed.InputDigit(sign);
        }
        return shown.StartsWith(code, StringComparison.Ordinal) ? shown[code.Length..].Trim(' ', '-') : digits;
    }

    /// <summary>A mobile number of a country, as an example; "" when there is
    /// none.</summary>
    public static string Example(Land land) =>
        Util.GetExampleNumberForType(land.Region, PhoneNumberType.MOBILE) is PhoneNumber number
            ? Grouped(land, Util.GetNationalSignificantNumber(number)) : "";

    /// <summary>What digits are as a number of a country.</summary>
    /// <returns><c>Enough</c>: as many as a whole one has, or more.
    /// <c>Number</c>: the number as WhatsApp needs it (its code first, nothing
    /// that is only dialled), when there are such numbers there; or "".</returns>
    public static (bool Enough, string Number) Look(Land land, string digits)
    {
        try
        {
            PhoneNumber number = Util.Parse($"+{land.Code}{digits}", null);
            // As a whole one: a few digits can be a number within a town.
            bool Short(PhoneNumberType type) => Util.IsPossibleNumberForTypeWithReason(number, type)
                is PhoneNumberUtil.ValidationResult.TOO_SHORT or PhoneNumberUtil.ValidationResult.IS_POSSIBLE_LOCAL_ONLY;
            bool enough = !Short(PhoneNumberType.MOBILE) || !Short(PhoneNumberType.FIXED_LINE);
            return (enough, enough && Util.IsValidNumber(number) ? $"{number.CountryCode}{Util.GetNationalSignificantNumber(number)}" : "");
        }
        catch (NumberParseException error)
        {
            return (error.ErrorType == ErrorType.TOO_LONG, "");
        }
    }

    /// <summary>Only what numbers are written with, and some digits of one
    /// already: a number being typed, not a name.</summary>
    public static bool Typed(string text) => text.Count(char.IsAsciiDigit) >= 3 && Begun(text);

    /// <summary>The same from its first digit.</summary>
    public static bool Begun(string text) => text.Any(char.IsAsciiDigit) && text.All(sign => char.IsAsciiDigit(sign) || sign is '+' or ' ' or '-' or '(' or ')' or '.' or '\u00A0');

    /// <summary>Whether somebody's number (an id, or "+90555…") is one of those
    /// that what was typed stands for: as it begins, with its country code or,
    /// in our own country, without it ("555…", "0555…"); or any three digits
    /// or more in it. False when what was typed isn't a number.</summary>
    public static bool Holds(string number, string typed)
    {
        if (!Typed(typed) || (number.Contains('@') && !number.EndsWith("@s.whatsapp.net", StringComparison.Ordinal)))
        {
            return false;
        }
        string whole = number.Split('@')[0].TrimStart('+');
        string digits = new(typed.Where(char.IsAsciiDigit).ToArray());
        bool abroad = typed.TrimStart().StartsWith('+');
        if (!abroad && digits.StartsWith("00", StringComparison.Ordinal))
        {
            digits = digits[2..];
            abroad = true;
        }
        if (abroad)
        {
            return digits.Length > 0 && whole.StartsWith(digits, StringComparison.Ordinal);
        }
        return whole.Contains(digits, StringComparison.Ordinal)
            || AtHome(digits)
            || (_trunk.Length > 0 && digits.Length > _trunk.Length && digits.StartsWith(_trunk, StringComparison.Ordinal) && AtHome(digits[_trunk.Length..]));

        bool AtHome(string rest) => _code.Length > 0 && whole.StartsWith(_code + rest, StringComparison.Ordinal);
    }

    /// <summary>A notice's numbers ("Ada added +905551234567") spaced out; a
    /// group's name, which is the rest of a notice that tells it, stays as
    /// it is.</summary>
    public static string InNotice(string notice)
    {
        int people = GroupNamePattern().Match(notice) is { Success: true } named ? named.Index : notice.Length;
        return NumberPattern().Replace(notice[..people], number => Format(number.Value)) + notice[people..];
    }

    [GeneratedRegex(@"(?<!\w)\+[0-9]{7,15}(?!\w)")]
    private static partial Regex NumberPattern();

    [GeneratedRegex(@"(created group|changed the group name to) "".*", RegexOptions.Singleline)]
    private static partial Regex GroupNamePattern();

    /// <summary>A name that is only a number ("+905551234567") spaced out.</summary>
    public static string Name(string name) =>
        name.StartsWith('+') && name.Length > 6 && name[1..].All(char.IsAsciiDigit) ? Format(name) : name;
}

/// <summary>A country there are phone numbers in.</summary>
/// <param name="Region">Its two letters ("TR").</param>
/// <param name="Code">What its numbers begin with (90).</param>
internal sealed record Land(string Region, string Name, int Code)
{
    /// <summary>Its flag, as an emoji.</summary>
    public string Flag => string.Concat(Region.Select(letter => char.ConvertFromUtf32(0x1F1E6 + letter - 'A')));
}
