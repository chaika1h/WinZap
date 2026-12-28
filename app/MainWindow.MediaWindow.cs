using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace WinZap;

/// <summary>
/// The Media window (Media, at the foot of the sidebar): the photos and
/// videos, documents and links of every chat in one place, in a popup over
/// the dimmed window. A gallery (MediaGallery) under one bar: its tabs, the
/// kinds of the tab to keep to, the search (by who sent it, their chat, what
/// was said with it), the order, picking and closing.
///
/// It is made afresh each time it opens, on Media, and all of it goes when
/// it closes (its pictures with it): only stepping aside for the viewer, a
/// PDF or a dialog keeps it as it was.
/// </summary>
public sealed partial class MainWindow
{
    private Flyout? _mediaWindow;
    private Grid _mwContent = null!;
    private MediaGallery? _mwGallery;
    private PanelStrip _mwStrip = null!;
    /// <summary>The kinds' place: beside the tabs, or under them in a narrow window.</summary>
    private Grid _mwKinds = null!;
    private Border? _mwKindsLine;
    private TextBox _mwSearch = null!;
    private TextBlock? _mwOrderWord;
    private DispatcherQueueTimer? _mwSearchTimer;
    private Windows.Foundation.Point _mwAt;

    private string _mwTab = "media";
    /// <summary>Only this kind of the tab's: "photo", "pdf"; empty, all.</summary>
    private string _mwKind = "";
    private string _mwOrder = "newest";
    private string _mwQuery = "";
    /// <summary>How many have come: where the next page starts.</summary>
    private int _mwShown;
    /// <summary>Where the page being waited for starts: some may be deleted
    /// before it comes.</summary>
    private int _mwAsked;
    private bool _mwMore;
    private bool _mwLoading;
    /// <summary>How what is asked for now is to come in.</summary>
    private GalleryEntrance _mwEntrance;
    /// <summary>The viewer was opened from here: closing it comes back.</summary>
    private bool _viewerBackToMedia;
    /// <summary>It comes back round a photo that is going to its tile: with no
    /// growing of its own.</summary>
    private bool _mwInPlace;
    /// <summary>Hidden for a dialog or a PDF, to come back after it.</summary>
    private bool _mwAway;
    /// <summary>The window's frame, found once open, for its motion.</summary>
    private FlyoutPresenter? _mwFrame;
    /// <summary>The motion out, held at its end until the window is back.</summary>
    private Storyboard? _mwOut;
    /// <summary>Closing: the motion out runs, and once it has, it may close.</summary>
    private bool _mwLeaving;
    /// <summary>The one that has closed, and hasn't said so yet: what is asked
    /// to show again meanwhile waits for that. A click beside the window as it
    /// fades out closes it there and then.</summary>
    private Flyout? _mwGoing;
    /// <summary>To come back once it has closed, and whether in its place.</summary>
    private bool? _mwBack;
    /// <summary>Esc ended the picking: it isn't to close the window too.</summary>
    private bool _mwStays;

    private const int MediaWindowPage = 60;
    private static readonly string[] MediaTabs = { "media", "docs", "links" };

    // --- opening -------------------------------------------------------------------

    /// <summary>From the sidebar: the window, made afresh, on Media, newest first.</summary>
    private void ShowMediaWindow()
    {
        DropMediaWindow();
        _mwTab = "media";
        _mwKind = "";
        _mwOrder = "newest";
        _mwQuery = "";
        _viewerBackToMedia = false;
        _mwInPlace = false;
        _mwBack = null;
        _mwAway = false;
        // Most of the window, in its middle.
        double width = Math.Clamp(Root.ActualWidth * 0.78, Math.Min(600, Root.ActualWidth - 24), 1280);
        double height = Math.Clamp(Root.ActualHeight * 0.84, Math.Min(420, Root.ActualHeight - 24), 1000);
        _mwAt = new Windows.Foundation.Point((Root.ActualWidth - width) / 2, (Root.ActualHeight - height) / 2);
        _mediaWindow = BuildMediaWindow(width, height);
        OpenMediaWindow();
        RestartMediaWindow(GalleryEntrance.Open);
    }

