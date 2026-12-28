using Microsoft.UI.Xaml;

namespace WinZap;

/// <summary>
/// A voice message belongs to the chat it was begun in. When that one is left,
/// WinZap is locked or its window goes, the microphone stops and what was said
/// waits there, paused, till the chat is open again.
/// </summary>
public sealed partial class MainWindow
{
    private sealed record HeldRecording(List<string> Segments, string Path, string Preview, TimeSpan Length, bool ViewOnce, double[] Heard);

    private readonly Dictionary<string, HeldRecording> _heldRecordings = [];

    /// <summary>The chat what is being recorded is for.</summary>
    private string _recordChat = "";

    /// <summary>Bumped when all recordings are discarded on logout or quit.</summary>
    private int _recordingsGen;

    /// <summary>Puts what is being recorded by. The text box is there again at
    /// once; the file is whole a moment later.</summary>
    private async void HoldRecording()
    {
        if (!_recordingActive)
        {
            return;
        }
        _recordingActive = false;
        int gen = _recordingsGen;
        string chat = _recordChat;
        TimeSpan length = Recorded;
        bool viewOnce = _recordViewOnce.IsChecked == true;
        double[] heard = _recordWave.Heard;
        StopOurTyping();
        StopRecordPreview();
        _recordTimer?.Stop();
        PulseRecordDot(false);
        _recordBar.Visibility = Visibility.Collapsed;
        ShowBehindRecording();
        try
        {
            while (_recordStarting)
            {
                await Task.Delay(20);
            }
            // Till this is put by, no other is begun.
            _recordStarting = true;
            await StopCaptureSegmentAsync();
            string preview = _recordPreviewPath;
            List<string> segments = [.. _recordSegments];
            _recordSegments.Clear();
            _recordCurrentSegment = "";
            if (gen != _recordingsGen)
            {
                foreach (string file in segments)
                {
                    TryDelete(file);
                }
                TryDelete(preview);
                return;
            }
            await Task.Run(() => MergeWavSegments(segments, preview));
            if (gen != _recordingsGen)
            {
                foreach (string file in segments)
                {
                    TryDelete(file);
                }
                TryDelete(preview);
                return;
            }
            _heldRecordings[chat] = new HeldRecording(segments, _recordPath, preview, length, viewOnce, heard);
        }
        catch (Exception error)
        {
            CrashLog.Write("putting a recording by", error);
        }
        finally
        {
            _recordStarting = false;
        }
        TakeRecording();
    }

    /// <summary>The open chat's recording, if one waits there: in the bar,
    /// paused, to be gone on with, listened to or sent.</summary>
    private void TakeRecording()
    {
        if (_open is null || _locked || WindowHidden || _recordingActive || _recordStarting || !_heldRecordings.Remove(_open.Id, out HeldRecording? held))
        {
            return;
        }
        _recordChat = _open.Id;
        _recordSegments.Clear();
        _recordSegments.AddRange(held.Segments);
        _recordCurrentSegment = "";
        _recordPath = held.Path;
        _recordPreviewPath = held.Preview;
        _recordingActive = true;
        _recordPaused = true;
        _recordPausedFor = TimeSpan.Zero;
        _recordPausedAt = DateTime.UtcNow;
        _recordStarted = _recordPausedAt.Value - held.Length;
        FluentIcons.Put(_recordPauseGlyph, FluentIcons.Mic);
        _recordViewOnce.IsChecked = held.ViewOnce;
        _recordWave.Clear();
        _recordWave.Heard = held.Heard;
        _recordWave.Paused = true;
        ShowRecordBar();
        PulseRecordDot(false);
        _recordPreviewBtn.Visibility = File.Exists(held.Preview) ? Visibility.Visible : Visibility.Collapsed;
        RecordTick(null, EventArgs.Empty);
    }

    /// <summary>WinZap ends, or its account goes: nothing waits any more.</summary>
    private void DropRecordings()
    {
        _recordingsGen++;
        if (_recordingActive)
        {
            _ = StopRecordingAsync(send: false);
        }
        foreach (HeldRecording held in _heldRecordings.Values)
        {
            foreach (string file in held.Segments)
            {
                TryDelete(file);
            }
            TryDelete(held.Preview);
        }
        _heldRecordings.Clear();
    }
}
