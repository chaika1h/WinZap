using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Runtime;

namespace WinZap;

/// <summary>
/// Keeping memory in check while WinZap stays open for days: big profile
/// pictures kept for the few seen last, moving GIFs let go when their panel
/// shuts, Win2D drawings freed when their page goes, and what a closed chat
/// held given back once things are quiet.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>How many full-size profile pictures stay decoded.</summary>
    private const int HiResKept = 8;

    /// <summary>Bubbles' decoded pictures kept: those near the screen always,
    /// the rest let go (least lately seen first) and decoded again if they
    /// come back. A chat scrolled through held every photo it had shown until
    /// it was closed.</summary>
    private const int PicturesKept = 48;
    private readonly LinkedList<MessageItem> _pictured = new();
    private readonly Dictionary<MessageItem, LinkedListNode<MessageItem>> _picturedAt = new(ReferenceEqualityComparer.Instance);

    /// <summary>A bubble near the screen has (or is decoding) its picture.</summary>
    private void KeepPicture(MessageItem message)
    {
        if (!message.MayHoldPicture)
        {
            return;
        }
        if (_picturedAt.TryGetValue(message, out LinkedListNode<MessageItem>? seen))
        {
            _pictured.Remove(seen);
            _pictured.AddLast(seen);
            return;
        }
        _picturedAt[message] = _pictured.AddLast(message);
        if (_pictured.Count <= PicturesKept)
        {
            return;
        }
        var keep = new HashSet<MessageItem>(ReferenceEqualityComparer.Instance) { message };
        static void KeepRow(HashSet<MessageItem> set, MessageItem row)
        {
            set.Add(row);
            if (row.IsAlbum)
            {
                foreach (MessageItem child in row.AlbumItems)
                {
                    set.Add(child);
                }
            }
        }
        if (MessageList.ItemsPanelRoot is ItemsStackPanel panel && panel.FirstVisibleIndex >= 0)
        {
            int from = Math.Max(0, panel.FirstVisibleIndex - NearRows);
            int to = Math.Min(Messages.Count - 1, panel.LastVisibleIndex + NearRows);
            for (int i = from; i <= to; i++)
            {
                KeepRow(keep, Messages[i]);
            }
        }
        else
        {
            int from = Math.Max(0, Messages.Count - NearRows * 2);
            for (int i = from; i < Messages.Count; i++)
            {
                KeepRow(keep, Messages[i]);
            }
        }
        for (LinkedListNode<MessageItem>? oldest = _pictured.First; oldest is not null && _pictured.Count > PicturesKept;)
        {
            LinkedListNode<MessageItem>? next = oldest.Next;
            MessageItem item = oldest.Value;
            if (!keep.Contains(item))
            {
                item.UnloadVisuals();
                _pictured.Remove(oldest);
                _picturedAt.Remove(item);
            }
            oldest = next;
        }
    }
    private readonly LinkedList<string> _hiResOrder = new();
    private DispatcherTimer? _trimTimer;

    private void KeepHiRes(string id, ImageSource picture)
    {
        _hiResCache[id] = picture;
        _hiResOrder.Remove(id);
        _hiResOrder.AddLast(id);
        while (_hiResOrder.Count > HiResKept && _hiResOrder.First is LinkedListNode<string> oldest)
        {
            _hiResCache.Remove(oldest.Value);
            _hiResOrder.RemoveFirst();
        }
    }

    /// <summary>A Win2D drawing holds graphics memory until told it is gone.</summary>
    private static void ReleaseCanvases(DependencyObject root)
    {
        var pending = new Stack<DependencyObject>();
        pending.Push(root);
        var seen = new HashSet<DependencyObject>(ReferenceEqualityComparer.Instance);
        var found = new List<CanvasControl>();
        while (pending.Count > 0)
        {
            DependencyObject node = pending.Pop();
            if (!seen.Add(node))
            {
                continue;
            }
            if (node is CanvasControl canvas)
            {
                found.Add(canvas);
                continue;
            }
            switch (node)
            {
                case Panel panel:
                    foreach (UIElement child in panel.Children)
                    {
                        pending.Push(child);
                    }
                    break;
                case Border { Child: DependencyObject child }:
                    pending.Push(child);
                    break;
                case ContentControl { Content: DependencyObject content }:
                    pending.Push(content);
                    break;
                case Viewbox { Child: DependencyObject boxed }:
                    pending.Push(boxed);
                    break;
            }
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                pending.Push(VisualTreeHelper.GetChild(node, i));
            }
        }
        foreach (CanvasControl canvas in found)
        {
            canvas.RemoveFromVisualTree();
        }
    }

    private void StartMemoryTrim()
    {
        _trimTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _trimTimer.Tick += (_, _) =>
        {
            _trimTimer.Stop();
            // In use: a background collection, no pause. Hidden: all of it.
            Trim(deep: !AppWindow.IsVisible);
        };
        // Hidden in the tray: what it held can go now.
        AppWindow.Changed += (window, _) =>
        {
            if (!window.IsVisible && !_inBackground)
            {
                TrimSoon();
            }
        };
        WatchBackground();
    }

    /// <summary>A chat closed or changed: once nothing has happened for a
    /// while, the memory its pictures held is collected. While the window is
    /// shown this never stops the app (a full compacting collection after
    /// each chat change held it still for a moment).</summary>
    private void TrimSoon()
    {
        if (_trimTimer is null)
        {
            return;
        }
        _trimTimer.Stop();
        _trimTimer.Start();
    }

    private void Trim(bool deep)
    {
        if (!deep)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
            NoteMemory("in use");
            return;
        }
        // Twice: what WinUI holds for a .NET object goes once that has been
        // finalized, and only then can the .NET objects it held go too.
        for (int pass = 0; pass < 2; pass++)
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }
        try
        {
            // What the graphics card's driver keeps for the next drawing.
            _doodleDevice?.Trim();
        }
        catch (Exception)
        {
            // The device was lost: nothing is kept by it.
        }
        Efficiency.TidyHeaps();
        if (_inBackground)
        {
            Efficiency.EmptyWorkingSet();
        }
        NoteMemory("out of sight", emptyAfter: _inBackground);
    }

    /// <summary>A line of memory.log (MemoryUse.cs), with what the open chat
    /// has made.</summary>
    private void NoteMemory(string when, bool emptyAfter = false)
    {
        int rows = MessageList.ItemsPanelRoot is Panel panel ? panel.Children.Count : 0;
        string made = $"rows {rows}, GIFs {GifPlayer.Open}";
        bool away = _inBackground;
        _ = Task.Run(() =>
        {
            MemoryUse.Note(when, made, threads: away);
            // Writing the log touches .NET and process snapshots after the
            // trim: hand those pages back too if we are still out of sight.
            if (emptyAfter && _inBackground)
            {
                Efficiency.EmptyWorkingSet();
            }
        });
    }
}
