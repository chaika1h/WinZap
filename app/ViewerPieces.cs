using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace WinZap;

/// <summary>
/// The viewers' button for a reaction (a photo's, a PDF's): the reactions come
/// out over it one after another, and the one given takes the smiley's place.
/// </summary>
internal sealed class ReactKey
{
    private readonly PathIcon _sign;
    private readonly TextBlock _given = new()
    {
        FontSize = 20,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
    };
    /// <summary>The message whose reactions it follows.</summary>
    private MessageItem? _followed;

    public Button Button { get; }

    /// <param name="reactions">The flyout with the quick reactions.</param>
    public ReactKey(Flyout reactions)
    {
        Button = MainWindow.ViewerKey(FluentIcons.Emoji, Strings.T("React"), null);
        _sign = (PathIcon)Button.Content;
        Button.Content = null;
        Button.Content = new Grid { Children = { _sign, _given } };
        reactions.Placement = FlyoutPlacementMode.Top;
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
        Button.Flyout = reactions;
    }

    public void Follow(MessageItem? message)
    {
        if (!ReferenceEquals(message, _followed))
        {
            if (_followed is not null)
            {
                _followed.PropertyChanged -= Changed;
            }
            _followed = message;
            if (message is not null)
            {
                message.PropertyChanged += Changed;
            }
        }
        Show(animate: false);
    }

    private void Changed(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MessageItem.ReactionsText) && ReferenceEquals(sender, _followed))
        {
            Show(animate: true);
        }
    }

    private void Show(bool animate)
    {
        string given = _followed?.MyReaction ?? "";
        if (_given.Text == given)
        {
            return;
        }
        _given.Text = given;
        _given.Visibility = given.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _sign.Visibility = given.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (animate)
        {
            Motion.SlideUp(given.Length > 0 ? _given : _sign, 14, Motion.Gentle);
        }
    }
}

/// <summary>The viewers' button that saves: a tick on it for a moment once
/// it is saved.</summary>
internal sealed class SaveKey
{
    private readonly PathIcon _sign;
    private int _turn;

    public Button Button { get; }

    public SaveKey(Action press)
    {
        Button = MainWindow.ViewerKey(FluentIcons.Download, Strings.T("Save as"), press);
        _sign = (PathIcon)Button.Content;
    }

    public async void Tick()
    {
        int turn = ++_turn;
        Motion.Glyph(_sign, FluentIcons.Tick);
        _sign.Foreground = Theme.Brush("AccentTextFillColorPrimaryBrush");
        await Task.Delay(1500);
        if (turn != _turn)
        {
            return;
        }
        _sign.ClearValue(IconElement.ForegroundProperty);
        Motion.Glyph(_sign, FluentIcons.Download);
    }
}
