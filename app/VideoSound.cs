using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace WinZap;

/// <summary>A video's sound, by itself, in a WAV file.</summary>
internal static class VideoSound
{
    /// <summary>Whether a downloaded message's file is a video (the engine
    /// names them), not a voice message, whose sound the engine reads.</summary>
    public static bool IsVideo(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".mov" or ".3gp" or ".webm";

    /// <summary>What is said in a video, as a WAV for the transcriber, which
    /// the caller deletes. "" for a video without a sound, null when it can't
    /// be read.</summary>
    public static Task<string?> SpeechAsync(string path) => Task.Run(async () =>
    {
        try
        {
            StorageFile video = await StorageFile.GetFileFromPathAsync(path);
            if ((await MediaClip.CreateFromFileAsync(video)).EmbeddedAudioTracks.Count == 0)
            {
                return "";
            }
            Directory.CreateDirectory(App.Outbox);
            string wav = Path.Combine(App.Outbox, Guid.NewGuid().ToString("N") + ".wav");
            return await ExtractAsync(video, wav, speech: true) ? wav : null;
        }
        catch (Exception error)
        {
            CrashLog.Write("taking the sound out of a video message", error);
            return null;
        }
    });

    /// <summary>Written to <paramref name="wavPath"/>: all of it, or from a
    /// second on for so many.</summary>
    /// <param name="speech">Only as good as whoever writes it out needs it
    /// (one channel, 16 kHz).</param>
    /// <returns>False when it has none, or it can't be read; nothing is left
    /// there then.</returns>
    public static async Task<bool> ExtractAsync(StorageFile video, string wavPath, double from = 0, double? lasts = null, bool speech = false)
    {
        try
        {
            await File.WriteAllBytesAsync(wavPath, Array.Empty<byte>());
            StorageFile wav = await StorageFile.GetFileFromPathAsync(wavPath);
            var transcoder = new MediaTranscoder { TrimStartTime = TimeSpan.FromSeconds(from) };
            if (lasts is double seconds)
            {
                transcoder.TrimStopTime = TimeSpan.FromSeconds(from + seconds);
            }
            MediaEncodingProfile profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.Medium);
            if (speech)
            {
                profile.Audio = AudioEncodingProperties.CreatePcm(16000, 1, 16);
            }
            PrepareTranscodeResult ready = await transcoder.PrepareFileTranscodeAsync(video, wav, profile);
            if (ready.CanTranscode)
            {
                await ready.TranscodeAsync();
                // More than the header.
                if (new FileInfo(wavPath) is { Exists: true, Length: > 44 })
                {
                    return true;
                }
            }
        }
        catch (Exception)
        {
            // As one without a sound.
        }
        TryDelete(wavPath);
        return false;
    }
}
