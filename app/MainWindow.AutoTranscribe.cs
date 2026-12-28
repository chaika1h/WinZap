using System.Text.Json;
using Microsoft.UI.Xaml.Controls;

namespace WinZap;

/// <summary>
/// Voice messages and round videos written out by themselves, in the chats
/// Settings says or whose own menu does:
/// those received as they come, whether the chat is open or not, and older
/// ones as they are scrolled to. One at a time and in no hurry; one that
/// can't be is left as it was, with its Transcribe button.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Waiting to be written out, oldest first.</summary>
    private readonly Queue<(string Chat, string Id)> _autoVoices = new();
    /// <summary>Those waiting, the one under way, and those given up on:
    /// not queued again.</summary>
    private readonly HashSet<(string Chat, string Id)> _autoKnown = new();
    /// <summary>Those that couldn't be downloaded for want of a connection:
    /// queued again with the next one.</summary>
    private readonly List<(string Chat, string Id)> _autoOffline = [];
    private bool _autoRunning;
    /// <summary>The one under way.</summary>
    private (string Chat, string Id)? _autoNow;
    /// <summary>Its bubble, when its Transcribe button was pressed meanwhile:
    /// it says how that went.</summary>
    private MessageItem? _autoAsked;
    private TaskCompletionSource<(string Path, string Why)>? _autoMedia;
    private (string Path, TaskCompletionSource<string> Wav)? _autoWav;

    /// <summary>Whether a chat's voice messages are written out: as chosen in
    /// its own menu, else as Settings says.</summary>
    private bool Transcribes(string chat) => _settings.TranscribedChats.Contains(chat)
        || (TranscribedAnyway(chat) && !_settings.UntranscribedChats.Contains(chat));

    /// <summary>What Settings says of a chat.</summary>
    private bool TranscribedAnyway(string chat) => chat != StatusChat && chat != _me && _settings.TranscribeIn switch
    {
        "all" => true,
        "people" => !chat.EndsWith("@g.us", StringComparison.Ordinal),
        _ => false,
    };

    /// <summary>The chat menus' line for it: says what it would do, as mute
    /// and pin do (a check mark would push every line's icon aside), with
    /// the mark of a voice message's own Transcribe button.</summary>
    private MenuFlyoutItem AutoTranscribeItem(ChatItem chat)
    {
        bool on = Transcribes(chat.Id);
        return MenuItem(on ? Strings.T("Stop transcribing") : Strings.T("Transcribe voice messages"), "\uE8D2",
            () => _ = SetAutoTranscribeAsync(chat.Id, chat.Name, !on));
    }

    /// <summary>A chat's own choice, kept only where it isn't what Settings says.</summary>
    private void ChooseTranscribed(string chat, bool on)
    {
        _settings.TranscribedChats.Remove(chat);
        _settings.UntranscribedChats.Remove(chat);
        if (on != TranscribedAnyway(chat))
        {
            (on ? _settings.TranscribedChats : _settings.UntranscribedChats).Add(chat);
        }
        _settings.Save();
    }

    private async Task SetAutoTranscribeAsync(string chat, string name, bool on)
    {
        ChooseTranscribed(chat, on);
        if (!on)
        {
            return;
        }
        if (!await ReadyToTranscribeAsync())
        {
            ChooseTranscribed(chat, false);
            return;
        }
        if (!Transcribes(chat))
        {
            return;
        }
        Toast(Strings.F($"Voice messages from {name} will be transcribed as they arrive."), ToastKind.Success);
        TranscribeShown();
    }

    /// <summary>Settings' own choice, for all chats at once.</summary>
    private async void TranscribeIn(string where)
    {
        string before = _settings.TranscribeIn;
        _settings.TranscribeIn = where;
        if (where.Length == 0)
        {
            return;
        }
        if (await ReadyToTranscribeAsync())
        {
            TranscribeShown();
        }
        else if (_settings.TranscribeIn == where)
        {
            _settings.TranscribeIn = before;
            _settings.Save();
        }
        // The languages are there now, or the choice is what it was.
        SettingsChanged();
    }

    /// <summary>The languages, downloaded the first time they are needed;
    /// false when they couldn't be.</summary>
    private async Task<bool> ReadyToTranscribeAsync()
    {
        if (VoiceTranscriber.IsReady)
        {
            return true;
        }
        Toast(Strings.T("Downloading the languages for transcription…"));
        try
        {
            await Task.Run(() => VoiceTranscriber.MakeReadyAsync(_ => { }));
            return true;
        }
        catch (Exception error)
        {
            CrashLog.Write("downloading the transcription languages", error);
            Toast(Strings.T("Download failed. Try again."), ToastKind.Error);
            return false;
        }
    }

    /// <summary>Those on screen now, too.</summary>
    private void TranscribeShown()
    {
        foreach (MessageItem message in AllChatMessages().Where(WantsTranscript).ToList())
        {
            DownloadSoon(message);
        }
    }

    /// <summary>A message that came: queued when it is one to write out.</summary>
    private void AutoTranscribeArrived(string chat, JsonElement json)
    {
        if (Transcribes(chat)
            && Speaks(json.GetProperty("kind").GetString() ?? "", json.GetProperty("file_name").GetString() ?? "")
            && !json.GetProperty("from_me").GetBoolean())
        {
            AutoTranscribe(chat, json.GetProperty("id").GetString() ?? "");
        }
    }

    /// <summary>Someone speaking to the chat: a voice message or a round
    /// video, not a song or a video sent as a file.</summary>
    private static bool Speaks(string kind, string fileName) =>
        kind == "ptv" || (kind == "audio" && fileName == "Voice message");

    /// <summary>One shown, received in such a chat and not written out yet.</summary>
    private bool WantsTranscript(MessageItem message) =>
        Speaks(message.Kind, message.FileName) && !message.FromMe
        && !message.VoiceTranscribing && message.VoiceTranscript.Length == 0
        && Transcribes(message.Chat)
        && !_autoKnown.Contains((message.Chat, message.Id))
        // Its languages removed since, nothing is fetched for it.
        && VoiceTranscriber.IsReady;

    private void AutoTranscribe(string chat, string id)
    {
        if (id.Length == 0 || !VoiceTranscriber.IsReady || !_autoKnown.Add((chat, id)))
        {
            return;
        }
        _autoVoices.Enqueue((chat, id));
        if (!_autoRunning)
        {
            _ = RunAutoTranscribeAsync();
        }
    }

    private async Task RunAutoTranscribeAsync()
    {
        _autoRunning = true;
        try
        {
            while (_autoVoices.TryDequeue(out (string Chat, string Id) voice))
            {
                // Turned off, asked for by hand, or its languages removed since.
                // (Written out and nothing said in it is kept too, as "".)
                if (!Transcribes(voice.Chat) || !VoiceTranscriber.IsReady
                    || _transcribing.ContainsKey(voice) || VoiceTranscriber.GetCached(voice.Chat, voice.Id) is not null)
                {
                    _autoKnown.Remove(voice);
                    continue;
                }
                _autoNow = voice;
                string? text = null;
                try
                {
                    text = await AutoTranscriptAsync(voice.Chat, voice.Id);
                }
                catch (Exception error)
                {
                    CrashLog.Write("transcribing a voice message by itself", error);
                }
                _autoNow = null;
                MessageItem? asked = _autoAsked;
                _autoAsked = null;
                // Logged out meanwhile: nothing of it is kept.
                if (text is not null && _autoKnown.Remove(voice))
                {
                    VoiceTranscriber.SaveCached(voice.Chat, voice.Id, text);
                    if (text.Length > 0)
                    {
                        ShowAutoTranscript(voice.Chat, voice.Id, text);
                    }
                }
                if (asked is { VoiceTranscribing: true })
                {
                    asked.CompleteVoiceTranscript(
                        text is null ? Strings.T("Couldn't transcribe voice message.")
                            : text.Length > 0 ? text : Strings.T("(No speech detected)"),
                        animateWords: text is { Length: > 0 });
                }
            }
        }
        finally
        {
            _autoRunning = false;
        }
    }

    /// <summary>What a voice message says: its file fetched when it isn't
    /// here, made into the WAV the model reads. Null when that can't be.</summary>
    private async Task<string?> AutoTranscriptAsync(string chat, string id)
    {
        var media = new TaskCompletionSource<(string Path, string Why)>(TaskCreationOptions.RunContinuationsAsynchronously);
        _autoMedia = media;
        (string path, string why) = ("", "offline");
        Engine.GetMedia(chat, id, auto: true);
        try
        {
            (path, why) = await media.Task.WaitAsync(TimeSpan.FromMinutes(2));
        }
        catch (TimeoutException)
        {
        }
        _autoMedia = null;
        if (path.Length == 0 || !File.Exists(path))
        {
            if (why == "offline")
            {
                _autoOffline.Add((chat, id));
            }
            return null;
        }

        if (VideoSound.IsVideo(path))
        {
            string? sound = await VideoSound.SpeechAsync(path);
            if (sound is not { Length: > 0 })
            {
                // Without a sound nothing is said.
                return sound;
            }
            try
            {
                return await VoiceTranscriber.TranscribeWavAsync(sound, _ => { });
            }
            finally
            {
                TryDelete(sound);
            }
        }
        string wav = Path.ChangeExtension(path, ".play.wav");
        bool made = !File.Exists(wav);
        if (made)
        {
            var decoded = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _autoWav = (path, decoded);
            Engine.VoiceAudio(path);
            try
            {
                wav = await decoded.Task.WaitAsync(TimeSpan.FromMinutes(2));
            }
            finally
            {
                _autoWav = null;
            }
            if (wav.Length == 0)
            {
                return null;
            }
        }
        try
        {
            return await VoiceTranscriber.TranscribeWavAsync(wav, _ => { });
        }
        finally
        {
            // Six megabytes a minute: not left for each one that comes. One
            // played meanwhile keeps it.
            if (made && !(_voiceFor is MessageItem playing && playing.Chat == chat && playing.Id == id))
            {
                try
                {
                    File.Delete(wav);
                }
                catch (Exception)
                {
                    // In use: it goes with its message.
                }
            }
        }
    }

    /// <summary>The transcript under its bubble, in the open chat and in one
    /// kept in memory; elsewhere it is found when the chat opens.</summary>
    private void ShowAutoTranscript(string chat, string id, string text)
    {
        foreach (MessageItem message in AllChatMessages().Where(item => item.Chat == chat && item.Id == id).ToList())
        {
            message.CompleteVoiceTranscript(text, animateWords: true);
        }
        if (_keptChats.TryGetValue(chat, out KeptChat? kept))
        {
            foreach (MessageItem message in kept.Messages.Where(item => item.Id == id && item.VoiceTranscript.Length == 0))
            {
                message.CompleteVoiceTranscript(text, animateWords: false);
            }
        }
    }

    private void AutoTranscribeMedia(string chat, string id, string path, string why)
    {
        if (_autoNow == (chat, id))
        {
            _autoMedia?.TrySetResult((path, why));
        }
    }

    private void AutoTranscribeWav(string path, string wav)
    {
        if (_autoWav is (string waiting, TaskCompletionSource<string> decoded) && waiting == path)
        {
            decoded.TrySetResult(wav);
        }
    }

    /// <summary>Connected again: those that waited for it.</summary>
    private void RetryAutoTranscribe()
    {
        (string Chat, string Id)[] waited = _autoOffline.ToArray();
        _autoOffline.Clear();
        foreach ((string chat, string id) in waited)
        {
            _autoKnown.Remove((chat, id));
            AutoTranscribe(chat, id);
        }
    }

    private void ClearAutoTranscribeOnLogout()
    {
        _autoVoices.Clear();
        _autoKnown.Clear();
        _autoOffline.Clear();
    }
}
