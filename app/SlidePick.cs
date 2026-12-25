using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace WinZap;

/// <summary>
/// One of a few, side by side, all of them seen: a plate slides under the one
/// picked.
/// </summary>
internal sealed class SlidePick
{
    private const double High = 36, Inset = 3;

    /// <summary>The plate: it stands out of the ground it slides on.</summary>
    private static readonly SolidColorBrush Raised = Theme.Paired(
        Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), Windows.UI.Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));

    private readonly TranslateTransform _move = new();
    private readonly Border _plate;
    private readonly Button[] _choices;
    private readonly string[] _names;
    private readonly Grid _inside;
    private Storyboard? _run;

    public Border View { get; }

    public int Picked { get; private set; }

    /// <param name="choices">Each one's icon and word.</param>
    /// <param name="picked">Told which one was clicked, when it is another.</param>
    public SlidePick(string name, IReadOnlyList<(string Icon, string Words)> choices, Action<int> picked)
    {
        _names = choices.Select(choice => choice.Words).ToArray();
        _plate = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(5),
            Background = Raised,
            BorderBrush = Theme.Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            RenderTransform = _move,
        };
        // The Tab key stops at it once; the arrows go along it.
        _inside = new Grid
        {
            Children = { _plate },
            TabFocusNavigation = KeyboardNavigationMode.Once,
            XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled,
        };
        Grid.SetColumnSpan(_plate, choices.Count);
        _choices = new Button[choices.Count];
        var nothing = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        for (int index = 0; index < choices.Count; index++)
        {
            int which = index;
            var face = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { FluentIcons.Make(choices[index].Icon, 17), InfoPieces.Words(choices[index].Words, 13.5) },
            };
            Button button = PanelTab.Quiet(face, High - (2 * Inset) - 2, 5);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Resources["ButtonBackgroundPointerOver"] = nothing;
            button.Resources["ButtonBackgroundPressed"] = nothing;
            button.Click += (_, _) =>
            {
                if (Pick(which))
                {
                    picked(which);
                }
            };
            Cursors.Hand(button);
            _inside.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(button, index);
            _inside.Children.Add(button);
            _choices[index] = button;
        }
        _inside.SizeChanged += (_, args) =>
        {
            _plate.Width = args.NewSize.Width / _choices.Length;
            _run?.Stop();
            _move.X = _plate.Width * Picked;
        };
        View = new Border
        {
            Height = High,
            Padding = new Thickness(Inset),
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Background = PanelSearch.Ground,
            BorderBrush = PanelSearch.Line,
            Child = _inside,
        };
        AutomationProperties.SetName(View, name);
        Say();
    }

    /// <summary>The keyboard starts at the one picked.</summary>
    public void Focus() => _choices[Picked].Focus(FocusState.Programmatic);

    /// <returns>It is another than was picked.</returns>
    private bool Pick(int which)
    {
        if (which == Picked)
        {
            return false;
        }
        double from = _move.X, to = _plate.Width * which;
        Picked = which;
        Say();
        _run?.Stop();
        _move.X = to;
        if (Motion.Enabled && View.IsLoaded)
        {
            Storyboard run = _run = new Storyboard();
            run.Children.Add(Motion.Tween(_move, "X", from, to, Motion.Gentle, Motion.DecelerateMax));
            run.Completed += (_, _) => run.Stop();
            run.Begin();
        }
        return true;
    }

    /// <summary>What a screen reader says of each: the one picked too.</summary>
    private void Say()
    {
        for (int index = 0; index < _choices.Length; index++)
        {
            AutomationProperties.SetName(_choices[index], index == Picked ? $"{_names[index]}, {Strings.T("Selected")}" : _names[index]);
        }
    }
}
