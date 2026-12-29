using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WinZap;

/// <summary>
/// WinZap.exe started as the speech process (see <see cref="VoiceTranscriber"/>):
/// no window, only sherpa-onnx, or the onnxruntime.dll it brings
/// (<see cref="TinyAsr"/>), and the languages it was given. It reads a WAV
/// file's path a line and answers each with a line of JSON, {"text":…} or
/// {"error":…}, until its input closes, as it does when WinZap ends. What
/// can't be loaded, and so has to be downloaded again, is named beside it, in
/// "broken": a language's code, or <see cref="Engine"/>.
/// </summary>
internal static unsafe class SpeechWorker
{
    /// <summary>Followed by each language's folder, or that of a model with
    /// several and which of them it is. The engine is only ever WinZap's own.</summary>
    public const string Argument = "--speech-worker";

    /// <summary>What the engine is called among the "broken".</summary>
    public const string Engine = "engine";

    /// <summary>Between a folder and a language in it: no path has one.</summary>
    public const char In = '?';

    /// <summary>The name of the folder with what tells the languages apart.</summary>
    public const string Recogniser = "languages";

    // With it, only the languages it takes for the likeliest are listened to:
    // these many, and none that is e^5 times less likely than the first. Fewer
    // than that and some are missed.
    private const int MostHeard = 3;
    private const double FurthestHeard = 5;

    public const string RuntimeDll = "onnxruntime.dll";
    public const string ApiDll = "sherpa-onnx-c-api.dll";

    /// <summary>Where the engine is (the folder App.DataDir names; nothing of
    /// the app itself is started in this process).</summary>
    public static string EngineDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinZap", "speech", "engine");

    /// <summary>What it is made of, checked as it is installed and each time
    /// it is loaded.</summary>
    public static readonly (string Name, string Sha256)[] EngineFiles =
    [
        (RuntimeDll, "7f66f939a881baf4f46a2216496798edf4a1429878b646d12674aa62f27d8a25"),
        (ApiDll, "ed3560d8abd22766f97c873c00e51701fa92be2a2b9a20646e21a8cde681fb6a"),
    ];

