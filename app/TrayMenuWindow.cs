using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics;
using Windows.System;

namespace WinZap;

internal sealed record TrayUnreadChat(
    string Id,
    string Name,
    string Preview,
    int Unread,
    bool MarkedUnread,
    bool Mentioned,
    bool Verified,
    ImageSource? Avatar,
    bool IsGroup);

internal sealed record TrayMenuState(
    bool WindowVisible,
    bool Locked,
    bool Connected,
    bool Connecting,
    bool DndMode,
    int UnreadCount,
    bool NotificationsMuted,
    bool CanLock,
    string GlobalHotKey,
    IReadOnlyList<TrayUnreadChat> UnreadChats,
    Action ToggleWindow,
    Action OpenQuickSwitch,
    Action? MarkAllRead,
    Action ToggleMute,
    Action ToggleDnd,
    Action LockApp,
    Action OpenSettings,
    Action<string> OpenChat,
    Action Quit);

/// <summary>
/// Windows 11 Fluent Acrylic popup menu for the system tray icon: replaces the
/// legacy Win32 popup with dark/light theme matching, rounded corners, live
/// connection status, unread chat quick-jump rows, and icon-led actions.
/// </summary>
internal sealed partial class TrayMenuWindow : Window
{
    private const double MinMenuWidthDip = 256;
    private const double MaxMenuWidthDip = 320;
    private const double MostActionWidthDip = 440;
    private const string ActionTag = "action";
    private const int ScreenMarginDip = 8;

    private const int GwlExStyle = -20;
    private const nint WsExToolWindow = 0x00000080;
    private const nint WsExAppWindow = 0x00040000;
    private const uint DwmwaWindowCornerPreference = 33;
    private const uint DwmwaBorderColor = 34;
    private const int DwmwcpRound = 2;
    private const uint MonitorDefaultToNearest = 2;
    private const int MdtEffectiveDpi = 0;

    private readonly IntPtr _hwnd;
    private readonly Border _shell;
    private readonly StackPanel _body;
    private bool _closing;
    private bool _showing;
    private bool _cloaked;
    private int _anchorX;
    private int _anchorY;
    private long _shownAtTick;
    private int _revealGen;
    private EventHandler<object>? _revealFrame;
    private DispatcherTimer? _revealFallback;

