using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace WinZap;

/// <summary>A newer WinZap, as its signed latest.json describes it.</summary>
internal sealed record UpdateManifest(Version Version, string File, long Size, string Sha256, string Notes, string Url);

/// <summary>
/// Updates from WinZap's own releases on GitHub, which anyone can read. Each
/// holds the installer, a latest.json naming it (version, size, SHA-256,
/// notes) and latest.json.sig, an ECDSA P-256 signature of latest.json's
/// bytes made by build.ps1 -Publish with a key that never leaves the machine
/// that publishes. The signature is what makes an installer trusted, wherever
/// it came from: a file that doesn't match it is never run.
/// </summary>
internal static partial class Updater
{
    private const string Releases = "https://github.com/chaika1h/WinZap/releases";
    private const string ManifestName = "latest.json";
    private const string SignatureName = "latest.json.sig";

    // Built in from %USERPROFILE%\.winzap-release by the project file (see
    // WinZap.csproj, WinZapUpdateKey): a build without it, anyone else's, has
    // no updater, which would put this one in its place.
    static partial void BuiltIn(ref string publicKey);

    private static readonly string PublicKey = LoadKey();

    private static string LoadKey()
    {
        string publicKey = "";
        BuiltIn(ref publicKey);
        return publicKey.Trim();
    }

    public static bool Enabled => PublicKey.Length > 0;

    private static readonly HttpClient Small = new() { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 1024 * 1024 };
    private static readonly HttpClient Files = new() { Timeout = Timeout.InfiniteTimeSpan };

    public static Version Current { get; } = typeof(Updater).Assembly.GetName().Version is Version v
        ? new Version(v.Major, v.Minor, Math.Max(0, v.Build))
        : new Version(0, 0, 0);

    /// <summary>A download that brings nothing for this long is given up.</summary>
    private static readonly TimeSpan Stalled = TimeSpan.FromSeconds(60);

    /// <summary>Where downloaded installers wait to be run.</summary>
    public static string Folder => Path.Combine(App.DataDir, "update");

    /// <summary>The newest release when it is newer than this WinZap and
    /// its latest.json carries a good signature; null when up to date.
    /// Throws when GitHub can't be asked or a release is malformed.</summary>
    public static async Task<UpdateManifest?> FindAsync(CancellationToken cancel)
    {
        if (!Enabled)
        {
            return null;
        }
        byte[]? manifest = await DownloadSmallAsync($"{Releases}/latest/download/{ManifestName}", cancel);
        if (manifest is null)
        {
            // Nothing published yet.
            return null;
        }
        byte[] signature = await DownloadSmallAsync($"{Releases}/latest/download/{SignatureName}", cancel)
            ?? throw new InvalidDataException("The latest release has no signature.");
        if (!Verify(manifest, System.Text.Encoding.ASCII.GetString(signature).Trim(), PublicKey))
        {
            throw new InvalidDataException("latest.json is not signed with WinZap's key.");
        }
        UpdateManifest found = Parse(manifest);
        return found.Version > Current ? found : null;
    }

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
        using (HttpRequestMessage ask = Request(update.Url))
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

    private static UpdateManifest Parse(byte[] manifest)
    {
        using JsonDocument doc = JsonDocument.Parse(manifest);
        JsonElement root = doc.RootElement;
        string versionText = root.GetProperty("version").GetString() ?? "";
        string file = root.GetProperty("file").GetString() ?? "";
        long size = root.GetProperty("size").GetInt64();
        string sha256 = root.GetProperty("sha256").GetString() ?? "";
        // In the app's language where it is told in that, else in English.
        string notes = root.TryGetProperty("notes_in", out JsonElement others) && others.ValueKind == JsonValueKind.Object
            && others.TryGetProperty(Strings.Current, out JsonElement ours) && ours.GetString() is { Length: > 0 } told ? told
            : root.TryGetProperty("notes", out JsonElement n) ? n.GetString() ?? "" : "";
        if (!Version.TryParse(versionText, out Version? version)
            || file.Length == 0 || file != Path.GetFileName(file) || !file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            || size <= 0 || sha256.Length != 64)
        {
            throw new InvalidDataException("latest.json doesn't describe an installer.");
        }
        version = new Version(version.Major, version.Minor, Math.Max(0, version.Build));
        // In the release of that version (build.ps1 names its tag so).
        string url = $"{Releases}/download/v{version.ToString(3)}/{Uri.EscapeDataString(file)}";
        return new UpdateManifest(version, file, size, sha256, notes, url);
    }

    // WinZap-Setup-0.11.0.exe → 0.11.0
    private static Version? VersionInName(string name)
    {
        string stem = Path.GetFileNameWithoutExtension(name);
        int dash = stem.LastIndexOf('-');
        return dash >= 0 && Version.TryParse(stem[(dash + 1)..], out Version? version) ? version : null;
    }

    /// <summary>A small file of a release; null when there is none.</summary>
    private static async Task<byte[]?> DownloadSmallAsync(string url, CancellationToken cancel)
    {
        using HttpRequestMessage ask = Request(url);
        using HttpResponseMessage answer = await Small.SendAsync(ask, cancel);
        if (answer.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
        answer.EnsureSuccessStatusCode();
        return await answer.Content.ReadAsByteArrayAsync(cancel);
    }

    private static HttpRequestMessage Request(string url)
    {
        var ask = new HttpRequestMessage(HttpMethod.Get, url);
        ask.Headers.UserAgent.Add(new ProductInfoHeaderValue("WinZap", Current.ToString(3)));
        return ask;
    }
}
