using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WinZap;

/// <summary>
/// What a photo's or video's tile shows while it has no picture: quietly
/// what it is, as long as one may still come; and once its file can't be
/// had, that, in the words its bubble uses. Without it such a tile was an
/// empty square, the same whether it loaded, failed or was gone for good.
/// It leaves as a picture comes.
/// </summary>
internal static class EmptyTile
{
    private const string Mark = "empty";

    /// <summary>The tag of a play button in a small tile's middle, where the
    /// sign would be: such a tile isn't empty, and is left as it is.</summary>
    public const string Play = "play";

    /// <summary>Under this there is only room for the icon.</summary>
    private const double WordsWidth = 78, WordsHeight = 72;

    /// <param name="image">The tile's picture, in the grid that is its tile.</param>
    /// <param name="why">Why its file can't be had, as the engine says it
    /// (<see cref="MessageItem.Unavailable"/>); empty while that isn't known.</param>
    public static void Show(Image image, string kind, string why)
    {
        if (image.Source is not null || image.Parent is not Grid tile)
        {
            return;
        }
        if (tile.Children.OfType<FrameworkElement>().Any(child => child.Tag is Play))
        {
            return;
        }
        // One at a time: what it says now, in place of what it said.
        foreach (FrameworkElement before in tile.Children.OfType<FrameworkElement>().Where(child => child.Tag is Mark).ToList())
        {
            tile.Children.Remove(before);
        }
        Grid sign = Sign(kind, why);
        // Under what else is on the tile: a video's length, its tick.
        tile.Children.Insert(tile.Children.IndexOf(image) + 1, sign);
        image.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) =>
        {
            if (image.Source is not null && tile.Children.Contains(sign))
            {
                Motion.Fade(sign, 0, Motion.Normal, Motion.DecelerateMin, () => tile.Children.Remove(sign));
            }
        });
    }

    /// <summary>What it is; crossed out once it is gone for good, and the
    /// arrow round for what another try may bring. The viewer's card for a
    /// file that can't be had shows the same.</summary>
    public static FrameworkElement Icon(string kind, string why, double size, string ink)
    {
        bool photo = kind == "image";
        FrameworkElement icon = FluentIcons.Make(
            why.Length == 0 ? (photo ? FluentIcons.Photo : FluentIcons.Video)
                : !MessageItem.GoneForGood(why) ? FluentIcons.Again
                : photo ? FluentIcons.PhotoOff : FluentIcons.VideoOff,
            size, Theme.Brush(ink));
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        return icon;
    }

    private static Grid Sign(string kind, string why)
    {
        FrameworkElement drawn = Icon(kind, why, 20, why.Length == 0 ? "TextFillColorTertiaryBrush" : "TextFillColorSecondaryBrush");
        var column = new StackPanel
        {
            Spacing = 4,
            Margin = new Thickness(4),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { drawn },
        };
        var sign = new Grid { Tag = Mark, IsHitTestVisible = false, Children = { column } };
        if (why.Length > 0)
        {
            TextBlock words = InfoPieces.Words(MessageItem.WhyUnavailable(why), 11.5, second: true);
            words.TextAlignment = TextAlignment.Center;
            words.TextWrapping = TextWrapping.Wrap;
            words.Visibility = Visibility.Collapsed;
            column.Children.Add(words);
            sign.SizeChanged += (_, args) => words.Visibility =
                args.NewSize.Width >= WordsWidth && args.NewSize.Height >= WordsHeight ? Visibility.Visible : Visibility.Collapsed;
        }
        return sign;
    }
}