    /// <summary>All of a window shown before goes: its tiles, their
    /// pictures, what was picked.</summary>
    private void DropMediaWindow()
    {
        if (_mediaWindow is null)
        {
            return;
        }
        _mwSearchTimer?.Stop();
        _mwGallery?.Clear();
        _mwGallery = null;
        Flyout gone = _mediaWindow;
        _mediaWindow = null;
        EndMediaWindowMotion();
        VeilMediaWindow(false);
        _mwFrame = null;
        if (gone.IsOpen)
        {
            // On its way out still, or open under what took its place.
            gone.Hide();
        }
        gone.Content = null;
        _mwMore = false;
        _mwLoading = false;
        _mwAway = false;
    }

    /// <summary>The viewer closes, and the window comes back. Not at once when
    /// its photo is <paramref name="landing"/> on its tile: the window would
    /// lie over it all the way. It comes in round the photo, near its end; what
    /// is behind is dark from the start, under the photo, or the chat was seen
    /// bright for a moment between the two.</summary>
    private void MediaWindowAfterViewer(bool landing)
    {
        if (!landing || !Motion.Enabled || _mwLeaving)
        {
            _viewerBackToMedia = false;
            ReturnToMediaWindow();
            return;
        }
        LiftViewer(true);
        VeilMediaWindow(true);
        Later(Motion.UltraFast, () =>
        {
            // Nor when it was opened afresh, or WinZap was locked, meanwhile.
            if (_viewerBackToMedia && !_viewerOpen)
            {
                _viewerBackToMedia = false;
                ReturnToMediaWindow(inPlace: true);
            }
            else if (_mediaWindow is not { IsOpen: true })
            {
                VeilMediaWindow(false);
            }
        });
    }

    /// <summary>Back from the viewer, a PDF or a dialog: as it was left.</summary>
    private void ReturnToMediaWindow(bool inPlace = false)
    {
        _mwAway = false;
        if (_mediaWindow is null)
        {
            VeilMediaWindow(false);
            return;
        }
        if (_locked)
        {
            // The dialog it stepped aside for closed as WinZap was locked.
            DropMediaWindow();
            return;
        }
        if (ReferenceEquals(_mwGoing, _mediaWindow))
        {
            _mwBack = inPlace;
            return;
        }
        if (_mwLeaving && _mwFrame is { RenderTransform: ScaleTransform zoom } frame)
        {
            // Back before it was gone: it stays, from where it had got to.
            (double size, double seen) = (zoom.ScaleX, frame.Opacity);
            EndMediaWindowMotion();
            VeilMediaWindow(true);
            BringMediaWindowIn(size, seen);
        }
        else if (!_mediaWindow.IsOpen)
        {
            _mwInPlace = inPlace;
            OpenMediaWindow();
        }
    }

    private void OpenMediaWindow() =>
        _mediaWindow!.ShowAt(Root, new FlyoutShowOptions
        {
            Position = _mwAt,
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            ShowMode = FlyoutShowMode.Standard,
        });

    /// <summary>For a dialog or another window: the Media window steps
    /// aside, and comes back after. The dialog waits until it is gone, which
    /// takes the keyboard back from whatever has it.</summary>
    private async Task AwayFromMediaWindowAsync(Func<Task> action)
    {
        if (_mwAway)
        {
            return;
        }
        _mwAway = true;
        try
        {
            if (_mediaWindow is { IsOpen: true } window)
            {
                var gone = new TaskCompletionSource();
                void Closed(object? sender, object args) => gone.TrySetResult();
                window.Closed += Closed;
                window.Hide();
                await Task.WhenAny(gone.Task, Task.Delay(500));
                window.Closed -= Closed;
            }
            await action();
        }
        finally
        {
            ReturnToMediaWindow();
        }
    }

    /// <summary>Closed for good (not for the viewer or a dialog): all of
    /// it goes, until it is opened again.</summary>
    private void MediaWindowClosed(Flyout closed)
    {
        if (ReferenceEquals(_mediaWindow, closed) && !closed.IsOpen && !_viewerBackToMedia && !_mwAway && _mwBack is null)
        {
            DropMediaWindow();
        }
    }

    // --- motion ----------------------------------------------------------------------

