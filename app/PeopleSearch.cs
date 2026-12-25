using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace WinZap;

/// <summary>
/// The search of the people a card of the info pane lists: a button at the
/// card's head, and the box it brings, with the cursor in it. Pressed again,
/// or Esc in the box, it goes, and what was searched with it.
/// </summary>
internal sealed class PeopleSearch
{
    /// <summary>What it is at, for the one made in its place as the info is
    /// built again (its people changed) in the middle of typing.</summary>
    public sealed record State(string Text, int At, bool Typing);

    private readonly Action<string> _changed;
    /// <summary>What was last searched for: a box tells of its text again,
    /// later, when that was set from here.</summary>
    private string _wanted = "";

    /// <param name="changed">What is searched for now; empty, all of them.</param>
    public PeopleSearch(Action<string> changed)
    {
        _changed = changed;
        Box = new TextBox
        {
            PlaceholderText = Strings.T("Search members"),
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(10, 0, 10, 8),
        };
        Box.TextChanged += (_, _) => Look();
        Box.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Escape)
            {
                args.Handled = true;
                Close();
                Tool!.Focus(FocusState.Keyboard);
            }
        };
        Tool = InfoPieces.Tool(FluentIcons.Search, Strings.T("Search members"), () =>
        {
            if (Box.Visibility == Visibility.Visible)
            {
                Close();
                return;
            }
            Motion.Reflow(Box, () => Box.Visibility = Visibility.Visible, () => new[] { Box });
            Box.Focus(FocusState.Programmatic);
        });
    }

    public TextBox Box { get; }

    public Button Tool { get; }

    /// <summary>Null while its box isn't shown.</summary>
    public State? Now => Box.Visibility == Visibility.Visible
        ? new State(Box.Text, Box.SelectionStart, Box.FocusState != FocusState.Unfocused)
        : null;

    public void Resume(State? left)
    {
        if (left is null)
        {
            return;
        }
        Box.Visibility = Visibility.Visible;
        Box.Text = left.Text;
        Look();
        if (!left.Typing)
        {
            return;
        }
        void Loaded(object sender, RoutedEventArgs args)
        {
            Box.Loaded -= Loaded;
            Box.Focus(FocusState.Programmatic);
            Box.SelectionStart = Math.Min(left.At, Box.Text.Length);
        }
        Box.Loaded += Loaded;
    }

    /// <summary>The box goes and everyone is listed again in one: what is
    /// under them glides to its place once.</summary>
    private void Close() => Motion.Reflow(Box, () =>
    {
        Box.Visibility = Visibility.Collapsed;
        Box.Text = "";
        Look();
    });

    private void Look()
    {
        string wanted = Box.Text.Trim();
        if (wanted != _wanted)
        {
            _wanted = wanted;
            _changed(wanted);
        }
    }
}
