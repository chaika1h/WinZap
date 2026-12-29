using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace WinZap;

/// <summary>
/// WinZap's motion, on Fluent 2's tokens: panes slide in from the side
/// they sit on, entering on curveDecelerateMid (0,0,0,1) over
/// durationNormal, leaving on curveAccelerateMid (1,0,1,1) over the
/// quicker durationFast; pages and content enter on curveDecelerateMax.
/// Every animation here is timed, not stepped, so it runs as smoothly as
/// the screen refreshes, however fast.
/// </summary>
internal static class Motion
{
    private const double Distance = 28;
    private static readonly Dictionary<FrameworkElement, Storyboard> Running = new();

    public static void SlideIn(FrameworkElement pane)
    {
        (double x, double opacity) = Stop(pane);
        if (_going.Pane == pane)
        {
            (_going, _gone) = (default, null);
        }
        pane.Visibility = Visibility.Visible;
        var storyboard = new Storyboard();
        Animate(storyboard, pane, "(UIElement.RenderTransform).(TranslateTransform.X)", x == 0 ? Distance : x, 0, Normal, decelerate: true);
        Animate(storyboard, pane, "Opacity", opacity >= 1 ? 0 : opacity, 1, Normal, decelerate: true);
        Start(pane, storyboard);
    }

    public static void SlideOut(FrameworkElement pane)
    {
        if (pane.Visibility == Visibility.Collapsed)
        {
            return;
        }
        (double x, double opacity) = Stop(pane);
        var storyboard = new Storyboard();
        Animate(storyboard, pane, "(UIElement.RenderTransform).(TranslateTransform.X)", x, Distance, Fast, decelerate: false);
        Animate(storyboard, pane, "Opacity", opacity, 0, Fast, decelerate: false);
        _going = (pane, storyboard);
        Start(pane, storyboard, () =>
        {
            if (_going.Story == storyboard)
            {
                Action? gone = _gone;
                (_going, _gone) = (default, null);
                gone?.Invoke();
            }
            pane.Visibility = Visibility.Collapsed;
        });
    }

    private static (FrameworkElement? Pane, Storyboard? Story) _going;
    private static Action? _gone;

    /// <summary>Something that can wait until the pane now sliding away is out
    /// of sight, done just before it is closed: what else this thread does
    /// meanwhile is taken from the slide, which is so short that nothing may
    /// be left of it, and the pane is gone at once. Left undone when the pane
    /// comes back instead. False when none is sliding away.</summary>
    public static bool OnceGone(Action action)
    {
        if (_going is not { Pane: { } pane, Story: { } story } || !Running.TryGetValue(pane, out Storyboard? now) || now != story)
        {
            return false;
        }
        _gone = action;
        return true;
    }

    /// <summary>From one page to the next inside a pane (Settings' pages, a
    /// community's, New call): the page comes in from the side it is going
    /// to, as Fluent 2's navigation does: a short slide on its strongest
    /// decelerating curve (durationSlow, curveDecelerateMax) under a quicker
    /// fade (durationFast, curveDecelerateMid: half there in its first frame,
    /// so what was there before doesn't leave a blank behind).</summary>
    public static void DrillIn(FrameworkElement element, bool back = false)
    {
        float from = (float)(back ? -DrillDistance : DrillDistance);
        AtRest(element);
        if (Enter(element, new Vector3(from, 0, 0), Slow, Fast))
        {
            return;
        }
        var storyboard = new Storyboard();
        storyboard.Children.Add(Tween(element, "(UIElement.RenderTransform).(TranslateTransform.X)", from, 0, Slow, DecelerateMax));
        storyboard.Children.Add(Tween(element, "Opacity", 0, 1, Fast, DecelerateMid));
        Play(element, storyboard);
    }

    /// <summary>A whole section, or another list in the place of one: every
    /// one of them the same way. It is there in the very frame the one before
    /// it goes, a third seen already, and whole a moment later as it settles
    /// (rows stand where rows stood: from nothing, the pictures all blinked).</summary>
    public static void TakePlace(FrameworkElement element)
    {
        AtRest(element);
        Enter(element, new Vector3(0, 8, 0), Normal, Fast, seen: 0.35f);
    }

    /// <summary>A list's row as the list comes: the first ones rise in one
    /// after another, each a moment behind the one over it.</summary>
    /// <param name="order">How many are over it.</param>
    /// <param name="apart">Milliseconds from one to the next.</param>
    public static void Rise(FrameworkElement row, int order, int apart = 18) =>
        Enter(row, new Vector3(0, 10, 0), Slow, Normal, wait: order * apart);

    /// <summary>Something picked in one place that is now shown in another: it
    /// goes there from where it was seen, whole all the way.</summary>
    /// <param name="from">Where that was, in the window (<see cref="PlaceOf"/>).</param>
    public static void FlyFrom(FrameworkElement element, Windows.Foundation.Point from)
    {
        element.UpdateLayout();
        Windows.Foundation.Point to = PlaceOf(element);
        Enter(element, new Vector3((float)(from.X - to.X), (float)(from.Y - to.Y), 0), Slow, Fast, seen: 1);
    }

    /// <summary>The next page of the same thing (a calendar's month) in the
    /// place of the last: it comes from the side it is on.</summary>
    /// <param name="way">1, one further on; -1, one further back.</param>
    public static void Turn(FrameworkElement page, int way) =>
        Enter(page, new Vector3(way * 24, 0, 0), Normal, Fast);

    /// <summary>What a dialog comes and goes with: up from a little smaller
    /// than it is, and back a little (WinUI's shrinks into place from larger,
    /// and grows as it goes). To be called once it has been asked to show,
    /// which is when it has its parts: it opens a moment after.</summary>
    public static void DialogComes(ContentDialog dialog)
    {
        if (VisualTreeHelper.GetChildrenCount(dialog) == 0 || VisualTreeHelper.GetChild(dialog, 0) is not FrameworkElement card)
        {
            return;
        }
        foreach (VisualStateGroup group in VisualStateManager.GetVisualStateGroups(card))
        {
            if (group.Name != "DialogShowingStates")
            {
                continue;
            }
            foreach (VisualTransition transition in group.Transitions)
            {
                (double from, double to) = transition.To == "DialogShowing" ? (0.97, 1.0) : (1.0, 0.98);
                foreach (Timeline part in transition.Storyboard?.Children ?? [])
                {
                    if (part is DoubleAnimationUsingKeyFrames { KeyFrames.Count: 2 } scale
                        && Storyboard.GetTargetProperty(scale) is "ScaleX" or "ScaleY")
                    {
                        scale.KeyFrames[0].Value = from;
                        scale.KeyFrames[1].Value = to;
                    }
                }
            }
        }
    }

