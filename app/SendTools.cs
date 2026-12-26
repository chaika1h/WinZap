using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// One thing to do to what is about to be sent, on the bar under it: an icon
/// and a word, on the accent's soft ground while it is on. In a narrow
/// window the icon alone. When it can't be used, its tooltip says why: a
/// button turned off would show none, so what is round it does.
/// </summary>
internal sealed class SendTool
{
    private const double High = 36;

    private readonly Button _button;
    private readonly Border _soft;
    private readonly TextBlock? _words;
    private readonly Microsoft.UI.Xaml.Shapes.Path? _shape;
    private readonly Grid _inside;
    private readonly StackPanel _face;
    private string _tip;

    /// <param name="icon">One of <see cref="FluentIcons"/>; "" for a word alone.</param>
    /// <param name="words">"" for an icon alone.</param>
    public SendTool(string icon, string words, string tip, Action click)
    {
        _tip = tip;
        StackPanel face = _face = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        if (icon.Length > 0)
        {
            face.Children.Add(FluentIcons.Make(icon, 18, 20, null, out _shape));
        }
        if (words.Length > 0)
        {
            _words = InfoPieces.Words(words, 13);
            face.Children.Add(_words);
        }
        _soft = new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = Theme.Brush("AccentFillColorDefaultBrush"),
            Opacity = 0,
            IsHitTestVisible = false,
        };
        face.Margin = new Thickness(words.Length > 0 ? 11 : 9, 0, words.Length > 0 ? 11 : 9, 0);
        _inside = new Grid { Children = { _soft, face } };
        _button = InfoPieces.Quiet(_inside, High, null, click);
        _button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _button.VerticalContentAlignment = VerticalAlignment.Stretch;
        View = new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Child = _button };
        Say(tip);
    }

    public Border View { get; }

    /// <summary>Something else than an icon: a dot as thick as the pen.</summary>
    public void Wear(FrameworkElement mark)
    {
        mark.HorizontalAlignment = HorizontalAlignment.Center;
        mark.VerticalAlignment = VerticalAlignment.Center;
        _face.Children.Add(new Grid { Width = 14, Children = { mark } });
    }

    public bool On { get; private set; }

    public string Words
    {
        set
        {
            if (_words is not null)
            {
                _words.Text = value;
            }
        }
    }

    public string Icon
    {
        set
        {
            if (_shape is not null)
            {
                _shape.Data = ShapeOf(value);
            }
        }
    }

    /// <summary>Whether its word is shown beside its icon.</summary>
    public bool Wordy
    {
        set
        {
            if (_words is not null && _shape is not null)
            {
                _words.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    public void Set(bool on)
    {
        if (On == on)
        {
            return;
        }
        On = on;
        Brush? ink = Theme.Brush(on ? "AccentTextFillColorPrimaryBrush" : "TextFillColorPrimaryBrush");
        if (_words is not null)
        {
            _words.Foreground = ink;
        }
        if (_shape is not null)
        {
            _shape.Fill = ink;
        }
        Say(_tip);
        if (Motion.Enabled && _soft.IsLoaded)
        {
            Motion.Fade(_soft, on ? 0.16 : 0, Motion.Fast, Motion.DecelerateMin);
        }
        else
        {
            Motion.Cancel(_soft);
            _soft.Opacity = on ? 0.16 : 0;
        }
    }

    /// <param name="why">What it says while it can't be used.</param>
    public void Allow(bool can, string? why = null)
    {
        _button.IsEnabled = can;
        _inside.Opacity = can ? 1 : 0.38;
        ToolTipService.SetToolTip(View, can ? _tip : why ?? _tip);
    }

    private void Say(string tip)
    {
        _tip = tip;
        ToolTipService.SetToolTip(View, tip);
        AutomationProperties.SetName(_button, On ? $"{tip}, {Strings.T("Selected")}" : tip);
    }

    public string Tip
    {
        set => Say(value);
    }
}

/// <summary>
/// The bar the tools are on: one card, floating as the message box does, that
/// holds the tools of what is shown, or those of the one in use in their
/// place.
/// </summary>
internal sealed class SendBar
{
    private readonly List<(StackPanel Row, List<SendTool> Tools)> _sets = new();
    private readonly Grid _inside = new();
    private int _shown = -1;

    public SendBar()
    {
        View = new Border
        {
            Child = new ScrollViewer
            {
                Content = _inside,
                HorizontalScrollMode = ScrollMode.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollMode = ScrollMode.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            },
            HorizontalAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(3),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Background = Theme.Brush("AcrylicInAppFillColorDefaultBrush"),
            BorderBrush = Theme.Brush("SurfaceStrokeColorFlyoutBrush"),
            Shadow = new ThemeShadow(),
            Translation = new System.Numerics.Vector3(0, 0, 16),
            Visibility = Visibility.Collapsed,
        };
    }

    public Border View { get; }

    /// <summary>A set of tools: elements, or null for a line between two
    /// groups. Its number is what <see cref="Show"/> takes.</summary>
    public int Add(IReadOnlyList<object?> pieces)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Visibility = Visibility.Collapsed };
        var tools = new List<SendTool>();
        foreach (object? piece in pieces)
        {
            switch (piece)
            {
                case SendTool tool:
                    tools.Add(tool);
                    row.Children.Add(tool.View);
                    break;
                case UIElement element:
                    row.Children.Add(element);
                    break;
                default:
                    row.Children.Add(new Border
                    {
                        Width = 1,
                        Height = 20,
                        Margin = new Thickness(4, 0, 4, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Background = Theme.Brush("DividerStrokeColorDefaultBrush"),
                    });
                    break;
            }
        }
        _sets.Add((row, tools));
        _inside.Children.Add(row);
        return _sets.Count - 1;
    }

    /// <summary>One set of tools, or none (-1).</summary>
    public void Show(int set)
    {
        if (set == _shown)
        {
            return;
        }
        bool first = _shown < 0;
        _shown = set;
        for (int at = 0; at < _sets.Count; at++)
        {
            _sets[at].Row.Visibility = at == set ? Visibility.Visible : Visibility.Collapsed;
        }
        View.Visibility = set < 0 ? Visibility.Collapsed : Visibility.Visible;
        if (set < 0)
        {
            return;
        }
        if (first)
        {
            Motion.FadeIn(View);
        }
        else
        {
            Motion.SlideUp(_sets[set].Row, distance: 6);
        }
    }

    /// <summary>With words beside the icons, or in a narrow window without.</summary>
    public void Wordy(bool on)
    {
        foreach (SendTool tool in _sets.SelectMany(set => set.Tools))
        {
            tool.Wordy = on;
        }
    }
}
