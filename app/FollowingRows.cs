using System.Collections.ObjectModel;
using System.Collections.Specialized;

namespace WinZap;

/// <summary>
/// One list kept as another is, change by change: the rows a chat's list
/// shows follow the chat's messages, and can be left behind for a moment
/// (from one chat to the next, MainWindow.ChatSwitch.cs) and then caught up.
/// </summary>
internal static class FollowingRows
{
    /// <summary>The same change, made to <paramref name="rows"/>.</summary>
    public static void Apply<T>(ObservableCollection<T> rows, IReadOnlyList<T> source, NotifyCollectionChangedEventArgs change)
    {
        switch (change.Action)
        {
            case NotifyCollectionChangedAction.Add when change.NewItems is { } added:
                for (int index = 0; index < added.Count; index++)
                {
                    rows.Insert(change.NewStartingIndex + index, (T)added[index]!);
                }
                break;
            case NotifyCollectionChangedAction.Remove when change.OldItems is { } removed:
                for (int index = 0; index < removed.Count; index++)
                {
                    rows.RemoveAt(change.OldStartingIndex);
                }
                break;
            case NotifyCollectionChangedAction.Replace when change.NewItems is { } put:
                for (int index = 0; index < put.Count; index++)
                {
                    rows[change.NewStartingIndex + index] = (T)put[index]!;
                }
                break;
            case NotifyCollectionChangedAction.Move when change.NewItems is { Count: 1 }:
                rows.Move(change.OldStartingIndex, change.NewStartingIndex);
                break;
            default:
                CatchUp(rows, source);
                break;
        }
    }

    /// <summary>All of <paramref name="source"/>, in place of what was there.</summary>
    public static void CatchUp<T>(ObservableCollection<T> rows, IReadOnlyList<T> source)
    {
        if (rows.Count > 0)
        {
            rows.Clear();
        }
        foreach (T item in source)
        {
            rows.Add(item);
        }
    }
}
