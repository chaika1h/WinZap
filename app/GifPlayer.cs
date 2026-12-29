using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace WinZap;

/// <summary>
/// A GIF in its bubble, as WhatsApp's: WhatsApp sends one as a short video
/// to loop, and it plays there by itself, silent, over its preview, while
/// the bubble is on screen. Set on a panel over the picture in the bubble's
/// template (local:GifPlayer.Message); it fetches the file the first time,
/// shows "GIF" on the preview until it plays, stands still while its bubble
/// is scrolled out of view (the list keeps rows made well past the screen),
/// and lets the player go with its row. A few play at once at most.
/// </summary>
public sealed partial class GifPlayer : DependencyObject
{
    public static bool AutoDownloadEnabled { get; set; } = true;

    public static readonly DependencyProperty MessageProperty = DependencyProperty.RegisterAttached(
        "Message", typeof(MessageItem), typeof(GifPlayer), new PropertyMetadata(null, OnMessageChanged));

    public static MessageItem? GetMessage(DependencyObject element) => (MessageItem?)element.GetValue(MessageProperty);

    public static void SetMessage(DependencyObject element, MessageItem? value) => element.SetValue(MessageProperty, value);

    /// <summary>What a panel holds while it plays, or watches for the file.</summary>
    private sealed class Playing(Panel host)
    {
        public Panel Host { get; } = host;
        public GifFrames? Frames;
        public MediaPlayer? Player;
        /// <summary>What it has open: a player let go of keeps the file open
        /// till this is too.</summary>
        public MediaSource? Source;
        public TypedEventHandler<MediaPlaybackSession, object>? StateHandler;
        /// <summary>Its player goes; false while it stands still.</summary>
        public bool Moves;
        /// <summary>A viewport check is already queued outside layout.</summary>
        public bool ViewQueued;
        public FrameworkElement? Element;
        public MessageItem? Watched;
        public PropertyChangedEventHandler? Handler;
    }

    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(object), typeof(GifPlayer), new PropertyMetadata(null));

    private static readonly DependencyProperty HookedProperty = DependencyProperty.RegisterAttached(
        "Hooked", typeof(object), typeof(GifPlayer), new PropertyMetadata(null));

    /// <summary>The part of the panel last in view (a boxed Rect, in its own space).</summary>
    private static readonly DependencyProperty ViewProperty = DependencyProperty.RegisterAttached(
        "View", typeof(object), typeof(GifPlayer), new PropertyMetadata(null));

    /// <summary>Players at once: more GIFs on screen keep their preview.</summary>
    private const int MostPlaying = 4;
    private static bool s_paused;
    /// <summary>The panels with a player, playing or standing still.</summary>
    private static readonly HashSet<Playing> Active = new();
    /// <summary>GIFs in view that found every player taken.</summary>
    private static readonly HashSet<Panel> Waiting = new();

    /// <summary>A GIF scrolled out of view keeps its player this long, to go on
    /// at once should it come back. No longer: each has threads, decoders and
    /// some 15 MB of its own.</summary>
    private static readonly TimeSpan UnseenFor = TimeSpan.FromSeconds(8);
    private static DispatcherTimer? s_unseen;

    /// <summary>How many have a player now.</summary>
    public static int Open => Active.Count;

    /// <summary>Every player let go of: the chat is closed. A GIF that comes
    /// into view again gets another.</summary>
    public static void LetGo()
    {
        s_unseen?.Stop();
        Waiting.Clear();
        foreach (Playing state in Active.ToList())
        {
            Release(state);
        }
    }

    private static void LetGoUnseenSoon()
    {
        if (s_unseen is null)
        {
            s_unseen = new DispatcherTimer { Interval = UnseenFor };
            s_unseen.Tick += (_, _) =>
            {
                s_unseen.Stop();
                foreach (Playing state in Active.Where(state => !InView(state.Host)).ToList())
                {
                    Release(state);
                }
            };
        }
        s_unseen.Stop();
        s_unseen.Start();
    }

    /// <summary>Pause all chat GIF playback while nobody sees the chat (the
    /// window unfocused, minimized or in the tray, another section or a
    /// viewer over it) so Media Foundation and Win2D sit completely idle.</summary>
    public static void SetPaused(bool paused)
    {
        if (s_paused == paused)
        {
            return;
        }
        s_paused = paused;
        foreach (Playing state in Active)
        {
            PlayIfSeen(state);
        }
    }

    /// <summary>Its player goes while the chat is seen and it is in view, and
    /// stands still otherwise.</summary>
    private static void PlayIfSeen(Playing state)
    {
        bool play = !s_paused && InView(state.Host);
        if (state.Moves == play)
        {
            return;
        }
        state.Moves = play;
        if (play)
        {
            state.Frames?.Play();
        }
        else
        {
            state.Frames?.Pause();
        }
        try
        {
            if (play)
            {
                state.Player?.Play();
            }
            else
            {
                state.Player?.Pause();
            }
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Some of it is on screen, by the last view it was told of.</summary>
    private static bool InView(Panel host) =>
        host.GetValue(ViewProperty) is Rect { IsEmpty: false } view
        && Math.Min(view.X + view.Width, host.ActualWidth) > Math.Max(view.X, 0)
        && Math.Min(view.Y + view.Height, host.ActualHeight) > Math.Max(view.Y, 0);

    /// <summary>Viewport and size events run inside XAML's layout pass: defer
    /// player start/stop and child-tree changes outside layout.</summary>
    private static void QueueView(Panel host)
    {
        Playing state = StateOf(host);
        if (state.ViewQueued)
        {
            return;
        }
        state.ViewQueued = true;
        if (!host.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            state.ViewQueued = false;
            ViewMoved(host);
        }))
        {
            state.ViewQueued = false;
        }
    }

    /// <summary>Scrolled into view or out of it (or given its size).</summary>
    private static void ViewMoved(Panel host)
    {
        if (!host.IsLoaded || GetMessage(host) is not MessageItem { IsGif: true })
        {
            return;
        }
        if (host.GetValue(StateProperty) is Playing state && Active.Contains(state))
        {
            PlayIfSeen(state);
            if (!InView(host))
            {
                GiveTurn(host);
                LetGoUnseenSoon();
            }
        }
        else if (InView(host))
        {
            Play(host);
        }
        else
        {
            Waiting.Remove(host);
        }
    }

    /// <summary>A player may be free: a GIF in view without one plays. Not
    /// within the layout that freed it.</summary>
    private static void GiveTurn(Panel from)
    {
        if (Waiting.Count == 0)
        {
            return;
        }
        from.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            foreach (Panel host in Waiting.ToList())
            {
                Play(host);
            }
        });
    }

    /// <summary>GIFs whose file was asked for, so it is asked once.</summary>
    private static readonly HashSet<(string, string)> Asked = new();

    /// <summary>Forgets every GIF fetch request (on logout).</summary>
    public static void ForgetAsked() => Asked.Clear();

    /// <summary>Forgets one GIF fetch request (after failure) so it can retry later.</summary>
    public static void ForgetAsked(string chat, string id) => Asked.Remove((chat, id));

    private static void OnMessageChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not Panel host)
        {
            return;
        }
        Stop(host);
        if (args.NewValue is not MessageItem { IsGif: true })
        {
            return;
        }
        if (host.GetValue(HookedProperty) is not true)
        {
            host.SetValue(HookedProperty, true);
            host.Loaded += (_, _) => Start(host);
            host.Unloaded += (_, _) => Stop(host);
            host.EffectiveViewportChanged += (_, view) =>
            {
                host.SetValue(ViewProperty, view.EffectiveViewport);
                QueueView(host);
            };
            host.SizeChanged += (_, _) => QueueView(host);
        }
        if (host.IsLoaded)
        {
            Start(host);
        }
    }

    private static Playing StateOf(Panel host)
    {
        if (host.GetValue(StateProperty) is not Playing state)
        {
            state = new Playing(host);
            host.SetValue(StateProperty, state);
        }
        return state;
    }

    /// <summary>Its badge, and its file asked for; then it plays once in view.</summary>
    private static void Start(Panel host)
    {
        if (GetMessage(host) is not MessageItem { IsGif: true } message)
        {
            return;
        }
        Playing state = StateOf(host);
        if (Active.Contains(state))
        {
            return;
        }
        if (host.Children.Count == 0)
        {
            host.Children.Add(Badge());
        }
        string path = message.MediaPath;
        if (path.Length == 0 || !File.Exists(path))
        {
            // Not here yet: fetched once (GIFs are small), played when it comes.
            if (state.Watched is null)
            {
                state.Watched = message;
                state.Handler = (_, change) =>
                {
                    if (change.PropertyName == nameof(MessageItem.MediaPath) && ReferenceEquals(GetMessage(host), message))
                    {
                        host.DispatcherQueue.TryEnqueue(() => Start(host));
                    }
                };
                message.PropertyChanged += state.Handler;
            }
            if (AutoDownloadEnabled && Asked.Add((message.Chat, message.Id)))
            {
                message.IsDownloading = true;
                Engine.GetMedia(message.Chat, message.Id);
            }
            return;
        }
        // A reused row that stays where it was gets no new view: once laid
        // out, its last one says whether this GIF is on screen.
        QueueView(host);
    }

    /// <summary>In view: its player made (one standing still out of view
    /// makes way), or its turn waited for.</summary>
    private static void Play(Panel host)
    {
        if (!host.IsLoaded || GetMessage(host) is not MessageItem { IsGif: true } message || !InView(host))
        {
            Waiting.Remove(host);
            return;
        }
        Playing state = StateOf(host);
        string path = message.MediaPath;
        if (Active.Contains(state) || path.Length == 0 || !File.Exists(path))
        {
            Waiting.Remove(host);
            return;
        }
        if (host.Children.Count == 0)
        {
            // Its player had made way for another.
            host.Children.Add(Badge());
        }
        if (Active.Count >= MostPlaying && Active.FirstOrDefault(other => !InView(other.Host)) is Playing unseen)
        {
            Release(unseen);
        }
        if (Active.Count >= MostPlaying)
        {
            Waiting.Add(host);
            return;
        }
        Waiting.Remove(host);
        state.Moves = !s_paused;
        // Drawn frame by frame, as the video notes are: a player's own
        // element in a chat's row draws nothing, and the preview stood still.
        var frames = new Image
        {
            Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        try
        {
            var drawn = new GifFrames(path, frames, startPaused: s_paused);
            drawn.Shown += () => DropBadge(host);
            drawn.Failed += () =>
            {
                if (ReferenceEquals(state.Frames, drawn))
                {
                    Release(state);
                    if (host.IsLoaded && GetMessage(host) is MessageItem { IsGif: true } && host.Children.Count == 0)
                    {
                        host.Children.Add(Badge());
                    }
                }
            };
            host.Children.Insert(0, frames);
            state.Frames = drawn;
            state.Element = frames;
            Active.Add(state);
            return;
        }
        catch (Exception)
        {
            // Win2D won't start: the player's own element, as before.
        }
        var player = new MediaPlayer
        {
            IsLoopingEnabled = true,
            IsMuted = true,
            AutoPlay = !s_paused,
        };
        player.CommandManager.IsEnabled = false;
        var shown = new MediaPlayerElement
        {
            Stretch = Stretch.UniformToFill,
            AreTransportControlsEnabled = false,
            IsHitTestVisible = false,
            // Shown at its first frame, not as a black box before it.
            Opacity = 0,
        };
        shown.SetMediaPlayer(player);
        TypedEventHandler<MediaPlaybackSession, object> stateHandler = (session, _) =>
        {
            if (session.PlaybackState == MediaPlaybackState.Playing)
            {
                host.DispatcherQueue.TryEnqueue(() =>
                {
                    shown.Opacity = 1;
                    DropBadge(host);
                });
            }
        };
        player.PlaybackSession.PlaybackStateChanged += stateHandler;
        MediaSource source;
        try
        {
            source = MediaSource.CreateFromUri(new Uri(path));
            player.Source = source;
        }
        catch (Exception)
        {
            player.PlaybackSession.PlaybackStateChanged -= stateHandler;
            player.Dispose();
            return;
        }
        host.Children.Insert(0, shown);
        state.Player = player;
        state.Source = source;
        state.StateHandler = stateHandler;
        state.Element = shown;
        Active.Add(state);
    }

    /// <summary>Playing: "GIF" is no longer said over it.</summary>
    private static void DropBadge(Panel host)
    {
        foreach (UIElement badge in host.Children.Where(child => child is Border).ToList())
        {
            host.Children.Remove(badge);
        }
    }

    /// <summary>The row left the list or was reused: its player let go of,
    /// its file no longer watched for.</summary>
    private static void Stop(Panel host)
    {
        Waiting.Remove(host);
        if (host.GetValue(StateProperty) is not Playing state)
        {
            return;
        }
        if (state.Watched is not null && state.Handler is not null)
        {
            state.Watched.PropertyChanged -= state.Handler;
        }
        state.Watched = null;
        state.Handler = null;
        Release(state);
    }

    /// <summary>The player let go of; another GIF may have its turn.</summary>
    private static void Release(Playing state)
    {
        bool played = Active.Remove(state);
        state.Frames?.Dispose();
        state.Frames = null;
        if (state.Player is not null)
        {
            MediaPlayer player = state.Player;
            MediaSource? source = state.Source;
            TypedEventHandler<MediaPlaybackSession, object>? stateHandler = state.StateHandler;
            if (stateHandler is not null)
            {
                try
                {
                    player.PlaybackSession.PlaybackStateChanged -= stateHandler;
                }
                catch (Exception)
                {
                }
            }
            (state.Element as MediaPlayerElement)?.SetMediaPlayer(null);
            state.Player = null;
            state.Source = null;
            state.StateHandler = null;
            _ = Task.Run(() => DisposeFallbackPlayer(player, source));
        }
        state.Element = null;
        state.Host.Children.Clear();
        if (played)
        {
            GiveTurn(state.Host);
        }
    }

    private static void DisposeFallbackPlayer(MediaPlayer player, MediaSource? source)
    {
        try
        {
            player.Pause();
        }
        catch (Exception)
        {
        }
        try
        {
            player.Source = null;
        }
        catch (Exception)
        {
        }
        try
        {
            player.Dispose();
        }
        catch (Exception)
        {
        }
        if (source is not null)
        {
            try
            {
                source.Dispose();
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>"GIF" on the preview's corner until it plays, as WhatsApp's.</summary>
    private static Border Badge() => new()
    {
        Margin = new Thickness(8, 0, 0, 6),
        Padding = new Thickness(6, 1, 6, 2),
        CornerRadius = new CornerRadius(4),
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Bottom,
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0, 0, 0)),
        Child = new TextBlock
        {
            Text = "GIF",
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        },
    };
}
