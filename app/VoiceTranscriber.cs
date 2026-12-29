using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinZap;

/// <summary>
/// Voice messages written out on this PC, offline, a language pack each:
/// a small speech model of its own (about 70 MB) that sherpa-onnx runs, or a
/// share of one of Telegram's (47 MB, two to four languages in it), and one
/// core while it listens. The engine and the packs are downloaded once
/// into <c>%LOCALAPPDATA%\WinZap\speech\</c>, every file checked against its
/// pinned SHA-256. They run in a process of their own (WinZap.exe started
/// as <see cref="SpeechWorker"/>), kept warm for a few minutes: its memory
/// goes back with it, and its onnxruntime.dll never meets the one the
/// Windows App SDK brings. With several packs, the worker finds which of
/// their languages was spoken, helped by a model of 12 MB that only does that.
/// </summary>
internal static class VoiceTranscriber
{
    /// <summary>A language: the model's files at a pinned commit (which names
    /// the version too), and their size together.</summary>
    internal sealed class Pack
    {
        public required string Code { get; init; }

        public required string EnglishName { get; init; }

        public required string BaseUrl { get; init; }

        public required string Revision { get; init; }

        public required long Size { get; init; }

        /// <summary>Each file's name there, its name here, and its digest.</summary>
        public required (string Name, string SavedAs, string Sha256)[] Files { get; init; }

        /// <summary>The folder of a model that has other languages too, and is
        /// here once for them all; empty for a language with its own.</summary>
        public string Shared { get; init; } = "";

        /// <summary>The language's name, in the app's.</summary>
        public string Name => Strings.T(EnglishName);
    }

    /// <summary>Where Telegram's TinyASR models (GPL-3.0, kept beside each) are
    /// as ONNX files, at a pinned commit, and what is between a model's name
    /// and a file's there.</summary>
    private sealed record Source(string Url, string Revision, char Between);

    private static readonly Source Istupakovs = new(
        "https://huggingface.co/istupakov/tinyasr-onnx/resolve/", "b44810a30581f3a3f79a278b5219b3b9337ee1fb", '/');

    /// <summary>Made for WinZap: the languages that aren't in istupakov's.</summary>
    private static readonly Source WinZaps = new(
        "https://huggingface.co/chaikas/tinyasr-winzap/resolve/", "d58bec0fe51936cf8c23cf866d6cccc1bfe5075c", '.');

    /// <summary>What tells which language is spoken, for when there are
    /// several to choose from. It isn't one of them, and shows nowhere.</summary>
    private static readonly Pack Recogniser = new()
    {
        Code = SpeechWorker.Recogniser,
        EnglishName = "",
        BaseUrl = WinZaps.Url,
        Revision = WinZaps.Revision,
        Size = 12_516_940,
        Files =
        [
            ("languages.int8.onnx", "languages.onnx", "d437fe76fd33c4ba6f8deac05835ddbd4ec4941d9d77732a40f51a68e2f0111f"),
            ("languages.json", "languages.json", "fb4b537a1b904b5761d1330e450f08cc5bdc8d2eb3919b0fc9c10f03e86cca80"),
            ("LICENSE", "NOTICE", "3972dc9744f6499f0f9b2dbf76696f2ae7ad8af9b23dde66d6af86c9dfb36986"),
        ],
    };

