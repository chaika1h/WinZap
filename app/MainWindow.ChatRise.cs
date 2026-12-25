using System.Numerics;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace WinZap;

/// <summary>
/// A chat just written in goes up the list to its new place, over the rows
/// it passes, which move down one together; the rest stand still. One that
/// was out of sight comes in where room is made for it. A message to us
/// tints its row for a moment. WinUI's own moving of rows is left off: it
/// moves every row it lays out, and read as the list redrawing.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The chats a message just came or went in, not yet put where
    /// they now belong.</summary>
    private readonly HashSet<ChatItem> _risen = new(ReferenceEqualityComparer.Instance);

    /// <summary>More at once isn't someone writing, but the list catching up.</summary>
    private const int MostRisen = 3;

    /// <summary>How round a row's highlight is, as its template has it.</summary>
    private const int RowCorner = 8;

    /// <summary>A message older than this, in seconds, is one caught up with
    /// (WinZap starting, the connection back).</summary>
    private const int JustNow = 60;

    /// <summary>Rows are on their way; what else changes the order waits for
    /// them.</summary>
    private bool _rising;
    private bool _orderWaits;
    private DispatcherTimer? _riseLate;

    /// <summary>The rows going over the others, and those cut where one goes
    /// over them.</summary>
    private readonly List<ListViewItem> _overOthers = new();
    private readonly List<FrameworkElement> _cut = new();

    /// <summary>What lies under a row's content for a moment, and what fades it.</summary>
    private sealed record Plates(ListViewItem Row, Grid Body, List<Border> Borders, Storyboard Fading);

    /// <summary>A row where it is laid out: its body (the heading over it, if
    /// any, stands still) and the body's top in the list.</summary>
    private readonly record struct RowPlace(ChatItem Chat, ListViewItem Row, Grid Body, double Top);

    private readonly List<Plates> _plates = new();

    private ScrollViewer? _chatScroll;

    /// <summary>Told of each chat as the engine's list is taken: one with a
    /// message newer than it had goes up.</summary>
    private void NoteWritten(ChatItem chat, long newest, long before)
    {
        if (newest > before && DateTimeOffset.UtcNow.ToUnixTimeSeconds() - newest < JustNow)
        {
            _risen.Add(chat);
        }
    }

    /// <summary>The list put in order after news from the engine. Rows on
    /// their way get there first: what came meanwhile then goes together, so
    /// that several messages at once don't have them starting over.</summary>
    private void OrderChats()
    {
        if (_rising)
        {
            _orderWaits = true;
            return;
        }
        Dictionary<ChatItem, double>? before = RiseShows ? RowPlaces().ToDictionary(row => row.Chat, row => row.Top) : null;
        if (FillChats() && before is not null)
        {
            Rise(before);
        }
        CountAbove();
        _risen.Clear();
        UpdateListTop();
    }

    /// <summary>The list as it should be, at once (another section, another
    /// filter, a chat pinned).</summary>
    /// <param name="another">Another list: what was in view of the last one
    /// isn't kept there.</param>
    private void ApplyChatFilter(bool another = false)
    {
        EndRise();
        _orderWaits = false;
        _risen.Clear();
        if (another)
        {
            _newAbove.Clear();
        }
        FillChats(another);
        UpdateListTop();
    }

    /// <summary>Whether a chat going up would be seen, at the top of the
    /// list: scrolled down, it goes out of view.</summary>
    private bool RiseShows =>
        _risen.Count is > 0 and <= MostRisen
        && !_away && !WindowHidden && !_inBackground && !_locked && !_selectingChats
        && _uiSettings.AnimationsEnabled
        && Chats.Count > 0
        && ChatView.Visibility == Visibility.Visible
        && ChatListPane.Visibility == Visibility.Visible
        && ChatList is { Visibility: Visibility.Visible, ActualHeight: > 0 }
        && AtListTop;

    private bool AtListTop =>
        (_chatScroll ??= Descendant<ScrollViewer>(ChatList)) is { VerticalOffset: <= 1 };

    /// <summary>The rows made (those in view and a little past it), each with
    /// its top in the list as laid out, wherever it is on its way.</summary>
    private List<RowPlace> RowPlaces()
    {
        var places = new List<RowPlace>();
        if (ChatList.ItemsPanelRoot is not ItemsStackPanel panel || panel.FirstCacheIndex < 0)
        {
            return places;
        }
        double origin = panel.TransformToVisual(ChatList).TransformPoint(default).Y;
        int last = Math.Min(panel.LastCacheIndex, Chats.Count - 1);
        for (int index = panel.FirstCacheIndex; index <= last; index++)
        {
            if (ChatList.ContainerFromIndex(index) is ListViewItem { ActualHeight: > 0 } row && BodyOf(row) is Grid body)
            {
                places.Add(new RowPlace(Chats[index], row, body, origin + row.ActualOffset.Y + body.ActualOffset.Y));
            }
        }
        return places;
    }

    /// <summary>The list just put in order, its rows go to their places from
    /// where they were.</summary>
    private void Rise(Dictionary<ChatItem, double> before)
    {
        ChatList.UpdateLayout();
        if (ChatList.ItemsPanelRoot is not Panel panel || !AtListTop)
        {
            return;
        }
        const string Down = "(UIElement.RenderTransform).(TranslateTransform.Y)";
        double bottom = ChatList.ActualHeight;
        var moving = new Storyboard();
        // Every row in view, from the top, and those going over the others.
        var ways = new List<(RowPlace Row, Passing.Way Way, bool Over)>();
        foreach (RowPlace row in RowPlaces())
        {
            (ChatItem chat, _, Grid body, double top) = row;
            bool known = before.TryGetValue(chat, out double was);
            double gap = known ? was - top : 0;
            if (_risen.Contains(chat) && (!known || gap > 0.5))
            {
                if (top >= bottom || top + body.ActualHeight <= 0)
                {
                    continue;
                }
                // Its own message only moves; nor is one asked to look at a
                // muted chat, or at the one being read.
                bool tint = !chat.LastFromMe && !chat.Muted && !(ReferenceEquals(chat, _open) && _windowActive);
                // Barely in view at the bottom counts as out of sight.
                bool seen = known && was < bottom - 24;
                Motion.AtRest(body);
                if (seen)
                {
                    ways.Add((row, new Passing.Way(top, gap, body.ActualHeight), true));
                    moving.Children.Add(Motion.Tween(body, Down, gap, 0, Motion.Slow, Motion.DecelerateMin));
                }
                else
                {
                    moving.Children.Add(Motion.Tween(body, Down, 14, 0, Motion.Gentle, Motion.DecelerateMin, after: 90));
                    moving.Children.Add(Motion.Tween(body, "Opacity", 0, 1, Motion.Gentle, Motion.DecelerateMin, after: 90));
                }
                LayPlates(row.Row, body, over: seen, tint);
            }
            else if (known && Math.Abs(gap) > 0.5 && Math.Min(was, top) < bottom)
            {
                Motion.AtRest(body);
                ways.Add((row, new Passing.Way(top, gap, body.ActualHeight), false));
                moving.Children.Add(Motion.Tween(body, Down, gap, 0, Motion.Slow, Motion.DecelerateMin));
            }
            else if (known && Math.Min(was, top) < bottom)
            {
                ways.Add((row, new Passing.Way(top, 0, body.ActualHeight), false));
            }
        }
        CutPassed(ways, moving);
        if (moving.Children.Count == 0)
        {
            return;
        }
        _rising = true;
        moving.Completed += (_, _) => RiseDone();
        Motion.Play(panel, moving);
        // Should its end not be told (the window gone meanwhile), the list
        // doesn't wait for it.
        if (_riseLate is null)
        {
            _riseLate = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            _riseLate.Tick += (_, _) => RiseDone();
        }
        _riseLate.Start();
    }

    /// <summary>The rows gone over are cut where another is over them, along
    /// with its way: nothing shows through it, and it needs no ground.</summary>
    private void CutPassed(List<(RowPlace Row, Passing.Way Way, bool Over)> ways, Storyboard moving)
    {
        const int Step = 10;
        // Of several going up, the one going highest is over the rest.
        ways.Sort((one, other) => one.Way.Top.CompareTo(other.Way.Top));
        var over = new List<Passing.Way>();
        foreach ((RowPlace row, Passing.Way way, bool goesOver) in ways.OrderByDescending(way => way.Over))
        {
            var shown = new (double Top, double Bottom)[(Motion.Slow / Step) + 1];
            for (int index = 0; index < shown.Length; index++)
            {
                shown[index] = Passing.Shown(way, over, Passing.Gone(Motion.DecelerateMin, (double)index / (shown.Length - 1)));
            }
            if (shown.Any(part => part.Bottom - part.Top < way.Height - 0.5))
            {
                // One high, scaled to the part that shows and moved to it; its
                // own values show the whole row, as at the end.
                var part = new CompositeTransform { ScaleY = way.Height };
                row.Body.Clip = new RectangleGeometry
                {
                    Rect = new Windows.Foundation.Rect(-20, 0, row.Body.ActualWidth + 40, 1),
                    Transform = part,
                };
                _cut.Add(row.Body);
                moving.Children.Add(Motion.Along(part, "TranslateY", shown.Select(at => at.Top), Step));
                moving.Children.Add(Motion.Along(part, "ScaleY", shown.Select(at => Math.Max(0.001, at.Bottom - at.Top)), Step));
            }
            if (goesOver)
            {
                over.Add(way);
                _overOthers.Add(row.Row);
            }
        }
        for (int index = 0; index < _overOthers.Count; index++)
        {
            Canvas.SetZIndex(_overOthers[index], _overOthers.Count - index);
        }
    }

    /// <summary>Every row is where it belongs: what waited is next.</summary>
    private void RiseDone()
    {
        if (!_rising)
        {
            return;
        }
        EndRise();
        if (_orderWaits)
        {
            _orderWaits = false;
            OrderChats();
        }
    }

    /// <summary>Rows on their way are where they were going.</summary>
    private void EndRise()
    {
        _riseLate?.Stop();
        if (!_rising)
        {
            return;
        }
        _rising = false;
        if (ChatList.ItemsPanelRoot is Panel panel)
        {
            Motion.Cancel(panel);
        }
        foreach (ListViewItem row in _overOthers)
        {
            row.ClearValue(Canvas.ZIndexProperty);
        }
        _overOthers.Clear();
        foreach (FrameworkElement body in _cut)
        {
            body.ClearValue(UIElement.ClipProperty);
        }
        _cut.Clear();
    }

    /// <summary>Under a row's content: while it goes over others, its shadow
    /// on them and the list's own highlight (the open chat's row has that
    /// already); for a message to us, the accent colour, faintly. All fade by
    /// themselves.</summary>
    private void LayPlates(ListViewItem row, Grid body, bool over, bool tint)
    {
        LiftPlates(row);
        if (!(over || tint))
        {
            return;
        }
        var borders = new List<Border>();
        var fading = new Storyboard();
        Border Lay(string? brush, double opacity, params (int At, double Opacity)[] steps)
        {
            var plate = new Border
            {
                Background = brush is null ? null : Theme.Brush(brush),
                CornerRadius = new CornerRadius(RowCorner),
                Opacity = opacity,
                IsHitTestVisible = false,
            };
            // Over the row's own ground (its first part, which stays the
            // first), under all else.
            body.Children.Insert(1 + borders.Count, plate);
            borders.Add(plate);
            var fade = new DoubleAnimationUsingKeyFrames();
            foreach ((int at, double value) in steps)
            {
                fade.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(at), Value = value });
            }
            Storyboard.SetTarget(fade, plate);
            Storyboard.SetTargetProperty(fade, "Opacity");
            fading.Children.Add(fade);
            return plate;
        }
        if (over)
        {
            Border shadow = Lay(null, 1, (0, 1), (Motion.Slow, 1), (Motion.Slow + Motion.Fast, 0));
            try
            {
                CastShadow(shadow, new Vector2(
                    (float)Math.Max(0, body.ActualWidth), (float)Math.Max(0, body.ActualHeight)));
            }
            catch (Exception error)
            {
                // The graphics device gone, say: the row goes up without one.
                CrashLog.Write("chat row's shadow", error);
            }
            if (!row.IsSelected)
            {
                Lay("SubtleFillColorSecondaryBrush", 1, (0, 1), (Motion.Slow, 1), (Motion.Slow + Motion.Fast, 0));
            }
        }
        if (tint)
        {
            Lay("AccentFillColorDefaultBrush", 0, (0, 0), (170, 0.15), (380, 0.15), (850, 0));
        }
        var plates = new Plates(row, body, borders, fading);
        _plates.Add(plates);
        fading.Completed += (_, _) => Lift(plates);
        fading.Begin();
    }

    /// <summary>The shadow of a plate of this size, drawn in an element of
    /// its own so that it fades with that: a thin one all around and a wider
    /// one below, as Fluent 2's, fainter on a light list. Cut out where the
    /// plate is, which it would darken through.</summary>
    private static void CastShadow(UIElement host, Vector2 size)
    {
        Compositor compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
        ContainerVisual both = compositor.CreateContainerVisual();
        void Cast(float blur, float down, float opacity)
        {
            DropShadow shadow = compositor.CreateDropShadow();
            shadow.Color = Microsoft.UI.Colors.Black;
            shadow.BlurRadius = blur;
            shadow.Offset = new Vector3(0, down, 0);
            shadow.Opacity = opacity;
            SpriteVisual caster = compositor.CreateSpriteVisual();
            caster.Size = size;
            caster.Shadow = shadow;
            both.Children.InsertAtTop(caster);
        }
        bool light = Theme.Current == ElementTheme.Light;
        Cast(2, 0, light ? 0.12f : 0.2f);
        Cast(10, 4, light ? 0.2f : 0.4f);
        const float Reach = 24;
        using CanvasGeometry all = CanvasGeometry.CreateRectangle(
            null, -Reach, -Reach, size.X + (2 * Reach), size.Y + (2 * Reach));
        using CanvasGeometry plate = CanvasGeometry.CreateRoundedRectangle(null, 0, 0, size.X, size.Y, RowCorner, RowCorner);
        CanvasGeometry around = all.CombineWith(plate, Matrix3x2.Identity, CanvasGeometryCombine.Exclude);
        both.Clip = compositor.CreateGeometricClip(compositor.CreatePathGeometry(new CompositionPath(around)));
        ElementCompositionPreview.SetElementChildVisual(host, both);
    }

    /// <summary>A row's plates gone: they faded, or the row is to show
    /// another chat.</summary>
    private void LiftPlates(ListViewItem row)
    {
        for (int index = _plates.Count - 1; index >= 0; index--)
        {
            if (ReferenceEquals(_plates[index].Row, row))
            {
                Lift(_plates[index]);
            }
        }
    }

    private void Lift(Plates plates)
    {
        if (!_plates.Remove(plates))
        {
            return;
        }
        plates.Fading.Stop();
        foreach (Border plate in plates.Borders)
        {
            plates.Body.Children.Remove(plate);
        }
    }
}
