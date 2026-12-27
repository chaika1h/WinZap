using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WinZap;

/// <summary>
/// WinZap.exe started as the speech process (see <see cref="VoiceTranscriber"/>):
/// no window, only sherpa-onnx and the languages it was given. It reads a WAV
/// file's path a line and answers each with a line of JSON, {"text":…} or
/// {"error":…}, until its input closes, as it does when WinZap ends.
/// </summary>
internal static unsafe class SpeechWorker
{
    /// <summary>Followed by each language's folder. The engine is only ever
    /// WinZap's own.</summary>
    public const string Argument = "--speech-worker";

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
        Speech[]? languages = null;
        while (input.ReadLine() is string path)
        {
            using var line = new MemoryStream();
            using (var json = new Utf8JsonWriter(line))
            {
                json.WriteStartObject();
                try
                {
                    languages ??= Load(args);
                    json.WriteString("text", Transcribe(languages, path));
                }
                catch (Exception error)
                {
                    json.WriteString("error", $"{error.GetType().Name}: {error.Message}");
                }
                json.WriteEndObject();
            }
            line.WriteByte((byte)'\n');
            output.Write(line.GetBuffer(), 0, (int)line.Length);
            output.Flush();
        }
        return 0;
    }

    private static Speech[] Load(string[] packDirs)
    {
        // By its whole path, before the one that needs it: Windows then takes
        // this onnxruntime.dll, not another of that name.
        // Held as they are while they are checked and loaded: what runs is
        // what was checked, not what was put there since it was installed.
        var held = new List<FileStream>();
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
            NativeLibrary.Load(Path.Combine(EngineDir, RuntimeDll));
            api = new Api(NativeLibrary.Load(Path.Combine(EngineDir, ApiDll)));
        }
        finally
        {
            held.ForEach(file => file.Dispose());
        }
        var languages = new Speech[packDirs.Length];
        Parallel.For(0, packDirs.Length, i => languages[i] = new Speech(api, packDirs[i]));
        return languages;
    }

    /// <summary>What the English model's sureness is raised by. The German and
    /// the Spanish one have learned English too, and are surer of it than the
    /// English one is: without this, two of three recordings in English were
    /// taken for German. Measured with all five; to be looked at again with
    /// another language or another version of a model.</summary>
    private const double EnglishLead = 0.3;

    /// <summary>Heard in each language, a core each; the one surest of its
    /// words is the one that was spoken.</summary>
    private static string Transcribe(Speech[] languages, string path)
    {
        (float[] samples, int rate) = ReadWav(File.ReadAllBytes(path));
        var heard = new (string Text, double Sureness)[languages.Length];
        Parallel.For(0, languages.Length, i => heard[i] = languages[i].Hear(samples, rate));
        return heard.Select((one, i) => (one.Text, Sureness: one.Sureness + (languages[i].Code == "en" ? EnglishLead : 0)))
            .MaxBy(one => one.Sureness).Text;
    }

    /// <summary>A 16-bit PCM WAV file's sound, its channels mixed into one.</summary>
    internal static (float[] Samples, int Rate) ReadWav(byte[] wav)
    {
        if (wav.Length < 12 || !wav.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !wav.AsSpan(8, 4).SequenceEqual("WAVE"u8))
        {
            throw new InvalidDataException("Not a WAV file.");
        }
        int channels = 0;
        int rate = 0;
        int bits = 0;
        int at = 12;
        while (at + 8 <= wav.Length)
        {
            ReadOnlySpan<byte> id = wav.AsSpan(at, 4);
            // A recording cut short says more than there is.
            int size = (int)Math.Min(BitConverter.ToUInt32(wav, at + 4), (uint)(wav.Length - at - 8));
            at += 8;
            if (id.SequenceEqual("fmt "u8) && size >= 16)
            {
                channels = BitConverter.ToInt16(wav, at + 2);
                rate = BitConverter.ToInt32(wav, at + 4);
                bits = BitConverter.ToInt16(wav, at + 14);
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (bits != 16 || channels <= 0 || rate <= 0)
                {
                    break;
                }
                ReadOnlySpan<short> pcm = MemoryMarshal.Cast<byte, short>(wav.AsSpan(at, size));
                var samples = new float[pcm.Length / channels];
                for (int i = 0; i < samples.Length; i++)
                {
                    int sum = 0;
                    for (int channel = 0; channel < channels; channel++)
                    {
                        sum += pcm[i * channels + channel];
                    }
                    samples[i] = sum / (32768f * channels);
                }
                return (samples, rate);
            }
            at += size + (size & 1);
        }
        throw new InvalidDataException("Not a 16-bit PCM WAV file.");
    }

    /// <summary>A language's model, loaded.</summary>
    private sealed class Speech
    {
        // Silence after the end, so the last word comes out too.
        private const double Tail = 1.5;

        private readonly Api _api;
        private readonly nint _recognizer;
        private readonly CultureInfo _culture;

        public string Code { get; }

        public Speech(Api api, string dir)
        {
            _api = api;
            Code = Path.GetFileName(dir);
            _culture = CultureInfo.GetCultureInfo(Code);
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

        /// <summary>What it makes of the sound, and how sure it is of that:
        /// its tokens' mean log-probability (lowest for nothing heard).</summary>
        public (string Text, double Sureness) Hear(float[] samples, int rate)
        {
            nint stream = _api.CreateStream(_recognizer);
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

        private (string Text, double Sureness) Read(ReadOnlySpan<byte> result)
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
            // Some sentences come without their capital.
            text = char.ToUpper(text[0], _culture) + text[1..];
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