    /// <summary>Where <paramref name="from"/> lies as seen from a card, as a
    /// point on the card's own edge or in it (0 to 1 each way): what the card
    /// grows out of.</summary>
    public static Windows.Foundation.Point Toward(FrameworkElement card, FrameworkElement from)
    {
        if (card.ActualWidth <= 0 || card.ActualHeight <= 0 || !from.IsLoaded)
        {
            return new Windows.Foundation.Point(0.5, 0.5);
        }
        Windows.Foundation.Point at = PlaceOf(card), its = PlaceOf(from);
        return new Windows.Foundation.Point(
            Math.Clamp((its.X + (from.ActualWidth / 2) - at.X) / card.ActualWidth, 0, 1),
            Math.Clamp((its.Y + (from.ActualHeight / 2) - at.Y) / card.ActualHeight, 0, 1));
    }

    /// <summary>A card just opened grows out of what it is about, whole after
    /// a moment.</summary>
    /// <param name="origin">Where that is (<see cref="Toward"/>).</param>
    public static void GrowOut(FrameworkElement card, Windows.Foundation.Point origin)
    {
        var size = new ScaleTransform();
        card.RenderTransform = size;
        card.RenderTransformOrigin = origin;
        if (!Enabled)
        {
            return;
        }
        var storyboard = new Storyboard();
        storyboard.Children.Add(Tween(size, "ScaleX", 0.88, 1, Slow, DecelerateMax));
        storyboard.Children.Add(Tween(size, "ScaleY", 0.88, 1, Slow, DecelerateMax));
        storyboard.Children.Add(Tween(card, "Opacity", 0, 1, Fast, DecelerateMin));
        Play(card, storyboard);
    }

    /// <summary>The same card going: back a little towards where it came from,
    /// much sooner than it came. Then <paramref name="done"/>.</summary>
    public static void ShrinkBack(FrameworkElement card, Action done)
    {
        if (card.RenderTransform is not ScaleTransform size)
        {
            card.RenderTransform = size = new ScaleTransform();
        }
        Cancel(card);
        // Gone where it ends: it isn't seen whole again before it is closed.
        card.Opacity = 0;
        var storyboard = new Storyboard();
        storyboard.Children.Add(Tween(size, "ScaleX", 1, 0.95, Faster, EasyEase));
        storyboard.Children.Add(Tween(size, "ScaleY", 1, 0.95, Faster, EasyEase));
        storyboard.Children.Add(Tween(card, "Opacity", 1, 0, Faster, EasyEase));
        storyboard.Completed += (_, _) => done();
        BeginAfterLayout(card, storyboard, () => true);
    }

    /// <summary>A bar there is no more need of closes up, and what is under it
    /// comes with its foot.</summary>
    public static void FoldAway(FrameworkElement bar)
    {
        double high = bar.ActualHeight, own = bar.Height;
        var storyboard = new Storyboard();
        storyboard.Children.Add(Tween(bar, "Height", high, 0, Gentle, EasyEase, layout: true));
        storyboard.Children.Add(Tween(bar, "Opacity", 1, 0, Faster, EasyEase));
        storyboard.Completed += (_, _) =>
        {
            if (Running.TryGetValue(bar, out Storyboard? now) && now == storyboard)
            {
                bar.Visibility = Visibility.Collapsed;
            }
        };
        bar.Height = own;
        Play(bar, storyboard);
    }

    /// <summary>An element that has been given another place in a row: it
    /// slides there from where it was.</summary>
    /// <param name="from">Where it was, from its new place.</param>
    public static void SlideAlong(FrameworkElement element, double from)
    {
        AtRest(element);
        if (!Enabled)
        {
            Cancel(element);
            return;
        }
        var storyboard = new Storyboard();
        storyboard.Children.Add(Tween(element, "(UIElement.RenderTransform).(TranslateTransform.X)", from, 0, Normal, DecelerateMax));
        Play(element, storyboard);
    }

    /// <summary>
    /// An element comes to its place, drawn by Windows' compositor from the
    /// very frame it is laid out in. A storyboard's every step needs this
    /// thread at least once more to get going: with work right behind the
    /// change of page (a list filling in), the page stood there blank until
    /// that was done, and the animation, its time up, jumped to its end. So
    /// one and the same change took one frame or ten.
    /// </summary>
    /// <param name="seen">How much of it is seen at the start.</param>
    /// <param name="wait">How long it is held there.</param>
    /// <returns>False for an element with a translation of its own (a card
    /// raised for its shadow), which WinUI doesn't let be moved this way.</returns>
    private static bool Enter(FrameworkElement element, Vector3 from, int move, int fade, float seen = 0, int wait = 0)
    {
        Cancel(element);
        if (!Enabled)
        {
            return true;
        }
        if (Movable(element) is not Visual visual)
        {
            return false;
        }
        Compositor compositor = visual.Compositor;
        Vector3KeyFrameAnimation glide = compositor.CreateVector3KeyFrameAnimation();
        glide.InsertKeyFrame(0, from);
        glide.InsertKeyFrame(1, Vector3.Zero, Ease(compositor, DecelerateMax));
        glide.Duration = TimeSpan.FromMilliseconds(move);
        ScalarKeyFrameAnimation show = compositor.CreateScalarKeyFrameAnimation();
        show.InsertKeyFrame(0, seen);
        show.InsertKeyFrame(1, 1, Ease(compositor, DecelerateMid));
        show.Duration = TimeSpan.FromMilliseconds(fade);
        if (wait > 0)
        {
            glide.DelayTime = show.DelayTime = TimeSpan.FromMilliseconds(wait);
            glide.DelayBehavior = show.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        }
        visual.StartAnimation("Translation", glide);
        visual.StartAnimation("Opacity", show);
        return true;
    }

