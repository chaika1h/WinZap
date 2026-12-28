using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.System;

namespace WinZap;

/// <summary>The send screen's videos: played where they are, cut on the
/// strip of their frames, silenced, turned, or made a GIF; and what plays a
/// sound file too.</summary>
public sealed partial class MainWindow
{
    private sealed partial class SendScreen
    {
        private readonly SendFrame _film = new();
        private readonly Canvas _filmLayer = new();
        private readonly Grid _upright = new() { RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5) };
        private readonly CompositeTransform _filmTurn = new();
        /// <summary>The video's own size, as it was filmed.</summary>
        private (double Wide, double High) _filmSize = (1, 1);
        private readonly Image _poster = new() { Stretch = Stretch.Uniform };
        private readonly MediaPlayer _player = new() { AutoPlay = false };
        private MediaPlayerElement _screen = null!;
        private Seeker _seek = null!;

        private Grid _filmRow = null!;
        private FilmTrim _trim = null!;
        private Button _play = null!;
        private Microsoft.UI.Xaml.Shapes.Path _playShape = null!;
        private StackPanel _filmWords = null!;
        private TextBlock _filmTime = null!, _filmBytes = null!;
        private int _videoTools;
        private SendTool _sound = null!, _gif = null!, _onceVideo = null!, _rotateVideo = null!;

        /// <summary>What the player has: a file, once opened, and where it is
        /// to go then.</summary>
        private string _loaded = "";
        private MediaSource? _source;
        private bool _opened, _playing;
        private double? _whenOpened;
        /// <summary>The moment it was last sent to.</summary>
        private double _moment;
        private DispatcherTimer _tick = null!;

        private readonly CancellationTokenSource _noFrames = new();
        private readonly Dictionary<string, Task<List<BitmapImage>>> _frames = new(StringComparer.OrdinalIgnoreCase);
        private MediaDraft? _framesOf;

        private void BuildVideo()
        {
            _player.CommandManager.IsEnabled = false;
            _seek = new Seeker(_player);
            _screen = new MediaPlayerElement
            {
                AreTransportControlsEnabled = false,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            _screen.SetMediaPlayer(_player);
            _upright.RenderTransform = _filmTurn;
            // Its first frame lies over the player until that has drawn one
            // itself (Uncover): before it has, there is nothing there, not
            // even what is under it.
            _upright.Children.Add(_screen);
            _upright.Children.Add(_poster);
            _filmLayer.Children.Add(_upright);
            var click = new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            Cursors.Clickable(click);
            click.Tapped += (_, _) =>
            {
                TakeKeys();
                PlayOrPause();
            };
            _film.Inside.Background = new SolidColorBrush(Microsoft.UI.Colors.Black);
            _film.Inside.Children.Add(_filmLayer);
            _film.Inside.Children.Add(click);
            _film.Placed += PlaceFilm;

            _play = InfoPieces.Quiet(FluentIcons.Make(FluentIcons.Play, 18, 20, null, out _playShape), 36, Strings.T("Play"), () =>
            {
                TakeKeys();
                PlayOrPause();
            });
            _play.Width = 36;
            _play.CornerRadius = new CornerRadius(18);
            _trim = new FilmTrim();
            _trim.Taken += Pause;
            _trim.Seek += ToMoment;
            _trim.Changed += () =>
            {
                if (Item is { Kind: "video" } item)
                {
                    (item.TrimStart, item.TrimEnd) = (_trim.Start, _trim.End);
                    SyncFilmWords(item);
                }
            };
            _filmTime = InfoPieces.Words("", 12.5);
            _filmBytes = InfoPieces.Words("", 12.5, second: true);
            _filmWords = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _filmTime, _filmBytes } };
            ToolTipService.SetToolTip(_filmWords, Strings.T("Drag the handles to trim. Keys: Space play, ←/→ step, I/O set start/end"));
            _filmRow = new Grid { MaxWidth = 720, ColumnSpacing = 10, RowSpacing = 6, Margin = new Thickness(16, 0, 16, 12), Children = { _play, _trim.View, _filmWords } };
            _filmRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _filmRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _filmRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _filmRow.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _filmRow.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(_trim.View, 1);

