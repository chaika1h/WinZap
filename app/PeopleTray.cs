using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;

namespace WinZap;

/// <summary>
/// Those picked so far, along the foot of a <see cref="PeopleWindow"/>: a face
/// and a first name each, and a click on one takes them out again. It comes up
/// over the list with the first of them and goes with the last.
/// </summary>
internal sealed class PeopleTray
{
    public const double High = 84;
    private const double Each = 64, Face = 40;

    private readonly Action<PersonPicture, PersonRow> _face;
    private readonly Action<PersonRow> _drop;
    private readonly StackPanel _row;
    private readonly ScrollViewer _scroll;
    private readonly List<(string Id, Button Shown)> _people = new();

    /// <summary>Over the foot of what it is in, which cuts off what is below.</summary>
    public Grid View { get; }

    /// <summary>It stands there in full, or has begun to go: the list ends
    /// over it, or doesn't.</summary>
    public event Action<bool>? Stands;

    /// <param name="face">Shows somebody's picture.</param>
    /// <param name="drop">Somebody was clicked: out with them.</param>
    public PeopleTray(Action<PersonPicture, PersonRow> face, Action<PersonRow> drop)
    {
        _face = face;
        _drop = drop;
        _row = new StackPanel { Orientation = Orientation.Horizontal, Padding = new Thickness(12, 0, 12, 0) };
        _scroll = new ScrollViewer
        {
            Content = _row,
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsTabStop = false,
        };
        _scroll.PointerWheelChanged += (_, args) =>
        {
            int turned = args.GetCurrentPoint(_scroll).Properties.MouseWheelDelta;
            if (turned != 0 && _scroll.ScrollableWidth > 0)
            {
                args.Handled = true;
                _scroll.ChangeView(_scroll.HorizontalOffset - turned * 0.75, null, null, false);
            }
        };
        // The dialog's own two grounds, one on the other: the rows under it
        // are not to be seen through it.
        View = new Grid
        {
            Height = High,
            VerticalAlignment = VerticalAlignment.Bottom,
            Visibility = Visibility.Collapsed,
            Background = Theme.Brush("SolidBackgroundFillColorBaseBrush"),
            Children =
            {
                new Border
                {
                    Background = Theme.Brush("LayerFillColorAltBrush"),
                    BorderBrush = Theme.Brush("DividerStrokeColorDefaultBrush"),
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    Child = _scroll,
                },
            },
        };
        AutomationProperties.SetName(View, Strings.T("Selected"));
    }

    public void Add(PersonRow person)
    {
        Button shown = Make(person);
        _people.Add((person.Id, shown));
        _row.Children.Add(shown);
        if (_people.Count == 1)
        {
            Come();
            return;
        }
        Motion.SlideUp(shown, distance: 10, milliseconds: Motion.Normal);
        _scroll.UpdateLayout();
        _scroll.ChangeView(_scroll.ScrollableWidth, null, null, !Motion.Enabled);
    }

    /// <summary>Those picked before the window opened: there from the start.</summary>
    public void Start(IReadOnlyList<PersonRow> people)
    {
        foreach (PersonRow person in people)
        {
            Button shown = Make(person);
            _people.Add((person.Id, shown));
            _row.Children.Add(shown);
        }
        View.Visibility = Visibility.Visible;
        Stands?.Invoke(true);
    }

    public void Remove(PersonRow person)
    {
        int at = _people.FindIndex(one => one.Id == person.Id);
        if (at < 0)
        {
            return;
        }
        if (_people.Count == 1)
        {
            // It goes with them still in it.
            _people.Clear();
            Go();
            return;
        }
        _row.Children.Remove(_people[at].Shown);
        _people.RemoveAt(at);
        foreach ((_, Button after) in _people.Skip(at))
        {
            Motion.SlideAlong(after, Each);
        }
    }

    // --- coming and going -------------------------------------------------------

