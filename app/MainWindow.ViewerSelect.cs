using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace WinZap;

/// <summary>
/// Selecting in the viewer: Select in its menu turns the filmstrip's pictures
/// into ones to tick (the one showing ticked first), the name at the left into
/// how many are, and the buttons at the right into what to do with them: Forward, Star, Save to a folder, Delete. A click
/// on a picture ticks it, or clears it, and shows it. Esc or the cross ends
/// it; so does doing something with them.
/// </summary>
public sealed partial class MainWindow
{
    private bool _viewerSelecting;
    private readonly HashSet<ViewerItem> _viewerPicked = new(ReferenceEqualityComparer.Instance);
    /// <summary>The line's usual ends, and what takes their place.</summary>
    private FrameworkElement _viewerWhoBar = null!;
    private FrameworkElement _viewerPickedBar = null!;
    private FrameworkElement _viewerActionBar = null!;
    private FrameworkElement _viewerSelectBar = null!;
    private TextBlock _viewerSelectCount = null!;
    private readonly List<Button> _viewerSelectActions = [];

    /// <summary>While selecting, at the left: the cross, and how many.</summary>
    private FrameworkElement BuildViewerPicked()
    {
        _viewerSelectCount = InfoPieces.Words("", 14.5, strong: true);
        _viewerSelectCount.Margin = new Thickness(8, 0, 18, 0);
        _viewerPickedBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Children = { ViewerKey(FluentIcons.Dismiss, Strings.T("Cancel selection (Esc)"), () => EndViewerSelect()), _viewerSelectCount },
        };
        return _viewerPickedBar;
    }

    /// <summary>And at the right, what to do with them.</summary>
    private FrameworkElement BuildViewerSelectBar()
    {
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Visibility = Visibility.Collapsed,
        };
        Button Action(string icon, string tip, Action act)
        {
            Button button = ViewerKey(icon, tip, act);
            bar.Children.Add(button);
            _viewerSelectActions.Add(button);
            return button;
        }
        Action(FluentIcons.Forward, Strings.T("Forward"), () => _ = ForwardPickedAsync());
        Action(FluentIcons.Star, Strings.T("Star"), StarPicked);
        Action(FluentIcons.Download, Strings.T("Save to a folder"), () => _ = SavePickedAsync());
        Button delete = Action(FluentIcons.Delete, Strings.T("Delete"), () => _ = DeletePickedAsync());
        delete.Foreground = InfoPieces.Danger;
        delete.Resources["ButtonForegroundPointerOver"] = InfoPieces.Danger;
        delete.Resources["ButtonForegroundPressed"] = InfoPieces.Danger;
        _viewerSelectBar = bar;
        return bar;
    }

    /// <summary>The one showing is ticked first.</summary>
    private void StartViewerSelect()
    {
        if (_viewerSelecting || _viewerItems.Count == 0)
        {
            return;
        }
        _viewerSelecting = true;
        ZoomViewerAt(ViewerMiddle, 1, glide: false);
        EndViewerText();
        _viewerPicked.Clear();
        if (_viewerItems[_viewerIndex].Message is not null)
        {
            _viewerPicked.Add(_viewerItems[_viewerIndex]);
        }
        SwapViewerBars(selecting: true);
        PaintFilmstripTicks();
    }

    /// <summary>Selecting ends (the cross, Esc, an action done, the viewer
    /// closed); false when it wasn't on.</summary>
    private bool EndViewerSelect(bool animate = true)
    {
        if (!_viewerSelecting)
        {
            return false;
        }
        _viewerSelecting = false;
        _viewerPicked.Clear();
        SwapViewerBars(selecting: false, animate);
        PaintFilmstripTicks();
        return true;
    }

    private void SwapViewerBars(bool selecting, bool animate = true)
    {
        foreach ((FrameworkElement usual, FrameworkElement picking) in new[] { (_viewerWhoBar, _viewerPickedBar), (_viewerActionBar, _viewerSelectBar) })
        {
            (FrameworkElement shown, FrameworkElement hidden) = selecting ? (picking, usual) : (usual, picking);
            Motion.Cancel(hidden);
            hidden.Visibility = Visibility.Collapsed;
            hidden.Opacity = 1;
            Motion.Cancel(shown);
            shown.Opacity = 1;
            shown.Visibility = Visibility.Visible;
            if (animate)
            {
                Motion.SlideUp(shown, 12, Motion.Gentle);
            }
        }
        FitViewerLine(Root.ActualWidth);
        UpdateViewerSelectCount();
    }

    private void UpdateViewerSelectCount()
    {
        int count = _viewerPicked.Count;
        _viewerSelectCount.Text = count == 1 ? Strings.T("1 selected") : Strings.F($"{count} selected");
        foreach (Button action in _viewerSelectActions)
        {
            action.IsEnabled = count > 0;
        }
    }

    /// <summary>A filmstrip picture clicked while selecting: ticked, or cleared.</summary>
    private void TogglePicked(int index)
    {
        if (index < 0 || index >= _viewerItems.Count || _viewerItems[index].Message is null)
        {
            return;
        }
        ViewerItem item = _viewerItems[index];
        if (!_viewerPicked.Remove(item))
        {
            _viewerPicked.Add(item);
        }
        PaintFilmstripTicks();
        UpdateViewerSelectCount();
    }

    /// <summary>A filmstrip tile's tick (FillFilmstripTile), shown while selecting.</summary>
    private static Border FilmstripTick(FilmstripTile tile)
    {
        FrameworkElement tick = FluentIcons.MakeSmall(FluentIcons.Small.Tick, 12, new SolidColorBrush(Microsoft.UI.Colors.White));
        var mark = new Border
        {
            Width = 18,
            Height = 18,
            Margin = new Thickness(0, 0, 3, 3),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.White),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(9),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Child = tick,
        };
        (tile.Mark, tile.Tick) = (mark, tick);
        return mark;
    }

    private void PaintFilmstripTicks()
    {
        foreach (FilmstripTile tile in _filmFilled)
        {
            PaintFilmstripTick(tile);
            PaintFilmstripFrame(tile);
        }
    }

    private void PaintFilmstripTick(FilmstripTile tile)
    {
        // One that is only its place yet is painted as it is filled.
        if (tile.Mark is not Border mark || tile.Tick is not FrameworkElement tick)
        {
            return;
        }
        bool picked = _viewerPicked.Contains(tile.Item);
        bool was = tick.Visibility == Visibility.Visible;
        mark.Visibility = _viewerSelecting && tile.Item.Message is not null ? Visibility.Visible : Visibility.Collapsed;
        mark.Background = picked ? Theme.Brush("AccentFillColorDefaultBrush") : new SolidColorBrush(Windows.UI.Color.FromArgb(0x59, 0, 0, 0));
        tick.Visibility = picked ? Visibility.Visible : Visibility.Collapsed;
        if (picked && !was)
        {
            Motion.Draw(tick, 12);
        }
    }

    /// <summary>The ticked ones' messages, oldest first.</summary>
    private List<MessageItem> PickedMessages() => _viewerItems
        .Where(_viewerPicked.Contains)
        .Select(item => item.Message)
        .OfType<MessageItem>()
        .OrderBy(message => message.Ts)
        .ToList();

    private async Task ForwardPickedAsync()
    {
        List<MessageItem> messages = PickedMessages().Where(message => !message.IsRevoked && !message.IsViewOnce).ToList();
        if (messages.Count == 0)
        {
            return;
        }
        await ForwardAsync(messages);
        EndViewerSelect();
    }

    private void StarPicked()
    {
        List<MessageItem> messages = PickedMessages().Where(message => !message.IsRevoked).ToList();
        bool star = messages.Any(message => !message.Starred);
        foreach (MessageItem message in messages)
        {
            Engine.Star(message.Chat, message.Id, star);
        }
        EndViewerSelect();
    }

    /// <summary>The ticked ones into a folder picked, each fetched first if
    /// it isn't here yet.</summary>
    private async Task SavePickedAsync()
    {
        List<MessageItem> messages = PickedMessages().Where(message => !message.IsRevoked).ToList();
        if (messages.Count == 0)
        {
            return;
        }
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        StorageFolder? folder = await picker.PickSingleFolderAsync();
        if (folder is null)
        {
            return;
        }
        EndViewerSelect();
        int left = messages.Count;
        int failed = 0;
        foreach (MessageItem message in messages)
        {
            WithMedia(message, path =>
            {
                try
                {
                    File.Copy(path, FreeName(folder.Path, message, Path.GetExtension(path)));
                }
                catch (Exception)
                {
                    failed++;
                }
                if (--left == 0)
                {
                    Toast(failed == 0 ? Strings.F($"Saved to {folder.Name}") : Strings.F($"{failed} couldn't be saved"),
                        failed == 0 ? ToastKind.Success : ToastKind.Error);
                }
                return Task.CompletedTask;
            });
        }
    }

    /// <summary>"WinZap 2026-12-14 17.43.05.jpg", numbered when that is taken
    /// (an album's photos share their second).</summary>
    private static string FreeName(string folder, MessageItem message, string extension)
    {
        string stem = $"WinZap {DateTimeOffset.FromUnixTimeSeconds(message.Ts).LocalDateTime:yyyy-MM-dd HH.mm.ss}";
        string path = Path.Combine(folder, stem + extension);
        for (int number = 2; File.Exists(path); number++)
        {
            path = Path.Combine(folder, $"{stem} ({number}){extension}");
        }
        return path;
    }

    private async Task DeletePickedAsync()
    {
        List<MessageItem> messages = PickedMessages();
        if (messages.Count > 0 && await DeleteAsync(messages))
        {
            // What was showing may be gone: back to the chat.
            EndViewerSelect(animate: false);
            CloseViewer();
        }
    }
}
