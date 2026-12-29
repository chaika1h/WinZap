using System.Text;
using System.Text.Json;

namespace WinZap;

/// <summary>
/// One of Telegram's TinyASR models: a few languages in 47 MB. sherpa-onnx has
/// no place for them, so the onnxruntime.dll it brings runs them directly: the
/// sound's features, the encoder over all of it at once, and then a word piece
/// at a time (a transducer, taking the likeliest each time). It is MIT-licensed
/// onnx-asr's way of doing it, and its maker's way of laying the files out.
/// </summary>
internal sealed class TinyAsr
{
    public const int Rate = 16000;

    // The encoder can take 40 seconds at once, but twice as long takes it three
    // times the work: what is longer is cut where it is quietest between these.
    private const int LongestPart = 20 * Rate;
    private const int ShortestPart = 10 * Rate;

    private readonly OnnxModel _encoder;
    private readonly OnnxModel _decoder;
    private readonly OnnxModel _joiner;
    private readonly bool _recurrent;
    private readonly bool _decoderKnowsLanguage;
    private readonly string[] _pieces;
    private readonly string[] _languages;
    private readonly bool[][] _barred;
    private readonly int _context;
    private readonly int _blank;
    private readonly int _end;
    private readonly int _mostAtOnce;

    public TinyAsr(OnnxRuntime runtime, string dir)
    {
        _encoder = new OnnxModel(runtime, Path.Combine(dir, "encoder.onnx"), large: true);
        _decoder = new OnnxModel(runtime, Path.Combine(dir, "decoder.onnx"));
        _joiner = new OnnxModel(runtime, Path.Combine(dir, "joiner.onnx"));
        _recurrent = _decoder.Inputs.Contains("h");
        _decoderKnowsLanguage = _decoder.Inputs.Contains("language_id");
        using JsonDocument tokens = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir, "tokens.json")));
        _pieces = tokens.RootElement.EnumerateArray().Select(piece => piece.GetString() ?? "").ToArray();
        using JsonDocument config = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir, "config.json")));
        JsonElement root = config.RootElement;
        _languages = root.GetProperty("languages").EnumerateArray().Select(code => code.GetString() ?? "").ToArray();
        _context = root.GetProperty("context_size").GetInt32();
        _blank = root.GetProperty("blank_idx").GetInt32();
        _end = root.GetProperty("eou_idx").GetInt32();
        _mostAtOnce = root.GetProperty("max_tokens_per_step").GetInt32();
        _barred = Barred(root);
    }

    /// <summary>For each language, the pieces it never writes: the others'
    /// own, and those with a letter only they have.</summary>
    private bool[][] Barred(JsonElement config)
    {
        int shared = config.GetProperty("shared_vocab_size").GetInt32();
        int own = config.GetProperty("language_vocab_size").GetInt32();
        bool firstForAll = !config.TryGetProperty("first_block_all", out JsonElement first) || first.GetBoolean();
        var letters = new Dictionary<string, string>();
        if (config.TryGetProperty("language_characters", out JsonElement characters))
        {
            foreach (JsonProperty language in characters.EnumerateObject())
            {
                letters[language.Name] = language.Value.GetString() ?? "";
            }
        }
        string all = string.Concat(letters.Values);
        var barred = new bool[_languages.Length][];
        for (int language = 0; language < _languages.Length; language++)
        {
            string its = letters.GetValueOrDefault(_languages[language], "");
            char[] foreign = all.Where(letter => !its.Contains(letter)).Distinct().ToArray();
            int from = shared + language * own;
            barred[language] = new bool[_pieces.Length];
            for (int piece = 0; piece < _pieces.Length; piece++)
            {
                bool allowed = piece < shared + (firstForAll ? own : 0) || (piece >= from && piece < from + own);
                barred[language][piece] = !allowed || _pieces[piece].IndexOfAny(foreign) >= 0;
            }
        }
        return barred;
    }

    /// <summary>The features of a recording at <see cref="Rate"/>, a part of it
    /// each: the same for every language, so they are worked out once. Not of
    /// a part nobody speaks in: the models make words of that too, the
    /// Indonesian one a "thank you" nearly every time. None, then nothing is
    /// said at all.</summary>
    public static List<float[]> Listen(float[] samples)
    {
        var parts = new List<float[]>();
        void Add(ReadOnlySpan<float> part)
        {
            if (SomebodySpeaks(part))
            {
                parts.Add(SpeechFeatures.Of(part));
            }
        }
        int from = 0;
        while (samples.Length - from > LongestPart)
        {
            int to = Quietest(samples, from + ShortestPart, from + LongestPart);
            Add(samples.AsSpan(from, to - from));
            from = to;
        }
        Add(samples.AsSpan(from));
        return parts;
    }

    // Speech rises and falls. Silence and a steady noise (a fan, a hum, the
    // line) don't, above the lowest tones. In recordings of eleven languages
    // the loud moments stood at least 9 dB over the quiet ones, and 2.8 with a
    // noise as loud as the voice put over them; a steady noise's own at most
    // 1.3. None of 1098 recordings was taken for one without speech.
    private const double Rises = 2.5;
    private const double Silence = -75;

    /// <summary>False for a part that is silent, or the same noise all along.
    /// In doubt it is true: what somebody said is not to be left out.</summary>
    public static bool SomebodySpeaks(ReadOnlySpan<float> samples)
    {
        const int Step = Rate / 50;
        const int Smooth = 3;
        const double Keeps = 1 / (1 + 2 * Math.PI * 100 / Rate);
        int count = samples.Length / Step;
        if (count < 2 * Smooth)
        {
            // Too short to say.
            return samples.Length > 0;
        }
        var loud = new double[count];
        double before = samples[0], once = 0, onceBefore = 0, twice = 0;
        for (int i = 0; i < count * Step; i++)
        {
            // Without what is under 100 Hz, where a rumble comes and goes.
            once = Keeps * (once + samples[i] - before);
            twice = Keeps * (twice + once - onceBefore);
            (before, onceBefore) = (samples[i], once);
            loud[i / Step] += twice * twice / Step;
        }
        var levels = new double[count - Smooth + 1];
        for (int i = 0; i < levels.Length; i++)
        {
            levels[i] = 10 * Math.Log10((loud[i] + loud[i + 1] + loud[i + 2]) / Smooth + 1e-9);
        }
        Array.Sort(levels);
        double high = levels[levels.Length * 95 / 100], low = levels[levels.Length / 10];
        return high > Silence && high - low >= Rises;
    }

    /// <summary>The recording at the models' rate. What is too high for that
    /// goes first: it would come back as another sound.</summary>
    public static float[] AtRate(float[] samples, int rate)
    {
        if (rate == Rate)
        {
            return samples;
        }
        if (rate is < 8_000 or > 192_000)
        {
            throw new InvalidDataException($"Unsupported sample rate: {rate}.");
        }
        if (samples.Length == 0)
        {
            return [];
        }
        const int Around = 16;
        const int MaxOutputSamples = Rate * 3600;
        double top = 0.95 * Math.Min(1, (double)Rate / rate);
        int reach = (int)Math.Ceiling(Around / top);
        (int common, int rest) = (rate, Rate);
        while (rest != 0)
        {
            (common, rest) = (rest, common % rest);
        }
        int up = Rate / common;
        int down = rate / common;
        long outLen = (long)samples.Length * up / down;
        if (outLen <= 0)
        {
            return [];
        }
        if (outLen > MaxOutputSamples)
        {
            outLen = MaxOutputSamples;
        }
        var made = new float[(int)outLen];
        if (up > 256)
        {
            // Non-standard rates coprime to 16 kHz would build a huge polyphase table;
            // evaluate the windowed sinc directly for each output sample instead.
            double ratio = (double)down / up;
            for (int n = 0; n < made.Length; n++)
            {
                double exact = n * ratio;
                int middle = (int)Math.Floor(exact);
                double frac = exact - middle;
                double sum = 0;
                int from = Math.Max(0, middle - reach);
                int to = Math.Min(samples.Length - 1, middle + reach);
                for (int i = from; i <= to; i++)
                {
                    double away = i - middle - frac;
                    if (Math.Abs(away) >= reach)
                    {
                        continue;
                    }
                    double angle = Math.PI * top * away;
                    double wave = away == 0 ? 1 : Math.Sin(angle) / angle;
                    double fade = 0.5 + 0.5 * Math.Cos(Math.PI * away / reach);
                    sum += samples[i] * (top * wave * fade);
                }
                made[n] = (float)sum;
            }
            return made;
        }
        // The places between two samples a new one can fall on, and what each
        // sample around it counts for there.
        var weights = new float[up][];
        for (int place = 0; place < up; place++)
        {
            weights[place] = new float[2 * reach + 1];
            for (int i = -reach; i <= reach; i++)
            {
                double away = i - (double)place / up;
                double angle = Math.PI * top * away;
                double wave = away == 0 ? 1 : Math.Sin(angle) / angle;
                double fade = Math.Abs(away) < reach ? 0.5 + 0.5 * Math.Cos(Math.PI * away / reach) : 0;
                weights[place][i + reach] = (float)(top * wave * fade);
            }
        }
        for (int n = 0; n < made.Length; n++)
        {
            long at = (long)n * down;
            int middle = (int)(at / up);
            float[] around = weights[at % up];
            double sum = 0;
            for (int i = Math.Max(0, middle - reach); i <= Math.Min(samples.Length - 1, middle + reach); i++)
            {
                sum += samples[i] * around[i - middle + reach];
            }
            made[n] = (float)sum;
        }
        return made;
    }

    /// <summary>The middle of the quietest third of a second between two places.</summary>
    private static int Quietest(float[] samples, int from, int to)
    {
        const int Step = Rate / 100;
        const int Steps = 33;
        int count = (to - from) / Step;
        var loud = new double[count];
        for (int i = 0; i < count; i++)
        {
            foreach (float sample in samples.AsSpan(from + i * Step, Step))
            {
                loud[i] += sample * sample;
            }
        }
        double sum = loud.Take(Steps).Sum();
        double least = sum;
        int at = 0;
        for (int i = 1; i + Steps <= count; i++)
        {
            sum += loud[i + Steps - 1] - loud[i - 1];
            if (sum < least)
            {
                least = sum;
                at = i;
            }
        }
        return from + (at + Steps / 2) * Step;
    }

    /// <summary>What was said, taken for this language, and how sure it is of
    /// that: its pieces' mean log-probability (lowest for nothing heard).</summary>
    public (string Text, double Sureness) Hear(List<float[]> parts, string language)
    {
        int number = Array.IndexOf(_languages, language);
        if (number < 0)
        {
            throw new InvalidDataException($"The model doesn't know \"{language}\".");
        }
        var text = new StringBuilder();
        double sum = 0;
        int count = 0;
        foreach (float[] features in parts)
        {
            int before = text.Length;
            Hear(features, number, text, ref sum, ref count);
            if (before > 0 && text.Length > before && text[before] != ' ')
            {
                text.Insert(before, ' ');
            }
        }
        string said = text.ToString().Trim();
        return said.Length > 0 ? (said, sum / count) : ("", double.NegativeInfinity);
    }

    private void Hear(float[] features, int language, StringBuilder text, ref double sum, ref int count)
    {
        int length = features.Length / SpeechFeatures.Bands;
        // Fewer than its first layers need: a tenth of a second.
        if (length < 9)
        {
            return;
        }
        long[] number = [language];
        Tensor[] encoded = _encoder.Run(
            [
                new("features", features, [1, length, SpeechFeatures.Bands]),
                new("features_lens", new long[] { length }, [1]),
                new("language_id", number, [1]),
            ],
            ["encoder_out", "encoder_out_lens"]);
        var frames = (float[])encoded[0].Data;
        int width = (int)encoded[0].Shape[2];
        int end = (int)Math.Min(((long[])encoded[1].Data)[0], encoded[0].Shape[1]);

        var history = new long[_context];
        Array.Fill(history, _blank);
        bool[] barred = _barred[language];
        Tensor? h = null, c = null;
        if (_recurrent)
        {
            h = new("h", new float[512], [1, 1, 512]);
            c = new("c", new float[512], [1, 1, 512]);
        }
        Tensor predicted = Predict(history, number, ref h, ref c);
        int atOnce = 0;
        for (int at = 0; at < end;)
        {
            Tensor[] joined = _joiner.Run(
                [new("encoder_out", frames.AsSpan(at * width, width).ToArray(), [1, width]), predicted],
                _joiner.Outputs);
            var scores = (float[])joined[0].Data;
            int best = _blank;
            for (int piece = 0; piece < scores.Length; piece++)
            {
                if (!barred[piece] && scores[piece] > scores[best])
                {
                    best = piece;
                }
            }
            // Some of the models say how far to go on; the others stay until
            // nothing more is heard here.
            int step = 0;
            if (joined.Length > 1)
            {
                var far = (float[])joined[1].Data;
                step = best == _blank ? 1 : 0;
                for (int i = step + 1; i < far.Length; i++)
                {
                    step = far[i] > far[step] ? i : step;
                }
            }
            if (best != _blank)
            {
                double others = 0;
                for (int piece = 0; piece < scores.Length; piece++)
                {
                    others += barred[piece] ? 0 : Math.Exp(scores[piece] - scores[best]);
                }
                sum -= Math.Log(others);
                count++;
                atOnce++;
                if (best != _end)
                {
                    text.Append(_pieces[best].Replace('\u2581', ' '));
                }
                history.AsSpan(1).CopyTo(history);
                history[^1] = best;
                predicted = Predict(history, number, ref h, ref c);
            }
            if (step > 0 || best == _blank || atOnce == _mostAtOnce)
            {
                at += Math.Max(1, step);
                atOnce = 0;
            }
        }
    }

    /// <summary>What it expects after the last pieces, as the joiner takes it.</summary>
    private Tensor Predict(long[] history, long[] language, ref Tensor? h, ref Tensor? c)
    {
        Tensor said = new("tokens", (long[])history.Clone(), [1, _context]);
        Tensor[] inputs = _decoderKnowsLanguage ? [said, new("language_id", language, [1])] : [said];
        if (h is null || c is null)
        {
            return _decoder.Run(inputs, ["decoder_out"])[0];
        }
        Tensor[] next = _decoder.Run([.. inputs, h, c], ["decoder_out", "h_out", "c_out"]);
        h = next[1] with { Name = "h" };
        c = next[2] with { Name = "c" };
        return next[0];
    }
}