    private void Come()
    {
        // Come back while on its way out, with who went last still in it.
        foreach (UIElement old in _row.Children.Where(shown => !ReferenceEquals(shown, _people[0].Shown)).ToList())
        {
            _row.Children.Remove(old);
        }
        View.Visibility = Visibility.Visible;
        View.IsHitTestVisible = true;
        Move(High, 0, Motion.Gentle, Motion.DecelerateMax, () => Stands?.Invoke(true));
    }

    private void Go()
    {
        // Who went last is still seen in it: a second click isn't for them.
        View.IsHitTestVisible = false;
        Stands?.Invoke(false);
        Move(0, High, Motion.Fast, Motion.EasyEase, () =>
        {
            View.Visibility = Visibility.Collapsed;
            _row.Children.Clear();
        });
    }

    private void Move(double from, double to, int milliseconds, (double, double, double, double) curve, Action done)
    {
        Motion.AtRest(View);
        if (!Motion.Enabled)
        {
            Motion.Cancel(View);
            done();
            return;
        }
        var storyboard = new Storyboard();
        storyboard.Children.Add(Motion.Tween(View, "(UIElement.RenderTransform).(TranslateTransform.Y)", from, to, milliseconds, curve));
        bool come = to == 0;
        storyboard.Completed += (_, _) =>
        {
            // Not if it has turned round meanwhile.
            if (come == _people.Count > 0)
            {
                done();
            }
        };
        Motion.Play(View, storyboard);
    }

    // --- one of them --------------------------------------------------------------

    private Button Make(PersonRow person)
    {
        var face = new PersonPicture { Width = Face, Height = Face };
        Faces.Show(face, person.Id, person.Name, null, person.Group);
        Faces.Wait(face);
        _face(face, person);
        FrameworkElement cross = FluentIcons.MakeSmall(FluentIcons.Small.Dismiss, 9, Theme.Brush("SolidBackgroundFillColorBaseBrush"));
        cross.HorizontalAlignment = HorizontalAlignment.Center;
        // On a ring of the ground's colour, cut out of the picture.
        var mark = new Grid
        {
            Width = 22,
            Height = 22,
            Margin = new Thickness(0, -5, -6, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Opacity = 0,
            IsHitTestVisible = false,
            Children =
            {
                new Ellipse { Fill = Theme.Brush("SolidBackgroundFillColorBaseBrush") },
                new Ellipse { Fill = Theme.Brush("LayerFillColorAltBrush") },
                new Ellipse { Fill = Theme.Brush("TextFillColorSecondaryBrush"), Margin = new Thickness(2) },
                cross,
            },
        };
        if (Motion.Enabled)
        {
            mark.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Faster) };
        }
        TextBlock name = InfoPieces.Words(Short(person), 11.5, second: true);
        name.HorizontalAlignment = HorizontalAlignment.Center;
        var button = new Button
        {
            Width = Each,
            Height = High - 1,
            MinWidth = 0,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            // The search box keeps the typing.
            AllowFocusOnInteraction = false,
            Content = new StackPanel
            {
                Width = Each - 4,
                Spacing = 5,
                Children =
                {
                    new Grid { Width = Face, Height = Face, HorizontalAlignment = HorizontalAlignment.Center, Children = { face, mark } },
                    name,
                },
            },
        };
        foreach (string state in new[] { "ButtonBackgroundPointerOver", "ButtonBackgroundPressed" })
        {
            button.Resources[state] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
        Cursors.Hand(button);
        string tip = Strings.F($"Take {person.Name} out");
        ToolTipService.SetToolTip(button, tip);
        AutomationProperties.SetName(button, tip);
        button.PointerEntered += (_, _) => mark.Opacity = 1;
        button.PointerExited += (_, _) => mark.Opacity = 0;
        button.GotFocus += (_, _) => mark.Opacity = 1;
        button.LostFocus += (_, _) => mark.Opacity = 0;
        button.Click += (_, _) => _drop(person);
        return button;
    }

    /// <summary>A first name; a group's whole, as a number is.</summary>
    private static string Short(PersonRow person)
    {
        string name = person.Name.Trim();
        int first = name.IndexOf(' ');
        return person.Group || first <= 0 || !name.Any(char.IsLetter) ? name : name[..first];
    }
}