    /// <summary>Something that waits, coming and going softly for as long as
    /// it is there. Several a little after each other make a wave.</summary>
    /// <param name="low">How much of it is seen at its faintest.</param>
    /// <param name="milliseconds">From one time to the next.</param>
    public static void Breathe(FrameworkElement element, double low, int milliseconds, int wait)
    {
        if (!Enabled)
        {
            return;
        }
        Visual visual = ElementCompositionPreview.GetElementVisual(element);
        ScalarKeyFrameAnimation breath = visual.Compositor.CreateScalarKeyFrameAnimation();
        CompositionEasingFunction ease = Ease(visual.Compositor, EasyEase);
        breath.InsertKeyFrame(0, (float)low);
        breath.InsertKeyFrame(0.5f, 1, ease);
        breath.InsertKeyFrame(1, (float)low, ease);
        breath.Duration = TimeSpan.FromMilliseconds(milliseconds);
        breath.IterationBehavior = AnimationIterationBehavior.Forever;
        breath.DelayTime = TimeSpan.FromMilliseconds(wait);
        breath.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        visual.StartAnimation("Opacity", breath);
        element.Unloaded += (_, _) => visual.StopAnimation("Opacity");
    }

    /// <summary>A ring that goes out from under something and is gone, over
    /// and over (who calls). <see cref="Settle"/> ends it.</summary>
    public static void Ripple(FrameworkElement ring, double size, float reach, int milliseconds, int wait)
    {
        if (!Enabled)
        {
            return;
        }
        Visual visual = ElementCompositionPreview.GetElementVisual(ring);
        visual.CenterPoint = new Vector3((float)size / 2, (float)size / 2, 0);
        Vector3KeyFrameAnimation grow = visual.Compositor.CreateVector3KeyFrameAnimation();
        grow.InsertKeyFrame(0, Vector3.One);
        grow.InsertKeyFrame(1, new Vector3(reach, reach, 1), Ease(visual.Compositor, DecelerateMin));
        ScalarKeyFrameAnimation fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0.4f);
        fade.InsertKeyFrame(1, 0, Ease(visual.Compositor, EasyEase));
        Forever(visual, "Scale", grow, milliseconds, wait);
        Forever(visual, "Opacity", fade, milliseconds, wait);
    }

    /// <summary>A handset that rings: it shakes, and rests, over and over.
    /// <see cref="Settle"/> ends it.</summary>
    public static void Ring(FrameworkElement icon, double size)
    {
        if (!Enabled)
        {
            return;
        }
        Visual visual = ElementCompositionPreview.GetElementVisual(icon);
        visual.CenterPoint = new Vector3((float)size / 2, (float)size / 2, 0);
        ScalarKeyFrameAnimation shake = visual.Compositor.CreateScalarKeyFrameAnimation();
        shake.InsertKeyFrame(0, 0);
        for (int turn = 0; turn < 6; turn++)
        {
            shake.InsertKeyFrame(0.08f * (turn + 1), turn % 2 == 0 ? -14 : 14, Ease(visual.Compositor, EasyEase));
        }
        shake.InsertKeyFrame(0.56f, 0, Ease(visual.Compositor, EasyEase));
        shake.InsertKeyFrame(1, 0);
        Forever(visual, "RotationAngleInDegrees", shake, 1500, 0);
    }

    private static void Forever(Visual visual, string property, KeyFrameAnimation animation, int milliseconds, int wait)
    {
        animation.Duration = TimeSpan.FromMilliseconds(milliseconds);
        animation.IterationBehavior = AnimationIterationBehavior.Forever;
        animation.DelayTime = TimeSpan.FromMilliseconds(wait);
        animation.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        visual.StartAnimation(property, animation);
    }

    /// <summary>No: from side to side, and still again.</summary>
    public static void Shake(FrameworkElement element)
    {
        if (!Enabled)
        {
            return;
        }
        Transform(element).X = 0;
        var storyboard = new Storyboard();
        storyboard.Children.Add(Along(element, "(UIElement.RenderTransform).(TranslateTransform.X)", new double[] { 0, -9, 9, -9, 9, -4, 0 }, 65));
        Play(element, storyboard);
    }

    /// <summary>Yes: a hop, the next one of a row a moment after the last.</summary>
    public static void Hop(FrameworkElement element, int order)
    {
        if (!Enabled)
        {
            return;
        }
        Transform(element).Y = 0;
        var storyboard = new Storyboard();
        storyboard.Children.Add(Along(element, "(UIElement.RenderTransform).(TranslateTransform.Y)",
            Enumerable.Repeat(0.0, order).Concat(new double[] { 0, -3, -6, -7, -6, -3.5, -1.5, 0 }), 30));
        Play(element, storyboard);
    }

    /// <summary>Let go of (a star taken from a message): it swells, and falls
    /// turning until it is gone. Then <paramref name="gone"/>.</summary>
    public static void LetFall(FrameworkElement icon, Action gone)
    {
        if (!Enabled)
        {
            gone();
            return;
        }
        var fall = new CompositeTransform();
        icon.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        icon.RenderTransform = fall;
        var storyboard = new Storyboard();
        foreach (string axis in new[] { "ScaleX", "ScaleY" })
        {
            storyboard.Children.Add(Along(fall, axis, new double[] { 1, 1.22, 1.35, 1.2, 0.95, 0.7, 0.5, 0.3 }, 45));
        }
        storyboard.Children.Add(Along(fall, "Rotation", new double[] { 0, -8, -10, 5, 25, 45, 65, 80 }, 45));
        storyboard.Children.Add(Along(fall, "TranslateY", new double[] { 0, 0, 0, 2, 5, 9, 13, 18 }, 45));
        storyboard.Children.Add(Along(icon, "Opacity", new double[] { 1, 1, 1, 1, 0.85, 0.6, 0.3, 0 }, 45));
        storyboard.Completed += (_, _) =>
        {
            icon.Opacity = 0;
            storyboard.Stop();
            gone();
        };
        storyboard.Begin();
    }

    /// <summary>What goes on by itself (<see cref="Ripple"/>,
    /// <see cref="Ring"/>) stops, and is as it was.</summary>
    public static void Settle(FrameworkElement element)
    {
        if (!Enabled)
        {
            return;
        }
        Visual visual = ElementCompositionPreview.GetElementVisual(element);
        foreach (string property in new[] { "Scale", "Opacity", "RotationAngleInDegrees" })
        {
            visual.StopAnimation(property);
        }
        (visual.Scale, visual.Opacity, visual.RotationAngleInDegrees) = (Vector3.One, 1, 0);
    }

    /// <summary>A list's rows, just put elsewhere all together: drawn from
    /// where they were seen, they go to their new place. Evenly slower, not on
    /// Fluent's curves, half of whose way is gone in two frames: that is right
    /// for what comes new, but what is being read then seems to jump.</summary>
    /// <param name="from">Where that was, from their new place, downwards.</param>
    public static void GlideFrom(FrameworkElement rows, double from)
    {
        Cancel(rows);
        if (!Enabled || Movable(rows) is not Visual visual)
        {
            return;
        }
        Vector3KeyFrameAnimation glide = visual.Compositor.CreateVector3KeyFrameAnimation();
        glide.InsertKeyFrame(0, new Vector3(0, (float)from, 0));
        // This curve is 1 - (1 - t)³, which GlideLeft goes by.
        glide.InsertKeyFrame(1, Vector3.Zero, Ease(visual.Compositor, (1 / 3.0, 1, 2 / 3.0, 1)));
        glide.Duration = TimeSpan.FromMilliseconds(Slow);
        visual.StartAnimation("Translation", glide);
    }

    /// <summary>How much of its way a <see cref="GlideFrom"/> has left after
    /// so long.</summary>
    public static double GlideLeft(TimeSpan since) => Math.Pow(1 - Math.Clamp(since.TotalMilliseconds / Slow, 0, 1), 3);

    /// <summary>What Windows' compositor moves an element by; null for one
    /// with a translation of its own.</summary>
    private static Visual? Movable(FrameworkElement element)
    {
        if (!Entering.TryGetValue(element, out Visual? visual))
        {
            if (element.Translation != Vector3.Zero || element.Shadow is not null)
            {
                return null;
            }
            ElementCompositionPreview.SetIsTranslationEnabled(element, true);
            visual = ElementCompositionPreview.GetElementVisual(element);
            Entering.Add(element, visual);
        }
        return visual;
    }

    /// <summary>What <see cref="Movable"/> gave a visual to be moved by: an
    /// opacity and an offset of their own, over the element's.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, Visual> Entering = new();

    private static CompositionEasingFunction Ease(Compositor compositor, (double X1, double Y1, double X2, double Y2) curve) =>
        compositor.CreateCubicBezierEasingFunction(
            new Vector2((float)curve.X1, (float)curve.Y1), new Vector2((float)curve.X2, (float)curve.Y2));

    /// <summary>An element's animation, in place of one it has running. The
    /// element's own values must be where it rests at the end: the
    /// storyboard holds where it starts until it runs, so should it be
    /// stopped early, or never run, the element stands where it rests (its
    /// own values had been where it starts, and a page could be left there,
    /// stuck part way in).</summary>
    public static void Play(FrameworkElement element, Storyboard storyboard)
    {
        Cancel(element);
        Running[element] = storyboard;
        bool Current() => Running.TryGetValue(element, out Storyboard? now) && now == storyboard;
        storyboard.Completed += (_, _) =>
        {
            if (Current())
            {
                Running.Remove(element);
            }
            // Its own values are the ones it ended at: nothing moves.
            storyboard.Stop();
        };
        BeginAfterLayout(element, storyboard, Current);
    }

    /// <summary>A storyboard begun at once and held at its start, then let
    /// go as soon as what it moves has been laid out (the window's next
    /// layout pass, done; or, with nothing to lay out, the next frame):
    /// content that takes a moment to lay out (a page of controls, a
    /// section shown the first time) otherwise spent the first part of its
    /// animation unseen, then jumped. Not held a moment longer: waiting for a
    /// second frame, it waited out whatever work came next too (the calls
    /// list filling in), the page blank meanwhile. Let go all the same after
    /// a moment, should neither come. Not let go once <paramref name="still"/>
    /// says another took its place (which stops it).</summary>
    public static void BeginAfterLayout(FrameworkElement element, Storyboard storyboard, Func<bool> still)
    {
        storyboard.Begin();
        storyboard.Pause();
        storyboard.SeekAlignedToLastTick(TimeSpan.Zero);
        int frames = 0;
        bool resumed = false;
        void Resume()
        {
            if (resumed)
            {
                return;
            }
            resumed = true;
            element.LayoutUpdated -= Laid;
            CompositionTarget.Rendering -= Frame;
            if (still())
            {
                storyboard.Resume();
            }
        }
        void Laid(object? sender, object args) => Resume();
        void Frame(object? sender, object args)
        {
            // The first comes before this frame's layout; the second, after.
            if (++frames >= 2)
            {
                Resume();
            }
        }
        element.LayoutUpdated += Laid;
        CompositionTarget.Rendering += Frame;
        Later(Fast, Resume);
    }

    /// <summary>An element's opacity to a value, at once begun (a surface
    /// going, or what it covered coming back): its own value set to where it
    /// ends, so a fade cut short leaves it there. Then <paramref name="done"/>.</summary>
    public static void Fade(FrameworkElement element, double to, int milliseconds,
        (double X1, double Y1, double X2, double Y2) curve, Action? done = null)
    {
        double from = element.Opacity;
        if (Running.Remove(element, out Storyboard? previous))
        {
            previous.Stop();
        }
        element.Opacity = to;
        var storyboard = new Storyboard();
        storyboard.Children.Add(Tween(element, "Opacity", from, to, milliseconds, curve));
        storyboard.Completed += (_, _) =>
        {
            if (Running.TryGetValue(element, out Storyboard? now) && now == storyboard)
            {
                Running.Remove(element);
            }
            storyboard.Stop();
            done?.Invoke();
        };
        Running[element] = storyboard;
        if (done is null)
        {
            storyboard.Begin();
            return;
        }
        // Something is going, and what goes with it is let go of now too: its
        // time counts from when it is seen, or it would be gone at once.
        BeginAfterLayout(element, storyboard, () => Running.TryGetValue(element, out Storyboard? now) && now == storyboard);
    }

    /// <summary>The accent bar beside a list's picked row (its render
    /// transform a scale): it grows out of its middle, or shrinks back into
    /// it, from however tall it is; or is so at once, <paramref name="still"/>.</summary>
    public static void Grow(FrameworkElement bar, bool shown, bool still)
    {
        var scale = (ScaleTransform)bar.RenderTransform;
        double from = scale.ScaleY;
        double to = shown ? 1 : 0;
        Cancel(bar);
        scale.ScaleY = to;
        if (still || !WindowsUi.AnimationsEnabled)
        {
            return;
        }
        var storyboard = new Storyboard();
        storyboard.Children.Add(Tween(scale, "ScaleY", from, to, Fast, DecelerateMax));
        storyboard.Completed += (_, _) =>
        {
            if (Running.TryGetValue(bar, out Storyboard? now) && now == storyboard)
            {
                Running.Remove(bar);
            }
            storyboard.Stop();
        };
        Running[bar] = storyboard;
        storyboard.Begin();
    }

    /// <summary>An element about its middle to a size (its render transform a
    /// scale), from however large it is; at once, <paramref name="still"/>.
    /// Then <paramref name="done"/>, unless it is sent elsewhere meanwhile.</summary>
    public static void Scale(FrameworkElement element, double to, bool still, Action? done = null) =>
        Scale(element, to, to, still, Normal, done);

    /// <summary>The same, to a size of its own each way (a photo that steps
    /// back as far from its sides as from its top), or slower.</summary>
    public static void Scale(FrameworkElement element, double wide, double high, bool still, int milliseconds, Action? done = null)
    {
        var scale = (ScaleTransform)element.RenderTransform;
        (double wasWide, double wasHigh) = (scale.ScaleX, scale.ScaleY);
        Cancel(element);
        scale.ScaleX = wide;
        scale.ScaleY = high;
        if (still || !Enabled)
        {
            done?.Invoke();
            return;
        }
        var storyboard = new Storyboard();
        storyboard.Children.Add(Tween(scale, "ScaleX", wasWide, wide, milliseconds, DecelerateMax));
        storyboard.Children.Add(Tween(scale, "ScaleY", wasHigh, high, milliseconds, DecelerateMax));
        storyboard.Completed += (_, _) =>
        {
            if (Running.TryGetValue(element, out Storyboard? now) && now == storyboard)
            {
                Running.Remove(element);
            }
            storyboard.Stop();
            done?.Invoke();
        };
        Running[element] = storyboard;
        storyboard.Begin();
    }

    /// <summary><see cref="Scale"/> with a little spring in it: past the size,
    /// then back to it (an emoji pointed at).</summary>
    public static void Spring(FrameworkElement element, double to)
    {
        var scale = (ScaleTransform)element.RenderTransform;
        double from = scale.ScaleX;
        Cancel(element);
        scale.ScaleX = scale.ScaleY = to;
        if (!Enabled || from == to)
        {
            return;
        }
        var storyboard = new Storyboard();
        foreach (string axis in new[] { "ScaleX", "ScaleY" })
        {
            var spring = new DoubleAnimation
            {
                From = from,
                To = to,
                Duration = TimeSpan.FromMilliseconds(Normal),
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.7 },
            };
            Storyboard.SetTarget(spring, scale);
            Storyboard.SetTargetProperty(spring, axis);
            storyboard.Children.Add(spring);
        }
        storyboard.Completed += (_, _) =>
        {
            if (Running.TryGetValue(element, out Storyboard? now) && now == storyboard)
            {
                Running.Remove(element);
            }
            storyboard.Stop();
        };
        Running[element] = storyboard;
        storyboard.Begin();
    }

    /// <summary>A tick drawn from its left to its right, as if written. Not
    /// grown from small: Windows draws a letter once, as big as it is when its
    /// animation starts, and stretches that picture until it ends.</summary>
    /// <param name="size">The square it stands in, no smaller than it.</param>
    public static void Draw(FrameworkElement tick, double size)
    {
        Drawn(tick);
        if (!Enabled)
        {
            return;
        }
        var shown = new TranslateTransform();
        var cut = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, size, size), Transform = shown };
        tick.Clip = cut;
        var storyboard = new Storyboard();
        storyboard.Children.Add(Tween(shown, "X", -size, 0, Normal, DecelerateMid));
        storyboard.Completed += (_, _) =>
        {
            if (ReferenceEquals(tick.Clip, cut))
            {
                tick.Clip = null;
            }
        };
        Play(tick, storyboard);
    }

    /// <summary>A tick as it is once drawn, whatever was left of its drawing.</summary>
    public static void Drawn(FrameworkElement tick)
    {
        Cancel(tick);
        tick.Clip = null;
    }

    /// <summary>An element's animation stopped where it is going, if it has
    /// one running (its own values then hold).</summary>
    public static void Cancel(FrameworkElement element)
    {
        if (Running.Remove(element, out Storyboard? running))
        {
            running.Stop();
        }
        if (Entering.TryGetValue(element, out Visual? visual))
        {
            visual.StopAnimation("Translation");
            visual.StopAnimation("Opacity");
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            visual.Opacity = 1;
        }
    }

    /// <summary>A window that is closing: what still moves in it would be kept
    /// here, and the window by it.</summary>
    public static void LetGo(FrameworkElement window)
    {
        if (window.XamlRoot is not XamlRoot root)
        {
            return;
        }
        foreach (FrameworkElement element in Running.Keys.Where(element => element.XamlRoot == root).ToList())
        {
            Cancel(element);
        }
    }

    /// <summary>Something small just added (a thumbnail in a row): it grows
    /// in from a little smaller as it fades in (durationNormal,
    /// curveDecelerateMax), once laid out.</summary>
    public static void PopIn(FrameworkElement element)
    {
        if (element.RenderTransform is not ScaleTransform scale)
        {
            scale = new ScaleTransform();
            element.RenderTransform = scale;
        }
        element.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        scale.ScaleX = 1;
        scale.ScaleY = 1;
        element.Opacity = 1;
        if (!WindowsUi.AnimationsEnabled)
        {
            Cancel(element);
            return;
        }
        var storyboard = new Storyboard();
        storyboard.Children.Add(Tween(scale, "ScaleX", 0.8, 1, Normal, DecelerateMax));
        storyboard.Children.Add(Tween(scale, "ScaleY", 0.8, 1, Normal, DecelerateMax));
        storyboard.Children.Add(Tween(element, "Opacity", 0, 1, Fast, DecelerateMin));
        Play(element, storyboard);
    }

    /// <summary>Whether Windows is set to show animations.</summary>
    private static readonly Windows.UI.ViewManagement.UISettings WindowsUi = new();

    /// <summary>Windows' own switch for animations.</summary>
    public static bool Enabled => WindowsUi.AnimationsEnabled;

    /// <summary>A chevron turned to another angle, from wherever it is.</summary>
    public static void Turn(RotateTransform turn, double angle)
    {
        double from = turn.Angle;
        StopMoving(turn);
        turn.Angle = angle;
        if (Enabled)
        {
            Move(turn, Tween(turn, "Angle", from, angle, Normal, EasyEase));
        }
    }

    /// <summary>What is moved by a transform alone, whatever else its element
    /// is doing: the storyboard of each.</summary>
    private static readonly Dictionary<Transform, Storyboard> Moving = new();

    /// <summary>A transform's animation, let go of at its end: the transform
    /// is where that is already.</summary>
    private static void Move(Transform what, Timeline tween)
    {
        var storyboard = new Storyboard { Children = { tween } };
        Moving[what] = storyboard;
        storyboard.Completed += (_, _) =>
        {
            if (Moving.TryGetValue(what, out Storyboard? now) && now == storyboard)
            {
                Moving.Remove(what);
            }
            storyboard.Stop();
        };
        storyboard.Begin();
    }

    private static void StopMoving(Transform what)
    {
        if (Moving.Remove(what, out Storyboard? running))
        {
            running.Stop();
        }
    }

    /// <summary>Another sign in an icon's place (play for pause): it grows
    /// in; the same one again, nothing.</summary>
    public static void Glyph(FontIcon icon, string glyph)
    {
        if (icon.Glyph != glyph)
        {
            icon.Glyph = glyph;
            PopIn(icon);
        }
    }

    /// <summary>The same for one of <see cref="FluentIcons"/>.</summary>
    public static void Glyph(PathIcon icon, string data)
    {
        if (FluentIcons.Put(icon, data))
        {
            PopIn(icon);
        }
    }

    /// <summary>What was covered, or gone, faded in where it is; from a
    /// little seen already, for what takes the place of something else, so
    /// that nothing looks empty between the two.</summary>
    public static void FadeIn(FrameworkElement element, double from = 0)
    {
        if (!WindowsUi.AnimationsEnabled)
        {
            return;
        }
        var storyboard = new Storyboard();
        storyboard.Children.Add(Tween(element, "Opacity", from, 1, Fast, DecelerateMin));
        Play(element, storyboard);
    }

    /// <summary>An element put at a new place, of a new size: it goes there
    /// from where it was seen, stretching on the way.</summary>
    /// <param name="move">Its render transform, from its upper left corner.</param>
    /// <param name="x">Where it was, from the new place.</param>
    /// <param name="wide">How wide it was, of its new width.</param>
    public static void Glide(FrameworkElement element, CompositeTransform move, double x, double y, double wide, double high)
    {
        Cancel(element);
        if (!WindowsUi.AnimationsEnabled)
        {
            return;
        }
        var storyboard = new Storyboard();
        storyboard.Children.Add(Tween(move, "TranslateX", x, 0, Slow, DecelerateMax));
        storyboard.Children.Add(Tween(move, "TranslateY", y, 0, Slow, DecelerateMax));
        storyboard.Children.Add(Tween(move, "ScaleX", wide, 1, Slow, DecelerateMax));
        storyboard.Children.Add(Tween(move, "ScaleY", high, 1, Slow, DecelerateMax));
        Play(element, storyboard);
    }

    /// <summary>Several things coming together, as one.</summary>
    public static void FadeIn(IReadOnlyList<FrameworkElement> elements)
    {
        if (elements.Count == 0 || !WindowsUi.AnimationsEnabled)
        {
            return;
        }
        var storyboard = new Storyboard();
        foreach (FrameworkElement element in elements)
        {
            storyboard.Children.Add(Tween(element, "Opacity", 0, 1, Fast, DecelerateMin));
        }
        Play(elements[0], storyboard);
    }

    /// <summary>Something grows, shrinks, comes or goes in a page
    /// (<paramref name="change"/>), and what is under it, however far out in
    /// the page, glides from where it was to its new place instead of being
    /// there at once. Nothing is laid out again on the way: each is at its
    /// new place already, and only drawn as coming to it.</summary>
    /// <param name="at">What changes, or is right over what does.</param>
    /// <param name="come">What is new, to fade in; asked after the change.</param>
    public static void Reflow(FrameworkElement at, Action change, Func<IReadOnlyList<FrameworkElement>>? come = null)
    {
        var below = new List<(FrameworkElement Element, float From)>();
        if (Enabled && at.IsLoaded)
        {
            FrameworkElement inner = at;
            while (VisualTreeHelper.GetParent(inner) is FrameworkElement outer and not ScrollViewer)
            {
                if (outer is StackPanel { Orientation: Orientation.Vertical } page)
                {
                    foreach (FrameworkElement next in page.Children.Skip(page.Children.IndexOf(inner) + 1).OfType<FrameworkElement>())
                    {
                        if (next.Visibility == Visibility.Visible && next.RenderTransform is null or TranslateTransform)
                        {
                            // Still on its way from the last change: from
                            // where it has got to.
                            double on = next.RenderTransform is TranslateTransform now ? now.Y : 0;
                            below.Add((next, next.ActualOffset.Y + (float)on));
                        }
                    }
                }
                inner = outer;
            }
        }
        change();
        if (come is not null)
        {
            FadeIn(come());
        }
        if (below.Count == 0)
        {
            return;
        }
        at.UpdateLayout();
        foreach ((FrameworkElement element, float from) in below)
        {
            float moved = from - element.ActualOffset.Y;
            if (Math.Abs(moved) < 1 || !element.IsLoaded)
            {
                continue;
            }
            if (element.RenderTransform is not TranslateTransform move)
            {
                element.RenderTransform = move = new TranslateTransform();
            }
            StopMoving(move);
            Move(move, Tween(move, "Y", moved, 0, Gentle, DecelerateMax));
        }
    }

    /// <summary>A bar going, <see cref="SlideUp"/> the other way: it fades as
    /// it sinks a little, then collapses. Its own values stay where it
    /// rests, so shown again meanwhile it is whole; ask
    /// <see cref="Leaving"/> whether one still seen is on its way out.</summary>
    public static void Leave(FrameworkElement element, double distance = 6)
    {
        if (element.Visibility == Visibility.Collapsed || Leaving(element))
        {
            return;
        }
        Cancel(element);
        if (!WindowsUi.AnimationsEnabled)
        {
            element.Visibility = Visibility.Collapsed;
            return;
        }
        TranslateTransform move = Transform(element);
        move.X = 0;
        move.Y = 0;
        element.Opacity = 1;
        var storyboard = new Storyboard();
        storyboard.Children.Add(Tween(element, "(UIElement.RenderTransform).(TranslateTransform.Y)", 0, distance, Faster, EasyEase));
        storyboard.Children.Add(Tween(element, "Opacity", 1, 0, Faster, EasyEase));
        storyboard.Completed += (_, _) =>
        {
            if (Running.TryGetValue(element, out Storyboard? now) && now == storyboard)
            {
                Running.Remove(element);
                element.Visibility = Visibility.Collapsed;
            }
            storyboard.Stop();
        };
        Running[element] = storyboard;
        Goers.Add(storyboard, element);
        BeginAfterLayout(element, storyboard, () => Running.TryGetValue(element, out Storyboard? now) && now == storyboard);
    }

    /// <summary>On its way out (<see cref="Leave"/>), though still seen.</summary>
    public static bool Leaving(FrameworkElement element) =>
        Running.TryGetValue(element, out Storyboard? now)
        && Goers.TryGetValue(now, out _);

    /// <summary>The ways out, while they run: known by themselves, so that
    /// what went (a call's window, say) isn't kept by them.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Storyboard, object> Goers = new();

    /// <summary>How far a page slides in (Fluent's short distance for
    /// content moving within a surface).</summary>
    private const double DrillDistance = 24;

    /// <summary>A small rise and fade in, for bars appearing (reply,
    /// selection) and what comes in below others: a short
    /// rise on Fluent 2's strongest decelerating curve, under a quick fade
    /// from nothing, once laid out (see <see cref="Play"/>). For a whole
    /// section or page, <see cref="TakePlace"/>.</summary>
    public static void SlideUp(FrameworkElement element, double distance = 8, int milliseconds = 150)
    {
        TranslateTransform move = Transform(element);
        move.X = 0;
        move.Y = 0;
        element.Opacity = 1;
        var storyboard = new Storyboard();
        storyboard.Children.Add(Tween(element, "(UIElement.RenderTransform).(TranslateTransform.Y)", distance, 0,
            Math.Max(milliseconds, Normal), DecelerateMax));
        storyboard.Children.Add(Tween(element, "Opacity", 0, 1, Fast, DecelerateMin));
        Play(element, storyboard);
    }

    /// <summary>A menu just opened (<see cref="Ui.WindowMenu"/>): it glides a
    /// little way out from what it was opened from, its shadow with it from
    /// the start, as its items fade in.</summary>
    public static void MenuIn(MenuFlyout menu)
    {
        if (menu.Items.Count == 0 || FindAncestor<MenuFlyoutPresenter>(menu.Items[0]) is not { } card)
        {
            return;
        }
        // Up, when the whole of it is above.
        bool above = menu.Target is { IsLoaded: true } from
            && PlaceOf(card).Y + card.ActualHeight <= PlaceOf(from).Y + MenuDistance;
        // One in a window of its own stays where that is.
        CardIn(card, "Y", above ? MenuDistance : -MenuDistance, whole: menu.IsConstrainedToRootBounds);
    }

    /// <summary>The menu beside an item (<see cref="Ui.SubMenu"/>), out from
    /// the side it was opened from. WinUI gives it its own motion whatever
    /// the menu it is in says, once it has been laid out the first time
    /// (its size is told): taken back there and then, before it is shown.</summary>
    public static void WatchSubMenu(MenuFlyoutSubItem item)
    {
        FrameworkElement first = item.Items[0];
        bool found = false;
        first.SizeChanged += (_, _) =>
        {
            if (!found && FindAncestor<MenuFlyoutPresenter>(first) is { } card)
            {
                found = true;
                TakeMotion(card);
                // Told of its size after its items are, WinUI first.
                card.SizeChanged += (_, _) => TakeMotion(card);
            }
        };
        // Each time it opens.
        first.Loaded += (_, _) =>
        {
            if (FindAncestor<MenuFlyoutPresenter>(first) is { } card)
            {
                bool left = item.IsLoaded && PlaceOf(card).X < PlaceOf(item).X;
                CardIn(card, "X", left ? MenuDistance : -MenuDistance, whole: true);
            }
        };
    }

    private static void TakeMotion(MenuFlyoutPresenter card)
    {
        if (card.XamlRoot is not { } root)
        {
            return;
        }
        foreach (Popup popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
        {
            if (card.Equals(popup.Child))
            {
                popup.ChildTransitions = null;
            }
        }
    }

    /// <summary>A menu's card, or what is in it alone, gliding to its place as
    /// its items fade in. The items only: its acrylic takes in what is behind
    /// it, which it can't while it is itself see-through.</summary>
    private static void CardIn(MenuFlyoutPresenter card, string axis, double from, bool whole)
    {
        if (!Enabled || VisualTreeHelper.GetChildrenCount(card) == 0
            || VisualTreeHelper.GetChild(card, 0) is not Border { Child: FrameworkElement items })
        {
            return;
        }
        FrameworkElement moved = whole ? card : items;
        AtRest(moved);
        var storyboard = new Storyboard();
        storyboard.Children.Add(Tween(moved, $"(UIElement.RenderTransform).(TranslateTransform.{axis})", from, 0, Normal, DecelerateMax));
        storyboard.Children.Add(Tween(items, "Opacity", 0, 1, Fast, DecelerateMin));
        Play(card, storyboard);
    }

    public static Windows.Foundation.Point PlaceOf(FrameworkElement element) =>
        element.TransformToVisual(null).TransformPoint(default);

    private const double MenuDistance = 8;

    /// <summary>An element about to be moved by a storyboard of several: its
    /// own values are where it rests, which <see cref="Play"/> goes by.</summary>
    public static void AtRest(FrameworkElement element)
    {
        TranslateTransform move = Transform(element);
        move.X = 0;
        move.Y = 0;
        element.Opacity = 1;
    }

    private static TranslateTransform Transform(FrameworkElement pane)
    {
        if (pane.RenderTransform is not TranslateTransform move)
        {
            move = new TranslateTransform();
            pane.RenderTransform = move;
        }
        return move;
    }

    private static void Animate(Storyboard storyboard, FrameworkElement target, string property,
        double from, double to, int milliseconds, bool decelerate) =>
        storyboard.Children.Add(Tween(target, property, from, to, milliseconds, decelerate));

    // --- Fluent 2's motion tokens -------------------------------------------------

    /// <summary>Fluent 2's durations, in milliseconds: the smaller and
    /// nearer the change, the shorter.</summary>
    public const int UltraFast = 50, Faster = 100, Fast = 150, Normal = 200, Gentle = 250, Slow = 300, Slower = 400;

    /// <summary>Fluent 2's curves, as cubic Béziers' two control points.</summary>
    public static readonly (double X1, double Y1, double X2, double Y2)
        DecelerateMax = (0.1, 0.9, 0.2, 1),
        DecelerateMid = (0, 0, 0, 1),
        DecelerateMin = (0.33, 0, 0.1, 1),
        AccelerateMax = (0.9, 0.1, 1, 0.2),
        AccelerateMid = (1, 0, 1, 1),
        AccelerateMin = (0.8, 0, 0.78, 1),
        EasyEase = (0.33, 0, 0.67, 1),
        EasyEaseMax = (0.8, 0, 0.2, 1);

    /// <summary>How far along a curve is at a moment of it, both from 0 to
    /// 1: for what no single property animates (a line's two ends).</summary>
    public static double At((double X1, double Y1, double X2, double Y2) curve, double moment)
    {
        if (moment is <= 0 or >= 1)
        {
            return Math.Clamp(moment, 0, 1);
        }
        static double Along(double first, double second, double s) =>
            3 * (1 - s) * (1 - s) * s * first + 3 * (1 - s) * s * s * second + s * s * s;
        // Its time only grows along the curve: halved down to the moment.
        double low = 0, high = 1;
        for (int step = 0; step < 24; step++)
        {
            double middle = (low + high) / 2;
            if (Along(curve.X1, curve.X2, middle) < moment)
            {
                low = middle;
            }
            else
            {
                high = middle;
            }
        }
        return Along(curve.Y1, curve.Y2, (low + high) / 2);
    }

    /// <summary>One property on one of Fluent 2's curves, held where it
    /// starts for the first <paramref name="after"/> milliseconds.</summary>
    public static DoubleAnimationUsingKeyFrames Tween(DependencyObject target, string property, double from, double to,
        int milliseconds, (double X1, double Y1, double X2, double Y2) curve, bool layout = false, int after = 0)
    {
        var animation = new DoubleAnimationUsingKeyFrames { EnableDependentAnimation = layout };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = from });
        if (after > 0)
        {
            animation.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(after), Value = from });
        }
        animation.KeyFrames.Add(new SplineDoubleKeyFrame
        {
            KeyTime = TimeSpan.FromMilliseconds(after + milliseconds),
            Value = to,
            KeySpline = new KeySpline
            {
                ControlPoint1 = new Windows.Foundation.Point(curve.X1, curve.Y1),
                ControlPoint2 = new Windows.Foundation.Point(curve.X2, curve.Y2),
            },
        });
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        return animation;
    }

    /// <summary>One property through these values, one every
    /// <paramref name="step"/> milliseconds, straight between them.</summary>
    public static DoubleAnimationUsingKeyFrames Along(DependencyObject target, string property, IEnumerable<double> values, int step)
    {
        var animation = new DoubleAnimationUsingKeyFrames();
        int at = 0;
        foreach (double value in values)
        {
            animation.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(at), Value = value });
            at += step;
        }
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        return animation;
    }

    /// <summary>One property's Fluent motion: its decelerating curve
    /// (0,0,0,1) for what comes in, its accelerating one (1,0,1,1) for what
    /// goes; <paramref name="layout"/> for a property that moves the layout
    /// (a height), which then runs on the UI thread.</summary>
    public static DoubleAnimationUsingKeyFrames Tween(DependencyObject target, string property, double from, double to,
        int milliseconds, bool decelerate, bool layout = false)
    {
        var animation = new DoubleAnimationUsingKeyFrames { EnableDependentAnimation = layout };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = from });
        animation.KeyFrames.Add(new SplineDoubleKeyFrame
        {
            KeyTime = TimeSpan.FromMilliseconds(milliseconds),
            Value = to,
            KeySpline = decelerate
                ? new KeySpline { ControlPoint1 = new Windows.Foundation.Point(0, 0), ControlPoint2 = new Windows.Foundation.Point(0, 1) }
                : new KeySpline { ControlPoint1 = new Windows.Foundation.Point(1, 0), ControlPoint2 = new Windows.Foundation.Point(1, 1) },
        });
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        return animation;
    }

    /// <summary>A pane's slide begun, its own values where it rests: let go
    /// of at its end (a storyboard that ended holds what it moved, over
    /// anything set on it later), after <paramref name="ended"/>.</summary>
    private static void Start(FrameworkElement pane, Storyboard storyboard, Action? ended = null)
    {
        Running[pane] = storyboard;
        storyboard.Completed += (_, _) =>
        {
            if (Running.TryGetValue(pane, out Storyboard? now) && now == storyboard)
            {
                Running.Remove(pane);
                ended?.Invoke();
            }
            storyboard.Stop();
        };
        BeginAfterLayout(pane, storyboard, () => Running.TryGetValue(pane, out Storyboard? now) && now == storyboard);
    }

    /// <summary>A pane's slide let go of, and where it had got to: the next
    /// goes on from there.</summary>
    private static (double X, double Opacity) Stop(FrameworkElement pane)
    {
        TranslateTransform move = Transform(pane);
        (double X, double Opacity) at = (move.X, pane.Opacity);
        if (Running.Remove(pane, out Storyboard? storyboard))
        {
            storyboard.Stop();
        }
        move.X = 0;
        pane.Opacity = 1;
        return at;
    }
}
