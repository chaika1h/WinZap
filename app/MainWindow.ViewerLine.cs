using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// The line under what the viewer shows: who sent it and when at the left,
/// the chat's other photos in the middle (Filmstrip), what to do with it at
/// the right. The photo is kept clear of it, so nothing on it needs a card;
/// zoomed in, the photo goes under it, and each part gets a ground of its own.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>A button's side, and the line's height and place.</summary>
    private const double ViewerKeySize = 44, ViewerLineHigh = 64, ViewerLineUnder = 12;
    /// <summary>What is kept clear of the photo: its sides, for the arrows,
    /// and over it.</summary>
    private const double ViewerAside = 84, ViewerAsideNarrow = 20, ViewerAbove = 8;
    /// <summary>In a window narrower than this the arrows lie on the photo.</summary>
    private const double ViewerNarrow = 720;
    /// <summary>The ends of the line, as wide as each other so that the
    /// middle is the photo's middle too.</summary>
    private const double ViewerEnd = 6 * ViewerKeySize + 8;
    private const double ViewerLineSide = 22, ViewerLineGap = 14;

    /// <summary>One part of the line, or a button over the photo, and the
    /// ground it stands on while the photo lies behind it.</summary>
    private sealed class ViewerPart
    {
        private readonly Border _ground;
        private bool _onPhoto;

        public Grid View { get; }

        public ViewerPart(FrameworkElement inside, double high, HorizontalAlignment side)
        {
            _ground = new Border
            {
                CornerRadius = new CornerRadius(high / 2),
                Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("SolidBackgroundFillColorTertiaryBrush"),
                BorderBrush = Res<Brush>("SurfaceStrokeColorFlyoutBrush"),
                BorderThickness = new Thickness(1),
                Opacity = 0,
                IsHitTestVisible = false,
            };
            View = new Grid { Height = high, HorizontalAlignment = side, VerticalAlignment = VerticalAlignment.Center, Children = { _ground, inside } };
        }

        public void OnPhoto(bool on)
        {
            if (on != _onPhoto)
            {
                _onPhoto = on;
                Motion.Fade(_ground, on ? 1 : 0, Motion.Fast, Motion.EasyEase);
            }
        }
    }

    private Grid _viewerLine = null!;
    private ViewerPart _viewerWho = null!;
    private ViewerPart _viewerDo = null!;
    private ViewerPart _viewerShut = null!;
    private ViewerPart _viewerBefore = null!;
    private ViewerPart _viewerAfter = null!;
    private StackPanel _viewerNames = null!;
    private Button _viewerReact = null!;
    private PathIcon _viewerReactSign = null!;
    private TextBlock _viewerReactGiven = null!;
    private Button _viewerSave = null!;
    private Button _viewerMore = null!;
    /// <summary>What stands in the strip's place while the photo is zoomed in,
    /// or its text is picked out.</summary>
    private Border _viewerZoomBar = null!;
    private TextBlock _viewerZoomSays = null!;

    /// <summary>One of the viewer's buttons: its sign, and a round light
    /// under it while it is pointed at.</summary>
    private static Button ViewerKey(string icon, string tip, Action? press, double size = ViewerKeySize, double drawn = 20)
    {
        Button button = PanelTab.Quiet(FluentIcons.Sign(icon, drawn), size, size / 2);
        button.Width = size;
        // Reached by Tab, and seen to be.
        button.AllowFocusOnInteraction = true;
        CallKey.Say(button, tip);
        if (press is not null)
        {
            button.Click += (_, _) => press();
        }
        return button;
    }

    private Grid BuildViewerLine()
    {
        _viewerPicture = new PersonPicture { Width = 38, Height = 38 };
        _viewerTitle = InfoPieces.Words("", 14.5, strong: true);
        _viewerTime = InfoPieces.Words("", 13, second: true);
        _viewerNames = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _viewerTitle, _viewerTime } };
        Grid who = InfoPieces.Columns(12, (_viewerPicture, false), (_viewerNames, true));
        who.Background = null;
        who.Padding = new Thickness(7, 0, 20, 0);
        _viewerWhoBar = who;
        _viewerWho = new ViewerPart(new Grid { Children = { who, BuildViewerPicked() } }, 52, HorizontalAlignment.Left);
        _viewerWho.View.Margin = new Thickness(-7, 0, 0, 0);

        var keys = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        void Add(Button button, bool needsMessage = false, bool needsFile = false)
        {
            keys.Children.Add(button);
            if (needsMessage)
            {
                _viewerMessageActions.Add(button);
            }
            if (needsFile)
            {
                _viewerFileActions.Add(button);
            }
        }
        Add(BuildViewerReact(), needsMessage: true);
        Add(ViewerKey(FluentIcons.Reply, Strings.T("Reply"), ReplyFromViewer), needsMessage: true);
        Add(ViewerKey(FluentIcons.Forward, Strings.T("Forward"), () => _ = ForwardFromViewerAsync()), needsMessage: true);
        _viewerOcr = ViewerKey(FluentIcons.ScanText, Strings.T("Copy text from image"), () => _ = ExtractViewerTextAsync());
        Add(_viewerOcr);
        _viewerSave = ViewerKey(FluentIcons.Download, Strings.T("Save as"), () => _ = SaveViewerAsync());
        Add(_viewerSave, needsFile: true);
        _viewerMore = ViewerKey(FluentIcons.More, Strings.T("More"), ShowViewerMore);
        Add(_viewerMore);
        _viewerActionBar = keys;
        _viewerDo = new ViewerPart(new Grid { Padding = new Thickness(4, 0, 4, 0), Children = { keys, BuildViewerSelectBar() } }, 52, HorizontalAlignment.Right);
        _viewerDo.View.Margin = new Thickness(0, 0, -4, 0);

        var middle = new Grid { Children = { BuildFilmstrip(), BuildViewerZoomBar(), BuildViewerTextBar() } };
        _viewerLine = new Grid
        {
            Height = ViewerLineHigh,
            Margin = new Thickness(ViewerLineSide, 0, ViewerLineSide, ViewerLineUnder),
            VerticalAlignment = VerticalAlignment.Bottom,
            ColumnSpacing = ViewerLineGap,
            Children = { _viewerWho.View, middle, _viewerDo.View },
        };
        foreach (double wide in new[] { ViewerEnd, 0, ViewerEnd })
        {
            _viewerLine.ColumnDefinitions.Add(new ColumnDefinition { Width = wide > 0 ? new GridLength(wide) : new GridLength(1, GridUnitType.Star) });
        }
        Grid.SetColumn(middle, 1);
        Grid.SetColumn(_viewerDo.View, 2);
        return _viewerLine;
    }

    /// <summary>In a narrow window the photos in the middle keep some room,
    /// then the name goes.</summary>
    private void FitViewerLine(double wide)
    {
        const double strip = 170;
        double left = wide - 2 * ViewerLineSide - 2 * ViewerLineGap - ViewerEnd - strip;
        double end = Math.Clamp(left, 0, ViewerEnd);
        if (end < 96)
        {
            // While selecting it says how many: that stays.
            end = _viewerSelecting ? 130 : 0;
        }
        if (_viewerLine.ColumnDefinitions[0].Width.Value != end)
        {
            _viewerLine.ColumnDefinitions[0].Width = new GridLength(end);
        }
        _viewerWho.View.Visibility = end > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>An arrow at one side of the photo.</summary>
    private ViewerPart ViewerArrow(string icon, string tip, HorizontalAlignment side, Windows.System.VirtualKey key, int step)
    {
        Button button = ViewerKey(icon, tip, () =>
        {
            if (!_locked)
            {
                StepViewer(step);
            }
        }, 48, 24);
        button.Background = Res<Brush>("SubtleFillColorSecondaryBrush");
        button.Resources["ButtonBackgroundPointerOver"] = Res<Brush>("SubtleFillColorTertiaryBrush");
        button.KeyboardAccelerators.Add(new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = key });
        // Pointed at, it leans the way it goes.
        var sign = (FrameworkElement)button.Content;
        sign.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) };
        button.PointerEntered += (_, _) => sign.Translation = new System.Numerics.Vector3(Motion.Enabled ? 3 * step : 0, 0, 0);
        button.PointerExited += (_, _) => sign.Translation = default;
        var part = new ViewerPart(button, 48, side);
        part.View.Margin = new Thickness(18, 0, 18, 0);
        if (step < 0)
        {
            _viewerPrevious = button;
        }
        else
        {
            _viewerNext = button;
        }
        return part;
    }

    // --- a reaction -------------------------------------------------------------

    /// <summary>Its reactions come out over the button one after another; the
    /// one given takes the button's sign's place.</summary>
    private Button BuildViewerReact()
    {
        _viewerReact = ViewerKey(FluentIcons.Emoji, Strings.T("React"), null);
        _viewerReactSign = (PathIcon)_viewerReact.Content;
        _viewerReactGiven = new TextBlock
        {
            FontSize = 20,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        _viewerReact.Content = null;
        _viewerReact.Content = new Grid { Children = { _viewerReactSign, _viewerReactGiven } };
        Flyout reactions = ReactFlyout(() =>
            _viewerItems.Count > 0 && _viewerItems[_viewerIndex].Message is MessageItem message && CanReact(message) ? message : null);
        reactions.Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Top;
        reactions.Opened += (_, _) =>
        {
            if (reactions.Content is not Grid row || !Motion.Enabled)
            {
                return;
            }
            for (int order = 0; order < row.Children.Count; order++)
            {
                if (row.Children[order] is FrameworkElement emoji)
                {
                    Motion.Rise(emoji, order, apart: 28);
                }
            }
        };
        _viewerReact.Flyout = reactions;
        return _viewerReact;
    }

    /// <summary>The message whose reactions the button follows.</summary>
    private MessageItem? _viewerFollowed;

    private void FollowViewerReaction(MessageItem? message)
    {
        if (!ReferenceEquals(message, _viewerFollowed))
        {
            if (_viewerFollowed is not null)
            {
                _viewerFollowed.PropertyChanged -= ViewerMessageChanged;
            }
            _viewerFollowed = message;
            if (message is not null)
            {
                message.PropertyChanged += ViewerMessageChanged;
            }
        }
        ShowViewerReaction(animate: false);
    }

    private void ViewerMessageChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MessageItem.ReactionsText) && ReferenceEquals(sender, _viewerFollowed))
        {
            ShowViewerReaction(animate: true);
        }
    }

    private void ShowViewerReaction(bool animate)
    {
        string given = _viewerFollowed?.MyReaction ?? "";
        if (_viewerReactGiven.Text == given)
        {
            return;
        }
        _viewerReactGiven.Text = given;
        _viewerReactGiven.Visibility = given.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _viewerReactSign.Visibility = given.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (animate)
        {
            Motion.SlideUp(given.Length > 0 ? _viewerReactGiven : _viewerReactSign, 14, Motion.Gentle);
        }
    }

    // --- zoomed in --------------------------------------------------------------

    private Border BuildViewerZoomBar()
    {
        _viewerZoomSays = InfoPieces.Words("", 14, strong: true);
        _viewerZoomSays.Width = 56;
        _viewerZoomSays.TextAlignment = TextAlignment.Center;
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(_viewerZoomSays, FontNumeralAlignment.Tabular);
        var keys = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                ViewerKey(FluentIcons.Minus, Strings.T("Zoom out"), () => ZoomViewerBy(ViewerMiddle, 1 / ZoomGlide.Step), 36, 18),
                _viewerZoomSays,
                ViewerKey(FluentIcons.Plus, Strings.T("Zoom in"), () => ZoomViewerBy(ViewerMiddle, ZoomGlide.Step), 36, 18),
                ViewerKey(FluentIcons.FitWidth, Strings.T("Fit"), () => ZoomViewerAt(ViewerMiddle, 1), 36, 18),
            },
        };
        _viewerZoomBar = ViewerPill(keys, new Thickness(4, 0, 4, 0));
        return _viewerZoomBar;
    }

    /// <summary>What takes the strip's place for a while.</summary>
    private static Border ViewerPill(UIElement keys, Thickness padding)
    {
        Border pill = FloatingCard(keys, 22, shadow: false);
        pill.Height = 44;
        pill.Padding = padding;
        pill.HorizontalAlignment = HorizontalAlignment.Center;
        pill.VerticalAlignment = VerticalAlignment.Center;
        pill.Visibility = Visibility.Collapsed;
        return pill;
    }

    private Windows.Foundation.Point ViewerMiddle => new(_viewerZoom.ViewportWidth / 2, _viewerZoom.ViewportHeight / 2);

    /// <summary>The photo is closer than whole, and lies under all of it.</summary>
    private bool _viewerNear;

    private void SyncViewerNear()
    {
        bool near = _viewerZoom.Visibility == Visibility.Visible && _viewerZoom.ZoomFactor > 1.01f;
        if (near)
        {
            _viewerZoomSays.Text = Strings.F($"{Math.Round(_viewerZoom.ZoomFactor * 100)}%");
        }
        if (near == _viewerNear)
        {
            return;
        }
        _viewerNear = near;
        _viewerWho.OnPhoto(near);
        _viewerDo.OnPhoto(near);
        _viewerShut.OnPhoto(near);
        if (near)
        {
            EndViewerText();
        }
        SyncViewerMiddle();
        ShowViewerArrows();
        Motion.Fade(_viewerCaption, near || !_viewerChromeShown ? 0 : 1, Motion.Fast, Motion.EasyEase);
    }

    /// <summary>The strip, or for a while the zoom's buttons or the text's.</summary>
    private void SyncViewerMiddle()
    {
        Swap(_viewerZoomBar, _viewerNear);
        Swap(_viewerTextBar, !_viewerNear && _viewerTextShown);
        bool strip = !_viewerNear && !_viewerReading;
        _filmstripScroll.IsHitTestVisible = strip;
        Motion.Fade(_filmstripScroll, strip ? 1 : 0, Motion.Fast, Motion.EasyEase);

        static void Swap(Border bar, bool shown)
        {
            if (shown == (bar.Visibility == Visibility.Visible))
            {
                return;
            }
            Motion.Cancel(bar);
            bar.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            if (shown)
            {
                Motion.SlideUp(bar, 10);
            }
        }
    }

    /// <summary>The arrows are there while there is somewhere to go, the
    /// photo is whole, and what lies over it shows.</summary>
    private void ShowViewerArrows()
    {
        bool shown = _viewerChromeShown && !_viewerNear;
        foreach (ViewerPart arrow in new[] { _viewerBefore, _viewerAfter })
        {
            arrow.View.IsHitTestVisible = shown;
            Motion.Fade(arrow.View, shown ? 1 : 0, shown ? Motion.Fast : Motion.Normal, shown ? Motion.DecelerateMid : Motion.EasyEase);
        }
    }

    // --- the rest of what can be done -------------------------------------------

    private void ShowViewerMore()
    {
        if (_viewerItems.Count == 0)
        {
            return;
        }
        ViewerItem item = _viewerItems[_viewerIndex];
        bool ready = item.Path.Length > 0 && File.Exists(item.Path);
        MenuFlyout menu = WindowMenu();
        MenuFlyoutItem Add(string icon, string words, Action act, bool enabled = true)
        {
            MenuFlyoutItem entry = MenuItem(words, icon, act);
            entry.IsEnabled = enabled;
            menu.Items.Add(entry);
            return entry;
        }
        Add(FluentIcons.Copy, Strings.T("Copy"), () => _ = CopyViewerAsync(), ready || item.Message is not null).KeyboardAcceleratorTextOverride = "Ctrl+C";
        Add(FluentIcons.Share, Strings.T("Share"), () => _ = ShareViewerAsync(), ready);
        Add(FluentIcons.Outside, Strings.T("Open with another app"), () => _ = OpenViewerExternallyAsync(), ready);
        bool goes = ViewerCanGoTo(item);
        if (goes || item.Message is not null)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        if (goes)
        {
            Add(FluentIcons.ToChat, Strings.T("Go to message"), ShowViewerInChat);
        }
        if (item.Message is not null)
        {
            Add(FluentIcons.Multiselect, Strings.T("Select"), StartViewerSelect);
        }
        menu.ShowAt(_viewerMore, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions
        {
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedRight,
        });
    }

    /// <summary>From the open chat (its bubbles, or its media): its message is
    /// there to go to.</summary>
    private bool ViewerCanGoTo(ViewerItem item) => item.Id.Length > 0 && (_open?.Id == item.Chat || MediaWindowOpen);

    private int _viewerSaveTickTurn;

    /// <summary>Saved: a tick on the button for a moment.</summary>
    private async void TickViewerSave()
    {
        if (_viewerSave.Content is not PathIcon sign)
        {
            return;
        }
        int turn = ++_viewerSaveTickTurn;
        Motion.Glyph(sign, FluentIcons.Tick);
        sign.Foreground = Theme.Brush("AccentTextFillColorPrimaryBrush");
        await Task.Delay(1500);
        if (turn != _viewerSaveTickTurn)
        {
            return;
        }
        sign.ClearValue(IconElement.ForegroundProperty);
        Motion.Glyph(sign, FluentIcons.Download);
    }
}
