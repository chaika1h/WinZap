using System.Globalization;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace WinZap;

/// <summary>A place on the map, and its name when that came with it.</summary>
/// <param name="Page">Its own page there (its photos, when it is open), when it has one.</param>
internal sealed record MapSpot(double Latitude, double Longitude, string Name = "", string Page = "")
{
    /// <summary>"41.0082,28.9784", as maps read it.</summary>
    public string Pair => string.Create(CultureInfo.InvariantCulture, $"{Latitude:0.######},{Longitude:0.######}");
}

/// <summary>
/// Places in what is pasted: coordinates, or a map's link that has them in it
/// (Google's, Apple's, Yandex's, OpenStreetMap's). A short link has none: it
/// is followed to the one it stands for. Of a route it is where that ends:
/// where it starts may be somebody's home.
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

    [GeneratedRegex(@"[?&](?:q|query|coordinate|ll|center|sll)=(?:loc:)?\s*" + Lat + @",[\s+]*" + Lon)]
    private static partial Regex Asked();

    [GeneratedRegex(@"/(?:search|place)/" + Lat + @",[\s+]*" + Lon)]
    private static partial Regex InPath();

    [GeneratedRegex("mlat=" + Lat + "&mlon=" + Lon)]
    private static partial Regex Marker();

    [GeneratedRegex("@" + Lat + "," + Lon)]
    private static partial Regex Turned();

    [GeneratedRegex(@"#map=\d+(?:\.\d+)?/" + Lat + "/" + Lon)]
    private static partial Regex Open();

    /// <summary>A route's end, where it is said by itself.</summary>
    [GeneratedRegex(@"[?&](?:destination|daddr)=([^&#]*)")]
    private static partial Regex Destination();

    /// <summary>OpenStreetMap's routes, and Yandex's: one place after another.</summary>
    [GeneratedRegex(@"[?&](?:route|rtext)=([^&#]*)")]
    private static partial Regex Stops();

    /// <summary>The places of Google's routes, how far east first.</summary>
    [GeneratedRegex("!2m2!1d" + Lon + "!2d" + Lat)]
    private static partial Regex GoogleStop();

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

    /// <summary>The number Google's map knows a place by: the second of two.</summary>
    [GeneratedRegex(@"(?:!1s|[?&]ftid=)0x[0-9a-f]+:0x([0-9a-f]{1,16})(?![0-9a-f])", RegexOptions.IgnoreCase)]
    private static partial Regex Numbered();

    [GeneratedRegex(@"[?&]cid=(\d{1,20})(?!\d)")]
    private static partial Regex Numeral();

    [GeneratedRegex(@"^(?:www\.|maps\.)?google\.(?:com|[a-z]{2}|com?\.[a-z]{2})$")]
    private static partial Regex GoogleMaps();

    [GeneratedRegex(@"^(?:www\.)?yandex\.(?:com|[a-z]{2}|com?\.[a-z]{2})$")]
    private static partial Regex YandexMaps();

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
        return At(text);
    }

    /// <summary>The link in a text; "" without one.</summary>
    public static string LinkIn(string text) => Link().Match(text).Value;

    /// <summary>Whether there is a link in it that only says where it is once
    /// it is followed.</summary>
    public static bool Leads(string text) => LeadsTo(text) is not null;

    private static Uri? LeadsTo(string text) =>
        Link().Match(text) is { Success: true } link && Read(text) is null && !IsRoute(link.Value)
            && Uri.TryCreate(link.Value, UriKind.Absolute, out Uri? to) && to.AbsolutePath.Length > 1 && Known(to) ? to : null;

    /// <summary>Google's, and nobody else's: it is told of the link.</summary>
    private static bool Known(Uri link) => Googles().IsMatch(link.Host.ToLowerInvariant());

    /// <summary>The place a short link stands for. Null when there is none to
    /// be found in what it leads to.</summary>
    public static async Task<MapSpot?> FollowAsync(string text, CancellationToken stop)
    {
        Uri? at = LeadsTo(text);
        string page = "";
        for (int step = 0; step < MostSteps && at is not null; step++)
        {
            using var asked = new HttpRequestMessage(HttpMethod.Get, new UriBuilder(at) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri);
            using HttpResponseMessage answer = await Web.SendAsync(asked, HttpCompletionOption.ResponseHeadersRead, stop);
            if (answer.Headers.Location is not { } next)
            {
                return null;
            }
            at = Beyond(next.IsAbsoluteUri ? next : new Uri(at, next));
            // It may be said on the way, and not where the coordinates are.
            page = PageOf(at.AbsoluteUri) is { Length: > 0 } own ? own : page;
            if (InLink(at.AbsoluteUri) is { } spot)
            {
                return spot with { Page = page };
            }
            if (!Known(at) || IsRoute(at.AbsoluteUri))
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
        if (IsRoute(link))
        {
            return EndOf(link);
        }
        if (Uri.TryCreate(link, UriKind.Absolute, out Uri? uri) && uri.Host.Contains("yandex.", StringComparison.OrdinalIgnoreCase))
        {
            return Yandex().Match(plain) is { Success: true } east ? Spot(east.Groups[2].Value, east.Groups[1].Value) : null;
        }
        foreach (Regex where in InLinks)
        {
            if (where.Match(plain) is { Success: true } match && Spot(match.Groups[1].Value, match.Groups[2].Value) is { } spot)
            {
                return spot with { Name = Named(link), Page = PageOf(link) };
            }
        }
        return null;
    }

    private static bool IsRoute(string link) =>
        link.Contains("/maps/dir/", StringComparison.Ordinal) || Destination().IsMatch(link) || Stops().IsMatch(link);

    /// <summary>Where a route goes to; null when its link doesn't say where
    /// that is: never the place it starts from, nor the middle of the map.</summary>
    private static MapSpot? EndOf(string link)
    {
        static string Read(string part) => Uri.UnescapeDataString(part.Replace('+', ' ')).Trim();
        if (Destination().Match(link) is { Success: true } said)
        {
            return At(Read(said.Groups[1].Value));
        }
        if (Stops().Match(link) is { Success: true } stops)
        {
            return At(Read(stops.Groups[1].Value).Split(';', '~')[^1]);
        }
        // Google's: "/maps/dir/from/to/@the map/data=…", each place one part.
        int from = link.IndexOf("/maps/dir/", StringComparison.Ordinal) + "/maps/dir/".Length;
        string way = link[from..].Split('?', '#')[0];
        List<string> places = way.Split('/').TakeWhile(part => !part.StartsWith('@') && !part.StartsWith("data=", StringComparison.Ordinal)).ToList();
        if (places.Count > 1 && way.EndsWith('/') && places[^1].Length == 0)
        {
            places.RemoveAt(places.Count - 1);
        }
        if (places.Count < 2 || places[^1].Length == 0)
        {
            return null;
        }
        string name = Read(places[^1]);
        if (At(name) is { } spot)
        {
            return spot;
        }
        return GoogleStop().Matches(Uri.UnescapeDataString(link)) is { Count: > 0 } all && Spot(all[^1].Groups[2].Value, all[^1].Groups[1].Value) is { } end
            ? end with { Name = name } : null;
    }

    private static MapSpot? At(string pair) =>
        Bare().Match(pair) is { Success: true } bare ? Spot(bare.Groups[1].Value, bare.Groups[2].Value) : null;

    /// <summary>A place's own page, by its number on Google's map. Made anew:
    /// nothing else of the link goes to whoever gets it, such as who shared it.
    /// None for a route, which has the address it starts from in it.</summary>
    private static string PageOf(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out Uri? uri) || !Known(uri) || IsRoute(link))
        {
            return "";
        }
        string plain = Uri.UnescapeDataString(link);
        ulong number = 0;
        bool there = Numbered().Match(plain) is { Success: true } two
            ? ulong.TryParse(two.Groups[1].Value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out number)
            : Numeral().Match(plain) is { Success: true } one
                && ulong.TryParse(one.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out number);
        return there && number > 0 ? string.Create(CultureInfo.InvariantCulture, $"https://maps.google.com/?cid={number}") : "";
    }

    /// <summary>A link that came with somebody's place, if it is a map's page
    /// of one; null for any other, since it is whatever they wrote there, and
    /// Google's own sites lead to others' too.</summary>
    public static Uri? Page(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out Uri? page) || page.Scheme != Uri.UriSchemeHttps || !page.IsDefaultPort || page.UserInfo.Length > 0)
        {
            return null;
        }
        string host = page.IdnHost.ToLowerInvariant(), path = page.AbsolutePath;
        // No way back out of where it says it is.
        if (path.Contains("..", StringComparison.Ordinal) || path.Contains("%2e", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        bool In(params string[] places) => places.Any(place => path.StartsWith(place + "/", StringComparison.Ordinal));
        bool maps = host switch
        {
            "maps.app.goo.gl" => path.Length > 1,
            "goo.gl" => In("/maps"),
            "maps.apple.com" => true,
            "openstreetmap.org" or "www.openstreetmap.org" => path == "/" || In("/node", "/way", "/relation"),
            _ when GoogleMaps().IsMatch(host) => path is "/maps" or "/maps/" || In("/maps/place", "/maps/search")
                || path.StartsWith("/maps/@", StringComparison.Ordinal) || (path == "/" && host.StartsWith("maps.", StringComparison.Ordinal)),
            _ when YandexMaps().IsMatch(host) => path is "/maps" or "/harita" || In("/maps", "/harita"),
            _ => false,
        };
        return maps ? page : null;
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