            _sound = new SendTool(FluentIcons.Speaker, Strings.T("With sound"), Strings.T("Mute audio"), () => ChangeVideo(item => item.Muted = !item.Muted));
            _gif = new SendTool(FluentIcons.Gif, Strings.T("GIF"), Strings.T("Send as a silent looping GIF (up to 6 s)"), () => ChangeVideo(item =>
            {
                item.AsGif = !item.AsGif;
                if (item.AsGif)
                {
                    // Its beginning stays, the end comes nearer.
                    item.TrimEnd = Math.Min(item.TrimEnd, item.TrimStart + VideoEditor.MaxGifSeconds);
                }
            }));
            _onceVideo = OnceTool();
            _rotateVideo = RotateTool();
            _videoTools = _bar.Add(new object?[] { _sound, _gif, _rotateVideo, null, _onceVideo });

            _player.MediaOpened += (_, _) => _window.DispatcherQueue.TryEnqueue(Opened);
            _player.MediaEnded += (_, _) => _window.DispatcherQueue.TryEnqueue(AtItsEnd);
            _player.MediaFailed += (_, _) => _window.DispatcherQueue.TryEnqueue(() =>
            {
                if (_closed || Item is not { } item || _loaded.Length == 0)
                {
                    return;
                }
                // Let go of, so that Play tries it again.
                ReleasePlayer();
                if (item.IsSound)
                {
                    _window.Toast(Strings.T("This file can't be played here."), ToastKind.Info);
                }
            });
            _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _tick.Tick += (_, _) => Tick();
        }

        /// <summary>The times beside the strip, or in a narrow window under it.</summary>
        private void FitFilm(bool narrow)
        {
            Grid.SetRow(_filmWords, narrow ? 1 : 0);
            Grid.SetColumn(_filmWords, narrow ? 0 : 2);
            Grid.SetColumnSpan(_filmWords, narrow ? 3 : 1);
            _filmWords.Orientation = narrow ? Orientation.Horizontal : Orientation.Vertical;
            _filmWords.Spacing = narrow ? 8 : 0;
            _filmWords.MinWidth = narrow ? 0 : 108;
            _filmWords.HorizontalAlignment = narrow ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        }

        // --- a video on the page --------------------------------------------------------

        private FrameworkElement ShowVideo(MediaDraft item)
        {
            bool sideways = item.Rotation / 90 % 2 != 0;
            _filmTurn.Rotation = item.Rotation;
            _filmSize = (Math.Max(1, item.OriginalWidth), Math.Max(1, item.OriginalHeight));
            _poster.Source = item.OriginalPreview;
            _film.Shape(sideways ? item.OriginalHeight : item.OriginalWidth, sideways ? item.OriginalWidth : item.OriginalHeight);
            bool cut = item.CanCut;
            _trim.Put(item.OriginalDurationSeconds, item.TrimStart, item.TrimEnd, item.AsGif ? VideoEditor.MaxGifSeconds : double.PositiveInfinity, cut);
            if (!_settling && item.SourceFile is StorageFile file)
            {
                if (_changing)
                {
                    LoadSoon(item, file.Path);
                }
                else
                {
                    Load(file.Path, item.TrimStart);
                }
                if (cut && !ReferenceEquals(_framesOf, item))
                {
                    _framesOf = item;
                    _trim.Fill(FramesOf(file), item.OriginalPreview);
                }
            }
            _player.IsMuted = item.Muted || item.AsGif;
            SyncFilmWords(item);
            return _film.View;
        }

        /// <summary>The video in the middle of what it fills once it is
        /// turned. Its own size is that of the video as it was filmed, however
        /// it is turned, and only drawn turned and smaller: its surface takes a
        /// few frames to be made in another size, and till then the video
        /// stood in a corner of its frame.</summary>
        private void PlaceFilm()
        {
            (double wide, double high) = _film.Fit(_filmSize.Wide, _filmSize.High);
            bool sideways = _filmTurn.Rotation / 90 % 2 != 0;
            (_upright.Width, _upright.Height) = (wide, high);
            _filmTurn.ScaleX = (sideways ? _film.Height : _film.Width) / wide;
            _filmTurn.ScaleY = (sideways ? _film.Width : _film.Height) / high;
            Canvas.SetLeft(_upright, (_film.Width - wide) / 2);
            Canvas.SetTop(_upright, (_film.Height - high) / 2);
        }

        private int VideoTools(MediaDraft item)
        {
            bool silent = item.Muted || item.AsGif, cut = item.CanCut;
            _sound.Set(silent);
            _sound.Words = Strings.T(silent ? "Silent" : "With sound");
            _sound.Icon = silent ? FluentIcons.SpeakerOff : FluentIcons.Speaker;
            _sound.Tip = Strings.T(silent ? "Send with sound" : "Mute audio");
            _sound.Allow(cut && !item.AsGif, item.AsGif ? Strings.T("A GIF is sent without sound") : null);
            _gif.Set(item.AsGif);
            _onceVideo.Set(item.ViewOnce);
            // WhatsApp has no GIF that opens once: each waits for the other.
            _gif.Allow(cut && !item.ViewOnce, item.ViewOnce ? Strings.T("A GIF can't be sent as view once") : null);
            _onceVideo.Allow(!item.AsGif, Strings.T("A GIF can't be sent as view once"));
            _rotateVideo.Allow(cut);
            return _videoTools;
        }

        private void ChangeVideo(Action<MediaDraft> change)
        {
            if (Item is { Kind: "video" } item)
            {
                double at = _trim.At;
                change(item);
                ShowVideo(item);
                if (_trim.At != at)
                {
                    // Where it was isn't sent any more.
                    ToMoment(_trim.At);
                }
                Sync();
            }
        }

        private void SyncFilmWords(MediaDraft item)
        {
            bool cut = item.IsCut;
            _filmTime.Text = cut
                ? $"{Format.Duration((long)item.TrimStart)} – {Format.Duration((long)Math.Round(item.TrimEnd))}"
                : $"{Format.Duration((long)_trim.At)} / {Format.Duration((long)Math.Round(item.OriginalDurationSeconds))}";
            double taken = item.TrimEnd - item.TrimStart;
            string size = item.VideoTouched
                ? "~" + Format.Size(VideoEditor.EstimateRenderedBytes(
                    item.OriginalFileSize, item.OriginalDurationSeconds, taken, item.OriginalWidth, item.OriginalHeight, item.Muted, item.AsGif))
                : Format.Size(item.OriginalFileSize);
            _filmBytes.Text = cut ? $"{Strings.F($"{taken:0.0} s")} · {size}" : size;
        }

        /// <summary>A video's strip of frames: made once, and kept while the
        /// page is open.</summary>
        private Task<List<BitmapImage>> FramesOf(StorageFile file)
        {
            if (!_frames.TryGetValue(file.Path, out Task<List<BitmapImage>>? frames) || frames.IsFaulted || frames.IsCanceled)
            {
                _frames[file.Path] = frames = ReadFramesAsync(file);
            }
            return frames;
        }

        /// <summary>Read once more when it didn't work, or gave none: the
        /// player opens the same file at the same moment.</summary>
        private async Task<List<BitmapImage>> ReadFramesAsync(StorageFile file)
        {
            try
            {
                if (await VideoEditor.ExtractFilmstripAsync(file, frameCount: 10, frameWidth: 160, _noFrames.Token) is { Count: > 0 } frames)
                {
                    return frames;
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                CrashLog.Write("reading a video's strip of frames", error);
            }
            await Task.Delay(700, _noFrames.Token);
            return await VideoEditor.ExtractFilmstripAsync(file, frameCount: 10, frameWidth: 160, _noFrames.Token);
        }

        // --- playing it ----------------------------------------------------------------------

        /// <summary>A video come to from another file: its player is made
        /// ready once it has slid in, over which that stumbled.</summary>
        private async void LoadSoon(MediaDraft item, string path)
        {
            await Task.Delay(Motion.Slow + 50);
            if (!_closed && ReferenceEquals(Item, item) && _loaded.Length == 0)
            {
                Load(path, _whenOpened ?? item.TrimStart);
            }
        }

        /// <summary>The picture over the player goes once the player has
        /// drawn its own first frame. Nothing says when that is: a moment
        /// after it is where it was sent.</summary>
        private async void Uncover(string path)
        {
            for (int waits = 0; waits < 12 && _seek.Busy; waits++)
            {
                await Task.Delay(50);
            }
            await Task.Delay(250);
            if (!_closed && path == _loaded && _opened)
            {
                Motion.Fade(_poster, 0, Motion.Normal, Motion.EasyEase);
            }
        }

        private void Load(string path, double from)
        {
            if (string.Equals(_loaded, path, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            ReleasePlayer();
            try
            {
                _whenOpened = from;
                // The speakers chosen in Settings, as they are now.
                _window.OnSpeaker(_player);
                _source = MediaSource.CreateFromUri(new Uri(path));
                _player.Source = _source;
                _loaded = path;
            }
            catch (Exception)
            {
                ReleasePlayer();
            }
        }

        private void Opened()
        {
            if (_loaded.Length == 0 || _closed)
            {
                return;
            }
            _opened = true;
            if (_whenOpened is double from)
            {
                _whenOpened = null;
                if (from > 0)
                {
                    ToMoment(from);
                }
            }
            if (Item is { Kind: "video" })
            {
                Uncover(_loaded);
            }
            SyncListen();
        }

        private void ReleasePlayer()
        {
            _playing = _opened = false;
            _whenOpened = null;
            _tick.Stop();
            _seek.Forget();
            Motion.Cancel(_poster);
            _poster.Opacity = 1;
            try
            {
                _player.Pause();
                _player.Source = null;
            }
            catch (Exception)
            {
            }
            _source?.Dispose();
            _source = null;
            _loaded = "";
            _framesOf = null;
            _trim.To(0);
            SyncPlay();
        }

        private void CloseVideo()
        {
            _noFrames.Cancel();
            ReleasePlayer();
            _screen.SetMediaPlayer(null);
            _player.Dispose();
        }

        /// <summary>The video was clicked: Space and the arrows are its now,
        /// unless a caption is being written.</summary>
        private void TakeKeys()
        {
            if (_caption.Text.Length == 0)
            {
                _roomHost.Focus(FocusState.Pointer);
            }
        }

        private void PlayOrPause()
        {
            if (_sending || Item is not MediaDraft item)
            {
                return;
            }
            if (_playing)
            {
                Pause();
                return;
            }
            if (item.SourceFile is StorageFile file && _loaded.Length == 0)
            {
                Load(file.Path, item.Kind == "video" ? item.TrimStart : 0);
            }
            if (_loaded.Length == 0)
            {
                return;
            }
            try
            {
                double at = _player.PlaybackSession.Position.TotalSeconds;
                double from = item.Kind == "video" ? item.TrimStart : 0;
                double to = item.Kind == "video" ? item.TrimEnd : _player.PlaybackSession.Length().TotalSeconds;
                if (at < from - 0.05 || (to > 0 && at >= to - 0.08))
                {
                    ToMoment(from);
                }
                _player.IsMuted = item.Kind == "video" && (item.Muted || item.AsGif);
                _player.Play();
                _playing = true;
                _tick.Start();
            }
            catch (Exception)
            {
                _playing = false;
            }
            SyncPlay();
        }

        private void Pause()
        {
            if (!_playing)
            {
                return;
            }
            _playing = false;
            _tick.Stop();
            try
            {
                _player.Pause();
            }
            catch (Exception)
            {
            }
            SyncPlay();
        }

        private void ToMoment(double seconds)
        {
            _moment = seconds;
            _trim.To(seconds);
            if (_opened)
            {
                // Its very end has no picture any more.
                double last = _player.PlaybackSession.Length().TotalSeconds - 0.05;
                _seek.To(last > 0 ? Math.Min(seconds, last) : seconds);
            }
            else
            {
                _whenOpened = seconds;
            }
            if (Item is { Kind: "video" } item)
            {
                SyncFilmWords(item);
            }
            SyncListen();
        }

        private void Tick()
        {
            if (!_playing || _seek.Busy || _trim.Held || Item is not MediaDraft item)
            {
                return;
            }
            double at = _player.PlaybackSession.Position.TotalSeconds;
            if (item.Kind != "video")
            {
                SyncListen();
            }
            else if (at >= item.TrimEnd - 0.03)
            {
                AtItsEnd();
            }
            else
            {
                _trim.To(Math.Max(at, item.TrimStart));
                SyncFilmWords(item);
            }
        }

        /// <summary>A GIF goes round; anything else stops, ready to be played
        /// from its beginning.</summary>
        private void AtItsEnd()
        {
            if (_closed || !_playing || Item is not MediaDraft item)
            {
                return;
            }
            if (!item.AsGif)
            {
                Pause();
            }
            ToMoment(item.Kind == "video" ? item.TrimStart : 0);
            if (_playing)
            {
                _player.Play();
            }
        }

        private void SyncPlay()
        {
            string name = Strings.T(_playing ? "Pause" : "Play");
            _playShape.Data = ShapeOf(_playing ? FluentIcons.Pause : FluentIcons.Play);
            AutomationProperties.SetName(_play, name);
            ToolTipService.SetToolTip(_play, name);
            SyncListen();
        }

        /// <summary>The arrows go a tenth of a second along (with Shift, one),
        /// Home and End to what is sent of it; I and O make where it is its
        /// beginning or its end.</summary>
        private bool VideoKey(MediaDraft item, VirtualKey key, bool shift)
        {
            if (!item.CanCut || (key is VirtualKey.Left or VirtualKey.Right && _trim.GripHasKeys))
            {
                return false;
            }
            double step = shift ? 1 : 0.1;
            switch (key)
            {
                case VirtualKey.Left:
                    Pause();
                    _trim.Step(_trim.At - step);
                    return true;
                case VirtualKey.Right:
                    Pause();
                    _trim.Step(_trim.At + step);
                    return true;
                case VirtualKey.Home:
                    Pause();
                    _trim.Step(_trim.Start);
                    return true;
                case VirtualKey.End:
                    Pause();
                    _trim.Step(_trim.End);
                    return true;
                case VirtualKey.I:
                    Pause();
                    _trim.StartHere();
                    return true;
                case VirtualKey.O:
                    Pause();
                    _trim.EndHere();
                    return true;
                default:
                    return false;
            }
        }

        // --- the file that is sent -------------------------------------------------------------

        /// <summary>A video made as it is to be sent. False when it can't be
        /// made, or was stopped.</summary>
        private async Task<bool> RenderAsync(MediaDraft item, CancellationToken stop)
        {
            if (item.SourceFile is null)
            {
                return false;
            }
            (double Start, double End, bool Muted, bool AsGif, int Rotation) wanted = item.WantedVideo;
            void Say(double percent)
            {
                _progress = Strings.F($"Processing video… {(int)Math.Round(percent)}%");
                if (_sending && !_closed)
                {
                    _meta.Text = _progress;
                }
            }
            Say(0);
            try
            {
                RenderedVideo? made = await VideoEditor.RenderAsync(
                    item.SourceFile, App.Outbox, wanted.Start, wanted.End, wanted.Muted, wanted.AsGif, wanted.Rotation,
                    percent => _window.DispatcherQueue.TryEnqueue(() => Say(percent)), stop);
                if (made is null || _closed)
                {
                    if (made is not null)
                    {
                        TryDelete(made.Path);
                    }
                    return false;
                }
                item.UseVideo(made, wanted);
                return true;
            }
            catch (Exception) when (stop.IsCancellationRequested || _closed)
            {
                // Stopped (which may come as an error of Windows' own).
                return false;
            }
            catch (Exception error)
            {
                CrashLog.Write("applying video edits", error);
                _window.Toast(Strings.T("Couldn't process the video."), ToastKind.Error);
                return false;
            }
        }
    }
}
