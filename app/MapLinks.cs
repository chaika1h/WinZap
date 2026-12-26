using System.Globalization;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace WinZap;

/// <summary>A place on the map, and its name when that came with it.</summary>
internal sealed record MapSpot(double Latitude, double Longitude, string Name = "")
{
    /// <summary>"41.0082,28.9784", as maps read it.</summary>
    public string Pair => string.Create(CultureInfo.InvariantCulture, $"{Latitude:0.######},{Longitude:0.######}");
}

/// <summary>
/// Places in what is pasted: coordinates, or a map's link that has them in it
/// (Google's, Apple's, Yandex's, OpenStreetMap's). A short link has none: it
/// is followed to the one it stands for.
/// </summary>
internal static partial class MapLinks
{
    private const string Lat = @"(-?\d{1,2}\.\d+)", Lon = @"(-?\d{1,3}\.\d+)";

    /// <summary>Where links keep their place. The pin itself comes before what
    /// the map is only turned to.</summary>
    private static readonly Regex[] InLinks = [Pin(), Asked(), InPath(), Marker(), Turned(), Open()];

    /// <summary>Google's links lead only to Google's.</summary>
    private const int MostSteps = 6;

    /// <summary>What it is given is asked for by hand, one step at a time.</summary>
    private static readonly HttpClient Web = Asker();

