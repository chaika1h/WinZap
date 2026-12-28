using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;

namespace WinZap;

/// <summary>
/// A video call's picture: the other side's camera, where their photo is
/// while there is none. The engine decodes it (core/src/picture.rs) and keeps
/// the newest frame, already upright; it is copied into the one bitmap on
/// screen when the window is ready to draw, so a busy moment skips frames
/// instead of falling behind. (A group's are in CallWindow.Tiles.cs, drawn
/// the same way.)
/// </summary>
internal sealed partial class CallWindow
{
    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint flags);

    private const uint KeepOn = 0x80000000;
    private const uint SystemRequired = 0x1;
    private const uint DisplayRequired = 0x2;

    private readonly Grid _screen = new() { Background = new SolidColorBrush(Colors.Black), Visibility = Visibility.Collapsed };
    private readonly Image _screenImage = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _screenStatus = new() { Foreground = new SolidColorBrush(Colors.White), Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
    /// <summary>Round the picture, where the window is of another shape (a
    /// phone held upright, in a wide one): its own colours (PictureGlow),
    /// each at the height it has in the picture.</summary>
    private readonly Image _screenGlow = new() { Stretch = Stretch.Fill };
    private PictureZoom _zoom = null!;
    /// <summary>Whose picture it is, and the call's time.</summary>
    private Border _screenCaption = null!;
    private bool _showingVideo;
    /// <summary>What the engine knows their picture by; 0 while there is none.</summary>
    private uint _theirs;
    private readonly Moving _sight = new();
    private bool _followsFrames;
    /// <summary>The pictures with a frame not drawn yet; whether a drawing of
    /// them waits already.</summary>
    private readonly HashSet<uint> _toDraw = new();
    private bool _drawWaits;
    /// <summary>A picture is to be seen: theirs, or one of a group's.</summary>
    private bool _picturesShow;

    /// <summary>The picture's place in the window, with whose it is and the
    /// call's time in its corner.</summary>
    private Grid Screen(string name)
    {
        // A long name ends in an ellipsis, the time beside it whole.
        var caption = new Grid { ColumnSpacing = 8 };
        caption.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        caption.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        caption.Children.Add(WithShare(WithMuted(new TextBlock
        {
            Text = name,
            Style = Style("BodyStrongTextBlockStyle"),
            Foreground = new SolidColorBrush(Colors.White),
            MaxWidth = 320,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        }, name, 14, HorizontalAlignment.Left, new SolidColorBrush(Colors.White)), name, 16));
        _screenStatus.Style = Style("BodyTextBlockStyle");
        Grid.SetColumn(_screenStatus, 1);
        caption.Children.Add(_screenStatus);
        _screen.Children.Add(_screenGlow);
        _screen.Children.Add(_screenImage);
        _screenCaption = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12, 12, PictureZoom.BarRoom, 12),
            Padding = new Thickness(10, 5, 10, 6),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0, 0, 0)),
            Child = caption,
        };
        _screen.Children.Add(_screenCaption);
        _zoom = new PictureZoom(_screen, _screenImage);
        // The keyboard's: +, - (or the keypad's), and 0 for all of it, as in
        // the photo viewer.
        void Key(VirtualKey key, Action act)
        {
            var accelerator = new KeyboardAccelerator { Key = key };
            accelerator.Invoked += (_, args) =>
            {
                if (_showingVideo && !_compact)
                {
                    args.Handled = true;
                    act();
                }
            };
            _root.KeyboardAccelerators.Add(accelerator);
        }
        _root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        Key(VirtualKey.Add, _zoom.In);
        Key((VirtualKey)187 /* = and + */, _zoom.In);
        Key(VirtualKey.Subtract, _zoom.Out);
        Key((VirtualKey)189 /* - */, _zoom.Out);
        Key(VirtualKey.Number0, () => _zoom.Whole());
        Key(VirtualKey.NumberPad0, () => _zoom.Whole());
        return _screen;
    }

    /// <summary>From here to the window's closing: the frames of a video call
    /// are drawn as they come.</summary>
    private void FollowFrames()
    {
        if (_followsFrames)
        {
            // A video call that was a voice call for a while.
            return;
        }
        _followsFrames = true;
        // On the decoders' threads: one drawing waits at a time.
        Action<uint> told = number =>
        {
            bool waits;
            lock (_toDraw)
            {
                _toDraw.Add(number);
                waits = _drawWaits;
                _drawWaits = true;
            }
            if (!waits && !_queue.TryEnqueue(DrawFrames))
            {
                lock (_toDraw)
                {
                    _drawWaits = false;
                }
            }
        };
        Engine.WatchCall(true);
        Engine.FollowCallFrames(told);
        AppWindow.Changed += (_, _) => WatchFrames();
        Closed += (_, _) =>
        {
            Engine.LeaveCallFrames(told);
            if (_picturesShow)
            {
                StayAwake(false);
            }
        };
    }

    /// <summary>Minimized: the pictures aren't decoded, nor ours made for the
    /// corner, which the small window hasn't got, or for a tile that has no
    /// room.</summary>
    private void WatchFrames()
    {
        if (!Ended)
        {
            bool watched = (!_compact || Pip) && AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };
            Engine.WatchCall(watched);
            if (_camera is not null)
            {
                _camera.Watched = watched && (_tilesShown ? _own.Placed : !_compact);
                _camera.Larger = _tilesShown;
            }
        }
    }

    private void DrawFrames()
    {
        uint[] numbers;
        lock (_toDraw)
        {
            // Before the frames are taken: one that comes meanwhile is told of.
            numbers = _toDraw.ToArray();
            _toDraw.Clear();
            _drawWaits = false;
        }
        foreach (uint number in numbers)
        {
            if (Ended)
            {
                return;
            }
            if (number == _theirs)
            {
                DrawFrame();
            }
            else
            {
                DrawTile(number);
            }
        }
    }

    /// <summary>The other side's newest frame, in a call of two.</summary>
    private void DrawFrame()
    {
        bool taken = _sight.Take(_theirs, out bool turned);
        if (turned)
        {
            _zoom.Fit(_sight.Width, _sight.Height);
        }
        if (!taken)
        {
            return;
        }
        _sight.ShowIn(_screenImage);
        if (!ReferenceEquals(_pipImage.Source, _screenImage.Source))
        {
            _pipImage.Source = _screenImage.Source;
            TurnPip();
        }
        if (!_compact)
        {
            // Not where the picture covers all of its place.
            double wide = _screen.ActualWidth, high = _screen.ActualHeight;
            double scale = Math.Min(wide / _sight.Width, high / _sight.Height);
            if (scale <= 0 || wide - (_sight.Width * scale) >= 1 || high - (_sight.Height * scale) >= 1)
            {
                _sight.GlowIn(_screenGlow);
            }
        }
    }

    /// <summary>A picture that moves, as it is drawn: its newest frame, and
    /// what goes round it.</summary>
    private sealed class Moving
    {
        private Drawn? _frame;
        private Drawn? _round;
        private PictureGlow? _glow;

        /// <summary>There is a frame of it.</summary>
        public bool Any => _frame is not null;

        public int Width => _frame?.Width ?? 0;

        public int Height => _frame?.Height ?? 0;

        /// <summary>Wide by high; 0 before its first frame.</summary>
        public double Shape => _frame is null ? 0 : (double)_frame.Width / _frame.Height;

        /// <summary>The engine's newest frame of a picture, straight into the
        /// bitmap's own pixels. False when there is none to show yet.</summary>
        /// <param name="turned">It is of another size: the first, or their
        /// phone was turned.</param>
        public bool Take(uint number, out bool turned)
        {
            (int width, int height) = Engine.CallFrame(number, _frame is null ? default : _frame.Pixels);
            turned = width != 0 && height != 0 && Sized(width, height);
            // Turned again just now: the frame after this one is drawn.
            return width != 0 && height != 0 && (!turned || Engine.CallFrame(number, _frame!.Pixels) == (width, height));
        }

        /// <summary>A frame given: ours.</summary>
        public bool Take(ReadOnlySpan<byte> pixels, int width, int height, out bool turned)
        {
            turned = false;
            if (width == 0 || height == 0 || pixels.Length != width * height * 4)
            {
                return false;
            }
            turned = Sized(width, height);
            Span<byte> to = _frame!.Pixels;
            if (to.Length != pixels.Length)
            {
                return false;
            }
            pixels.CopyTo(to);
            return true;
        }

        private bool Sized(int width, int height)
        {
            if (_frame is not null && _frame.Width == width && _frame.Height == height)
            {
                return false;
            }
            _frame = new Drawn(width, height);
            _glow = null;
            return true;
        }

        public void ShowIn(Image image) => _frame?.ShowIn(image);

        /// <summary>What goes round it, from the frame it shows.</summary>
        public void GlowIn(Image image)
        {
            if (_frame is null)
            {
                return;
            }
            if (_glow is null || _round is null)
            {
                _glow = new PictureGlow(_frame.Width, _frame.Height);
                _round = new Drawn(_glow.Width, _glow.Height);
            }
            _glow.Draw(_frame.Pixels, _frame.Width, _frame.Height, _round.Pixels);
            _round.ShowIn(image);
        }

        public void Clear()
        {
            _frame = null;
            _round = null;
            _glow = null;
        }
    }

    /// <summary>A bitmap drawn anew for every frame, with its pixels at hand:
    /// their buffer is kept with it, so it stays while they are written.</summary>
    internal sealed class Drawn(int width, int height)
    {
        private readonly WriteableBitmap _bitmap = new(width, height);
        private Windows.Storage.Streams.IBuffer? _buffer;

        public int Width => width;

        public int Height => height;

        public unsafe Span<byte> Pixels
        {
            get
            {
                _buffer ??= _bitmap.PixelBuffer;
                return WindowsRuntimeMarshal.TryGetDataUnsafe(_buffer, out IntPtr pixels)
                    ? new Span<byte>((void*)pixels, (int)_buffer.Length)
                    : default;
            }
        }

        /// <summary>What was written to it, on screen.</summary>
        public void ShowIn(Image image)
        {
            _bitmap.Invalidate();
            if (!ReferenceEquals(image.Source, _bitmap))
            {
                image.Source = _bitmap;
            }
        }
    }

    /// <summary>Their picture shows, or with 0 no longer does (their camera is
    /// off, or nothing came for a while): their photo is back then.</summary>
    public void SetVideo(uint picture)
    {
        _theirs = picture;
        bool on = picture != 0;
        if (on == _showingVideo)
        {
            return;
        }
        _showingVideo = on;
        _screen.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _single.Visibility = on || _tilesShown ? Visibility.Collapsed : Visibility.Visible;
        DressStage();
        PicturesChanged();
        if (on)
        {
            Motion.FadeIn(_screen);
            DrawFrame();
            TurnPip();
        }
        else
        {
            _zoom.Whole(atOnce: true);
            _screenImage.Source = null;
            _pipImage.Source = null;
            _screenGlow.Source = null;
            _sight.Clear();
        }
    }

    /// <summary>Pictures are seen now, or no more: the screen stays on for
    /// them, and what is told over them is to be read.</summary>
    private void PicturesChanged()
    {
        bool any = _showingVideo || (_tilesShown && _order.Any(tile => tile.Picture != 0));
        if (any == _picturesShow)
        {
            return;
        }
        _picturesShow = any;
        StayAwake(any);
        Brush? card = Theme.Brush(any ? "AcrylicInAppFillColorDefaultBrush" : "CardBackgroundFillColorDefaultBrush");
        _waitingBanner.Background = card;
        _reactionBanner.Background = card;
        if (any)
        {
            // A notice's own color is see-through: over a picture it can't be read.
            _notice.Background = card;
        }
        else
        {
            _notice.ClearValue(Control.BackgroundProperty);
        }
    }

    /// <summary>The screen isn't turned off while a picture is watched.</summary>
    private static void StayAwake(bool on) =>
        SetThreadExecutionState(on ? KeepOn | SystemRequired | DisplayRequired : KeepOn);
}