    /// <summary>Opening: the window grows a little into place as it fades in;
    /// only fades in, round a photo that comes back to its tile.</summary>
    private void MediaWindowOpened()
    {
        EndMediaWindowMotion();
        if (_mwFrame is not null && FocusManager.GetFocusedElement(Root.XamlRoot) is Control focused)
        {
            // Back after an Esc in the viewer, its first tab had a frame round
            // it, as if it had been gone to with the keyboard.
            focused.Focus(FocusState.Pointer);
        }
        _mwFrame ??= FindAncestor<FlyoutPresenter>(_mwContent);
        VeilMediaWindow(true);
        BringMediaWindowIn(_mwInPlace ? 1 : 0.95, 0);
        _mwInPlace = false;
    }

    private bool _mwVeiled;

    /// <summary>The window behind it darkens, or is light again.</summary>
    private void VeilMediaWindow(bool on)
    {
        if (_mwVeiled == on || Veil.Of(Root.XamlRoot) is not { } veil)
        {
            return;
        }
        _mwVeiled = on;
        if (on)
        {
            veil.Come();
        }
        else
        {
            veil.Go();
        }
    }

    /// <summary>To its whole size, all of it seen, from this much.</summary>
    private void BringMediaWindowIn(double size, double seen)
    {
        if (_mwFrame is null || !Motion.Enabled)
        {
            return;
        }
        var zoom = new ScaleTransform();
        _mwFrame.RenderTransform = zoom;
        _mwFrame.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        var storyboard = new Storyboard();
        storyboard.Children.Add(Motion.Tween(zoom, "ScaleX", size, 1, Motion.Slow, Motion.DecelerateMax));
        storyboard.Children.Add(Motion.Tween(zoom, "ScaleY", size, 1, Motion.Slow, Motion.DecelerateMax));
        storyboard.Children.Add(Motion.Tween(_mwFrame, "Opacity", seen, 1, Motion.Normal, Motion.DecelerateMin));
        Motion.Play(_mwFrame, storyboard);
    }

    /// <summary>The motion out is over, or cut short: whole again, and
    /// clicked again.</summary>
    private void EndMediaWindowMotion()
    {
        _mwOut?.Stop();
        _mwOut = null;
        _mwLeaving = false;
        _mwContent.IsHitTestVisible = true;
    }

    /// <summary>Closing, however it closes: the window shrinks a little as
    /// it fades, then goes; for the viewer it only fades, off the photo that
    /// waits where its tile is. Not on the Esc that ended the picking.</summary>
    private void MediaWindowClosing(Flyout flyout, FlyoutBaseClosingEventArgs args)
    {
        if (_mwStays)
        {
            args.Cancel = true;
            return;
        }
        if (_mwLeaving || !Motion.Enabled || _mwFrame is not { RenderTransform: ScaleTransform zoom } frame)
        {
            // It closes now. What is left of its motion holds it at its end,
            // and doesn't close it once more.
            _mwLeaving = false;
            _mwGoing = flyout.IsOpen ? flyout : null;
            return;
        }
        args.Cancel = true;
        _mwLeaving = true;
        VeilMediaWindow(false);
        // Nothing more is opened from it meanwhile.
        _mwContent.IsHitTestVisible = false;
        Motion.Cancel(frame);
        var storyboard = new Storyboard();
        double size = _viewerBackToMedia ? 1 : 0.97;
        storyboard.Children.Add(Motion.Tween(zoom, "ScaleX", 1, size, Motion.Faster, Motion.EasyEase));
        storyboard.Children.Add(Motion.Tween(zoom, "ScaleY", 1, size, Motion.Faster, Motion.EasyEase));
        storyboard.Children.Add(Motion.Tween(frame, "Opacity", 1, 0, Motion.Faster, Motion.EasyEase));
        storyboard.Completed += (_, _) =>
        {
            if (ReferenceEquals(_mwOut, storyboard) && _mwLeaving)
            {
                flyout.Hide();
            }
        };
        _mwOut = storyboard;
        storyboard.Begin();
    }

    // --- building ------------------------------------------------------------------

