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
            return $"{number.CountryCode}{number.NationalNumber}";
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

    /// <summary>The same of the country Windows is set to, before our own
    /// number is known ("+90 "); a "+" alone when it says none.</summary>
    public static string HereCode
    {
        get
        {
            int code = 0;
            try
            {
                code = Util.GetCountryCodeForRegion(System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName);
            }
            catch (ArgumentException)
            {
                // A region that is no country.
            }
            return code > 0 ? $"+{code} " : "+";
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
