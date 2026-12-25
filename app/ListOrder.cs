using System.Collections.ObjectModel;

namespace WinZap;

/// <summary>
/// Puts a list on screen in a new order by taking out and putting back as
/// few of its items as can be. Never by ObservableCollection's own Move:
/// WinUI takes that as a whole new list and hands every row's container
/// out again, so the one that was selected went to another item with its
/// accent bar still fading beside it.
/// </summary>
internal static class ListOrder
{
    /// <summary>The list made the same as <paramref name="target"/>. The row
    /// of <paramref name="keep"/> (the selected one) stays as it is and the
    /// others move around it, unless that takes more than
    /// <paramref name="most"/> more of them: it came from far out of sight
    /// then, where nobody sees its container change.</summary>
    public static void Apply<T>(ObservableCollection<T> list, IReadOnlyList<T> target, T? keep, int most = 30) where T : class
    {
        var place = new Dictionary<T, int>(target.Count, ReferenceEqualityComparer.Instance);
        for (int index = 0; index < target.Count; index++)
        {
            place[target[index]] = index;
        }
        for (int index = list.Count - 1; index >= 0; index--)
        {
            if (!place.ContainsKey(list[index]))
            {
                list.RemoveAt(index);
            }
        }
        var places = new int[list.Count];
        int kept = -1;
        for (int index = 0; index < places.Length; index++)
        {
            places[index] = place[list[index]];
            if (ReferenceEquals(list[index], keep))
            {
                kept = index;
            }
        }
        bool[] stays = Staying(places, kept, most);
        for (int index = list.Count - 1; index >= 0; index--)
        {
            if (!stays[index])
            {
                list.RemoveAt(index);
            }
        }
        for (int index = 0; index < target.Count; index++)
        {
            if (index >= list.Count || !ReferenceEquals(list[index], target[index]))
            {
                list.Insert(index, target[index]);
            }
        }
    }

    /// <summary>Which of the items, by the places they go to, are in order
    /// already and can stay: as many as can be, with the kept one among
    /// them.</summary>
    private static bool[] Staying(int[] places, int kept, int most)
    {
        bool[] stays = InOrder(places, _ => true);
        if (kept < 0 || stays[kept])
        {
            return stays;
        }
        // Around the kept one: those before it that go before it, and those
        // after it that go after it.
        bool[] around = InOrder(places, index =>
            index == kept || (index < kept ? places[index] < places[kept] : places[index] > places[kept]));
        return stays.Count(stay => stay) - around.Count(stay => stay) <= most ? around : stays;
    }

    /// <summary>The longest run of ever higher places, not all next to one
    /// another, among the items that may be in it.</summary>
    private static bool[] InOrder(int[] places, Func<int, bool> may)
    {
        // The item each length of run ends lowest at, and each item's
        // previous one in its run.
        var ends = new List<int>();
        var previous = new int[places.Length];
        for (int index = 0; index < places.Length; index++)
        {
            if (!may(index))
            {
                continue;
            }
            int low = 0, high = ends.Count;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (places[ends[middle]] < places[index])
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }
            previous[index] = low > 0 ? ends[low - 1] : -1;
            if (low == ends.Count)
            {
                ends.Add(index);
            }
            else
            {
                ends[low] = index;
            }
        }
        var stays = new bool[places.Length];
        for (int index = ends.Count > 0 ? ends[^1] : -1; index >= 0; index = previous[index])
        {
            stays[index] = true;
        }
        return stays;
    }
}