    /// <summary>The languages there are.</summary>
    public static readonly Pack[] Packs =
    [
        // mihuai/turkish-stt-66m-v2 (mihu Community License, kept beside it).
        new()
        {
            Code = "tr",
            EnglishName = "Turkish",
            BaseUrl = "https://huggingface.co/mihuai/turkish-stt-66m-v2/resolve/",
            Revision = "e93f4b6269d2b13329e0c031c9fdb6d1f2b29e7a",
            Size = 71_297_852,
            Files =
            [
                ("encoder.int8.onnx", "encoder.onnx", "bb045300f990cd17216f21213069e40e494d9f997b39276efdc74df5a0c25ea5"),
                ("decoder.int8.onnx", "decoder.onnx", "9aabfabc289ce9ae738c1a0d77b7105d26678e75651bf9b696f52d6eb2e33a51"),
                ("joiner.int8.onnx", "joiner.onnx", "ce373faa5d418a66f853406282a247c352e03f00c4d24a8a60bc73e310066757"),
                ("tokens.txt", "tokens.txt", "fc8914b269d37890a06052c7e63cb096e80edf66e63eb73d3409b05e13267f75"),
                ("LICENSE", "NOTICE", "551e083575847adf8be6217ead3f305b7433f0f4c0360c972d66294312659a0e"),
            ],
        },
        Kroko("en", "English", "572aaf4e2e0c603c3fc2a574d096e755a178faa1", 71_053_214,
            "d4881c57449d581e0770fd53fa66c2fdc6cd167d92ece7c715e603defc96d9d4",
            "455ba38466fce8d5a57e7db68a323b684079ca4d9e1dd93a740d9b2429aae3b1",
            "d406f616736350e2a7df3e39398b78eb2fc1a2ca6973a19d3853fa3227e25b52",
            "396dbeb5f4858875690716084f54e90d339679d0ba3e6b5b584f3d7589254d2d"),
        .. Telegram(Istupakovs, "fr-de", 47_468_743,
            "20d2048a7291cc2d9d4522b49a5471656aca42b13b41d3882ce56065a82cb439",
            "4314a10251836a69df759c1fc965037adcf38b9abd6656bc2f873e674af8d19d",
            "2f3085f456aaa720a5dee637f4da9e0de6e74d30975a87304d7e483dc96f52f8",
            "9a5f5da9d45c8379c7256940be33547310a60463857e37a880441e780b7a6669",
            "88a176a91f1a4a45920778779d171014255dc53e2e54fc18c944f21bad1e83f6",
            ("fr", "French"), ("de", "German")),
        .. Telegram(Istupakovs, "en-es-it-pt", 47_200_694,
            "5bedde8ca40dfc3d89088d703a093bddfd95fa8470a99584963779bc44f869a0",
            "f774b87357e47877a2e50aa7138149f5cdd176782087a0927b10535b4cbf5868",
            "fe8ee2bb7cc35ed28dadae3dfa564c506fde9a0e5013fdd9d776a8b74150e77d",
            "cc4e4f55f92782678576ee99898a2fe25e55600481f00598aa5e147254223d37",
            "84e9976e83fb10e49deca8e855de152e66a8e7d78d0d984babd184fa8ed19bee",
            ("es", "Spanish"), ("it", "Italian"), ("pt", "Portuguese")),
        .. Telegram(Istupakovs, "en-ru-uk", 48_542_751,
            "46fd78760260fc07bbcd66c828fc7fe6e2ffcd646cff1886cf94e639c515d46d",
            "daca3c56f4c2d6807368d39b694fe90f44b900836d1a097e91ceb5db7c8f0506",
            "8553e6e724ae635bb8ef9360fbea320c79b69f75fbadb8f9830cf3edb9155ca8",
            "008f37348ae8075df2ba0ad6a0772d5a924dfe54da2c23948d9e34cc4032093d",
            "c19f92c4e9ebf6dea728dfa53639c0431627e06af61721121f76056006aafb3b",
            ("ru", "Russian")),
        .. Telegram(WinZaps, "pl-cs-sk", 46_940_161,
            "d2a672780927cfdcd9085a99b7416b9224d77a53518d58b19e4ddf9013409316",
            "e0b16e9fa20b91e223ac8a8dc4b32e0604e370125c72762db0987d2bc9e84b02",
            "28ca8df3a8c8c77bfa2a2cdaecb4ad7ced83647ab79e566d344c0ab7b13e54b2",
            "8f41107237feda89730f48a9e7e5ff7f2e9f89961a3f9b420e2d8869c60de72a",
            "bc82642a6a773d025be7b521e73b8c79559f4c50218dd74b98700f83b3432b30",
            ("pl", "Polish")),
        .. Telegram(WinZaps, "id-ms", 46_406_532,
            "01080949312d545c61469255aad334efaa768eda132d3117b7c82ff5550dfc72",
            "be5419e3c437e30716399af82ccadc8d0d927ab5c705d16ac669051a7fb17590",
            "6bfdc0fefad762271820dd94583bca733824b97522616f6998e9289917949fc7",
            "452122c4485750996697ca72e99341a2ccc90757f279cc7e5d2a8879cd4cfbb1",
            "1bed33d1fc0f0ea4fce99d072cf48b12c813e47052fbf6a94072bbaf2986df78",
            ("id", "Indonesian")),
        .. Telegram(WinZaps, "nl-sv-no-da-is-af", 43_514_736,
            "91e8f7609de6d20a93e817ccc4d1f16d7dd902e11390e73a7b6136680ed344db",
            "db15845809ee90b6a79055058f5b07c27c281f5fb32232241ba39c3d7fe846dd",
            "93d71f89c5c8eff81d4ce1c10038fb62bfecf1abc940e283ee2e620d113a0aa2",
            "9c0c36fd8b3ec596c2fe0623a793ddd979d9e4b0ca4472d75aa48c70c59b1ef9",
            "6388ded3830f792d70a61434aaa1a27a4abdd0845aa0ecfc07dfa1df3e2fb8bd",
            ("nl", "Dutch")),
    ];

    /// <summary>The languages taken from one of Telegram's models.</summary>
    private static IEnumerable<Pack> Telegram(Source from, string model, long size, string encoder, string decoder, string joiner, string tokens, string config,
        params (string Code, string Name)[] languages) => languages.Select(language => new Pack
    {
        Code = language.Code,
        EnglishName = language.Name,
        Shared = model,
        BaseUrl = from.Url,
        Revision = from.Revision,
        Size = size,
        Files =
        [
            ($"{model}{from.Between}encoder.int4.onnx", "encoder.onnx", encoder),
            ($"{model}{from.Between}decoder.int4.onnx", "decoder.onnx", decoder),
            ($"{model}{from.Between}joiner.int4.onnx", "joiner.onnx", joiner),
            ($"{model}{from.Between}tokens.json", "tokens.json", tokens),
            ($"{model}{from.Between}config.json", "config.json", config),
            ("LICENSE", "NOTICE", "3972dc9744f6499f0f9b2dbf76696f2ae7ad8af9b23dde66d6af86c9dfb36986"),
        ],
    });

    /// <summary>One of Banafo's Kroko community models (CC BY-SA), as
    /// sherpa-onnx's files.</summary>
    private static Pack Kroko(string code, string name, string revision, long size, string encoder, string decoder, string joiner, string tokens) => new()
    {
        Code = code,
        EnglishName = name,
        BaseUrl = $"https://huggingface.co/csukuangfj/sherpa-onnx-streaming-zipformer-{code}-kroko-2025-08-06/resolve/",
        Revision = revision,
        Size = size,
        Files =
        [
            ("encoder.onnx", "encoder.onnx", encoder),
            ("decoder.onnx", "decoder.onnx", decoder),
            ("joiner.onnx", "joiner.onnx", joiner),
            ("tokens.txt", "tokens.txt", tokens),
        ],
    };

