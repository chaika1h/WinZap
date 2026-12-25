using System.Text.RegularExpressions;
using PhoneNumbers;

namespace WinZap;

/// <summary>Phone numbers as WhatsApp writes them: "+90 555 123 45 67",
/// each country's own grouping (Google's libphonenumber).</summary>
internal static partial class Phone
{
    private static readonly PhoneNumberUtil Util = PhoneNumberUtil.GetInstance();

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
    /// country (from <paramref name="own"/>, our number or id). Null when it
    /// can't be a phone number.</summary>
    public static string? International(string typed, string own)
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
                if (Country(own) is not int country)
                {
                    return null;
                }
                region = Util.GetRegionCodeForCountryCode(country);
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
    public static string OwnCode(string own) => Country(own) is int country ? $"+{country}" : "";

    /// <summary>Only what numbers are written with, and some digits of one
    /// already: a number being typed, not a name.</summary>
    public static bool Typed(string text) =>
        text.Count(char.IsAsciiDigit) >= 3 && text.All(sign => char.IsAsciiDigit(sign) || sign is '+' or ' ' or '-' or '(' or ')' or '.' or '\u00A0');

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