/// <summary>Telegram's tinylid: which of 78 languages is spoken, from the
/// sound itself.</summary>
internal sealed class LanguageRecogniser
{
    // As much as it listens to, and the least that says anything.
    private const int Longest = 30 * TinyAsr.Rate;
    private const int Shortest = TinyAsr.Rate / 4;

    private readonly OnnxModel _model;
    private readonly string[] _languages;

    public LanguageRecogniser(OnnxRuntime runtime, string dir)
    {
        _model = new OnnxModel(runtime, Path.Combine(dir, "languages.onnx"));
        using JsonDocument languages = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir, "languages.json")));
        _languages = languages.RootElement.EnumerateArray().Select(code => code.GetString() ?? "").ToArray();
    }

    /// <summary>What it makes of a recording at <see cref="TinyAsr.Rate"/>;
    /// null when that is too short to tell.</summary>
    public Told? Tell(float[] samples)
    {
        if (samples.Length < Shortest)
        {
            return null;
        }
        float[] start = samples.Length > Longest ? samples[..Longest] : samples;
        Tensor[] made = _model.Run([new("audio", start, [1, start.Length])], ["languages"]);
        return new Told(_languages, (float[])made[0].Data);
    }

    public sealed class Told(string[] languages, float[] logs)
    {
        /// <summary>How likely a language is, as a logarithm. Another that
        /// sounds like it, and isn't one of WinZap's, counts for it.</summary>
        public double Of(string code)
        {
            string[] alike = code switch
            {
                "id" => ["id", "ms"],
                "ru" => ["ru", "uk", "be"],
                "tr" => ["tr", "az", "tk"],
                _ => [code],
            };
            double sum = 0;
            for (int i = 0; i < languages.Length; i++)
            {
                sum += alike.Contains(languages[i]) ? Math.Exp(logs[i]) : 0;
            }
            return Math.Log(sum + 1e-6);
        }
    }
}