    private static HttpClient Asker()
    {
        var web = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(8) };
        web.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
        return web;
    }

    [GeneratedRegex("!3d" + Lat + "!4d" + Lon)]
    private static partial Regex Pin();

    [GeneratedRegex(@"[?&](?:q|query|coordinate|destination|daddr|ll|center|sll)=(?:loc:)?\s*" + Lat + @",[\s+]*" + Lon)]
    private static partial Regex Asked();

    [GeneratedRegex(@"/(?:search|place|dir)/" + Lat + @",[\s+]*" + Lon)]
    private static partial Regex InPath();

    [GeneratedRegex("mlat=" + Lat + "&mlon=" + Lon)]
    private static partial Regex Marker();

    [GeneratedRegex("@" + Lat + "," + Lon)]
    private static partial Regex Turned();

    [GeneratedRegex(@"#map=\d+(?:\.\d+)?/" + Lat + "/" + Lon)]
    private static partial Regex Open();

    /// <summary>Yandex says how far east first.</summary>
    [GeneratedRegex(@"[?&](?:whatshere\[point\]|pt|ll)=" + Lon + "," + Lat)]
    private static partial Regex Yandex();

    [GeneratedRegex(@"^(?:geo:)?\s*(-?\d{1,2}(?:\.\d+)?)\s*°?\s*[,;\s]\s*(-?\d{1,3}(?:\.\d+)?)\s*°?(?:\?.*)?$")]
    private static partial Regex Bare();

    /// <summary>"41,0082 28,9784".</summary>
    [GeneratedRegex(@"^(-?\d{1,2}),(\d{2,})\s*[;,\s]\s*(-?\d{1,3}),(\d{2,})$")]
    private static partial Regex WithCommas();

    [GeneratedRegex(@"https?://[^\s<>""]+", RegexOptions.IgnoreCase)]
    private static partial Regex Link();

    [GeneratedRegex("/maps/place/([^/@?]+)")]
    private static partial Regex PlaceName();

    [GeneratedRegex(@"^(?:[a-z0-9-]+\.)*(?:goo\.gl|g\.co|google\.[a-z]{2,3}(?:\.[a-z]{2})?)$")]
    private static partial Regex Googles();

    /// <summary>The place in a text, if it has one: a link in it, or the
    /// coordinates it is.</summary>
    public static MapSpot? Read(string text)
    {
        text = text.Trim();
        if (Link().Match(text) is { Success: true } link)
        {
            return InLink(link.Value);
        }
        if (WithCommas().Match(text) is { Success: true } commas)
        {
            return Spot($"{commas.Groups[1].Value}.{commas.Groups[2].Value}", $"{commas.Groups[3].Value}.{commas.Groups[4].Value}");
        }
        return Bare().Match(text) is { Success: true } bare ? Spot(bare.Groups[1].Value, bare.Groups[2].Value) : null;
    }

    /// <summary>Whether there is a link in it that only says where it is once
    /// it is followed.</summary>
    public static bool Leads(string text) => LeadsTo(text) is not null;

    private static Uri? LeadsTo(string text) =>
        Link().Match(text) is { Success: true } link && Read(text) is null
            && Uri.TryCreate(link.Value, UriKind.Absolute, out Uri? to) && to.AbsolutePath.Length > 1 && Known(to) ? to : null;

    /// <summary>Google's, and nobody else's: it is told of the link.</summary>
    private static bool Known(Uri link) => Googles().IsMatch(link.Host.ToLowerInvariant());

    /// <summary>The place a short link stands for. Null when there is none to
    /// be found in what it leads to.</summary>
    public static async Task<MapSpot?> FollowAsync(string text, CancellationToken stop)
    {
        Uri? at = LeadsTo(text);
        for (int step = 0; step < MostSteps && at is not null; step++)
        {
            using var asked = new HttpRequestMessage(HttpMethod.Get, new UriBuilder(at) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri);
            using HttpResponseMessage answer = await Web.SendAsync(asked, HttpCompletionOption.ResponseHeadersRead, stop);
            if (answer.Headers.Location is not { } next)
            {
                return null;
            }
            at = Beyond(next.IsAbsoluteUri ? next : new Uri(at, next));
            if (InLink(at.AbsoluteUri) is { } spot)
            {
                return spot;
            }
            if (!Known(at))
            {
                return null;
            }
        }
        return null;
    }

    /// <summary>Google may ask about cookies first: what it goes on to then.</summary>
    internal static Uri Beyond(Uri link)
    {
        if (link.Host.StartsWith("consent.", StringComparison.OrdinalIgnoreCase))
        {
            foreach (string part in link.Query.TrimStart('?').Split('&'))
            {
                if (part.StartsWith("continue=", StringComparison.Ordinal)
                    && Uri.TryCreate(Uri.UnescapeDataString(part["continue=".Length..]), UriKind.Absolute, out Uri? on))
                {
                    return on;
                }
            }
        }
        return link;
    }

    private static MapSpot? InLink(string link)
    {
        string plain = Uri.UnescapeDataString(link);
        if (Uri.TryCreate(link, UriKind.Absolute, out Uri? uri) && uri.Host.Contains("yandex.", StringComparison.OrdinalIgnoreCase))
        {
            return Yandex().Match(plain) is { Success: true } east ? Spot(east.Groups[2].Value, east.Groups[1].Value) : null;
        }
        foreach (Regex where in InLinks)
        {
            if (where.Match(plain) is { Success: true } match && Spot(match.Groups[1].Value, match.Groups[2].Value) is { } spot)
            {
                return spot with { Name = Named(link) };
            }
        }
        return null;
    }

    /// <summary>What Google calls it, when it is a place of its and not a
    /// point on the map.</summary>
    private static string Named(string link)
    {
        if (PlaceName().Match(link) is not { Success: true } match)
        {
            return "";
        }
        string name = Uri.UnescapeDataString(match.Groups[1].Value.Replace('+', ' ')).Trim();
        return name.Contains('°') || Bare().IsMatch(name) ? "" : name;
    }

    private static MapSpot? Spot(string latitude, string longitude) =>
        double.TryParse(latitude, NumberStyles.Float, CultureInfo.InvariantCulture, out double north)
            && double.TryParse(longitude, NumberStyles.Float, CultureInfo.InvariantCulture, out double east)
            && north is >= -90 and <= 90 && east is >= -180 and <= 180
            ? new MapSpot(north, east) : null;
}
