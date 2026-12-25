using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace WinZap;

/// <summary>What a <see cref="PeopleWindow"/> asks for.</summary>
internal sealed class PeopleAsk
{
    public required string Title { get; init; }

    /// <summary>The line under the title: what for, or where to.</summary>
    public string Under { get; init; } = "";

    /// <summary>Whose face stands before that line (the group added to).</summary>
    public PersonRow? About { get; init; }

    /// <summary>That line by how many are chosen, where it tells that.</summary>
    public Func<int, string>? Told { get; init; }

    /// <summary>In the empty search box.</summary>
    public required string Hint { get; init; }

    /// <summary>Who there is, for what is searched for.</summary>
    public required Func<string, List<PersonRow>> Rows { get; init; }

    /// <summary>Several are ticked, and the button goes on; without, a click
    /// on one does.</summary>
    public bool Many { get; init; } = true;

    /// <summary>The button's words, by how many are chosen.</summary>
    public Func<int, string> Act { get; init; } = _ => "";

    /// <summary>Another way to go on, in Cancel's place (the cross is there
    /// still).</summary>
    public string Other { get; init; } = "";

    public int Least { get; init; } = 1;

    public int Most { get; init; } = int.MaxValue;

    /// <summary>What else must be so for the button (a group's name);
    /// <see cref="PeopleWindow.Check"/> asks again.</summary>
    public Func<bool>? Ready { get; init; }

    /// <summary>Those chosen show along the foot of the list.</summary>
    public bool Tray { get; init; } = true;

    /// <summary>The first is lit from the start: Enter goes there.</summary>
    public bool Lit { get; init; }

    public IEnumerable<PersonRow>? Chosen { get; init; }

    /// <summary>Over the search box, and under the list (a caption).</summary>
    public FrameworkElement? Top { get; init; }
    public FrameworkElement? Foot { get; init; }

    /// <summary>What is typed in first, if not the search box.</summary>
    public Control? First { get; init; }
}

/// <summary>Who was picked, and which way on.</summary>
internal sealed record PeopleAnswer(IReadOnlyList<PersonRow> People, bool Other);

/// <summary>
/// The window every question for people or chats is asked in: who it is for at
/// its head, a search box, the list (<see cref="PeopleList"/>), and those
/// picked so far (<see cref="PeopleTray"/>). Always as high as this, however
/// few are found, so that nothing in it moves about.
/// </summary>
internal sealed class PeopleWindow
{
    private const double Wide = 440, HighMany = 660, HighOne = 600;
    /// <summary>What a ContentDialog keeps clear round its content.</summary>
    private const double Padding = 24;
    /// <summary>Its row of buttons, with the line over it and its border.</summary>
    private const double Buttons = 83;
    /// <summary>What is left of the window round it, at the least.</summary>
    private const double Round = 32;

    private readonly XamlRoot _root;
    private readonly PeopleAsk _ask;
    private readonly ContentDialog _dialog;
    private readonly Grid _body;
    private readonly TextBox _search;
    private readonly PeopleList _list;
    private readonly PeopleTray? _tray;
    private readonly TextBlock _under;
    private readonly StackPanel _nobody;
    private readonly TextBlock _nobodyWords;
    private PersonRow? _picked;

    /// <param name="face">Shows somebody's picture in a PersonPicture.</param>
    public PeopleWindow(XamlRoot root, PeopleAsk ask, Action<PersonPicture, PersonRow> face)
    {
        _root = root;
        _ask = ask;
        _list = new PeopleList(face, ask.Many, ask.Chosen);
        _search = new TextBox { PlaceholderText = ask.Hint };
        AutomationProperties.SetName(_search, ask.Hint);

        // Its head: the title, what it is for, and the cross.
        TextBlock title = InfoPieces.Words(ask.Title, 20, strong: true);
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        _under = InfoPieces.Words(ask.Under, 13, second: true);
        var line = new Grid { ColumnSpacing = 7, Margin = new Thickness(0, 3, 0, 0), Children = { _under } };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_under, 1);
        if (ask.About is PersonRow about)
        {
            var small = new PersonPicture { Width = 20, Height = 20 };
            Faces.Show(small, about.Id, about.Name, null, about.Group);
            Faces.Wait(small);
            face(small, about);
            line.Children.Add(small);
        }
        line.Visibility = ask.Under.Length > 0 || ask.Told is not null ? Visibility.Visible : Visibility.Collapsed;
        Button cross = InfoPieces.Tool(FluentIcons.Dismiss, Strings.T("Close"), () => _dialog!.Hide(), width: 32, height: 32, size: 16, second: true);
        cross.VerticalAlignment = VerticalAlignment.Top;
        Grid head = InfoPieces.TwoEnds(12, new StackPanel { Children = { title, line } }, cross);
        head.Padding = new Thickness(20, 18, 12, 0);

        Border field = PanelSearch.Field(_search);
        field.Margin = new Thickness(20, 12, 20, 6);