    public static int Run(string[] args)
    {
        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        using Stream output = Console.OpenStandardOutput();
        Language[]? languages = null;
        LanguageRecogniser? recogniser = null;
        var broken = new ConcurrentBag<string>();
        while (input.ReadLine() is string path)
        {
            using var line = new MemoryStream();
            using (var json = new Utf8JsonWriter(line))
            {
                json.WriteStartObject();
                try
                {
                    languages ??= Load(args, broken, out recogniser);
                    json.WriteString("text", Transcribe(languages, recogniser, path, broken));
                }
                catch (Exception error)
                {
                    json.WriteString("error", $"{error.GetType().Name}: {error.Message}");
                }
                if (!broken.IsEmpty)
                {
                    json.WriteStartArray("broken");
                    foreach (string one in broken.Distinct())
                    {
                        json.WriteStringValue(one);
                    }
                    json.WriteEndArray();
                }
                json.WriteEndObject();
            }
            line.WriteByte((byte)'\n');
            output.Write(line.GetBuffer(), 0, (int)line.Length);
            output.Flush();
        }
        return 0;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDefaultDllDirectories(uint directoryFlags);

    private const uint LoadLibrarySearchSystem32 = 0x00000800;

    /// <summary>Maximum decoded WAV samples kept for one transcription (1 hour at 48 kHz mono).</summary>
    private const int MaxWavSamples = 48_000 * 3600;
    private const int MinWavRate = 8_000;
    private const int MaxWavRate = 192_000;
    private const int MaxWavChannels = 8;

    private static Language[] Load(string[] args, ConcurrentBag<string> broken, out LanguageRecogniser? recogniser)
    {
        try
        {
            // Keep secondary/delay-loaded DLL resolution out of the user-writable engine folder.
            SetDefaultDllDirectories(LoadLibrarySearchSystem32);
        }
        catch (Exception)
        {
        }
        string? telling = args.FirstOrDefault(arg => Path.GetFileName(arg) == Recogniser);
        string[] packs = args.Where(arg => arg != telling).ToArray();
        // By its whole path, before the one that needs it: Windows then takes
        // this onnxruntime.dll, not another of that name.
        // Held as they are while they are checked and loaded: what runs is
        // what was checked, not what was put there since it was installed.
        var held = new List<FileStream>();
        nint runtime;
        Api api;
        try
        {
            foreach ((string name, string sha256) in EngineFiles)
            {
                FileStream file = File.OpenRead(Path.Combine(EngineDir, name));
                held.Add(file);
                if (!Convert.ToHexString(SHA256.HashData(file)).Equals(sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"{name} isn't the speech engine's.");
                }
            }
            runtime = NativeLibrary.Load(Path.Combine(EngineDir, RuntimeDll));
            api = new Api(NativeLibrary.Load(Path.Combine(EngineDir, ApiDll)));
        }
        catch (Exception)
        {
            broken.Add(Engine);
            throw;
        }
        finally
        {
            held.ForEach(file => file.Dispose());
        }
        var onnx = new Lazy<OnnxRuntime>(() => new OnnxRuntime(runtime));
        Dictionary<string, Lazy<TinyAsr>> shared = packs.Where(pack => pack.Contains(In))
            .Select(pack => pack[..pack.IndexOf(In)]).Distinct()
            .ToDictionary(dir => dir, dir => new Lazy<TinyAsr>(() => new TinyAsr(onnx.Value, dir)));
        try
        {
            recogniser = telling is null ? null : new LanguageRecogniser(onnx.Value, telling);
        }
        catch (Exception)
        {
            // Without it every language is listened to.
            recogniser = null;
            broken.Add(Recogniser);
        }
        return packs.Select(pack =>
        {
            int mark = pack.IndexOf(In);
            return mark < 0
                ? new Language(Path.GetFileName(pack), () => new SherpaSpeech(api, pack))
                : new Language(pack[(mark + 1)..], () => new TinySpeech(shared[pack[..mark]].Value, pack[(mark + 1)..]));
        }).ToArray();
    }

    /// <summary>What a model's sureness is raised by: Telegram's are surer of
    /// themselves than the Turkish and the English one. Measured with each of
    /// the other languages beside these two, on recordings of 2 and 5 seconds;
    /// to be looked at again with another language or another version of a
    /// model.</summary>
    private static double Lead(string code) => code switch
    {
        "tr" => 0.35,
        "en" => 0.55,
        _ => 0,
    };

    /// <summary>What the recogniser's log-probability counts for beside a
    /// model's own, measured as the leads were.</summary>
    private const double RecogniserWeight = 0.12;

    /// <summary>Heard in each language, a core each; the one surest of its
    /// words is the one that was spoken.</summary>
    private static string Transcribe(Language[] languages, LanguageRecogniser? recogniser, string path, ConcurrentBag<string> broken)
    {
        (float[] samples, int rate) = ReadWavFile(path);
        var sound = new Sound(samples, rate);
        if (sound.Features.Count == 0)
        {
            return "";
        }
        var likely = new double[languages.Length];
        if (languages.Length > 1 && recogniser is not null)
        {
            LanguageRecogniser.Spoken? told = null;
            try
            {
                told = recogniser.Tell(sound.AtModelsRate);
            }
            catch (Exception)
            {
                // Fall back to listening with every installed language.
            }
            if (told is not null)
            {
                (Language Language, double Likely)[] nearest = languages.Select(language => (language, told.Of(language.Code)))
                    .OrderByDescending(one => one.Item2).Take(MostHeard).ToArray();
                nearest = nearest.Where(one => one.Likely >= nearest[0].Likely - FurthestHeard).ToArray();
                languages = nearest.Select(one => one.Language).ToArray();
                likely = nearest.Select(one => RecogniserWeight * one.Likely).ToArray();
            }
        }
        var heard = new (string Text, double Sureness)[languages.Length];
        var failed = new ConcurrentBag<Exception>();
        Parallel.For(0, languages.Length, i =>
        {
            Speech speech;
            try
            {
                speech = languages[i].Speech;
            }
            catch (Exception error)
            {
                // Its files are damaged: the others still write it out.
                heard[i] = ("", double.NegativeInfinity);
                broken.Add(languages[i].Code);
                failed.Add(error);
                return;
            }
            heard[i] = speech.Hear(sound);
        });
        if (failed.Count == languages.Length)
        {
            throw failed.First();
        }
        int best = Enumerable.Range(0, heard.Length).MaxBy(i => heard[i].Sureness + Lead(languages[i].Code) + likely[i]);
        string text = heard[best].Text;
        // Some sentences come without their capital.
        return text.Length > 0 ? char.ToUpper(text[0], CultureInfo.GetCultureInfo(languages[best].Code)) + text[1..] : "";
    }

    /// <summary>A recording, and what Telegram's models take of it, worked out
    /// once for all of them.</summary>
    private sealed class Sound
    {
        private readonly Lazy<float[]> _atModelsRate;
        private readonly Lazy<List<float[]>> _features;

        public Sound(float[] samples, int rate)
        {
            Samples = samples;
            Rate = rate;
            _atModelsRate = new(() => TinyAsr.AtRate(samples, rate));
            _features = new(() => TinyAsr.Listen(AtModelsRate));
        }

        public float[] Samples { get; }

        public int Rate { get; }

        public float[] AtModelsRate => _atModelsRate.Value;

        public List<float[]> Features => _features.Value;
    }

    /// <summary>Streams a 16-bit PCM WAV file into mono float samples with strict
    /// header and size limits so malformed or huge files cannot exhaust memory.</summary>
    internal static (float[] Samples, int Rate) ReadWavFile(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        return ReadWav(file);
    }

    /// <summary>A 16-bit PCM WAV file's sound, its channels mixed into one.</summary>
    internal static (float[] Samples, int Rate) ReadWav(byte[] wav)
    {
        using var stream = new MemoryStream(wav, writable: false);
        return ReadWav(stream);
    }

    private static (float[] Samples, int Rate) ReadWav(Stream stream)
    {
        long fileLength = stream.Length;
        if (fileLength < 12)
        {
            throw new InvalidDataException("Not a WAV file.");
        }
        Span<byte> head = stackalloc byte[12];
        if (!ReadExact(stream, head) || !head[..4].SequenceEqual("RIFF"u8) || !head[8..12].SequenceEqual("WAVE"u8))
        {
            throw new InvalidDataException("Not a WAV file.");
        }
        int format = 0;
        int channels = 0;
        int rate = 0;
        int bits = 0;
        Span<byte> chunkHeader = stackalloc byte[8];
        Span<byte> fmtBuf = stackalloc byte[16];
        while (stream.Position + 8 <= fileLength)
        {
            if (!ReadExact(stream, chunkHeader))
            {
                break;
            }
            long remaining = fileLength - stream.Position;
            // A recording cut short says more than there is.
            long size = Math.Min((long)BitConverter.ToUInt32(chunkHeader[4..8]), remaining);
            long dataStart = stream.Position;
            if (chunkHeader[..4].SequenceEqual("fmt "u8) && size >= 16)
            {
                if (!ReadExact(stream, fmtBuf))
                {
                    break;
                }
                format = BitConverter.ToUInt16(fmtBuf[..2]);
                channels = BitConverter.ToUInt16(fmtBuf[2..4]);
                rate = BitConverter.ToInt32(fmtBuf[4..8]);
                bits = BitConverter.ToUInt16(fmtBuf[14..16]);
            }
            else if (chunkHeader[..4].SequenceEqual("data"u8))
            {
                if (format != 1 || bits != 16 || channels < 1 || channels > MaxWavChannels
                    || rate < MinWavRate || rate > MaxWavRate)
                {
                    break;
                }
                int frameBytes = channels * 2;
                long frameCount = Math.Min(size / frameBytes, MaxWavSamples);
                var samples = new float[(int)frameCount];
                int chunkFrames = Math.Max(1, (1 << 16) / frameBytes);
                byte[] buffer = new byte[chunkFrames * frameBytes];
                int written = 0;
                float scale = 1f / (32768f * channels);
                while (written < samples.Length)
                {
                    int wantBytes = (int)Math.Min((long)(samples.Length - written) * frameBytes, buffer.Length);
                    int got = ReadUpTo(stream, buffer, wantBytes);
                    int gotFrames = got / frameBytes;
                    if (gotFrames == 0)
                    {
                        break;
                    }
                    ReadOnlySpan<short> pcm = MemoryMarshal.Cast<byte, short>(buffer.AsSpan(0, gotFrames * frameBytes));
                    for (int i = 0; i < gotFrames; i++)
                    {
                        int sum = 0;
                        int baseIdx = i * channels;
                        for (int ch = 0; ch < channels; ch++)
                        {
                            sum += pcm[baseIdx + ch];
                        }
                        samples[written++] = sum * scale;
                    }
                }
                if (written < samples.Length)
                {
                    Array.Resize(ref samples, written);
                }
                return (samples, rate);
            }
            long next = dataStart + size + (size & 1);
            if (next <= dataStart || next > fileLength)
            {
                break;
            }
            stream.Position = next;
        }
        throw new InvalidDataException("Not a 16-bit PCM WAV file.");
    }

    private static bool ReadExact(Stream stream, Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int got = stream.Read(buffer[total..]);
            if (got == 0)
            {
                return false;
            }
            total += got;
        }
        return true;
    }

