using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// A picture on a business's card: the small one that came with the message,
/// then the photo itself once it is near what is seen, fetched as the chat's
/// photos are (Settings › Chats). A click opens it in the viewer; a video is
/// fetched by that click, and plays there.
/// </summary>
internal sealed class ShopPicture
{
    /// <summary>One to open in the viewer: its file is here.</summary>
    public static event Action<ShopPicture>? Opened;

    /// <summary>Whether photos come by themselves.</summary>
    public static Func<bool>? ByItself { get; set; }

    /// <summary>Those whose file is on its way.</summary>
    private static readonly List<ShopPicture> Waiting = [];

    private readonly Image _image = new() { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressRing _ring = new() { Width = 28, Height = 28, IsActive = false, Visibility = Visibility.Collapsed };
    private readonly FrameworkElement? _play;
    private readonly bool _video;
    private bool _open;

    /// <param name="id">What its file is asked for by: the message's id, and
    /// for a card its place after it ("3EB0…#2").</param>
    /// <param name="thumb">The small one (base64), or nothing.</param>
    /// <param name="path">The file, when it is here.</param>
    public ShopPicture(MessageItem message, string id, bool video, string thumb, string path, double height, CornerRadius corners)
    {
        Message = message;
        Id = id;
        _video = video;
        View = new Grid
        {
            Height = height,
            CornerRadius = corners,
            Background = Theme.Brush("SubtleFillColorSecondaryBrush"),
            Children = { _image, _ring },
        };
        if (video)
        {
            _play = new Border
            {
                Width = 44,
                Height = 44,
                CornerRadius = new CornerRadius(22),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x8C, 0, 0, 0)),
                Child = FluentIcons.Make(FluentIcons.Play, 20, new SolidColorBrush(Microsoft.UI.Colors.White)),
            };
            View.Children.Add(_play);
        }
        if (thumb.Length > 0)
        {
            _image.Source = Pictures.FromBytes(Convert.FromBase64String(thumb));
        }
        if (path.Length > 0 && File.Exists(path))
        {
            Show(path);
        }
        else if (!video)
        {
            View.EffectiveViewportChanged += Near;
        }
        Cursors.Clickable(View);
        View.Tapped += (_, args) =>
        {
            args.Handled = true;
            Open();
        };
    }

    public Grid View { get; }

    public MessageItem Message { get; }

    public string Id { get; }

    public string Kind => _video ? "video" : "image";

    /// <summary>Its file; empty until it came.</summary>
    public string Path { get; private set; } = "";

    private void Near(FrameworkElement sender, EffectiveViewportChangedEventArgs view)
    {
        if (view.BringIntoViewDistanceY > 400)
        {
            return;
        }
        View.EffectiveViewportChanged -= Near;
        if (ByItself?.Invoke() == true)
        {
            Ask(byItself: true);
        }
    }

    private void Ask(bool byItself)
    {
        if (!Waiting.Contains(this))
        {
            Waiting.Add(this);
        }
        Engine.GetMedia(Message.Chat, Id, auto: byItself);
    }

    private void Open()
    {
        if (Path.Length > 0)
        {
            Opened?.Invoke(this);
            return;
        }
        _open = true;
        Turn(true);
        Ask(byItself: false);
    }

    private void Turn(bool on)
    {
        _ring.IsActive = on;
        _ring.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (_play is not null)
        {
            _play.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void Show(string path)
    {
        Path = path;
        if (!_video)
        {
            _image.Source = Pictures.Load(path, 340);
        }
    }

    /// <summary>The "media" event, and "media_failed" with no path.</summary>
    /// <returns>Whether one was waited for that was clicked, and didn't come.</returns>
    public static bool Arrived(string chat, string id, string path)
    {
        bool missed = false;
        foreach (ShopPicture waiting in Waiting.Where(waiting => waiting.Id == id && waiting.Message.Chat == chat).ToArray())
        {
            Waiting.Remove(waiting);
            waiting.Turn(false);
            bool open = waiting._open;
            waiting._open = false;
            if (path.Length == 0)
            {
                missed |= open;
                continue;
            }
            waiting.Show(path);
            // Clicked, and still there to be looked at.
            if (open && waiting.View.IsLoaded)
            {
                Opened?.Invoke(waiting);
            }
        }
        return missed;
    }
}