    private Flyout BuildMediaWindow(double width, double height)
    {
        // Its own motion, not the flyout's; and the window's own veil (Veil.cs).
        var flyout = new Flyout { LightDismissOverlayMode = LightDismissOverlayMode.Off, AreOpenCloseAnimationsEnabled = false };
        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, double.PositiveInfinity));
        style.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, double.PositiveInfinity));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(10)));
        style.Setters.Add(new Setter(ScrollViewer.HorizontalScrollModeProperty, ScrollMode.Disabled));
        style.Setters.Add(new Setter(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled));
        style.Setters.Add(new Setter(ScrollViewer.VerticalScrollModeProperty, ScrollMode.Disabled));
        style.Setters.Add(new Setter(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled));
        flyout.FlyoutPresenterStyle = style;

        _mwContent = new Grid { Width = width, Height = height, RequestedTheme = Theme.Current };
        _mwContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _mwContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _mwContent.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        // In a narrow one the kinds have a row of their own.
        bool narrow = width < 860;
        _mwKinds = new Grid { VerticalAlignment = VerticalAlignment.Center };
        _mwContent.Children.Add(BuildMediaWindowBar(narrow, wide: width >= 1000));
        if (narrow)
        {
            _mwKinds.Margin = new Thickness(19, 0, 19, 8);
            Grid.SetRow(_mwKinds, 1);
            _mwContent.Children.Add(_mwKinds);
        }
        ShowMediaKinds(entrance: null);

        _mwGallery = new MediaGallery(this, everywhere: true, width, side: 20, MediaPeriod, MediaDay);
        Grid.SetRow(_mwGallery.View, 2);
        _mwContent.Children.Add(_mwGallery.View);
        _mwContent.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Escape && _mwGallery is { Selecting: true } gallery)
            {
                args.Handled = true;
                gallery.Select(false);
                _mwStays = true;
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => _mwStays = false);
            }
        };

        flyout.Content = _mwContent;
        flyout.Opened += (_, _) => MediaWindowOpened();
        flyout.Closing += (_, args) => MediaWindowClosing(flyout, args);
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_mwGoing, flyout))
            {
                _mwGoing = null;
            }
            if (_mwBack is not null && ReferenceEquals(_mediaWindow, flyout))
            {
                // Once it is done closing.
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_mwBack is bool inPlace)
                    {
                        _mwBack = null;
                        ReturnToMediaWindow(inPlace);
                    }
                });
                return;
            }
            // Not of one another has already taken the place of, nor of one
            // about to come back from the viewer.
            if (_mediaWindow is not { IsOpen: true } && (!_viewerBackToMedia || _viewerOpen))
            {
                VeilMediaWindow(false);
            }
        };
        flyout.Closed += (_, _) => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => MediaWindowClosed(flyout));
        return flyout;
    }

    /// <summary>The tabs and the kinds; then, at the right, the search, the
    /// order, Select and Close.</summary>
    /// <param name="narrow">The kinds are under it, not in it.</param>
    /// <param name="wide">The order says which it is, beside its icon.</param>
    private Grid BuildMediaWindowBar(bool narrow, bool wide)
    {
        var bar = new Grid { Height = 60, Padding = new Thickness(7, 0, 10, 0) };
        foreach (GridLength column in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
        {
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = column });
        }
        _mwStrip = new PanelStrip(44, 0, MediaTabs.Select((tab, index) =>
            new PanelTab(MediaTabName(tab), 0, () => PickMediaWindowTab(index), words: MediaTabName(tab), size: 15)));
        _mwStrip.Mark(0);
        _mwStrip.View.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(_mwStrip.View);
        _mwKindsLine = null;
        if (!narrow)
        {
            _mwKindsLine = new Border { Width = 1, Height = 26, Background = PanelSearch.Line };
            var beside = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 16,
                Margin = new Thickness(12, 0, 0, 0),
                Children = { _mwKindsLine, _mwKinds },
            };
            Grid.SetColumn(beside, 1);
            bar.Children.Add(beside);
        }

        _mwSearch = new TextBox();
        Border field = PanelSearch.Field(_mwSearch);
        field.Height = 34;
        field.HorizontalAlignment = HorizontalAlignment.Right;
        _mwSearch.MinHeight = 32;
        // As wide as it likes to be, or as there is room.
        var room = new Grid { Margin = new Thickness(14, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Children = { field } };
        room.SizeChanged += (_, args) => field.Width = Math.Clamp(args.NewSize.Width, 0, 262);
        Grid.SetColumn(room, 2);
        bar.Children.Add(room);
        _mwSearchTimer = DispatcherQueue.CreateTimer();
        _mwSearchTimer.Interval = TimeSpan.FromMilliseconds(250);
        _mwSearchTimer.IsRepeating = false;
        _mwSearchTimer.Tick += (_, _) => SearchMediaWindow();
        _mwSearch.TextChanged += (_, _) =>
        {
            _mwSearchTimer?.Stop();
            if (_mwSearch.Text.Trim().Length == 0)
            {
                // Emptied: all of it back at once.
                SearchMediaWindow();
            }
            else
            {
                _mwSearchTimer?.Start();
            }
        };

        Button order;
        if (wide)
        {
            var face = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Margin = new Thickness(8, 0, 10, 0) };
            face.Children.Add(PanelIcons.Make(PanelIcons.Sort, 19, 1.6, out Microsoft.UI.Xaml.Shapes.Path line));
            line.Stroke = Theme.Brush("TextFillColorPrimaryBrush");
            _mwOrderWord = new TextBlock { Text = MediaOrderName(_mwOrder), FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center };
            face.Children.Add(_mwOrderWord);
            order = PanelTab.Quiet(face, 36, 6);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(order, Strings.T("Sort"));
        }
        else
        {
            _mwOrderWord = null;
            order = GalleryBar.Tool(PanelIcons.Sort, Strings.T("Sort"), () => { });
        }
        order.Flyout = MediaOrderMenu();
        var tools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                order,
                GalleryBar.Tool(PanelIcons.Pick, Strings.T("Select"), () => _mwGallery?.Select(!_mwGallery.Selecting)),
                GalleryBar.Tool(PanelIcons.Cross, Strings.T("Close"), () => _mediaWindow?.Hide()),
            },
        };
        Grid.SetColumn(tools, 3);
        bar.Children.Add(tools);
        return bar;
    }

    private static string MediaTabName(string tab) => tab switch
    {
        "docs" => Strings.T("Docs"),
        "links" => Strings.T("Links"),
        _ => Strings.T("Media"),
    };

    private void PickMediaWindowTab(int index)
    {
        string tab = MediaTabs[index];
        if (tab == _mwTab)
        {
            return;
        }
        GalleryEntrance entrance = index > Array.IndexOf(MediaTabs, _mwTab) ? GalleryEntrance.FromRight : GalleryEntrance.FromLeft;
        _mwStrip.Mark(index);
        _mwTab = tab;
        _mwKind = "";
        // Only documents have sizes to go by.
        if (_mwOrder == "largest" && tab != "docs")
        {
            SetMediaOrder("newest");
        }
        ShowMediaKinds(entrance);
        RestartMediaWindow(entrance);
    }

    // --- the kinds -------------------------------------------------------------------

    /// <summary>The tab's kinds, each a word in a rounded box: one is kept
    /// to until it is clicked again.</summary>
    /// <param name="entrance">The side they come in from; none, they are there.</param>
    private void ShowMediaKinds(GalleryEntrance? entrance)
    {
        (string Kind, string Name)[] kinds = _mwTab switch
        {
            "docs" => new[] { ("pdf", "PDF"), ("word", "Word"), ("excel", "Excel") },
            "links" => Array.Empty<(string, string)>(),
            _ => new[] { ("photo", Strings.T("Photo")), ("video", Strings.T("Video")) },
        };
        _mwSearch.PlaceholderText = _mwTab switch
        {
            "docs" => Strings.T("Document, person or chat"),
            "links" => Strings.T("Link, person or chat"),
            _ => Strings.T("Person, chat or caption"),
        };
        _mwKinds.Children.Clear();
        _mwKinds.Visibility = kinds.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_mwKindsLine is not null)
        {
            _mwKindsLine.Visibility = _mwKinds.Visibility;
        }
        if (kinds.Length == 0)
        {
            return;
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var marks = new List<Action>();
        foreach ((string kind, string name) in kinds)
        {
            var word = new TextBlock { Text = name, FontSize = 12.5, Margin = new Thickness(12, 0, 12, 1), VerticalAlignment = VerticalAlignment.Center };
            Button chip = PanelTab.Quiet(word, 26, 13);
            var picked = new Border
            {
                CornerRadius = new CornerRadius(13),
                Background = Theme.Brush("SubtleFillColorSecondaryBrush"),
                BorderBrush = PanelSearch.Line,
                BorderThickness = new Thickness(1),
                Opacity = 0,
                OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Fast) },
            };
            void Mark()
            {
                bool on = _mwKind == kind;
                picked.Opacity = on ? 1 : 0;
                word.Foreground = Theme.Brush(on ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(chip, on ? Strings.T("On") : "");
            }
            Mark();
            marks.Add(Mark);
            chip.Click += (_, _) =>
            {
                _mwKind = _mwKind == kind ? "" : kind;
                marks.ForEach(mark => mark());
                RestartMediaWindow(GalleryEntrance.Again);
            };
            row.Children.Add(new Grid
            {
                Height = 26,
                Children = { new Border { CornerRadius = new CornerRadius(13), Background = PanelSearch.Ground }, picked, chip },
            });
        }
        _mwKinds.Children.Add(row);
        if (entrance is { } from && Motion.Enabled)
        {
            Motion.DrillIn(row, back: from == GalleryEntrance.FromLeft);
        }
    }

    // --- the order -------------------------------------------------------------------

    private static string MediaOrderName(string order) => order switch
    {
        "oldest" => Strings.T("Oldest"),
        "largest" => Strings.T("Largest"),
        _ => Strings.T("Newest"),
    };

    private void SetMediaOrder(string order)
    {
        _mwOrder = order;
        if (_mwOrderWord is not null)
        {
            _mwOrderWord.Text = MediaOrderName(order);
            if (Motion.Enabled)
            {
                Motion.SlideUp(_mwOrderWord, 6);
            }
        }
    }

    /// <summary>The orders, the one it is in marked with the accent bar a
    /// list's picked row has.</summary>
    private MenuFlyout MediaOrderMenu()
    {
        MenuFlyout menu = OverPopup(WindowMenu(FlyoutPlacementMode.BottomEdgeAlignedRight));
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            foreach (string order in _mwTab == "docs" ? new[] { "newest", "oldest", "largest" } : new[] { "newest", "oldest" })
            {
                var item = new MenuFlyoutItem { Text = MediaOrderName(order), MinWidth = 180 };
                if (order == _mwOrder)
                {
                    item.Background = Res<Brush>("SubtleFillColorSecondaryBrush");
                    item.Loaded += (_, _) => MarkMenuItem(item);
                }
                item.Click += (_, _) =>
                {
                    if (order != _mwOrder)
                    {
                        SetMediaOrder(order);
                        RestartMediaWindow(GalleryEntrance.Again);
                    }
                };
                menu.Items.Add(item);
            }
        };
        return menu;
    }

    /// <summary>The accent bar at a menu item's left edge.</summary>
    private static void MarkMenuItem(MenuFlyoutItem item)
    {
        if (Descendant<Grid>(item) is not { } inside || inside.Children.Any(child => child is Border { Tag: "mark" }))
        {
            return;
        }
        var bar = new Border
        {
            Tag = "mark",
            Width = 3,
            Height = 16,
            Margin = new Thickness(-inside.Padding.Left, 0, 0, 0),
            CornerRadius = new CornerRadius(1.5),
            Background = ChatAccent.Fill,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        Grid.SetColumnSpan(bar, Math.Max(1, inside.ColumnDefinitions.Count));
        inside.Children.Add(bar);
    }

    // --- loading -------------------------------------------------------------------

    private void SearchMediaWindow()
    {
        string query = _mwSearch.Text.Trim();
        if (_mediaWindow is not null && query != _mwQuery)
        {
            _mwQuery = query;
            RestartMediaWindow(GalleryEntrance.Again);
        }
    }

    /// <summary>The tab from its start, for the kind, order and search now.</summary>
    private void RestartMediaWindow(GalleryEntrance entrance)
    {
        _mwGallery?.Select(false);
        // Searched on top of a tab still on its way: that comes in as it was to.
        _mwEntrance = entrance == GalleryEntrance.Again && _mwLoading && _mwShown == 0 ? _mwEntrance : entrance;
        _mwShown = 0;
        _mwAsked = 0;
        _mwMore = false;
        _mwLoading = true;
        _mwGallery?.Wait(leave: entrance is GalleryEntrance.FromLeft or GalleryEntrance.FromRight);
        Engine.GetAllMedia(_mwTab, _mwKind, 0, MediaWindowPage, _mwOrder, _mwQuery, _lockedOpen);
    }

    /// <summary>Near the end (or with too few to scroll): the next page.</summary>
    private void MoreMediaWindow()
    {
        if (_mwMore && !_mwLoading)
        {
            _mwLoading = true;
            _mwAsked = _mwShown;
            Engine.GetAllMedia(_mwTab, _mwKind, _mwAsked, MediaWindowPage, _mwOrder, _mwQuery, _lockedOpen);
        }
    }

    /// <summary>The "all_media" event: a page for the tab shown.</summary>
    private void AllMediaArrived(JsonElement json)
    {
        if (_mwGallery is null || !_mwLoading
            || json.GetProperty("tab").GetString() != _mwTab
            || json.GetProperty("kind").GetString() != _mwKind
            || json.GetProperty("order").GetString() != _mwOrder
            || json.GetProperty("query").GetString() != _mwQuery
            || json.GetProperty("skip").GetInt32() != _mwAsked)
        {
            return;
        }
        List<JsonElement> page = json.GetProperty("items").EnumerateArray().ToList();
        List<GalleryItem> items = page
            .Select(item => GalleryItemOf(item, _mwTab, item.GetProperty("chat_name").GetString() ?? "", everywhere: true))
            .OfType<GalleryItem>().ToList();
        bool first = _mwAsked == 0;
        _mwLoading = false;
        _mwMore = json.GetProperty("more").GetBoolean();
        _mwShown += page.Count;
        if (first)
        {
            _mwGallery.Show(_mwTab, items, _mwEntrance, NothingInMediaWindow(),
                single: _mwOrder == "largest" ? Strings.T("From largest to smallest") : "");
        }
        else
        {
            _mwGallery.Add(items);
        }
    }

    private string NothingInMediaWindow() =>
        _mwQuery.Length > 0 || _mwKind.Length > 0 ? Strings.T("Nothing matches this")
        : _mwTab switch
        {
            "docs" => Strings.T("No documents yet."),
            "links" => Strings.T("No links yet."),
            _ => Strings.T("No photos or videos yet."),
        };

    // --- when they are from ---------------------------------------------------------

    /// <summary>The heading over a stretch of them, as WhatsApp's: today,
    /// yesterday, the week before that, then each month, with its dates.</summary>
    private static (string Title, string Dates) MediaPeriod(long ts)
    {
        DateTime day = DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime.Date;
        DateTime today = DateTime.Today;
        if (day >= today)
        {
            return (Strings.T("Today"), today.ToString(Strings.Dates("d MMMM")));
        }
        if (day == today.AddDays(-1))
        {
            return (Strings.T("Yesterday"), day.ToString(Strings.Dates("d MMMM")));
        }
        if (day >= today.AddDays(-7))
        {
            return (Strings.T("Last week"), DayRange(today.AddDays(-7), today.AddDays(-2)));
        }
        var first = new DateTime(day.Year, day.Month, 1);
        DateTime last = first.AddMonths(1).AddDays(-1);
        // This month's days before last week end where last week starts.
        if (last >= today.AddDays(-7))
        {
            last = today.AddDays(-8);
        }
        return (day.Year == today.Year ? day.ToString("MMMM") : day.ToString(Strings.Dates("MMMM yyyy")), DayRange(first, last));
    }

    /// <summary>"10–15 November", or across two months; the year is in the
    /// heading, when it isn't this one.</summary>
    private static string DayRange(DateTime from, DateTime to) =>
        from.Month != to.Month ? $"{from.ToString(Strings.Dates("d MMMM"))} – {to.ToString(Strings.Dates("d MMMM"))}"
        : from.Day == to.Day ? to.ToString(Strings.Dates("d MMMM"))
        : $"{from.ToString(Strings.Dates("d MMMM")).Split(' ')[0]}–{to.ToString(Strings.Dates("d MMMM"))}";

    /// <summary>Beside the scroll bar while it is scrolled: "22 December".</summary>
    private static string MediaDay(long ts)
    {
        DateTime day = DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime.Date;
        DateTime today = DateTime.Today;
        return day >= today ? Strings.T("Today")
            : day == today.AddDays(-1) ? Strings.T("Yesterday")
            : day.ToString(day.Year == today.Year ? "d MMMM" : "d MMMM yyyy");
    }
}
