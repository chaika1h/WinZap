using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;

namespace WinZap;

/// <summary>Where the lock's secret is typed: a PIN, or the password somebody
/// chose before there were PINs.</summary>
internal abstract class LockEntry
{
    public abstract FrameworkElement View { get; }

    /// <summary>What has the keyboard.</summary>
    public PasswordBox Box { get; } = new() { PasswordRevealMode = PasswordRevealMode.Hidden };

    /// <summary>All of it is typed.</summary>
    public Action<string>? Entered { get; set; }

    /// <summary>Something was typed: what was said of the last one no longer holds.</summary>
    public Action? Typed { get; set; }

    /// <summary>What was typed is being looked at, or there is a wait.</summary>
    protected bool Held { get; private set; }

    public static LockEntry Make(bool pin, double cell = 46) => pin ? new PinEntry(cell) : new PasswordEntry();

    public void Focus() => Box.Focus(FocusState.Programmatic);

    /// <summary>The keyboard is its own as a window opens; asked for again a
    /// moment later, when the window gave it to its first button instead.</summary>
    public void FocusIn(ContentDialog dialog) => dialog.Opened += (_, _) =>
    {
        Focus();
        dialog.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (Box.FocusState == FocusState.Unfocused)
            {
                Focus();
            }
        });
    };

    /// <summary>Nothing can be typed for now.</summary>
    public virtual void Hold(bool on) => Held = on;

    public virtual void Clear() => Box.Password = "";

    /// <summary>It isn't that: said by a shake, then there to be typed anew.</summary>
    public virtual async Task RefuseAsync()
    {
        Motion.Shake(View);
        await Task.Delay(Motion.Enabled ? 560 : 300);
    }

    /// <summary>It is.</summary>
    public virtual void Accept()
    {
    }
}

/// <summary>Six cells, a digit in each: the last one is all it takes. The box
/// that has the keyboard lies unseen under them.</summary>
internal sealed class PinEntry : LockEntry
{
    public const int Digits = 6;
    private const double Dot = 12;

    private readonly Grid _view = new() { HorizontalAlignment = HorizontalAlignment.Center, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly List<(Border Cell, Ellipse Dot)> _cells = new();
    private int _shown;
    private bool _focused;

    public override FrameworkElement View => _view;

    public PinEntry(double cell)
    {
        Box.MaxLength = Digits;
        Box.Opacity = 0;
        Box.MinHeight = 0;
        Box.InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.NumericPin) } };
        AutomationProperties.SetName(Box, Strings.T("PIN"));
        _view.Children.Add(Box);
        // All over the box: clicked, that would put its caret between the
        // digits. (Not made one that can't be clicked: it then has the
        // keyboard, and takes nothing typed.)
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = cell / 5, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        for (int at = 0; at < Digits; at++)
        {
            var dot = new Ellipse
            {
                Width = Dot,
                Height = Dot,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                RenderTransform = new ScaleTransform { ScaleX = 0, ScaleY = 0 },
            };
            var box = new Border
            {
                Width = cell,
                Height = Math.Round(cell * 1.16),
                CornerRadius = new CornerRadius(12),
                Background = Theme.Brush("ControlFillColorDefaultBrush"),
                Child = new Grid { RenderTransform = new TranslateTransform(), Children = { dot } },
            };
            _cells.Add((box, dot));
            row.Children.Add(box);
        }
        _view.Children.Add(row);
        _view.PointerPressed += (_, args) =>
        {
            Box.Focus(FocusState.Pointer);
            args.Handled = true;
        };
        Box.GotFocus += (_, _) => Point(true);
        Box.LostFocus += (_, _) => Point(false);
        Box.PreviewKeyDown += (_, args) => args.Handled = Held && args.Key != VirtualKey.Tab || NoDigit(args.Key);
        Box.PasswordChanged += (_, _) => Changed();
        Look();
    }

    /// <summary>Letters, and what would move the caret out of its place at the end.</summary>
    private static bool NoDigit(VirtualKey key) =>
        key is (>= VirtualKey.A and <= VirtualKey.Z) or VirtualKey.Space or VirtualKey.Left or VirtualKey.Right or VirtualKey.Home or VirtualKey.End or VirtualKey.Up or VirtualKey.Down;

    private void Point(bool focused)
    {
        _focused = focused;
        Look();
    }

    private void Changed()
    {
        string typed = Box.Password;
        if (!typed.All(char.IsAsciiDigit))
        {
            // Keep digits entered so far when a non-digit key (or paste) slips through.
            Box.Password = string.Concat(typed.Where(char.IsAsciiDigit));
            return;
        }
        for (int at = 0; at < Digits; at++)
        {
            if (at < typed.Length != at < _shown)
            {
                if (at < typed.Length)
                {
                    Motion.Spring(_cells[at].Dot, 1);
                }
                else
                {
                    Motion.Scale(_cells[at].Dot, 0, still: false);
                }
            }
        }
        _shown = typed.Length;
        Look();
        if (typed.Length > 0)
        {
            Typed?.Invoke();
        }
        if (typed.Length == Digits && !Held)
        {
            Entered?.Invoke(typed);
        }
    }

    /// <summary>The cells' edges: the one to be typed in next stands out.</summary>
    private void Look(Brush? all = null)
    {
        for (int at = 0; at < Digits; at++)
        {
            (Border cell, Ellipse dot) = _cells[at];
            bool next = all is null && _focused && !Held && at == _shown;
            cell.BorderBrush = all ?? Theme.Brush(next ? "AccentFillColorDefaultBrush" : "SurfaceStrokeColorDefaultBrush");
            cell.BorderThickness = new Thickness(next ? 2 : 1);
            dot.Fill = all ?? Theme.Brush("TextFillColorPrimaryBrush");
        }
    }

    public override void Hold(bool on)
    {
        base.Hold(on);
        Look();
    }

    public override async Task RefuseAsync()
    {
        Look(InfoPieces.Danger);
        await base.RefuseAsync();
        Clear();
        Look();
    }

    public override void Accept()
    {
        for (int at = 0; at < Digits; at++)
        {
            (Border cell, Ellipse dot) = _cells[at];
            dot.Fill = Theme.Brush("AccentFillColorDefaultBrush");
            Motion.Hop((FrameworkElement)cell.Child, at);
        }
    }
}

/// <summary>A password, as it was before there were PINs.</summary>
internal sealed class PasswordEntry : LockEntry
{
    private readonly Grid _view;

    public override FrameworkElement View => _view;

    public PasswordEntry()
    {
        Box.PlaceholderText = Strings.T("Password");
        Box.PasswordRevealMode = PasswordRevealMode.Peek;
        Box.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(Box, Strings.T("Password"));
        Button go = InfoPieces.Tool(FluentIcons.ChevronRight, Strings.T("Unlock"), Enter, 36, 32);
        Box.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter)
            {
                args.Handled = true;
                Enter();
            }
        };
        Box.PasswordChanged += (_, _) =>
        {
            if (Box.Password.Length > 0)
            {
                Typed?.Invoke();
            }
        };
        _view = InfoPieces.TwoEnds(4, Box, go);
        _view.Width = 300;
        _view.HorizontalAlignment = HorizontalAlignment.Center;
        void Enter()
        {
            if (!Held && Box.Password.Length > 0)
            {
                Entered?.Invoke(Box.Password);
            }
        }
    }

    public override async Task RefuseAsync()
    {
        await base.RefuseAsync();
        Box.SelectAll();
    }
}