        _nobodyWords = InfoPieces.Words("", 14, second: true);
        _nobodyWords.TextWrapping = TextWrapping.Wrap;
        _nobodyWords.TextAlignment = TextAlignment.Center;
        _nobody = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(30, 72, 30, 0),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            Children = { FluentIcons.Make(FluentIcons.Search, 28, Theme.Brush("TextFillColorSecondaryBrush")), _nobodyWords },
        };
        // The tray comes up from below it.
        var cut = new RectangleGeometry();
        var middle = new Grid { Clip = cut, Children = { _list.View, _nobody } };
        middle.SizeChanged += (_, args) => cut.Rect = new Windows.Foundation.Rect(default, args.NewSize);
        if (ask is { Many: true, Tray: true })
        {
            _tray = new PeopleTray(face, _list.Pick);
            // Over the list only while it moves: the list then ends at it, and
            // whoever was picked under it is seen again.
            _tray.Stands += stands =>
            {
                _list.View.Margin = new Thickness(0, 0, 0, stands ? PeopleTray.High : 0);
                if (stands && _list.Chosen.Count > 0)
                {
                    _list.View.UpdateLayout();
                    _list.Keep(_list.Chosen[^1]);
                }
            };
            middle.Children.Add(_tray.View);
            if (_list.Chosen.Count > 0)
            {
                _tray.Start(_list.Chosen);
            }
        }

        _body = new Grid { Margin = new Thickness(-Padding) };
        void Row(FrameworkElement? part, bool fills = false)
        {
            if (part is null)
            {
                return;
            }
            Grid.SetRow(part, _body.RowDefinitions.Count);
            _body.RowDefinitions.Add(new RowDefinition { Height = fills ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            _body.Children.Add(part);
        }
        Row(head);
        Row(ask.Top);
        Row(field);
        Row(middle, fills: true);
        Row(ask.Foot is null ? null : new Border
        {
            Padding = new Thickness(20, 10, 20, 10),
            BorderThickness = new Thickness(0, 1, 0, 0),
            BorderBrush = Theme.Brush("DividerStrokeColorDefaultBrush"),
            Child = ask.Foot,
        });

        _dialog = new ContentDialog { XamlRoot = root, RequestedTheme = Theme.Current, Content = _body };
        if (ask.Many)
        {
            _dialog.PrimaryButtonText = ask.Act(0);
            _dialog.SecondaryButtonText = ask.Other;
            _dialog.CloseButtonText = ask.Other.Length > 0 ? "" : Strings.T("Cancel");
            _dialog.DefaultButton = ContentDialogButton.Primary;
        }
        _dialog.Resources["ContentDialogMaxWidth"] = Wide + 2;
        _dialog.Resources["ContentDialogTitleMargin"] = new Thickness(0);
        AutomationProperties.SetName(_dialog, ask.Title);
        _dialog.Opened += (_, _) => (ask.First ?? _search).Focus(FocusState.Programmatic);

        _search.TextChanged += (_, _) => Fill();
        _search.PreviewKeyDown += Typed;
        _list.Clicked += row =>
        {
            _picked = row;
            _dialog.Hide();
        };
        _list.Changed += (row, on) =>
        {
            if (on)
            {
                _tray?.Add(row);
            }
            else
            {
                _tray?.Remove(row);
            }
            Check();
            if (on && _search.Text.Length > 0)
            {
                // Found: on to the next.
                _search.Text = "";
                _search.Focus(FocusState.Programmatic);
            }
        };
        Fill();
        Check();
    }

    /// <summary>Shows it. Null when it was closed with nobody picked.</summary>
    public async Task<PeopleAnswer?> AskAsync()
    {
        void Resized(XamlRoot root, XamlRootChangedEventArgs args) => Fit();
        Fit();
        _root.Changed += Resized;
        try
        {
            Windows.Foundation.IAsyncOperation<ContentDialogResult> asked = _dialog.ShowAsync();
            Motion.DialogComes(_dialog);
            ContentDialogResult result = await asked;
            if (!_ask.Many)
            {
                return _picked is null ? null : new PeopleAnswer(new[] { _picked }, false);
            }
            return result == ContentDialogResult.None ? null : new PeopleAnswer(_list.Chosen, result == ContentDialogResult.Secondary);
        }
        finally
        {
            _root.Changed -= Resized;
        }
    }

    /// <summary>The list again: the address book came, say.</summary>
    public void Fill()
    {
        string query = _search.Text.Trim();
        List<PersonRow> rows = _ask.Rows(query);
        _list.Show(rows, ready: query.Length > 0 || _ask.Lit);
        _nobodyWords.Text = query.Length > 0 ? Strings.F($"“{query}” wasn't found") : Strings.T("Nobody here yet");
        _nobody.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>What the button says, and whether it can be pressed.</summary>
    public void Check()
    {
        int count = _list.Chosen.Count;
        if (_ask.Told is not null)
        {
            _under.Text = _ask.Told(count);
        }
        if (!_ask.Many)
        {
            return;
        }
        _dialog.PrimaryButtonText = _ask.Act(count);
        _dialog.IsPrimaryButtonEnabled = _dialog.IsSecondaryButtonEnabled =
            count >= _ask.Least && count <= _ask.Most && _ask.Ready?.Invoke() != false;
    }

    private void Typed(object sender, KeyRoutedEventArgs args)
    {
        switch (args.Key)
        {
            case VirtualKey.Down:
                _list.Step(+1);
                args.Handled = true;
                break;
            case VirtualKey.Up:
                _list.Step(-1);
                args.Handled = true;
                break;
            // With nobody lit, it presses the button.
            case VirtualKey.Enter:
                args.Handled = _list.PickLit();
                break;
        }
    }

    /// <summary>As high as it is to be, or as the window has room for.</summary>
    private void Fit()
    {
        double below = _ask.Many ? Buttons : 2;
        double high = Math.Min(_ask.Many ? HighMany : HighOne, _root.Size.Height - Round);
        _body.Height = Math.Max(240, high - below);
        _body.Width = Math.Clamp(_root.Size.Width - Round, 320, Wide);
    }
}
