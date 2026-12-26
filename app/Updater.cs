using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace WinZap;

/// <summary>A newer WinZap, as its signed latest.json describes it.</summary>
internal sealed record UpdateManifest(Version Version, string File, long Size, string Sha256, string Notes, string AssetUrl);

/// <summary>GitHub doesn't take the key built in: it ran out or was
/// revoked, or it can't read the releases.</summary>
internal sealed class UpdateKeyException(System.Net.HttpStatusCode answer)
    : Exception($"GitHub doesn't take the update key ({(int)answer}).");

/// <summary>
/// Updates from a private GitHub repository of installers (never the
/// source's). Each release there holds the installer, a latest.json naming
/// it (version, size, SHA-256, notes) and latest.json.sig, an ECDSA P-256
/// signature of latest.json's bytes made by build.ps1 -Publish with a key
/// that never leaves the machine that publishes. The token built in can
/// only read that repository, and anyone who has WinZap could find it; the
/// signature is what makes an installer trusted, so a file that doesn't
/// match it is never run.
/// </summary>
internal static partial class Updater
{
    public const string Repository = "chaika1h/WinZap-releases";
    private const string ManifestName = "latest.json";
    private const string SignatureName = "latest.json.sig";

    // Built in from %USERPROFILE%\.winzap-release by the project file (see
    // WinZap.csproj, WinZapUpdateKeys): a build without them has no updater.
    static partial void BuiltIn(ref string token, ref string publicKey);

    private static readonly (string Token, string PublicKey) Keys = LoadKeys();

    private static (string, string) LoadKeys()
    {
        string token = "";
        string publicKey = "";
        BuiltIn(ref token, ref publicKey);
        return (token.Trim(), publicKey.Trim());
    }

    public static bool Enabled => Keys.Token.Length > 0 && Keys.PublicKey.Length > 0;

    private static readonly HttpClient Api = new() { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
    private static readonly HttpClient Files = new() { Timeout = Timeout.InfiniteTimeSpan };

    public static Version Current { get; } = typeof(Updater).Assembly.GetName().Version is Version v
        ? new Version(v.Major, v.Minor, Math.Max(0, v.Build))
        : new Version(0, 0, 0);

    /// <summary>The day the key built in runs out, as GitHub's last answer
    /// said; null when it doesn't (or hasn't been asked yet).</summary>
    public static DateOnly? KeyEnds { get; private set; }

    /// <summary>A download that brings nothing for this long is given up.</summary>
    private static readonly TimeSpan Stalled = TimeSpan.FromSeconds(60);

    /// <summary>Where downloaded installers wait to be run.</summary>
    public static string Folder => Path.Combine(App.DataDir, "update");

    /// <summary>The newest release when it is newer than this WinZap and
    /// its latest.json carries a good signature; null when up to date.
    /// Throws when GitHub can't be asked or a release is malformed, and
    /// <see cref="UpdateKeyException"/> when it doesn't take the key.</summary>
    public static async Task<UpdateManifest?> FindAsync(CancellationToken cancel)
    {
        if (!Enabled)
        {
            return null;
        }
        using HttpRequestMessage ask = Request($"https://api.github.com/repos/{Repository}/releases/latest", "application/vnd.github+json");
        using HttpResponseMessage answer = await Api.SendAsync(ask, cancel);
        if (answer.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // Nothing published yet, or a repository this key may not see:
            // GitHub says the same of both. The list of releases tells them
            // apart, empty or refused.
            using HttpRequestMessage askList = Request($"https://api.github.com/repos/{Repository}/releases?per_page=1", "application/vnd.github+json");
            using HttpResponseMessage releases = await Api.SendAsync(askList, cancel);
            if (releases.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                throw new UpdateKeyException(releases.StatusCode);
            }
            CheckKey(releases);
            releases.EnsureSuccessStatusCode();
            return null;
        }
        CheckKey(answer);
        answer.EnsureSuccessStatusCode();
        using JsonDocument release = JsonDocument.Parse(await answer.Content.ReadAsStreamAsync(cancel));

        var assets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (release.RootElement.TryGetProperty("assets", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in list.EnumerateArray())
            {
                if (asset.TryGetProperty("name", out JsonElement name) && name.GetString() is string assetName
                    && asset.TryGetProperty("url", out JsonElement url) && url.GetString() is string assetUrl)
                {
                    assets[assetName] = assetUrl;
                }
            }
        }
        if (!assets.TryGetValue(ManifestName, out string? manifestUrl) || !assets.TryGetValue(SignatureName, out string? signatureUrl))
        {
            throw new InvalidDataException("The latest release has no signed latest.json.");
        }
        byte[] manifest = await DownloadSmallAsync(manifestUrl, cancel);
        string signature = System.Text.Encoding.ASCII.GetString(await DownloadSmallAsync(signatureUrl, cancel)).Trim();
        if (!Verify(manifest, signature, Keys.PublicKey))
        {
            throw new InvalidDataException("latest.json is not signed with WinZap's key.");
        }
        UpdateManifest found = Parse(manifest, assets);
        return found.Version > Current ? found : null;
    }

    /// <summary>Throws when the key was refused; notes when it runs out.</summary>
    private static void CheckKey(HttpResponseMessage answer)
    {
        // A 403 is also how GitHub asks for a pause.
        bool pause = answer.Headers.RetryAfter is not null
            || (answer.Headers.TryGetValues("X-RateLimit-Remaining", out IEnumerable<string>? left) && left.FirstOrDefault() == "0");
        if (answer.StatusCode == System.Net.HttpStatusCode.Unauthorized
            || (answer.StatusCode == System.Net.HttpStatusCode.Forbidden && !pause))
        {
            throw new UpdateKeyException(answer.StatusCode);
        }
        if (answer.IsSuccessStatusCode)
        {
            KeyEnds = answer.Headers.TryGetValues("GitHub-Authentication-Token-Expiration", out IEnumerable<string>? ends)
                ? Day(ends.FirstOrDefault())
                : null;
        }
    }

    // "2027-03-01 09:30:00 UTC", or with an offset: the day will do.
    private static DateOnly? Day(string? time) =>
        time?.Trim() is { Length: >= 10 } text
        && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out DateOnly day)
            ? day
            : null;

