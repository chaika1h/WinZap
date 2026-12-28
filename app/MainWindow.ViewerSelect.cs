using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace WinZap;

/// <summary>
/// Selecting in the viewer: Select on its bar turns the filmstrip's pictures
/// into ones to tick (the one showing ticked first), and the bar into what
/// to do with those ticked: Forward, Star, Save to a folder, Delete. A click
/// on a picture ticks it, or clears it, and shows it. Esc or the cross ends
/// it; so does doing something with them.
/// </summary>
public sealed partial class MainWindow
{
    private bool _viewerSelecting;
    private readonly HashSet<ViewerItem> _viewerPicked = new(ReferenceEqualityComparer.Instance);
    /// <summary>The bar's usual buttons, and the one that takes its place.</summary>
    private Grid _viewerActionBar = null!;
    private Grid _viewerSelectBar = null!;
    private TextBlock _viewerSelectCount = null!;
    private readonly List<Button> _viewerSelectActions = [];

    /// <summary>The bar while selecting: the cross, how many, and the actions.</summary>
    private Grid BuildViewerSelectBar()
    {
        var bar = new Grid { ColumnSpacing = 2, Visibility = Visibility.Collapsed };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AddViewerButton(bar, 0, FluentIcons.Dismiss, Strings.T("Cancel selection (Esc)"), () => EndViewerSelect());
        _viewerSelectCount = new TextBlock
        {
            Style = Res<Style>("BodyStrongTextBlockStyle"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 12, 0),
        };
        Grid.SetColumn(_viewerSelectCount, 1);
        bar.Children.Add(_viewerSelectCount);
        int column = 2;
        void Action(string icon, string tip, Action action)
        {
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _viewerSelectActions.Add(AddViewerButton(bar, column++, icon, tip, action));
        }
        Action(FluentIcons.Forward, Strings.T("Forward"), () => _ = ForwardPickedAsync());
        Action(FluentIcons.Star, Strings.T("Star"), StarPicked);
        Action(FluentIcons.Download, Strings.T("Save to a folder"), () => _ = SavePickedAsync());
        Action(FluentIcons.Delete, Strings.T("Delete"), () => _ = DeletePickedAsync());
        _viewerSelectBar = bar;
        return bar;
    }

    /// <summary>Select on the viewer's bar: the one showing is ticked first.</summary>
    private void StartViewerSelect()
    {
        if (_viewerSelecting || _viewerItems.Count == 0)
        {
            return;
        }
        _viewerSelecting = true;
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
        Grid shown = selecting ? _viewerSelectBar : _viewerActionBar;
        Grid hidden = selecting ? _viewerActionBar : _viewerSelectBar;
        Motion.Cancel(hidden);
        hidden.Visibility = Visibility.Collapsed;
        hidden.Opacity = 1;
        shown.Visibility = Visibility.Visible;
        shown.Opacity = animate ? 0 : 1;
        if (animate)
        {
            Motion.Fade(shown, 1, Motion.Fast, Motion.DecelerateMid);
        }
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
        var tick = new FontIcon { FontSize = 10, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) };
        var mark = new Border
        {
            Width = 18,
            Height = 18,
            Margin = new Thickness(0, 3, 3, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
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
        foreach (FilmstripTile tile in _filmTiles)
        {
            PaintFilmstripTick(tile);
        }
        MarkFilmstrip(bringIntoView: false);
    }

    private void PaintFilmstripTick(FilmstripTile tile)
    {
        // One that is only its place yet is painted as it is filled.
        if (tile.Mark is not Border mark || tile.Tick is not FontIcon tick)
        {
            return;
        }
        bool picked = _viewerPicked.Contains(tile.Item);
        mark.Visibility = _viewerSelecting && tile.Item.Message is not null ? Visibility.Visible : Visibility.Collapsed;
        mark.Background = picked ? Res<Brush>("AccentFillColorDefaultBrush") : new SolidColorBrush(Windows.UI.Color.FromArgb(0x55, 0, 0, 0));
        tick.Glyph = picked ? "" : "";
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