/// <summary>What Kaldi makes of speech before a model hears it: 80 bands of
/// how loud each pitch is, a hundred times a second.</summary>
internal static class SpeechFeatures
{
    public const int Bands = 80;

    private const int Window = TinyAsr.Rate / 40;
    private const int Shift = TinyAsr.Rate / 100;
    private const int Size = 512;
    private const double Lowest = 20;
    private const double Highest = TinyAsr.Rate / 2 - 400;

    private static readonly double[] Shape = Enumerable.Range(0, Window)
        .Select(i => Math.Pow(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (Window - 1)), 0.85)).ToArray();

    private static readonly (int First, double[] Weights)[] Filters = MakeFilters();

    private static double Mel(double pitch) => 1127 * Math.Log(1 + pitch / 700);

    private static (int First, double[] Weights)[] MakeFilters()
    {
        double low = Mel(Lowest);
        double each = (Mel(Highest) - low) / (Bands + 1);
        var filters = new (int, double[])[Bands];
        for (int band = 0; band < Bands; band++)
        {
            double left = low + band * each;
            double middle = left + each;
            double right = middle + each;
            int first = -1;
            var weights = new List<double>();
            for (int i = 0; i < Size / 2; i++)
            {
                double mel = Mel((double)TinyAsr.Rate / Size * i);
                if (mel > left && mel < right)
                {
                    first = first < 0 ? i : first;
                    weights.Add(mel <= middle ? (mel - left) / each : (right - mel) / each);
                }
            }
            filters[band] = (Math.Max(0, first), weights.ToArray());
        }
        return filters;
    }

    /// <summary>One after the other, <see cref="Bands"/> for each hundredth of
    /// a second. What is before the start and after the end is mirrored.</summary>
    public static float[] Of(ReadOnlySpan<float> samples)
    {
        if (samples.Length < Window)
        {
            return [];
        }
        int count = (samples.Length + Shift / 2) / Shift;
        var features = new float[count * Bands];
        var real = new double[Size];
        var imaginary = new double[Size];
        for (int frame = 0; frame < count; frame++)
        {
            Array.Clear(real);
            Array.Clear(imaginary);
            int from = frame * Shift + Shift / 2 - Window / 2;
            double mean = 0;
            for (int i = 0; i < Window; i++)
            {
                int at = from + i;
                at = at < 0 ? -at - 1 : at >= samples.Length ? 2 * samples.Length - 1 - at : at;
                real[i] = samples[at];
                mean += real[i] / Window;
            }
            double before = real[0] - mean;
            for (int i = 0; i < Window; i++)
            {
                double now = real[i] - mean;
                real[i] = (now - 0.97 * before) * Shape[i];
                before = now;
            }
            Transform(real, imaginary);
            for (int band = 0; band < Bands; band++)
            {
                (int first, double[] weights) = Filters[band];
                double energy = 0;
                for (int i = 0; i < weights.Length; i++)
                {
                    int bin = first + i;
                    energy += weights[i] * (real[bin] * real[bin] + imaginary[bin] * imaginary[bin]);
                }
                features[frame * Bands + band] = (float)Math.Log(Math.Max(energy, 1.1920929e-07));
            }
        }
        return features;
    }

    /// <summary>The fast Fourier transform, in place.</summary>
    private static void Transform(double[] real, double[] imaginary)
    {
        for (int i = 1, j = 0; i < Size; i++)
        {
            int bit = Size >> 1;
            for (; (j & bit) != 0; bit >>= 1)
            {
                j ^= bit;
            }
            j ^= bit;
            if (i < j)
            {
                (real[i], real[j]) = (real[j], real[i]);
                (imaginary[i], imaginary[j]) = (imaginary[j], imaginary[i]);
            }
        }
        for (int length = 2; length <= Size; length <<= 1)
        {
            for (int k = 0; k < length / 2; k++)
            {
                (double sine, double cosine) = Math.SinCos(-2 * Math.PI * k / length);
                for (int i = k; i < Size; i += length)
                {
                    int j = i + length / 2;
                    double re = real[j] * cosine - imaginary[j] * sine;
                    double im = real[j] * sine + imaginary[j] * cosine;
                    (real[j], imaginary[j]) = (real[i] - re, imaginary[i] - im);
                    (real[i], imaginary[i]) = (real[i] + re, imaginary[i] + im);
                }
            }
        }
    }
}
