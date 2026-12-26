using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;

namespace WinZap;

/// <summary>
/// The hand pointer over things that can be clicked. WinUI keeps an
/// element's pointer (ProtectedCursor) for the element's own class to set;
/// it is set from outside through reflection, the usual way round that.
/// </summary>
internal static class Cursors
{
    private static readonly PropertyInfo? Property = typeof(UIElement).GetProperty(
        "ProtectedCursor", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    private static InputCursor? _hand;
    private static InputCursor? _arrow;

    /// <summary>Elements given a click of their own (Tapped), marked so the
    /// pointer turns into a hand over them.</summary>
    private static readonly ConditionalWeakTable<UIElement, object> Marked = new();

    /// <summary>Shows the hand (or the arrow) over <paramref name="element"/>
    /// and whatever inside it has no pointer of its own.</summary>
    public static void Set(UIElement element, bool hand)
    {
        try
        {
            Property?.SetValue(element, hand
                ? _hand ??= InputSystemCursor.Create(InputSystemCursorShape.Hand)
                : _arrow ??= InputSystemCursor.Create(InputSystemCursorShape.Arrow));
        }
        catch (Exception)
        {
            // Only the pointer's look; nothing depends on it.
        }
    }

    private static InputCursor? _move;

    /// <summary>The four-way arrow over what is dragged to look around (a
    /// zoomed photo); off, the element takes its parent's pointer again.</summary>
    public static void Move(UIElement element, bool on)
    {
        try
        {
            Property?.SetValue(element, on ? _move ??= InputSystemCursor.Create(InputSystemCursorShape.SizeAll) : null);
        }
        catch (Exception)
        {
            // Only the pointer's look.
        }
    }

    private static InputCursor? _text;

    /// <summary>The I-beam over text that can be selected (a PDF's words);
    /// off, the element takes its parent's pointer again.</summary>
    public static void Text(UIElement element, bool on)
    {
        try
        {
            Property?.SetValue(element, on ? _text ??= InputSystemCursor.Create(InputSystemCursorShape.IBeam) : null);
        }
        catch (Exception)
        {
            // Only the pointer's look.
        }
    }

    private static InputCursor? _sideways;

    /// <summary>The left-right arrows, over an edge that is dragged to
    /// resize what is beside it.</summary>
    public static T Resize<T>(T element) where T : UIElement
    {
        try
        {
            Property?.SetValue(element, _sideways ??= InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast));
        }
        catch (Exception)
        {
        }
        return element;
    }

    /// <summary>One of Windows' own pointers, over what is taken hold of in
    /// more ways than one (a crop's frame: its corners, its sides, all of it).</summary>
    public static void Set(UIElement element, InputSystemCursorShape shape)
    {
        try
        {
            if (!Shapes.TryGetValue(shape, out InputCursor? cursor))
            {
                Shapes[shape] = cursor = InputSystemCursor.Create(shape);
            }
            Property?.SetValue(element, cursor);
        }
        catch (Exception)
        {
            // Only the pointer's look.
        }
    }

    private static readonly Dictionary<InputSystemCursorShape, InputCursor> Shapes = new();

    /// <summary>Marks an element that reacts to clicks: sets the hand cursor
    /// directly on it so it works immediately inside ScrollViewers, side panes,
    /// and flyouts, and also marks it for the window's pointer tracker.</summary>
    public static T Clickable<T>(T element) where T : UIElement
    {
        Marked.AddOrUpdate(element, new object());
        Set(element, true);
        return element;
    }

    public static bool IsMarked(UIElement element) => Marked.TryGetValue(element, out _);

    /// <summary>For elements in flyouts and popups, outside the window's
    /// own tree: the hand set on them directly.</summary>
    public static T Hand<T>(T element) where T : UIElement
    {
        Set(element, true);
        return element;
    }
}
