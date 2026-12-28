using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace WinZap;

internal enum ToastKind
{
    Success,
    Info,
    Error,
}

/// <summary>
/// Short notices as WhatsApp gives them: a small pill near the bottom of the
/// window, its colours the reverse of the window's, with an icon, the text
/// and maybe one action ("Undo"). It slides up, stays a few seconds (longer
/// for a long text or an error, and while the pointer is over it), and
/// fades away. A click on it puts it away at once.
/// </summary>
public sealed partial class MainWindow
{
    private Border? _toast;
    private FontIcon _toastIcon = null!;
    private TextBlock _toastText = null!;
    private Button _toastAction = null!;
    private Action? _toastClick;
    private DispatcherTimer? _toastTimer;
    private Storyboard? _toastMotion;

    /// <summary>Errors, from anywhere: the engine, a failed send, a crash.</summary>
    public void ShowError(string text) => Toast(text, ToastKind.Error);

    private ToastKind _toastKind = ToastKind.Info;

    private static Brush ToastIconBrush(ToastKind kind) => kind switch
    {
        ToastKind.Success => Res<Brush>("SystemFillColorSuccessBrush")
            ?? new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0xFF, 0x3C, 0xC1, 0x62)),
        ToastKind.Error => Res<Brush>("SystemFillColorCriticalBrush")
            ?? new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0xFF, 0xFF, 0x6B, 0x6B)),
        _ => Res<Brush>("AccentTextFillColorPrimaryBrush")
            ?? Res<Brush>("AccentFillColorDefaultBrush")
            ?? new SolidColorBrush(Microsoft.UI.Colors.DeepSkyBlue),
    };

    private void Toast(string text, ToastKind kind = ToastKind.Info, string? action = null, Action? click = null)
    {
        if (string.IsNullOrWhiteSpace(text) || _locked || _closing || _quitting)
        {
            return;
        }
        _toast ??= BuildToast();
        _toastKind = kind;
        _toastIcon.Glyph = kind switch
        {
            ToastKind.Success => "",
            ToastKind.Error => "",
            _ => "",
        };
        _toastIcon.Foreground = ToastIconBrush(kind);
        _toastText.Text = text;
        _toastAction.Content = action;
        _toastAction.Visibility = action is null ? Visibility.Collapsed : Visibility.Visible;
        _toastClick = click;

        // Long enough to read: a few seconds, more for more words, and more
        // again for something that went wrong.
        double seconds = Math.Clamp(3 + text.Length / 25.0, 4, 10) + (kind == ToastKind.Error ? 2 : 0);
        _toastTimer ??= new DispatcherTimer();
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(seconds);
        _toastTimer.Tick -= ToastTimedOut;
        _toastTimer.Tick += ToastTimedOut;

        bool showing = _toast.Visibility == Visibility.Visible && _toast.Opacity > 0.99;
        _toast.Visibility = Visibility.Visible;
        if (!showing)
        {
            Animate(_toast, from: 0, to: 1, fromY: 14, toY: 0, milliseconds: 200, decelerate: true);
        }
        _toastTimer.Start();
        if (FrameworkElementAutomationPeer.FromElement(_toastText) is AutomationPeer peer)
        {
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private Border BuildToast()
    {
        // Frosted Fluent Acrylic pill matching the floating date pill, typing strip, and composer card.
        Brush? back = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("SolidBackgroundFillColorTertiaryBrush");
        Brush? border = Res<Brush>("SurfaceStrokeColorFlyoutBrush") ?? Res<Brush>("CardStrokeColorDefaultBrush");
        Brush? fore = Res<Brush>("TextFillColorPrimaryBrush");
        _toastIcon = new FontIcon { FontSize = 18, Foreground = ToastIconBrush(ToastKind.Info), VerticalAlignment = VerticalAlignment.Center };
        _toastText = new TextBlock
        {
            Foreground = fore,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 4,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        };
        AutomationProperties.SetLiveSetting(_toastText, AutomationLiveSetting.Polite);
        _toastAction = new Button
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 4, 12, 5),
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Visibility = Visibility.Collapsed,
        };
        _toastAction.Click += (_, _) =>
        {
            Action? click = _toastClick;
            HideToast();
            click?.Invoke();
        };
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(_toastIcon);
        Grid.SetColumn(_toastText, 1);
        row.Children.Add(_toastText);
        Grid.SetColumn(_toastAction, 2);
        row.Children.Add(_toastAction);

        var toast = new Border
        {
            Child = row,
            Background = back,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 10, 12, 10),
            MinHeight = 46,
            MinWidth = 240,
            MaxWidth = 520,
            // Over the chat list, as WhatsApp's, clear of the sidebar.
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(72, 0, 16, 24),
            Visibility = Visibility.Collapsed,
            Opacity = 0,
            RenderTransform = new TranslateTransform(),
            Shadow = new ThemeShadow(),
            Translation = new Vector3(0, 0, 32),
        };
        Theme.Changed += () =>
        {
            toast.Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("SolidBackgroundFillColorTertiaryBrush");
            toast.BorderBrush = Res<Brush>("SurfaceStrokeColorFlyoutBrush") ?? Res<Brush>("CardStrokeColorDefaultBrush");
            _toastText.Foreground = Res<Brush>("TextFillColorPrimaryBrush");
            _toastIcon.Foreground = ToastIconBrush(_toastKind);
        };
        Cursors.Clickable(toast);
        toast.Tapped += (_, args) =>
        {
            if (args.OriginalSource is not DependencyObject source || !IsInside(source, _toastAction))
            {
                HideToast();
            }
        };
        // Held while the pointer is over it, for a longer look.
        toast.PointerEntered += (_, _) => _toastTimer?.Stop();
        toast.PointerExited += (_, _) => _toastTimer?.Start();
        Grid.SetRowSpan(toast, Math.Max(1, Root.RowDefinitions.Count));
        Grid.SetColumnSpan(toast, Math.Max(1, Root.ColumnDefinitions.Count));
        Canvas.SetZIndex(toast, 200);
        Root.Children.Add(toast);
        return toast;
    }

    private void ToastTimedOut(object? sender, object args) => HideToast();

    private void HideToast()
    {
        _toastTimer?.Stop();
        if (_toast is not { Visibility: Visibility.Visible } toast)
        {
            return;
        }
        Animate(toast, from: toast.Opacity, to: 0, fromY: 0, toY: 8, milliseconds: 140, decelerate: false,
            done: () => toast.Visibility = Visibility.Collapsed);
    }

    /// <summary>In with Fluent's decelerate curve; out, quicker, accelerating.</summary>
    private void Animate(Border toast, double from, double to, double fromY, double toY, int milliseconds, bool decelerate, Action? done = null)
    {
        _toastMotion?.Stop();
        toast.Opacity = to;
        if (toast.RenderTransform is TranslateTransform move)
        {
            move.Y = toY;
        }
        var ease = new CubicEase { EasingMode = decelerate ? EasingMode.EaseOut : EasingMode.EaseIn };
        var fade = new DoubleAnimation { From = from, To = to, Duration = TimeSpan.FromMilliseconds(milliseconds), EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        Storyboard.SetTarget(fade, toast);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var slide = new DoubleAnimation { From = fromY, To = toY, Duration = TimeSpan.FromMilliseconds(milliseconds), EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        Storyboard.SetTarget(slide, toast);
        Storyboard.SetTargetProperty(slide, "(UIElement.RenderTransform).(TranslateTransform.Y)");
        var storyboard = new Storyboard();
        storyboard.Children.Add(fade);
        storyboard.Children.Add(slide);
        storyboard.Completed += (_, _) =>
        {
            if (ReferenceEquals(_toastMotion, storyboard))
            {
                _toastMotion = null;
                done?.Invoke();
            }
        };
        _toastMotion = storyboard;
        storyboard.Begin();
    }
}