    /// <summary>What the installer noted when it couldn't install an update
    /// (installer/src/install.rs): the version and why. Told once.</summary>
    public static (string Version, string Error)? TakeFailure()
    {
        try
        {
            string path = Path.Combine(Folder, "failed.txt");
            if (!File.Exists(path))
            {
                return null;
            }
            string[] lines = File.ReadAllLines(path);
            File.Delete(path);
            return (lines.FirstOrDefault() ?? "", string.Join(' ', lines.Skip(1)));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The installer, downloaded (or already there from before)
    /// and checked against the signed size and SHA-256: its path.</summary>
    public static async Task<string> DownloadAsync(UpdateManifest update, CancellationToken cancel)
    {
        Directory.CreateDirectory(Folder);
        string path = Path.Combine(Folder, update.File);
        if (IsIntact(update, path))
        {
            return path;
        }
        string partial = path + ".part";
        bool exceeded = false;
        // Told to stop when a minute goes by with nothing more of it: a
        // connection that dies silently would keep it waiting for ever.
        using var stalled = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        stalled.CancelAfter(Stalled);
        using (HttpRequestMessage ask = Request(update.AssetUrl, "application/octet-stream"))
        using (HttpResponseMessage answer = await Files.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, stalled.Token))
        {
            answer.EnsureSuccessStatusCode();
            await using Stream body = await answer.Content.ReadAsStreamAsync(stalled.Token);
            await using FileStream file = File.Create(partial);
            byte[] buffer = new byte[81_920];
            long written = 0;
            int read;
            while ((read = await body.ReadAsync(buffer, stalled.Token)) > 0)
            {
                stalled.CancelAfter(Stalled);
                written += read;
                if (written > update.Size)
                {
                    exceeded = true;
                    break;
                }
                await file.WriteAsync(buffer.AsMemory(0, read), cancel);
            }
        }
        if (exceeded || !IsIntact(update, partial))
        {
            try
            {
                File.Delete(partial);
            }
            catch (Exception)
            {
            }
            throw new InvalidDataException("The downloaded installer doesn't match its signed checksum.");
        }
        File.Move(partial, path, overwrite: true);
        return path;
    }

    /// <summary>Whether the file at <paramref name="path"/> is exactly the
    /// installer latest.json signed for (checked again just before it runs).</summary>
    public static bool IsIntact(UpdateManifest update, string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != update.Size)
            {
                return false;
            }
            using FileStream file = info.OpenRead();
            string hash = Convert.ToHexString(SHA256.HashData(file));
            return string.Equals(hash, update.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Installers left from versions already installed (or half
    /// downloads) are removed.</summary>
    public static void CleanUp()
    {
        if (!Directory.Exists(Folder))
        {
            return;
        }
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(Folder).ToList();
        }
        catch (Exception)
        {
            return;
        }
        foreach (string file in files)
        {
            string name = Path.GetFileName(file);
            bool stale = name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
                || VersionInName(name) is not Version version
                || version <= Current;
            if (!stale)
            {
                continue;
            }
            try
            {
                File.Delete(file);
            }
            catch (Exception)
            {
                // A file in use stays for next time; keep cleaning the rest.
            }
        }
    }

    /// <summary>The P-256 key as X‖Y (64 bytes, base64); the signature as
    /// r‖s (64 bytes, base64), what .NET's ECDsa makes by default.</summary>
    public static bool Verify(byte[] data, string signatureBase64, string publicKeyBase64)
    {
        try
        {
            byte[] key = Convert.FromBase64String(publicKeyBase64);
            byte[] signature = Convert.FromBase64String(signatureBase64);
            if (key.Length != 64 || signature.Length != 64)
            {
                return false;
            }
            using var ecdsa = ECDsa.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = key[..32], Y = key[32..] },
            });
            return ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256);
        }
        catch (FormatException)
        {
            return false;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static UpdateManifest Parse(byte[] manifest, Dictionary<string, string> assets)
    {
        using JsonDocument doc = JsonDocument.Parse(manifest);
        JsonElement root = doc.RootElement;
        string versionText = root.GetProperty("version").GetString() ?? "";
        string file = root.GetProperty("file").GetString() ?? "";
        long size = root.GetProperty("size").GetInt64();
        string sha256 = root.GetProperty("sha256").GetString() ?? "";
        string notes = root.TryGetProperty("notes", out JsonElement n) ? n.GetString() ?? "" : "";
        if (!Version.TryParse(versionText, out Version? version)
            || file.Length == 0 || file != Path.GetFileName(file) || !file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            || size <= 0 || sha256.Length != 64
            || !assets.TryGetValue(file, out string? url))
        {
            throw new InvalidDataException("latest.json doesn't describe an installer in its release.");
        }
        return new UpdateManifest(new Version(version.Major, version.Minor, Math.Max(0, version.Build)), file, size, sha256, notes, url);
    }

    // WinZap-Setup-0.11.0.exe → 0.11.0
    private static Version? VersionInName(string name)
    {
        string stem = Path.GetFileNameWithoutExtension(name);
        int dash = stem.LastIndexOf('-');
        return dash >= 0 && Version.TryParse(stem[(dash + 1)..], out Version? version) ? version : null;
    }

    private static async Task<byte[]> DownloadSmallAsync(string assetUrl, CancellationToken cancel)
    {
        using HttpRequestMessage ask = Request(assetUrl, "application/octet-stream");
        using HttpResponseMessage answer = await Api.SendAsync(ask, cancel);
        answer.EnsureSuccessStatusCode();
        return await answer.Content.ReadAsByteArrayAsync(cancel);
    }

    // GitHub answers an asset's download with a redirect to its file store,
    // which the client follows without the token (.NET drops Authorization
    // on a redirect), as that store wants.
    private static HttpRequestMessage Request(string url, string accept)
    {
        // The token goes to GitHub, whatever address a release names.
        if (!url.StartsWith("https://api.github.com/", StringComparison.Ordinal))
        {
            throw new InvalidDataException("A release names an address that isn't GitHub's.");
        }
        var ask = new HttpRequestMessage(HttpMethod.Get, url);
        ask.Headers.UserAgent.Add(new ProductInfoHeaderValue("WinZap", Current.ToString(3)));
        ask.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        ask.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Keys.Token);
        ask.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        return ask;
    }
}
