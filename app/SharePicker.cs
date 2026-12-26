using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel;
using Windows.Foundation;

namespace WinZap;

/// <summary>
/// What to share in a call: the screens, then the open windows, each as it
/// looks now, over the call's window. One is picked with a click and shared
/// with the button, or by a click on it twice. While it is open its pictures
/// go on, and windows that open or close come and go. A minimized one is there
/// by its icon. (What there is, and how it looks: <see cref="ShareSources"/>.)
/// </summary>
internal sealed class SharePicker
{
    /// <summary>As large as a dialog like this gets, and what of that its
    /// title, its buttons and its edges take.</summary>
    private const double Wide = 720;
    private const double High = 756;
    private const double Beside = 50;
    private const double Above = 170;
    /// <summary>Of its window, left free round it.</summary>
    private const double Round = 32;
    /// <summary>One that takes longer than this to draw isn't waited for, nor
    /// asked again.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    private readonly XamlRoot _root;
    private readonly IntPtr _asks;
    private readonly ContentDialog _dialog;
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _screensName = Heading();
    private readonly TextBlock _windowsName = Heading();
    private readonly CardGrid _screens = new();
    private readonly CardGrid _windows = new();
    private readonly List<Card> _cards = new();
    private readonly CancellationTokenSource _over = new();
    private Card? _picked;
    /// <summary>When it was, for a second click on it.</summary>
    private long _pickedAt;
    private bool _shared;
    private Task? _follows;

