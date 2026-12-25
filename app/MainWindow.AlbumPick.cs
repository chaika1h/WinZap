using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// Selecting messages, an album's photos are picked one by one, as WhatsApp
/// lets: a click on a tile ticks that photo alone (the "+N" tile opens the
/// album's photos to pick from), a click elsewhere on the bubble ticks or
/// clears them all. Copy, Star, Forward and Delete act on the photos ticked.
/// The list itself selects the album's row as a whole: the row stays
/// selected while any of its photos is ticked. What shows it: PhotoPick.cs on
/// the photos, PickRing.cs round the bubble.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>A press on an album's tile while selecting: the list's own
    /// change to the row that follows it becomes the tile's.</summary>
    private (MessageItem Lead, int Tile, FrameworkElement Element, long At)? _tilePress;

    /// <summary>Kept from each press on the messages (MessagePressed).</summary>
    private void RecordTilePress(PointerRoutedEventArgs args)
    {
        _tilePress = null;
        if (!_selecting || args.GetCurrentPoint(null).Properties.IsRightButtonPressed)
        {
            return;
        }
        if (BubblePart(args.OriginalSource) is not string part || part is not ("album0" or "album1" or "album2" or "album3")
            || (args.OriginalSource as FrameworkElement)?.DataContext is not MessageItem { IsAlbum: true } lead
            || Tagged(args.OriginalSource, part) is not FrameworkElement tile)
        {
            return;
        }
        _tilePress = (lead, part[5] - '0', tile, Environment.TickCount64);
    }

    /// <summary>The list's selection changed while selecting: the albums in
    /// it ticked to match (all of a row ticked, all of one let go cleared),
    /// or, for a click on a tile, that tile's photo alone.</summary>
    private void PicksSelectionChanged(SelectionChangedEventArgs args)
    {
        // Before anything else: SyncAlbumRow below changes the selection
        // again, and that change, heard in the middle of this one, is the
        // later of the two.
        foreach (MessageItem removed in args.RemovedItems.OfType<MessageItem>())
        {
            removed.RowPicked = false;
        }
        foreach (MessageItem added in args.AddedItems.OfType<MessageItem>())
        {
            added.RowPicked = true;
        }
        MessageItem? tileLead = null;
        if (_tilePress is { } press && Environment.TickCount64 - press.At < 1500
            && (args.AddedItems.Contains(press.Lead) || args.RemovedItems.Contains(press.Lead)))
        {
            _tilePress = null;
            tileLead = press.Lead;
            if (press.Tile == 3 && press.Lead.AlbumItems.Count > 4)
            {
                ShowAlbumPicker(press.Lead, press.Element);
            }
            else
            {
                foreach (MessageItem photo in press.Lead.TilePhotos(press.Tile))
                {
                    photo.AlbumPicked = !photo.AlbumPicked;
                }
                press.Lead.NotifyPicks();
            }
            SyncAlbumRow(press.Lead);
        }
        // Each rule leaves alone what already matches, so the row put back
        // in step with its ticks (SyncAlbumRow) changes nothing here.
        foreach (MessageItem added in args.AddedItems.OfType<MessageItem>())
        {
            if (added.IsAlbum && !ReferenceEquals(added, tileLead) && !added.AlbumItems.Any(photo => photo.AlbumPicked))
            {
                SetAllPicked(added, true);
            }
        }
        foreach (MessageItem removed in args.RemovedItems.OfType<MessageItem>())
        {
            if (removed.IsAlbum && !ReferenceEquals(removed, tileLead) && removed.AlbumItems.Any(photo => photo.AlbumPicked))
            {
                SetAllPicked(removed, false);
            }
        }
    }

    private static void SetAllPicked(MessageItem lead, bool picked)
    {
        foreach (MessageItem photo in lead.AlbumItems)
        {
            photo.AlbumPicked = picked;
        }
        lead.NotifyPicks();
    }

    /// <summary>The album's row selected while any of its photos is ticked.</summary>
    private void SyncAlbumRow(MessageItem lead)
    {
        bool any = lead.AlbumItems.Any(photo => photo.AlbumPicked);
        bool selected = MessageList.SelectedItems.Contains(lead);
        if (any && !selected)
        {
            MessageList.SelectedItems.Add(lead);
        }
        else if (!any && selected)
        {
            MessageList.SelectedItems.Remove(lead);
        }
        UpdateSelectCount();
    }

    /// <summary>"3 selected": each photo of an album counted.</summary>
    private void UpdateSelectCount()
    {
        if (!_selecting)
        {
            return;
        }
        int count = Selected().Count;
        _selectCount.Text = count == 0 ? Strings.T("Select messages")
            : count == 1 ? Strings.T("1 selected")
            : Strings.F($"{count} selected");
    }

    /// <summary>Selecting began or ended: the albums show their checkboxes,
    /// or put them away, and nothing is picked any more.</summary>
    private void SetPicking(bool on)
    {
        _tilePress = null;
        MessageItem.Selecting = on;
        foreach (MessageItem message in Messages)
        {
            if (!on)
            {
                foreach (MessageItem photo in message.AlbumItems)
                {
                    photo.AlbumPicked = false;
                }
                message.RowPicked = false;
            }
            if (message.IsAlbum)
            {
                message.NotifyPicks();
            }
        }
    }

    /// <summary>The "+N" tile, selecting: all the album's photos, small, to
    /// tick one by one.</summary>
    private void ShowAlbumPicker(MessageItem lead, FrameworkElement anchor)
    {
        const int across = 3;
        const double side = 96;
        var grid = new Grid { ColumnSpacing = 4, RowSpacing = 4 };
        for (int column = 0; column < across; column++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(side) });
        }
        IReadOnlyList<MessageItem> photos = lead.AlbumItems;
        // The photos past the bubble's four were never asked for: each comes
        // as the chat's own tiles do, and shows when it is ready.
        var watches = new List<(MessageItem Photo, PropertyChangedEventHandler Handler)>();
        for (int row = 0; row < (photos.Count + across - 1) / across; row++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(side) });
        }
        for (int index = 0; index < photos.Count; index++)
        {
            MessageItem photo = photos[index];
            var picture = new Image { Stretch = Stretch.UniformToFill };
            PropertyChangedEventHandler watch = (_, change) =>
            {
                if (change.PropertyName == nameof(MessageItem.Picture))
                {
                    DispatcherQueue.TryEnqueue(() => picture.Source = photo.Picture);
                }
            };
            photo.PropertyChanged += watch;
            watches.Add((photo, watch));
            MessageNear(photo);
            picture.Source = photo.Picture;
            // Marked as the bubble's own tiles are (PhotoPick.cs).
            var tile = new Grid();
            tile.Children.Add(new Border { Child = picture });
            void Mark() => PhotoPick.SetState(tile, (int)(photo.AlbumPicked ? Picked.All : Picked.None));
            Mark();
            var cell = new Border
            {
                CornerRadius = new CornerRadius(4),
                Background = Res<Brush>("SubtleFillColorSecondaryBrush"),
                Child = tile,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cell, Strings.T("Photo"));
            Cursors.Set(cell, true);
            cell.Tapped += (_, args) =>
            {
                args.Handled = true;
                if (!_selecting)
                {
                    return;
                }
                photo.AlbumPicked = !photo.AlbumPicked;
                Mark();
                lead.NotifyPicks();
                SyncAlbumRow(lead);
            };
            Grid.SetRow(cell, index / across);
            Grid.SetColumn(cell, index % across);
            grid.Children.Add(cell);
        }
        var flyout = new Flyout
        {
            Content = new ScrollViewer { Content = grid, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Right,
        };
        flyout.Opening += (_, _) => ThemeFlyoutSurface((FrameworkElement)flyout.Content);
        flyout.Closed += (_, _) =>
        {
            foreach ((MessageItem photo, PropertyChangedEventHandler handler) in watches)
            {
                photo.PropertyChanged -= handler;
            }
            watches.Clear();
        };
        flyout.ShowAt(anchor);
    }
}