    private static int ReadUpTo(Stream stream, byte[] buffer, int count)
    {
        int total = 0;
        while (total < count)
        {
            int got = stream.Read(buffer, total, count - total);
            if (got == 0)
            {
                break;
            }
            total += got;
        }
        return total;
    }

    /// <summary>A language there is, whose model is loaded the first time it
    /// is listened to: with many, most never are.</summary>
    private sealed class Language(string code, Func<Speech> load)
    {
        private readonly Lazy<Speech> _speech = new(load);

        public string Code => code;

        public Speech Speech => _speech.Value;
    }

    /// <summary>A language's model, loaded.</summary>
    private abstract class Speech
    {
        /// <summary>What it makes of the sound, and how sure it is of that:
        /// its pieces' mean log-probability (lowest for nothing heard).</summary>
        public abstract (string Text, double Sureness) Hear(Sound sound);
    }

    /// <summary>One of Telegram's, in a model with others.</summary>
    private sealed class TinySpeech(TinyAsr model, string code) : Speech
    {
        public override (string Text, double Sureness) Hear(Sound sound) => model.Hear(sound.Features, code);
    }

    /// <summary>A language with a model of its own, which sherpa-onnx runs.</summary>
    private sealed class SherpaSpeech : Speech
    {
        // Silence after the end, so the last word comes out too.
        private const double Tail = 1.5;