    /// <param name="root">The window's it is shown in.</param>
    /// <param name="asks">That window: it isn't one to pick.</param>
    public SharePicker(XamlRoot root, ElementTheme theme, IntPtr asks)
    {
        _root = root;
        _asks = asks;
        _windowsName.Text = Strings.T("Open windows");
        foreach (CardGrid grid in new[] { _screens, _windows })
        {
            grid.Widened = (whole, wide) => _cards.Find(card => card.Whole == whole)?.Widen(wide);
        }
        // Room for the scroll bar, and for the frame round the picked one.
        var body = new StackPanel { Margin = new Thickness(1, 0, 14, 2), XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
        body.Children.Add(_screensName);
        body.Children.Add(_screens);
        body.Children.Add(_windowsName);
        body.Children.Add(_windows);
        _scroll = new ScrollViewer { Content = body, HorizontalScrollMode = ScrollMode.Disabled };
        _dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = theme,
            Title = Strings.T("Share screen"),
            Content = _scroll,
            PrimaryButtonText = Strings.T("Share"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        _dialog.Resources["ContentDialogMaxWidth"] = Wide;
    }

    private static TextBlock Heading() => new()
    {
        Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        Margin = new Thickness(3, 12, 3, 8),
    };

    /// <summary>What was picked; null when nothing was.</summary>
    public async Task<ShareSource?> AskAsync()
    {
        Take(await Task.Run(() => ShareSources.All(_asks)));
        if (_over.IsCancellationRequested)
        {
            return null;
        }
        void Changed(XamlRoot root, XamlRootChangedEventArgs args) => FitWindow();
        FitWindow();
        _root.Changed += Changed;
        _scroll.Loaded += (_, _) => _follows ??= FollowAsync();
        try
        {
            ContentDialogResult result = await HeadedDialog.AskAsync(_dialog);
            return _shared || result == ContentDialogResult.Primary ? _picked?.Source : null;
        }
        finally
        {
            _over.Cancel();
            _root.Changed -= Changed;
        }
    }

    /// <summary>The call has gone on without it (its window may be gone, too).</summary>
    public void Close()
    {
        if (_over.IsCancellationRequested)
        {
            return;
        }
        _over.Cancel();
        try
        {
            _dialog.Hide();
        }
        catch (COMException)
        {
            // Gone with its window.
        }
    }

    private void FitWindow()
    {
        _scroll.Width = Math.Max(240, Math.Min(Wide, _root.Size.Width - Round) - Beside);
        _scroll.MaxHeight = Math.Max(120, Math.Min(High, _root.Size.Height - Round) - Above);
    }

    // --- what there is ----------------------------------------------------------------

    /// <summary>Its cards are those of what there is now. Those that stay
    /// stay where they are; new ones come after them, but before WinZap's own.</summary>
    private void Take(List<ShareSource> now)
    {
        foreach (Card gone in _cards.Where(card => now.All(source => !card.Is(source))).ToList())
        {
            _cards.Remove(gone);
            (gone.Source.IsScreen ? _screens : _windows).Children.Remove(gone.Whole);
            if (gone == _picked)
            {
                Pick(null);
            }
        }
        foreach (ShareSource source in now)
        {
            if (_cards.Find(card => card.Is(source)) is Card known)
            {
                known.Tell(source);
                continue;
            }
            var card = new Card(source);
            card.Clicked += () => Clicked(card);
            UIElementCollection into = (source.IsScreen ? _screens : _windows).Children;
            int ours = source.IsScreen || source.Ours ? 0 : _cards.Count(other => other.Source.Ours);
            _cards.Add(card);
            into.Insert(into.Count - ours, card.Whole);
        }
        _screensName.Text = _screens.Children.Count > 1 ? Strings.T("Screens") : Strings.T("Screen");
        _windowsName.Visibility = _windows.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Clicked(Card card)
    {
        long now = Environment.TickCount64;
        if (card == _picked && now - _pickedAt <= GetDoubleClickTime())
        {
            _shared = true;
            _dialog.Hide();
            return;
        }
        Pick(card);
        _pickedAt = now;
    }

    private void Pick(Card? card)
    {
        if (card == _picked)
        {
            return;
        }
        _picked?.Pick(false);
        _picked = card;
        card?.Pick(true);
        _dialog.IsPrimaryButtonEnabled = card is not null;
    }

    // --- how it looks -----------------------------------------------------------------

    /// <summary>Till it is closed: each in turn drawn anew, but for those that
    /// are scrolled away; then a rest twice as long as that took, and what
    /// there is looked for again.</summary>
    private async Task FollowAsync()
    {
        try
        {
            while (!_over.IsCancellationRequested)
            {
                long began = Environment.TickCount64;
                foreach (Card card in _cards.ToList())
                {
                    _over.Token.ThrowIfCancellationRequested();
                    await card.FindIconAsync();
                }
                foreach (Card card in _cards.ToList())
                {
                    _over.Token.ThrowIfCancellationRequested();
                    if (!card.WasSeen || IsInView(card))
                    {
                        await card.LookAsync(_root.RasterizationScale, Patience, _over.Token);
                    }
                }
                long took = Environment.TickCount64 - began;
                await Task.Delay((int)Math.Clamp(took * 2, 300, 3000), _over.Token);
                List<ShareSource> now = await Task.Run(() => ShareSources.All(_asks));
                if (!_over.IsCancellationRequested)
                {
                    Take(now);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Closed.
        }
        catch (Exception error)
        {
            CrashLog.Write("showing what there is to share in a call", error);
        }
    }

    private bool IsInView(Card card)
    {
        double top = card.Whole.TransformToVisual(_scroll).TransformPoint(default).Y;
        return top + card.Whole.ActualHeight > 0 && top < _scroll.ActualHeight;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    /// <summary>One screen, or window.</summary>
    private sealed class Card
    {
        private const string ScreenGlyph = "\uE7F4";
        private const string AppGlyph = "\uECAA";
        private const string CheckGlyph = "\uE73E";
        /// <summary>Of the room there is, what a window's picture takes at most.</summary>
        private const double Most = 0.9;

        private readonly Button _button;
        private readonly Border _well;
        private readonly Border _picture;
        private readonly StackPanel _away;
        private readonly TextBlock _awayWords;
        private readonly Border _icon = new() { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
        private readonly Border _largeIcon = new() { Width = 40, Height = 40, HorizontalAlignment = HorizontalAlignment.Center };
        private readonly TextBlock _name = new() { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _size;
        private readonly Border _frame;
        private readonly Border _tick;
        private WriteableBitmap? _bitmap;
        private bool _iconKnown;
        /// <summary>It took too long.</summary>
        private bool _stuck;

        public Card(ShareSource source)
        {
            Source = source;
            bool screen = source.IsScreen;
            _picture = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(screen ? 5 : 3),
            };
            if (!screen)
            {
                _picture.Shadow = new ThemeShadow();
                _picture.Translation = new System.Numerics.Vector3(0, 0, 8);
            }
            _awayWords = Quiet();
            _awayWords.Text = Strings.T("Minimized");
            _away = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
            _away.Children.Add(_largeIcon);
            _away.Children.Add(_awayWords);
            var inside = new Grid();
            inside.Children.Add(_picture);
            inside.Children.Add(_away);
            _well = new Border { CornerRadius = new CornerRadius(5), Background = Well, Child = inside };

            _size = Quiet();
            _icon.Child = Sign(screen ? ScreenGlyph : AppGlyph, 16);
            _largeIcon.Child = Sign(AppGlyph, 32);
            var row = new Grid { ColumnSpacing = 8, Margin = new Thickness(4, 0, 4, 0) };
            foreach (GridUnitType unit in new[] { GridUnitType.Auto, GridUnitType.Star, GridUnitType.Auto })
            {
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, unit) });
            }
            row.Children.Add(_icon);
            Grid.SetColumn(_name, 1);
            row.Children.Add(_name);
            Grid.SetColumn(_size, 2);
            row.Children.Add(_size);
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(_well);
            body.Children.Add(row);
            _button = new Button
            {
                Content = body,
                Padding = new Thickness(5, 5, 5, 8),
                CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Top,
            };
            _button.Click += (_, _) => Clicked?.Invoke();

            _frame = new Border
            {
                BorderBrush = Theme.Brush("AccentFillColorDefaultBrush"),
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(8),
                IsHitTestVisible = false,
                Opacity = 0,
                OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) },
            };
            _tick = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Margin = new Thickness(12),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Background = Theme.Brush("AccentFillColorDefaultBrush"),
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
                Child = new FontIcon { Glyph = CheckGlyph, FontSize = 12, Foreground = Theme.Brush("TextOnAccentFillColorPrimaryBrush") },
            };
            Whole = new Grid();
            Whole.Children.Add(_button);
            Whole.Children.Add(_frame);
            Whole.Children.Add(_tick);
            Tell(source);
        }

        public ShareSource Source { get; private set; }

        public Grid Whole { get; }

        public event Action? Clicked;

        /// <summary>It was drawn once, or there is nothing to draw.</summary>
        public bool WasSeen { get; private set; }

        /// <summary>What a picture stands on: a little darker than the card.</summary>
        private static readonly SolidColorBrush Well = Theme.Paired(ColorHelper.FromArgb(0x0A, 0, 0, 0), ColorHelper.FromArgb(0x33, 0, 0, 0));

        private static TextBlock Quiet() => new()
        {
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = Theme.Brush("TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };

        private static FontIcon Sign(string glyph, double size) => new() { Glyph = glyph, FontSize = size };

        public bool Is(ShareSource source) => source.Handle == Source.Handle && source.IsScreen == Source.IsScreen;

        /// <summary>What is known of it now.</summary>
        public void Tell(ShareSource source)
        {
            Source = source;
            string name = source.IsScreen ? Strings.F($"Screen {source.Number}") : source.Name;
            if (_name.Text != name)
            {
                _name.Text = name;
                ToolTipService.SetToolTip(_button, name);
                AutomationProperties.SetName(_button, name);
            }
            _size.Text = source.IsScreen ? $"{source.Width} × {source.Height}" : "";
            if (source.Minimized)
            {
                ShowAway(true);
            }
        }

        public void Pick(bool picked)
        {
            _frame.Opacity = picked ? 1 : 0;
            _tick.Visibility = picked ? Visibility.Visible : Visibility.Collapsed;
            if (picked)
            {
                Motion.PopIn(_tick);
            }
            AutomationProperties.SetItemStatus(_button, picked ? Strings.T("Selected") : "");
        }

        /// <summary>It is to be this wide: its picture's place keeps its shape,
        /// and in a narrow one there is no room for a screen's size.</summary>
        public void Widen(double wide)
        {
            double high = Math.Round((wide - 12) * (Source.IsScreen ? 9.0 / 16 : 10.0 / 16));
            if (_well.Height != high)
            {
                _well.Height = high;
                _size.Visibility = Source.IsScreen && wide >= 170 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        // --- its icon -----------------------------------------------------------------

        public async Task FindIconAsync()
        {
            if (_iconKnown || Source.IsScreen)
            {
                return;
            }
            _iconKnown = true;
            IntPtr window = Source.Handle;
            try
            {
                (string app, ShareLook? icon) = await Task.Run(() =>
                {
                    string app = ShareSources.AppOf(window);
                    return (app, app.Length > 0 ? null : ShareSources.Icon(window));
                });
                ImageSource? image = null;
                if (app.Length > 0 && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                {
                    var logo = new BitmapImage();
                    using (var stream = await AppInfo.GetFromAppUserModelId(app).DisplayInfo.GetLogo(new Size(64, 64)).OpenReadAsync())
                    {
                        await logo.SetSourceAsync(stream);
                    }
                    image = logo;
                }
                else if (icon is not null)
                {
                    image = Bitmap(null, icon);
                }
                if (image is not null)
                {
                    _icon.Child = new Image { Source = image };
                    _largeIcon.Child = new Image { Source = image };
                }
            }
            catch (Exception)
            {
                // It has the sign that stands for any app.
            }
        }

        // --- its picture --------------------------------------------------------------

        public async Task LookAsync(double scale, TimeSpan patience, CancellationToken over)
        {
            double wide = Whole.ActualWidth - 12, high = _well.Height;
            if (_stuck || Source.Minimized || wide < 1 || !(high > 1))
            {
                WasSeen |= _stuck || Source.Minimized;
                return;
            }
            double most = Source.IsScreen ? 1 : Most;
            int width = (int)(wide * most * scale), height = (int)(high * most * scale);
            ShareSource source = Source;
            ShareLook? look = null;
            try
            {
                look = await Task.Run(() => ShareSources.Look(source, width, height)).WaitAsync(patience, over);
            }
            catch (TimeoutException)
            {
                _stuck = true;
            }
            catch (OutOfMemoryException)
            {
                // There may be room for it the next time.
            }
            WasSeen = true;
            if (look is null)
            {
                // Seen before: as it was.
                if (_bitmap is null || _away.Visibility == Visibility.Visible)
                {
                    ShowAway(true);
                }
                return;
            }
            bool first = _bitmap is null || _away.Visibility == Visibility.Visible;
            _bitmap = Bitmap(_bitmap, look);
            if (_picture.Background is not ImageBrush brush || brush.ImageSource != _bitmap)
            {
                _picture.Background = new ImageBrush { ImageSource = _bitmap, Stretch = Stretch.Fill };
            }
            _picture.Width = look.Width / scale;
            _picture.Height = look.Height / scale;
            ShowAway(false);
            if (first)
            {
                Motion.FadeIn(_picture);
            }
        }

        /// <summary>Its icon in its picture's place: minimized, which is said,
        /// or it can't be drawn.</summary>
        private void ShowAway(bool away)
        {
            _away.Visibility = away ? Visibility.Visible : Visibility.Collapsed;
            _awayWords.Visibility = Source.Minimized ? Visibility.Visible : Visibility.Collapsed;
            _picture.Visibility = away ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>The pixels in a bitmap: the one there was, if they are as many.</summary>
        private static WriteableBitmap Bitmap(WriteableBitmap? bitmap, ShareLook look)
        {
            if (bitmap is null || bitmap.PixelWidth != look.Width || bitmap.PixelHeight != look.Height)
            {
                bitmap = new WriteableBitmap(look.Width, look.Height);
            }
            look.Pixels.CopyTo(0, bitmap.PixelBuffer, 0, look.Pixels.Length);
            bitmap.Invalidate();
            return bitmap;
        }
    }
}