    public TrayMenuWindow()
    {
        Title = "WinZap";
        try
        {
            SystemBackdrop = new DesktopAcrylicBackdrop();
        }
        catch (Exception)
        {
            try
            {
                SystemBackdrop = new MicaBackdrop();
            }
            catch (Exception)
            {
                // Plain themed surface when backdrops are unavailable.
            }
        }

        _body = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(4),
            Spacing = 1,
        };
        _shell = new Border
        {
            Child = _body,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = new SolidColorBrush(Colors.Transparent),
        };
        _shell.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Escape)
            {
                args.Handled = true;
                Dismiss();
            }
        };
        Content = _shell;

        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ConfigureWindowStyle();

        Activated += (_, args) =>
        {
            // Ignore transient Shell focus handoff within the first 120 ms of
            // opening (e.g. closing the Windows 11 tray overflow flyout).
            if (args.WindowActivationState == WindowActivationState.Deactivated
                && _showing
                && Environment.TickCount64 - _shownAtTick > 120)
            {
                Dismiss();
            }
        };
        AppWindow.Closing += (_, args) =>
        {
            if (!_closing)
            {
                args.Cancel = true;
                Dismiss();
            }
        };
    }

    private void ConfigureWindowStyle()
    {
        AppWindow.IsShownInSwitchers = false;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        }
        try
        {
            nint exStyle = GetWindowLongPtr(_hwnd, GwlExStyle);
            exStyle = (exStyle | WsExToolWindow) & ~WsExAppWindow;
            SetWindowLongPtr(_hwnd, GwlExStyle, exStyle);
            int corner = DwmwcpRound;
            _ = DwmSetWindowAttribute(_hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));
        }
        catch (Exception)
        {
            // Older Windows without DWM rounded corners.
        }
    }

    private void ApplyBorderColor(bool dark)
    {
        try
        {
            // Subtle Windows 11 flyout hairline (COLORREF 0x00BBGGRR) instead
            // of the heavier default active-window border.
            int color = dark ? 0x003D3D3D : 0x00DCDCDC;
            _ = DwmSetWindowAttribute(_hwnd, DwmwaBorderColor, ref color, sizeof(int));
        }
        catch (Exception)
        {
            // Windows 10 does not support DWMWA_BORDER_COLOR.
        }
    }

    /// <summary>Builds the menu for the latest state and opens it cleanly
    /// anchored near the cursor within the monitor's work area.</summary>
    public void ShowAt(int cursorX, int cursorY, TrayMenuState state)
    {
        if (_closing)
        {
            return;
        }
        _anchorX = cursorX;
        _anchorY = cursorY;

        ElementTheme theme = Theme.Current;
        bool dark = theme == ElementTheme.Dark;
        _shell.RequestedTheme = theme;
        Taskbar.SetDarkMode(_hwnd, dark);
        ApplyBorderColor(dark);

        BuildContent(state, theme);

        _showing = true;
        _shownAtTick = Environment.TickCount64;
        if (!_cloaked)
        {
            _cloaked = true;
            Taskbar.SetCloak(_hwnd, true);
        }

        PositionForContent();
        AppWindow.Show();
        Activate();
        Taskbar.BringToFront(_hwnd, alreadyShown: true);
        ScheduleReveal();
    }

    private double TargetMonitorScale(int pxX, int pxY)
    {
        try
        {
            IntPtr monitor = MonitorFromPoint(new NativePoint { X = pxX, Y = pxY }, MonitorDefaultToNearest);
            if (monitor != IntPtr.Zero && GetDpiForMonitor(monitor, MdtEffectiveDpi, out uint dpiX, out _) == 0 && dpiX > 0)
            {
                return dpiX / 96.0;
            }
        }
        catch (Exception)
        {
            // Fallback below.
        }
        if (_shell.XamlRoot is { RasterizationScale: > 0 } root)
        {
            return root.RasterizationScale;
        }
        uint dpi = GetDpiForWindow(_hwnd);
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    private void PositionForContent()
    {
        double scale = TargetMonitorScale(_anchorX, _anchorY);

        // First measure unconstrained width so localized labels + shortcut hints
        // fit comfortably with symmetric margins, then measure exact height at
        // the clamped width.
        _body.UpdateLayout();
        _body.Measure(new Windows.Foundation.Size(double.PositiveInfinity, 1200));
        double widthDip = Math.Clamp(Math.Ceiling(_body.DesiredSize.Width), MinMenuWidthDip, MaxMenuWidthDip);
        // A chat's name may be cut short, but not what a row does: some
        // languages need more for that.
        double actions = _body.Children.Where(row => row is FrameworkElement { Tag: ActionTag }).Select(row => row.DesiredSize.Width).DefaultIfEmpty().Max();
        widthDip = Math.Max(widthDip, Math.Min(Math.Ceiling(actions + _body.Padding.Left + _body.Padding.Right), MostActionWidthDip));
        _body.Measure(new Windows.Foundation.Size(widthDip, 1200));
        double measured = _body.DesiredSize.Height > 0 ? _body.DesiredSize.Height : _body.ActualHeight;
        double heightDip = Math.Clamp(Math.Ceiling(measured), 64, 580);

        int clientPxWidth = Math.Max(1, (int)Math.Ceiling(widthDip * scale));
        int clientPxHeight = Math.Max(1, (int)Math.Ceiling(heightDip * scale));

        // Compute the true non-client frame delta (Size - ClientSize) instead
        // of calling AppWindow.ResizeClient, which runs AdjustWindowRectExForDpi
        // with WS_CAPTION and adds ~32 DIPs of phantom bottom space even when
        // hasTitleBar is false.
        int frameW = AppWindow.ClientSize.Width > 0
            ? Math.Max(0, AppWindow.Size.Width - AppWindow.ClientSize.Width)
            : 0;
        int frameH = AppWindow.ClientSize.Height > 0
            ? Math.Max(0, AppWindow.Size.Height - AppWindow.ClientSize.Height)
            : 0;
        int pxWidth = clientPxWidth + frameW;
        int pxHeight = clientPxHeight + frameH;
        int margin = Math.Max(4, (int)Math.Round(ScreenMarginDip * scale));

        DisplayArea area = DisplayArea.GetFromPoint(new PointInt32(_anchorX, _anchorY), DisplayAreaFallback.Primary);
        RectInt32 work = area.WorkArea;
        // Prefer sitting just above the cursor (typical bottom taskbar), or
        // below it if the taskbar sits at the top edge.
        int x = _anchorX - pxWidth / 2;
        int y = _anchorY - pxHeight - margin;
        if (y < work.Y + margin)
        {
            y = _anchorY + margin;
        }
        x = Math.Clamp(x, work.X + margin, Math.Max(work.X + margin, work.X + work.Width - pxWidth - margin));
        y = Math.Clamp(y, work.Y + margin, Math.Max(work.Y + margin, work.Y + work.Height - pxHeight - margin));

        AppWindow.MoveAndResize(new RectInt32(x, y, pxWidth, pxHeight));
    }

    public void Dismiss()
    {
        _showing = false;
        CancelReveal(uncloak: true);
        if (!_closing && AppWindow is not null && AppWindow.IsVisible)
        {
            AppWindow.Hide();
        }
    }

    public void ForceClose()
    {
        _closing = true;
        _showing = false;
        CancelReveal(uncloak: false);
        try
        {
            Close();
        }
        catch (Exception)
        {
            // Already closed.
        }
    }

    private void ScheduleReveal()
    {
        CancelReveal(uncloak: false);
        int gen = ++_revealGen;
        int frames = 2;
        _revealFrame = (_, _) =>
        {
            if (gen != _revealGen || --frames > 0)
            {
                return;
            }
            CompleteReveal(gen);
        };
        CompositionTarget.Rendering += _revealFrame;
        if (_revealFallback is null)
        {
            _revealFallback = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
            _revealFallback.Tick += (_, _) =>
            {
                _revealFallback.Stop();
                if (_cloaked)
                {
                    CompleteReveal(_revealGen);
                }
            };
        }
        _revealFallback.Stop();
        _revealFallback.Start();
    }

    private void CompleteReveal(int gen)
    {
        if (gen != _revealGen)
        {
            return;
        }
        CancelReveal(uncloak: false);
        // Re-measure after XAML templates have applied (critical on first open)
        // while the window is still cloaked so size and placement are exact.
        PositionForContent();
        Taskbar.BringToFront(_hwnd, alreadyShown: true);
        PlayRevealMotion();
        if (_cloaked)
        {
            _cloaked = false;
            Taskbar.SetCloak(_hwnd, false);
        }
    }

    private void CancelReveal(bool uncloak)
    {
        _revealGen++;
        _revealFallback?.Stop();
        if (_revealFrame is not null)
        {
            CompositionTarget.Rendering -= _revealFrame;
            _revealFrame = null;
        }
        if (uncloak && _cloaked)
        {
            _cloaked = false;
            Taskbar.SetCloak(_hwnd, false);
        }
    }

    private void PlayRevealMotion()
    {
        try
        {
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(_shell, true);
            Microsoft.UI.Composition.Visual visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(_shell);
            Microsoft.UI.Composition.Compositor compositor = visual.Compositor;

            Microsoft.UI.Composition.CubicBezierEasingFunction ease = compositor.CreateCubicBezierEasingFunction(
                new System.Numerics.Vector2(0.1f, 0.9f),
                new System.Numerics.Vector2(0.2f, 1.0f));

            Microsoft.UI.Composition.ScalarKeyFrameAnimation opacity = compositor.CreateScalarKeyFrameAnimation();
            opacity.InsertKeyFrame(0f, 0.35f);
            opacity.InsertKeyFrame(1f, 1f, ease);
            opacity.Duration = TimeSpan.FromMilliseconds(110);

            Microsoft.UI.Composition.Vector3KeyFrameAnimation translate = compositor.CreateVector3KeyFrameAnimation();
            translate.InsertKeyFrame(0f, new System.Numerics.Vector3(0f, 6f, 0f));
            translate.InsertKeyFrame(1f, System.Numerics.Vector3.Zero, ease);
            translate.Duration = TimeSpan.FromMilliseconds(130);

            visual.StartAnimation(nameof(visual.Opacity), opacity);
            visual.StartAnimation("Translation", translate);
        }
        catch (Exception)
        {
            // Composition unavailable.
        }
    }

    // --- content building -------------------------------------------------------

    private static T? Res<T>(string key) where T : class => Theme.Lookup(key) as T;

    private void RunAfterDismiss(Action action)
    {
        Dismiss();
        DispatcherQueue.TryEnqueue(() => action());
    }

    private void BuildContent(TrayMenuState state, ElementTheme theme)
    {
        _body.Children.Clear();
        _body.Children.Add(BuildHeader(state));
        _body.Children.Add(Divider());

        if (state.UnreadChats.Count > 0)
        {
            _body.Children.Add(BuildUnreadHeader(state.UnreadCount));
            foreach (TrayUnreadChat chat in state.UnreadChats)
            {
                _body.Children.Add(BuildUnreadRow(chat, () => RunAfterDismiss(() => state.OpenChat(chat.Id))));
            }
            _body.Children.Add(Divider());
        }

        string openLabel = state.WindowVisible ? Strings.T("Hide to tray") : Strings.T("Open WinZap");
        string openIcon = state.WindowVisible ? FluentIcons.ToTray : FluentIcons.FromTray;
        _body.Children.Add(ActionRow(Icon(openIcon), openLabel, state.GlobalHotKey, () => RunAfterDismiss(state.ToggleWindow)));

        if (!state.Locked)
        {
            _body.Children.Add(ActionRow(Icon(FluentIcons.Search), Strings.T("Quick switch"), "Ctrl+K", () => RunAfterDismiss(state.OpenQuickSwitch)));

            if (state.MarkAllRead is Action markAll)
            {
                _body.Children.Add(ActionRow(Icon(FluentIcons.MailRead), Strings.T("Mark all as read"), "", () => RunAfterDismiss(markAll)));
            }

            string muteLabel = state.NotificationsMuted ? Strings.T("Unmute notifications") : Strings.T("Mute notifications");
            string muteIcon = state.NotificationsMuted ? FluentIcons.BellOff : FluentIcons.Bell;
            string muteHint = state.NotificationsMuted ? Strings.T("Muted") : "";
            _body.Children.Add(ActionRow(Icon(muteIcon), muteLabel, muteHint, () => RunAfterDismiss(state.ToggleMute), highlightHint: state.NotificationsMuted));

            string dndLabel = state.DndMode ? Strings.T("Resume from Do Not Disturb") : Strings.T("Do Not Disturb");
            // Beside the row above it would pass for another way to mute.
            string dndHint = state.DndMode ? Strings.T("Paused") : Strings.T("Pauses the connection");
            _body.Children.Add(ActionRow(Icon(FluentIcons.Moon), dndLabel, dndHint, () => RunAfterDismiss(state.ToggleDnd), highlightHint: state.DndMode));

            if (state.CanLock)
            {
                _body.Children.Add(ActionRow(Icon(FluentIcons.Lock), Strings.T("Lock WinZap"), "", () => RunAfterDismiss(state.LockApp)));
            }

            _body.Children.Add(ActionRow(Icon(FluentIcons.Settings), Strings.T("Settings"), "", () => RunAfterDismiss(state.OpenSettings)));
        }
        _body.Children.Add(Divider());
        _body.Children.Add(ActionRow(Icon(FluentIcons.Power), Strings.T("Quit"), "", () => RunAfterDismiss(state.Quit)));
    }

    private static FrameworkElement BuildHeader(TrayMenuState state)
    {
        var row = new Grid
        {
            Padding = new Thickness(10, 6, 10, 6),
            ColumnSpacing = 12,
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        row.Children.Add(Logo.Make(16));

        var name = new TextBlock
        {
            Text = "WinZap",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(name, 1);
        row.Children.Add(name);

        Windows.UI.Color dotColor = state.DndMode
            ? ColorHelper.FromArgb(0xFF, 0xA8, 0x55, 0xF7)
            : state.Connected
                ? ColorHelper.FromArgb(0xFF, 0x25, 0xD3, 0x66)
                : state.Connecting
                    ? ColorHelper.FromArgb(0xFF, 0xF5, 0x9E, 0x0B)
                    : ColorHelper.FromArgb(0xFF, 0x8E, 0x8E, 0x93);
        string statusLabel = state.DndMode
            ? Strings.T("Do Not Disturb")
            : state.Connected
                ? Strings.T("Connected")
                : state.Connecting
                    ? Strings.T("Connecting…")
                    : Strings.T("Offline");

        var status = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        status.Children.Add(new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = new SolidColorBrush(dotColor),
            VerticalAlignment = VerticalAlignment.Center,
        });
        status.Children.Add(new TextBlock
        {
            Text = statusLabel,
            FontSize = 12,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        Grid.SetColumn(status, 2);
        row.Children.Add(status);
        return row;
    }

    private static FrameworkElement BuildUnreadHeader(int count)
    {
        var row = new Grid
        {
            Padding = new Thickness(10, 4, 10, 2),
            ColumnSpacing = 8,
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        row.Children.Add(new TextBlock
        {
            Text = Strings.T("Unread"),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var pill = new Border
        {
            MinWidth = 18,
            Height = 18,
            Padding = new Thickness(5, 0, 5, 0),
            CornerRadius = new CornerRadius(9),
            Background = Res<Brush>("AccentFillColorDefaultBrush"),
            Child = new TextBlock
            {
                Text = count > 99 ? "99+" : count.ToString(),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Res<Brush>("TextOnAccentFillColorPrimaryBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        Grid.SetColumn(pill, 1);
        row.Children.Add(pill);
        return row;
    }

    private static Button BuildUnreadRow(TrayUnreadChat chat, Action click)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        PersonPicture face = Faces.Make(chat.Id, chat.Name, 26, chat.Avatar, chat.IsGroup);
        face.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(face);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        var nameBlock = new TextBlock
        {
            Text = chat.Name,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };
        if (chat.Verified)
        {
            var titleRow = new Grid { HorizontalAlignment = HorizontalAlignment.Left, ColumnSpacing = 4 };
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            titleRow.Children.Add(nameBlock);
            FrameworkElement badge = SmallVerifiedBadge();
            Grid.SetColumn(badge, 1);
            titleRow.Children.Add(badge);
            text.Children.Add(titleRow);
        }
        else
        {
            text.Children.Add(nameBlock);
        }
        if (chat.Preview.Length > 0)
        {
            text.Children.Add(new TextBlock
            {
                Text = chat.Preview,
                FontSize = 11.5,
                Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            });
        }
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var badges = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (chat.Mentioned)
        {
            badges.Children.Add(new Border
            {
                MinWidth = 18,
                Height = 18,
                Padding = new Thickness(4, 0, 4, 0),
                CornerRadius = new CornerRadius(9),
                VerticalAlignment = VerticalAlignment.Center,
                Background = Res<Brush>("AccentFillColorDefaultBrush"),
                Child = new TextBlock
                {
                    Text = "@",
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Res<Brush>("TextOnAccentFillColorPrimaryBrush"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            });
        }
        badges.Children.Add(chat.Unread > 0
            ? new Border
            {
                MinWidth = 18,
                Height = 18,
                Padding = new Thickness(5, 0, 5, 0),
                CornerRadius = new CornerRadius(9),
                VerticalAlignment = VerticalAlignment.Center,
                Background = Res<Brush>("AccentFillColorDefaultBrush"),
                Child = new TextBlock
                {
                    Text = chat.Unread > 99 ? "99+" : chat.Unread.ToString(),
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Res<Brush>("TextOnAccentFillColorPrimaryBrush"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            }
            : new Ellipse
            {
                Width = 8,
                Height = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Fill = Res<Brush>("AccentFillColorDefaultBrush"),
            });
        Grid.SetColumn(badges, 2);
        grid.Children.Add(badges);

        return MenuButton(grid, new Thickness(10, 5, 10, 5), click);
    }

    /// <summary>Each is drawn with a clear edge round it, which goes past the
    /// column: what is seen of it is as large as the logo above.</summary>
    private static FrameworkElement Icon(string data)
    {
        FrameworkElement icon = FluentIcons.Make(data, 18);
        icon.Margin = new Thickness(-1);
        return icon;
    }

    private static Button ActionRow(FrameworkElement icon, string label, string hint, Action click, bool highlightHint = false)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        grid.Children.Add(icon);

        var text = new TextBlock
        {
            Text = label,
            FontSize = 13.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        if (hint.Length > 0)
        {
            var right = new TextBlock
            {
                Text = hint,
                FontSize = 12,
                Margin = new Thickness(16, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = highlightHint
                    ? Res<Brush>("AccentTextFillColorPrimaryBrush")
                    : Res<Brush>("TextFillColorSecondaryBrush"),
            };
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);
        }

        Button row = MenuButton(grid, new Thickness(10, 6, 10, 6), click);
        row.Tag = ActionTag;
        return row;
    }

    private static Button MenuButton(FrameworkElement content, Thickness padding, Action click)
    {
        var button = new Button
        {
            Content = content,
            Padding = padding,
            MinHeight = 0,
            MinWidth = 0,
            CornerRadius = new CornerRadius(4),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        button.Resources["ButtonBackgroundPointerOver"] = Res<Brush>("SubtleFillColorSecondaryBrush");
        button.Resources["ButtonBackgroundPressed"] = Res<Brush>("SubtleFillColorTertiaryBrush");
        button.Resources["ButtonForegroundPointerOver"] = Res<Brush>("TextFillColorPrimaryBrush");
        button.Resources["ButtonForegroundPressed"] = Res<Brush>("TextFillColorSecondaryBrush");
        button.Resources["ButtonBorderBrushPointerOver"] = new SolidColorBrush(Colors.Transparent);
        button.Resources["ButtonBorderBrushPressed"] = new SolidColorBrush(Colors.Transparent);
        Cursors.Hand(button);
        button.Click += (_, _) => click();
        return button;
    }

    private static Border Divider() => new()
    {
        Height = 1,
        Margin = new Thickness(-4, 3, -4, 3),
        Background = Res<Brush>("DividerStrokeColorDefaultBrush"),
    };

    private static FrameworkElement SmallVerifiedBadge()
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = ShapeOf(FluentIcons.Filled.Verified),
            Fill = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x00, 0x7B, 0xFC)),
        });
        canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = ShapeOf(FluentIcons.Filled.VerifiedTick),
            Fill = new SolidColorBrush(Colors.White),
        });
        return new Viewbox
        {
            Width = 13,
            Height = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Child = canvas,
        };
    }

    // --- Win32 interop ----------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint pt, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(IntPtr hwnd, int index, nint value);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, uint attribute, ref int value, int size);
}