        private readonly Api _api;
        private readonly nint _recognizer;

        public SherpaSpeech(Api api, string dir)
        {
            _api = api;
            var texts = new List<nint>();
            nint Text(string text)
            {
                nint copy = Marshal.StringToCoTaskMemUTF8(text);
                texts.Add(copy);
                return copy;
            }
            try
            {
                var config = new RecognizerConfig
                {
                    SampleRate = 16000,
                    FeatureDim = 80,
                    Encoder = Text(Path.Combine(dir, "encoder.onnx")),
                    Decoder = Text(Path.Combine(dir, "decoder.onnx")),
                    Joiner = Text(Path.Combine(dir, "joiner.onnx")),
                    Tokens = Text(Path.Combine(dir, "tokens.txt")),
                    NumThreads = 1,
                    Provider = Text("cpu"),
                    DecodingMethod = Text("modified_beam_search"),
                    MaxActivePaths = 4,
                };
                _recognizer = api.CreateRecognizer(&config);
            }
            finally
            {
                texts.ForEach(Marshal.FreeCoTaskMem);
            }
            if (_recognizer == 0)
            {
                throw new InvalidOperationException($"The model in {dir} couldn't be loaded.");
            }
        }

        public override (string Text, double Sureness) Hear(Sound recording)
        {
            float[] samples = recording.Samples;
            int rate = recording.Rate;
            nint stream = _api.CreateStream(_recognizer);
            if (stream == 0)
            {
                throw new InvalidOperationException("Couldn't create speech stream.");
            }
            try
            {
                var tail = new float[(int)(rate * Tail)];
                fixed (float* sound = samples)
                fixed (float* silence = tail)
                {
                    if (samples.Length > 0)
                    {
                        _api.AcceptWaveform(stream, rate, sound, samples.Length);
                    }
                    _api.AcceptWaveform(stream, rate, silence, tail.Length);
                }
                _api.InputFinished(stream);
                while (_api.IsReady(_recognizer, stream) != 0)
                {
                    _api.Decode(_recognizer, stream);
                }
                byte* result = _api.GetResultAsJson(_recognizer, stream);
                try
                {
                    return Read(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(result));
                }
                finally
                {
                    _api.DestroyResultJson(result);
                }
            }
            finally
            {
                _api.DestroyStream(stream);
            }
        }