    // sherpa-onnx's own build for Windows, from its NuGet package. The two
    // files are pinned (SpeechWorker.EngineFiles) rather than the package:
    // NuGet may sign it again.
    private const string EngineVersion = "sherpa-onnx 2.0.4";
    private const string EngineUrl = "https://api.nuget.org/v3-flatcontainer/org.k2fsa.sherpa.onnx.runtime.win-x64/2.0.4/org.k2fsa.sherpa.onnx.runtime.win-x64.2.0.4.nupkg";
    private const long EngineSize = 9_050_858;
    private const long LargestEngineFile = 128L * 1024 * 1024;
    private const long LargestModelFile = 512L * 1024 * 1024;

    /// <summary>Written last into a finished folder: what it holds.</summary>
    private const string VersionFile = ".version";

    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromMinutes(15),
    };
    private static readonly SemaphoreSlim SetupGate = new(1, 1);
    private static readonly SemaphoreSlim RunGate = new(1, 1);
    private static readonly object WorkerLock = new();
    private static readonly TimeSpan WorkerIdleTimeout = TimeSpan.FromMinutes(3);
    /// <summary>With no window to ask for more from.</summary>
    private static readonly TimeSpan WorkerIdleInBackground = TimeSpan.FromSeconds(10);
    private static volatile bool _inBackground;
    private static Process? _worker;
    private static string _workerPacks = "";
    private static Timer? _workerIdleTimer;

    private static readonly object CacheLock = new();
    private static Dictionary<string, string>? _cache;

    static VoiceTranscriber()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => StopWorker();
        LeaveWhisperBehind();
    }

    private static string RootDir => Path.Combine(App.DataDir, "speech");
    private static string EngineDir => SpeechWorker.EngineDir;
    private static string PackDir(Pack pack) => Path.Combine(RootDir, pack.Shared.Length > 0 ? pack.Shared : pack.Code);

    /// <summary>In a shared model's folder, for each language wanted of it.</summary>
    private static string PackMark(Pack pack) => Path.Combine(PackDir(pack), pack.Code + ".wanted");

    private static string CachePath => Path.Combine(RootDir, "transcripts.dat");
    private static string LegacyCachePath => Path.Combine(RootDir, "transcripts.json");

    /// <summary>Until 0.12.7 Whisper did this, in a folder of its own: its
    /// transcripts are kept, its engine and models (up to 550 MB) go.</summary>
    private static void LeaveWhisperBehind()
    {
        string old = Path.Combine(App.DataDir, "whisper");
        try
        {
            if (!Directory.Exists(old))
            {
                return;
            }
            Directory.CreateDirectory(RootDir);
            foreach (string kept in new[] { CachePath, LegacyCachePath })
            {
                string from = Path.Combine(old, Path.GetFileName(kept));
                if (File.Exists(from) && !File.Exists(kept))
                {
                    File.Move(from, kept);
                }
            }
        }
        catch (Exception error)
        {
            // Tried again the next time: nothing goes before they are safe.
            CrashLog.Write("moving the transcripts out of Whisper's folder", error);
            return;
        }
        _ = Task.Run(() => TryDeleteDirectory(old));
    }

    /// <summary>Whether a language can be written out without a download.</summary>
    public static bool IsInstalled(Pack pack) => IsHere(pack) && (pack.Shared.Length == 0 || File.Exists(PackMark(pack)));

    /// <summary>Whether its files are here, be it for another language.</summary>
    public static bool IsHere(Pack pack) => HoldsVersion(PackDir(pack), pack.Revision);

    /// <summary>Whether voice messages can be written out without a download.</summary>
    public static bool IsReady => Packs.Any(IsInstalled) && IsEngineInstalled;

    private static bool IsEngineInstalled => HoldsVersion(EngineDir, EngineVersion);

    private static bool HoldsVersion(string dir, string version)
    {
        try
        {
            string file = Path.Combine(dir, VersionFile);
            return File.Exists(file) && File.ReadAllText(file).Trim() == version;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // --- downloading ------------------------------------------------------------

    /// <summary>Downloads what is missing of the engine and these languages,
    /// saying how far it is through <paramref name="onStatus"/>.</summary>
    public static async Task InstallAsync(IReadOnlyList<Pack> packs, Action<string> onStatus, CancellationToken ct = default)
    {
        await SetupGate.WaitAsync(ct);
        try
        {
            Pack[] missing = packs.Where(pack => !IsInstalled(pack)).ToArray();
            if (Packs.Count(IsInstalled) + missing.Length > 1 && !IsInstalled(Recogniser))
            {
                missing = [.. missing, Recogniser];
            }
            bool engine = !IsEngineInstalled;
            if (missing.Length == 0 && !engine)
            {
                return;
            }
            Directory.CreateDirectory(RootDir);
            string names = string.Join(", ", (missing.Any(pack => pack != Recogniser) ? missing.Where(pack => pack != Recogniser) : packs)
                .Select(pack => pack.Name));
            long total = missing.Where(pack => !IsHere(pack)).DistinctBy(PackDir).Sum(pack => pack.Size) + (engine ? EngineSize : 0);
            long before = 0;
            void Report(long done, double speed)
            {
                long all = Math.Min(total, before + done);
                int percent = (int)(all * 100 / Math.Max(1, total));
                onStatus(speed > 0
                    ? Strings.F($"Downloading {names}… {percent}% · {Format.Size(all)} / {Format.Size(total)} · {Format.Size((long)speed)}/s")
                    : Strings.F($"Downloading {names}… {percent}%"));
            }

            Report(0, 0);
            if (engine)
            {
                await InstallEngineAsync(Report, ct);
                before += EngineSize;
            }
            foreach (Pack pack in missing)
            {
                before += await InstallPackAsync(pack, Report, ct);
            }
        }
        finally
        {
            SetupGate.Release();
        }
    }

    /// <summary>Downloads what transcribing needs: the languages there are,
    /// with none yet those this person is likely to be spoken to in.</summary>
    public static Task MakeReadyAsync(Action<string> onStatus, CancellationToken ct = default)
    {
        Pack[] installed = Packs.Where(IsInstalled).ToArray();
        return InstallAsync(installed.Length > 0 ? installed : Likely(), onStatus, ct);
    }

    /// <summary>WinZap's own language, those in Windows' list, and English.
    /// The others are in Settings.</summary>
    private static Pack[] Likely()
    {
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "en", Strings.WithoutCountry };
        try
        {
            foreach (string tag in Windows.System.UserProfile.GlobalizationPreferences.Languages)
            {
                codes.Add(tag.Split('-')[0]);
            }
        }
        catch (Exception error)
        {
            CrashLog.Write("reading Windows' languages", error);
        }
        return Packs.Where(pack => codes.Contains(pack.Code)).ToArray();
    }

    private static async Task InstallEngineAsync(Action<long, double> report, CancellationToken ct)
    {
        string package = EngineDir + ".nupkg", staging = EngineDir + ".new";
        await DownloadVerifiedFileAsync(EngineUrl, package, null, LargestEngineFile, (done, _, speed) => report(done, speed), ct);
        try
        {
            TryDeleteDirectory(staging);
            Directory.CreateDirectory(staging);
            using (ZipArchive archive = ZipFile.OpenRead(package))
            {
                foreach ((string name, string sha256) in SpeechWorker.EngineFiles)
                {
                    ZipArchiveEntry entry = archive.GetEntry($"runtimes/win-x64/native/{name}")
                        ?? throw new InvalidDataException($"The speech engine's package has no {name}.");
                    if (entry.Length > LargestEngineFile)
                    {
                        throw new InvalidDataException($"{name} of the speech engine is too large.");
                    }
                    string path = Path.Combine(staging, name);
                    string actual = await ExtractBoundedAsync(entry, path, LargestEngineFile, ct);
                    if (!actual.Equals(sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException($"{name} of the speech engine failed SHA-256 verification.");
                    }
                }
            }
            File.WriteAllText(Path.Combine(staging, VersionFile), EngineVersion);
            // Once a transcript under way is done: its process has the files.
            await RunGate.WaitAsync(ct);
            try
            {
                StopWorker(andWait: true);
                if (Directory.Exists(EngineDir))
                {
                    Directory.Delete(EngineDir, recursive: true);
                }
                Directory.Move(staging, EngineDir);
            }
            finally
            {
                RunGate.Release();
            }
        }
        finally
        {
            TryDeleteFile(package);
            // Put in place it is gone by then; else half of it isn't left there.
            TryDeleteDirectory(staging);
        }
    }

    /// <summary>Extracts a ZIP entry while enforcing a hard decompressed byte limit
    /// and computing its SHA-256 on the fly (never trusting ZIP entry headers).</summary>
    private static async Task<string> ExtractBoundedAsync(ZipArchiveEntry entry, string destination, long maxBytes, CancellationToken ct)
    {
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using Stream input = entry.Open();
        await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
        byte[] buffer = new byte[1 << 16];
        long total = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                throw new InvalidDataException($"{entry.Name} exceeded the maximum extracted size.");
            }
            sha256.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        return Convert.ToHexString(sha256.GetHashAndReset());
    }

    /// <summary>A language's files, each put in place once it is checked; the
    /// version last. How many bytes they are.</summary>
    private static async Task<long> InstallPackAsync(Pack pack, Action<long, double> report, CancellationToken ct)
    {
        // The process running now, if there is one, doesn't know this language,
        // so it goes on with its own; the next transcript starts one that does.
        string dir = PackDir(pack);
        if (IsHere(pack))
        {
            File.WriteAllText(PackMark(pack), "");
            return 0;
        }
        Directory.CreateDirectory(dir);
        TryDeleteFile(Path.Combine(dir, VersionFile));
        long before = 0;
        foreach ((string name, string savedAs, string sha256) in pack.Files)
        {
            string path = Path.Combine(dir, savedAs);
            string part = path + ".part";
            if (await IsWholeAsync(path, sha256, ct))
            {
                // Put there before the download was cut short at a later one.
                before += FileLength(path);
                continue;
            }
            await DownloadVerifiedFileAsync($"{pack.BaseUrl}{pack.Revision}/{name}", part, sha256, LargestModelFile, (done, _, speed) => report(before + done, speed), ct);
            File.Move(part, path, overwrite: true);
            before += FileLength(path);
        }
        if (pack.Shared.Length > 0)
        {
            File.WriteAllText(PackMark(pack), "");
        }
        File.WriteAllText(Path.Combine(dir, VersionFile), pack.Revision);
        return pack.Size;
    }

    private static async Task<bool> IsWholeAsync(string path, string sha256, CancellationToken ct)
    {
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }
            await using FileStream file = File.OpenRead(path);
            return Convert.ToHexString(await SHA256.HashDataAsync(file, ct)).Equals(sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>Takes a language off this PC (once a transcript under way is
    /// done). A model others are still wanted of stays.</summary>
    public static async Task RemoveAsync(Pack pack)
    {
        await SetupGate.WaitAsync();
        try
        {
            await RunGate.WaitAsync();
            try
            {
                StopWorker(andWait: true);
                if (pack.Shared.Length > 0)
                {
                    TryDeleteFile(PackMark(pack));
                }
                if (!Packs.Any(other => other != pack && other.Shared == pack.Shared && pack.Shared.Length > 0 && IsInstalled(other)))
                {
                    TryDeleteFile(Path.Combine(PackDir(pack), VersionFile));
                    TryDeleteDirectory(PackDir(pack));
                }
                if (Packs.Count(IsInstalled) < 2)
                {
                    TryDeleteFile(Path.Combine(PackDir(Recogniser), VersionFile));
                    TryDeleteDirectory(PackDir(Recogniser));
                }
            }
            finally
            {
                RunGate.Release();
            }
        }
        finally
        {
            SetupGate.Release();
        }
    }

    // --- transcribing -----------------------------------------------------------

    /// <summary>What is said in a 16-bit PCM WAV file ("" when nothing), in
    /// whichever of the downloaded languages it is. With none downloaded yet,
    /// the likely ones are first.</summary>
    public static async Task<string> TranscribeWavAsync(string wavPath, Action<string> onStatus, CancellationToken ct = default)
    {
        if (!IsReady)
        {
            // Off the UI thread: callers start this from the UI, and every
            // chunk of the download would resume on its dispatcher.
            await Task.Run(() => MakeReadyAsync(onStatus, ct), ct);
        }

        await RunGate.WaitAsync(ct);
        try
        {
            onStatus(Strings.T("Transcribing…"));
            Pack[] packs = Packs.Where(IsInstalled).ToArray();
            if (packs.Length == 0)
            {
                throw new InvalidOperationException("The last language was removed while this waited for its turn.");
            }
            if (packs.Length > 1 && IsInstalled(Recogniser))
            {
                packs = [.. packs, Recogniser];
            }
            return await Task.Run(() => AskWorkerAsync(packs, wavPath, ct), ct);
        }
        finally
        {
            RunGate.Release();
        }
    }

    private static async Task<string> AskWorkerAsync(Pack[] packs, string wavPath, CancellationToken ct)
    {
        Process worker = EnsureWorker(packs);
        try
        {
            await worker.StandardInput.WriteLineAsync(wavPath.AsMemory(), ct);
            await worker.StandardInput.FlushAsync(ct);
            string answer = await worker.StandardOutput.ReadLineAsync(ct)
                ?? throw new InvalidOperationException("The speech worker ended without an answer.");
            using JsonDocument json = JsonDocument.Parse(answer);
            if (json.RootElement.TryGetProperty("broken", out JsonElement broken))
            {
                foreach (JsonElement one in broken.EnumerateArray())
                {
                    DownloadAgain(one.GetString() ?? "");
                }
                // The languages it goes on with aren't those it was started with.
                StopWorker();
            }
            if (json.RootElement.TryGetProperty("error", out JsonElement error))
            {
                throw new InvalidOperationException($"The speech worker failed: {error.GetString()}");
            }
            return json.RootElement.GetProperty("text").GetString() ?? "";
        }
        catch (Exception)
        {
            // An answer still to come would be taken for the next one's.
            StopWorker();
            throw;
        }
        finally
        {
            lock (WorkerLock)
            {
                if (_worker is not null)
                {
                    _workerIdleTimer ??= new Timer(_ => StopIdleWorker());
                    _workerIdleTimer.Change(_inBackground ? WorkerIdleInBackground : WorkerIdleTimeout, Timeout.InfiniteTimeSpan);
                }
            }
        }
    }

    /// <summary>The engine's or a language's files can't be loaded (an
    /// antivirus took one, say): it counts as not here, and what of it is
    /// missing or damaged is downloaded the next time it is wanted.</summary>
    private static void DownloadAgain(string what)
    {
        string dir = what == SpeechWorker.Engine ? EngineDir
            : Packs.Append(Recogniser).FirstOrDefault(pack => pack.Code == what) is { } pack ? PackDir(pack) : "";
        if (dir.Length > 0)
        {
            CrashLog.WriteMessage("speech", $"{what} can't be loaded, and is to be downloaded again");
            TryDeleteFile(Path.Combine(dir, VersionFile));
        }
    }

    private static Process EnsureWorker(Pack[] packs)
    {
        string wanted = string.Join(",", packs.Select(pack => pack.Code));
        lock (WorkerLock)
        {
            _workerIdleTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            if (_worker is { HasExited: false } running && _workerPacks == wanted)
            {
                return running;
            }
        }
        StopWorker();
        var start = new ProcessStartInfo
        {
            FileName = Environment.ProcessPath ?? throw new InvalidOperationException("WinZap's own path isn't known."),
            WorkingDirectory = Environment.SystemDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add(SpeechWorker.Argument);
        foreach (Pack pack in packs)
        {
            start.ArgumentList.Add(pack.Shared.Length > 0 ? $"{PackDir(pack)}{SpeechWorker.In}{pack.Code}" : PackDir(pack));
        }
        Process worker = Process.Start(start) ?? throw new InvalidOperationException("The speech worker didn't start.");
        try
        {
            // Never in the way of what the user is doing.
            worker.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception)
        {
        }
        lock (WorkerLock)
        {
            _worker = worker;
            _workerPacks = wanted;
        }
        return worker;
    }

    // Only between transcripts: one that just started keeps its worker.
    private static void StopIdleWorker()
    {
        if (!RunGate.Wait(0))
        {
            return;
        }
        try
        {
            StopWorker();
        }
        finally
        {
            RunGate.Release();
        }
    }

    /// <summary>The window went, or came back: with none, the speech process
    /// stays only for the voice message it is at.</summary>
    public static void SetBackground(bool background)
    {
        _inBackground = background;
        if (background)
        {
            StopIdleWorker();
        }
    }

    /// <summary>Ends the speech process, and with it the memory its models
    /// take. <paramref name="andWait"/>: and waits till it has let go of its files.</summary>
    public static void StopWorker(bool andWait = false)
    {
        Process? worker;
        lock (WorkerLock)
        {
            _workerIdleTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            worker = _worker;
            _worker = null;
            _workerPacks = "";
        }
        if (worker is null)
        {
            return;
        }
        try
        {
            if (!worker.HasExited)
            {
                worker.Kill();
                if (andWait)
                {
                    worker.WaitForExit(TimeSpan.FromSeconds(5));
                }
            }
        }
        catch (Exception)
        {
        }
        worker.Dispose();
    }

    // --- transcripts kept ---------------------------------------------------------

    public static string? GetCached(string chat, string messageId)
    {
        lock (CacheLock)
        {
            EnsureCacheLoaded();
            return _cache!.TryGetValue(CacheKey(chat, messageId), out string? text) ? text : null;
        }
    }

    /// <summary>The voice messages written out here that say the query, in
    /// one chat or (null) all.</summary>
    public static List<(string Chat, string Id)> Find(string query, string? chat)
    {
        var found = new List<(string, string)>();
        lock (CacheLock)
        {
            EnsureCacheLoaded();
            foreach ((string key, string text) in _cache!)
            {
                int bar = key.IndexOf('|');
                if (bar > 0 && (chat is null || key.AsSpan(0, bar).SequenceEqual(chat)) && SpokenSearch.Has(text, query))
                {
                    found.Add((key[..bar], key[(bar + 1)..]));
                }
            }
        }
        return found;
    }

    public static void SaveCached(string chat, string messageId, string text)
    {
        lock (CacheLock)
        {
            EnsureCacheLoaded();
            _cache![CacheKey(chat, messageId)] = text;
            WriteSealedCache(_cache);
        }
    }

    /// <summary>These messages are gone, and what they said with them.</summary>
    public static void Forget(string chat, IEnumerable<string> messageIds)
    {
        lock (CacheLock)
        {
            EnsureCacheLoaded();
            int gone = 0;
            foreach (string id in messageIds)
            {
                gone += _cache!.Remove(CacheKey(chat, id)) ? 1 : 0;
            }
            if (gone > 0)
            {
                WriteSealedCache(_cache!);
            }
        }
    }

    /// <summary>The chat is gone, or emptied but for the messages
    /// <paramref name="but"/>.</summary>
    public static void ForgetChat(string chat, IReadOnlySet<string>? but = null)
    {
        List<string> ids;
        lock (CacheLock)
        {
            EnsureCacheLoaded();
            ids = _cache!.Keys.Where(key => key.StartsWith(chat + "|", StringComparison.Ordinal))
                .Select(key => key[(chat.Length + 1)..]).Where(id => but?.Contains(id) != true).ToList();
        }
        Forget(chat, ids);
    }

    /// <summary>Wipes all cached voice transcripts from memory and disk (called on logout).</summary>
    public static void ClearCache()
    {
        lock (CacheLock)
        {
            _cache?.Clear();
            _cache = null;
            TryDeleteFile(CachePath);
            TryDeleteFile(CachePath + ".new");
            TryDeleteFile(LegacyCachePath);
            TryDeleteFile(LegacyCachePath + ".new");
        }
    }

    private static string CacheKey(string chat, string id) => $"{chat}|{id}";

    private static void WriteSealedCache(Dictionary<string, string> entries)
    {
        try
        {
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(entries, TranscriptCacheJson.Default.DictionaryStringString);
            byte[]? sealedBytes = Sealed.Seal(plain);
            Array.Clear(plain);
            if (sealedBytes is null)
            {
                return;
            }
            Directory.CreateDirectory(RootDir);
            string tmp = CachePath + ".new";
            File.WriteAllBytes(tmp, sealedBytes);
            File.Move(tmp, CachePath, overwrite: true);
        }
        catch (Exception error)
        {
            CrashLog.Write("saving voice transcript cache", error);
        }
    }

    private static void EnsureCacheLoaded()
    {
        if (_cache is not null)
        {
            return;
        }
        try
        {
            if (File.Exists(CachePath))
            {
                byte[]? opened = Sealed.Open(File.ReadAllBytes(CachePath));
                if (opened is not null)
                {
                    try
                    {
                        _cache = JsonSerializer.Deserialize(opened, TranscriptCacheJson.Default.DictionaryStringString)
                            ?? new Dictionary<string, string>(StringComparer.Ordinal);
                        TryDeleteFile(LegacyCachePath);
                        return;
                    }
                    finally
                    {
                        Array.Clear(opened);
                    }
                }
            }
            else if (File.Exists(LegacyCachePath))
            {
                // One-time migration from older plaintext transcripts.json into DPAPI-sealed transcripts.dat.
                _cache = JsonSerializer.Deserialize(File.ReadAllBytes(LegacyCachePath), TranscriptCacheJson.Default.DictionaryStringString)
                    ?? new Dictionary<string, string>(StringComparer.Ordinal);
                WriteSealedCache(_cache);
                TryDeleteFile(LegacyCachePath);
                return;
            }
        }
        catch (Exception error)
        {
            CrashLog.Write("loading voice transcript cache", error);
        }
        _cache = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    // --- downloads that resume ----------------------------------------------------

    // Large files download as up to 4 parallel byte ranges; each range is kept in
    // its own "<destination>.<n>" file so an interrupted download resumes where it
    // stopped, even after the app restarts.
    private const int DownloadParts = 4;
    private const long MinBytesPerPart = 16L * 1024 * 1024;
    private const int MaxAttemptsPerPart = 4;
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Downloads <paramref name="url"/> to <paramref name="destination"/> and
    /// verifies its SHA-256 (when one is given), reporting (downloaded bytes, total bytes or 0 if unknown,
    /// bytes per second) about twice a second. Part files are kept on failure or
    /// cancellation so the next attempt resumes; a checksum mismatch discards them.</summary>
    private static async Task DownloadVerifiedFileAsync(
        string url,
        string destination,
        string? expectedSha256,
        long maxBytes,
        Action<long, long, double> onProgress,
        CancellationToken ct)
    {
        try
        {
            long total = await ProbeLengthAsync(url, maxBytes, ct);
            string actual;
            string[] partPaths = [];
            if (total <= 0)
            {
                // The server can't do ranges (or won't say the size): one plain stream.
                actual = await DownloadWholeAsync(url, destination, maxBytes, onProgress, ct);
            }
            else
            {
                int parts = (int)Math.Clamp(total / MinBytesPerPart, 1, DownloadParts);
                long partSize = total / parts;
                var ranges = Enumerable.Range(0, parts)
                    .Select(i => (
                        Start: i * partSize,
                        End: i == parts - 1 ? total - 1 : (i + 1) * partSize - 1,
                        Path: $"{destination}.{i}"))
                    .ToArray();
                partPaths = ranges.Select(range => range.Path).ToArray();

                long[] downloaded = [0];
                foreach (var range in ranges)
                {
                    long have = FileLength(range.Path);
                    if (have > range.End - range.Start + 1)
                    {
                        TryDeleteFile(range.Path); // From a different split: start this part over.
                        have = 0;
                    }
                    downloaded[0] += have;
                }

                using (var reporting = CancellationTokenSource.CreateLinkedTokenSource(ct))
                using (var rangesCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    // One range failing for good stops the others (WhenAll waits for
                    // them), so nothing is still writing a part file once this throws.
                    async Task RunRange((long Start, long End, string Path) range)
                    {
                        try
                        {
                            await DownloadRangeAsync(url, range.Start, range.End, range.Path,
                                read => Interlocked.Add(ref downloaded[0], read), rangesCts.Token);
                        }
                        catch (Exception)
                        {
                            rangesCts.Cancel();
                            throw;
                        }
                    }

                    Task reporter = ReportProgressAsync(() => Interlocked.Read(ref downloaded[0]), total, onProgress, reporting.Token);
                    try
                    {
                        await Task.WhenAll(ranges.Select(RunRange));
                    }
                    finally
                    {
                        reporting.Cancel();
                        await reporter;
                    }
                }
                onProgress(total, total, 0);
                actual = await JoinPartsAsync(partPaths, destination, ct);
            }

            if (expectedSha256 is not null && !actual.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                TryDeleteFile(destination);
                foreach (string part in partPaths)
                {
                    TryDeleteFile(part);
                }
                CrashLog.WriteMessage("speech download checksum mismatch", $"url={url}; expected={expectedSha256}; actual={actual}");
                throw new InvalidDataException($"Downloaded file failed SHA-256 verification (expected {expectedSha256[..12]}…, got {actual[..12]}…).");
            }
            foreach (string part in partPaths)
            {
                TryDeleteFile(part);
            }
        }
        catch (Exception)
        {
            // Only the joined file: the part files stay for resuming.
            TryDeleteFile(destination);
            throw;
        }
    }

    private static long FileLength(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>Sends a GET request following up to 10 redirects while refusing
    /// any redirect that downgrades from HTTPS to HTTP.</summary>
    private static async Task<HttpResponseMessage> SendHttpsAsync(string url, RangeHeaderValue? range, CancellationToken ct)
    {
        var current = new Uri(url);
        for (int hops = 0; hops <= 10; hops++)
        {
            if (!string.Equals(current.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                throw new HttpRequestException("Refused non-HTTPS download redirect.");
            }
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            if (range is not null)
            {
                request.Headers.Range = range;
            }
            HttpResponseMessage response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            int code = (int)response.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is Uri next)
            {
                response.Dispose();
                current = next.IsAbsoluteUri ? next : new Uri(current, next);
                continue;
            }
            return response;
        }
        throw new HttpRequestException("Too many redirects.");
    }

    /// <summary>The file's size if the server serves byte ranges, else -1.</summary>
    private static async Task<long> ProbeLengthAsync(string url, long maxBytes, CancellationToken ct)
    {
        try
        {
            using HttpResponseMessage response = await SendHttpsAsync(url, new RangeHeaderValue(0, 0), ct);
            if (response.StatusCode == HttpStatusCode.PartialContent
                && response.Content.Headers.ContentRange?.Length is long length
                && length > 0)
            {
                if (length > maxBytes)
                {
                    throw new InvalidDataException("Downloaded speech file exceeded the size limit.");
                }
                return length;
            }
            return -1;
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return -1;
        }
    }

    /// <summary>Appends bytes <paramref name="start"/>..<paramref name="end"/> to
    /// <paramref name="path"/>, continuing from what it already holds, retrying
    /// dropped or stalled connections.</summary>
    private static async Task DownloadRangeAsync(
        string url,
        long start,
        long end,
        string path,
        Action<long> onBytes,
        CancellationToken ct)
    {
        long length = end - start + 1;
        for (int attempt = 1; ; attempt++)
        {
            long have = FileLength(path);
            if (have >= length)
            {
                return;
            }
            try
            {
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                stall.CancelAfter(StallTimeout);
                long expectedFrom = start + have;
                using HttpResponseMessage response = await SendHttpsAsync(url, new RangeHeaderValue(expectedFrom, end), stall.Token);
                if (response.StatusCode != HttpStatusCode.PartialContent)
                {
                    throw new HttpRequestException($"Range request answered {(int)response.StatusCode}.");
                }
                ContentRangeHeaderValue? range = response.Content.Headers.ContentRange;
                if (range is not { HasRange: true } || range.From != expectedFrom || range.To != end)
                {
                    throw new HttpRequestException("Range response header did not match requested byte range.");
                }
                await using Stream input = await response.Content.ReadAsStreamAsync(stall.Token);
                await using var output = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
                byte[] buffer = new byte[1 << 16];
                while (have < length)
                {
                    int read = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - have)), stall.Token);
                    if (read == 0)
                    {
                        break;
                    }
                    await output.WriteAsync(buffer.AsMemory(0, read), stall.Token);
                    have += read;
                    onBytes(read);
                    stall.CancelAfter(StallTimeout); // Still flowing: push the stall deadline back.
                }
                if (have >= length)
                {
                    return;
                }
                throw new IOException("The connection closed before the range finished.");
            }
            catch (Exception error) when (!ct.IsCancellationRequested
                && attempt < MaxAttemptsPerPart
                && error is HttpRequestException or IOException or OperationCanceledException)
            {
                // Dropped, stalled or refused: wait a little and continue from what's on disk.
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), ct);
            }
        }
    }

    /// <summary>Concatenates the part files into <paramref name="destination"/>,
    /// returning the result's SHA-256 (hex).</summary>
    private static async Task<string> JoinPartsAsync(string[] partPaths, string destination, CancellationToken ct)
    {
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
        {
            byte[] buffer = new byte[1 << 20];
            foreach (string part in partPaths)
            {
                await using var input = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
                int read;
                while ((read = await input.ReadAsync(buffer, ct)) > 0)
                {
                    sha256.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                }
            }
        }
        return Convert.ToHexString(sha256.GetHashAndReset());
    }

    /// <summary>Fallback without ranges: one stream, hashed as it arrives.</summary>
    private static async Task<string> DownloadWholeAsync(
        string url,
        string destination,
        long maxBytes,
        Action<long, long, double> onProgress,
        CancellationToken ct)
    {
        using HttpResponseMessage response = await SendHttpsAsync(url, range: null, ct);
        response.EnsureSuccessStatusCode();
        long total = response.Content.Headers.ContentLength ?? 0;
        if (total > maxBytes)
        {
            throw new InvalidDataException("Downloaded speech file exceeded the size limit.");
        }
        await using Stream input = await response.Content.ReadAsStreamAsync(ct);
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
        {
            byte[] buffer = new byte[1 << 16];
            long downloaded = 0;
            var clock = Stopwatch.StartNew();
            TimeSpan lastReport = TimeSpan.Zero;
            int read;
            while ((read = await input.ReadAsync(buffer, ct)) > 0)
            {
                downloaded += read;
                if (downloaded > maxBytes)
                {
                    throw new InvalidDataException("Downloaded speech file exceeded the size limit.");
                }
                sha256.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                if (clock.Elapsed - lastReport >= TimeSpan.FromMilliseconds(500))
                {
                    lastReport = clock.Elapsed;
                    onProgress(downloaded, total, downloaded / Math.Max(0.001, clock.Elapsed.TotalSeconds));
                }
            }
            onProgress(downloaded, total, 0);
        }
        return Convert.ToHexString(sha256.GetHashAndReset());
    }

    /// <summary>Reports the shared byte count about twice a second, with a smoothed speed.</summary>
    private static async Task ReportProgressAsync(
        Func<long> downloaded,
        long total,
        Action<long, long, double> onProgress,
        CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        long lastBytes = downloaded();
        TimeSpan lastAt = TimeSpan.Zero;
        double speed = 0;
        onProgress(lastBytes, total, 0);
        while (true)
        {
            try
            {
                await Task.Delay(500, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            long now = downloaded();
            TimeSpan at = clock.Elapsed;
            double instant = (now - lastBytes) / Math.Max(0.001, (at - lastAt).TotalSeconds);
            speed = speed == 0 ? instant : speed * 0.7 + instant * 0.3;
            (lastBytes, lastAt) = (now, at);
            onProgress(now, total, speed);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception error)
        {
            CrashLog.Write($"deleting speech file \"{Path.GetFileName(path)}\"", error);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception error)
        {
            CrashLog.Write($"deleting speech folder \"{Path.GetFileName(path)}\"", error);
        }
    }
}

[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class TranscriptCacheJson : JsonSerializerContext
{
}