        private static (string Text, double Sureness) Read(ReadOnlySpan<byte> result)
        {
            using JsonDocument json = JsonDocument.Parse(result.ToArray());
            string text = json.RootElement.GetProperty("text").GetString()?.Trim() ?? "";
            if (text.Length == 0)
            {
                return ("", double.NegativeInfinity);
            }
            double sum = 0;
            int count = 0;
            foreach (JsonElement one in json.RootElement.GetProperty("ys_probs").EnumerateArray())
            {
                sum += one.GetDouble();
                count++;
            }
            return (text, count > 0 ? sum / count : double.MinValue);
        }
    }

    /// <summary>The functions used of sherpa-onnx's C interface.</summary>
    private sealed class Api(nint library)
    {
        public readonly delegate* unmanaged[Cdecl]<RecognizerConfig*, nint> CreateRecognizer =
            (delegate* unmanaged[Cdecl]<RecognizerConfig*, nint>)NativeLibrary.GetExport(library, "SherpaOnnxCreateOnlineRecognizer");

        public readonly delegate* unmanaged[Cdecl]<nint, nint> CreateStream =
            (delegate* unmanaged[Cdecl]<nint, nint>)NativeLibrary.GetExport(library, "SherpaOnnxCreateOnlineStream");

        public readonly delegate* unmanaged[Cdecl]<nint, void> DestroyStream =
            (delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(library, "SherpaOnnxDestroyOnlineStream");

        public readonly delegate* unmanaged[Cdecl]<nint, int, float*, int, void> AcceptWaveform =
            (delegate* unmanaged[Cdecl]<nint, int, float*, int, void>)NativeLibrary.GetExport(library, "SherpaOnnxOnlineStreamAcceptWaveform");

        public readonly delegate* unmanaged[Cdecl]<nint, void> InputFinished =
            (delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(library, "SherpaOnnxOnlineStreamInputFinished");

        public readonly delegate* unmanaged[Cdecl]<nint, nint, int> IsReady =
            (delegate* unmanaged[Cdecl]<nint, nint, int>)NativeLibrary.GetExport(library, "SherpaOnnxIsOnlineStreamReady");

        public readonly delegate* unmanaged[Cdecl]<nint, nint, void> Decode =
            (delegate* unmanaged[Cdecl]<nint, nint, void>)NativeLibrary.GetExport(library, "SherpaOnnxDecodeOnlineStream");

        public readonly delegate* unmanaged[Cdecl]<nint, nint, byte*> GetResultAsJson =
            (delegate* unmanaged[Cdecl]<nint, nint, byte*>)NativeLibrary.GetExport(library, "SherpaOnnxGetOnlineStreamResultAsJson");

        public readonly delegate* unmanaged[Cdecl]<byte*, void> DestroyResultJson =
            (delegate* unmanaged[Cdecl]<byte*, void>)NativeLibrary.GetExport(library, "SherpaOnnxDestroyOnlineStreamResultJson");
    }

    /// <summary>SherpaOnnxOnlineRecognizerConfig of sherpa-onnx 2.0.4 (64-bit):
    /// what is used of it, where its header puts it; the rest stays zero, its
    /// default. To be looked at again with another version of the engine.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 280)]
    private struct RecognizerConfig
    {
        [FieldOffset(0)]
        public int SampleRate;

        [FieldOffset(4)]
        public int FeatureDim;

        [FieldOffset(8)]
        public nint Encoder;

        [FieldOffset(16)]
        public nint Decoder;

        [FieldOffset(24)]
        public nint Joiner;

        [FieldOffset(56)]
        public nint Tokens;

        [FieldOffset(64)]
        public int NumThreads;

        [FieldOffset(72)]
        public nint Provider;

        [FieldOffset(152)]
        public nint DecodingMethod;

        [FieldOffset(160)]
        public int MaxActivePaths;
    }
}
