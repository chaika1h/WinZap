using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace WinZap;

/// <summary>
/// The info pane shows whole, as WhatsApp's: it slides in, and its content
/// waits, hidden, until everything this computer knows of the chat has come
/// (the details, groups in common, abouts, the newest media). Then the
/// content fades and rises into place in one piece. What the server is
/// still to say (an about never fetched, groups in common, a business's
/// card) isn't waited for, since it can take a second or more: it fills in
/// where it belongs when it comes. Only a group's members are, when this
/// computer has none of them: without them its info is half empty.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The longest the content waits for its media, and for the
    /// chat's info itself (the engine may be busy), before it shows anyway.</summary>
    private const int DetailsWaitMs = 450, DetailsWaitMostMs = 1800;

    /// <summary>The chat whose info waits, hidden, to show.</summary>
    private string? _revealFor;
    /// <summary>The engine sent all it knows ("details_ready").</summary>
    private bool _detailsLocalDone;
    /// <summary>The server was asked for the rest of it.</summary>
    private bool _detailsAsked;
    /// <summary>When the content began to wait.</summary>
    private long _revealHeldAt;
    /// <summary>0 = initial rise reveal, +1 = drill forward from right, -1 = drill back from left.</summary>
    private int _detailsDrillDirection;
    private DispatcherTimer? _revealDeadline;
    private Storyboard? _revealStory;
    /// <summary>When the pane last opened (it slides in for a moment).</summary>
    private long _detailsOpenedAt;

    /// <summary>The content hidden until the chat's info is all in.</summary>
    private void HoldDetails(string chat)
    {
        _revealFor = chat;
        _detailsLocalDone = _detailsAsked = _infoNoMembers = false;
        _revealHeldAt = Environment.TickCount64;
        _revealStory?.Stop();
        _revealStory = null;
        _detailsBody.Opacity = 0;
        _infoFace.Opacity = 0;
        if (_revealDeadline is null)
        {
            _revealDeadline = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(DetailsWaitMs) };
            _revealDeadline.Tick += (_, _) =>
            {
                // Again a little later, while what matters is on its way.
                if (!DetailsIn && Environment.TickCount64 - _revealHeldAt < DetailsWaitMostMs)
                {
                    return;
                }
                _revealDeadline.Stop();
                TryRevealDetails(force: true);
            };
        }
        _revealDeadline.Stop();
        _revealDeadline.Start();
    }

    /// <summary>No longer waiting (the pane closed, or shows another chat).</summary>
    private void CancelReveal()
    {
        _revealFor = null;
        _revealDeadline?.Stop();
    }

    /// <summary>The "details_ready" event.</summary>
    private void DetailsReadyArrived(JsonElement json)
    {
        string chat = json.GetProperty("chat").GetString() ?? "";
        if (chat != _revealFor)
        {
            return;
        }
        // All this computer knows is in; the server's part fills in as it comes.
        _detailsLocalDone = true;
        _detailsAsked = Flag(json, "details");
        TryRevealDetails();
    }

    /// <summary>What the engine knows is in, and a group's members, unless
    /// nobody was asked for them (offline).</summary>
    private bool DetailsIn => _detailsLocalDone && !(_infoNoMembers && _detailsAsked);

    /// <summary>Shows the content once all of it is in (or when the wait is over).</summary>
    private void TryRevealDetails(bool force = false)
    {
        if (_revealFor is null || _revealFor != _detailsFor)
        {
            return;
        }
        // One shown before has what it had then.
        bool stripIn = _infoMedia is not { Waiting: true, Filled: false };
        if (!force && !(DetailsIn && stripIn))
        {
            return;
        }
        CancelReveal();
        RevealDetails();
    }

    /// <summary>What comes in: the content, and the picture over it.</summary>
    private FrameworkElement[] Revealed => [_detailsBody, _infoFace];

    /// <summary>The reveal stopped where it was: the content as it rests.</summary>
    private void StopReveal()
    {
        _revealStory?.Stop();
        _revealStory = null;
        foreach (FrameworkElement part in Revealed)
        {
            part.Opacity = 1;
            if (part.RenderTransform is TranslateTransform move)
            {
                move.X = 0;
                move.Y = 0;
            }
        }
    }

    /// <summary>How far to the side one info or page comes from, and how far
    /// up the first does.</summary>
    private const double DrillAcross = 48, RiseBy = 12;

    /// <summary>The content fades in as it slides into place, on Fluent 2's
    /// curves: rising a little on first open, from the side it is going to
    /// when moving within the open pane (a member's info, and back, there
    /// scrolled to where it was left). It
    /// starts once the content has been laid out (a group's members and
    /// media take a moment), so none of it is spent unseen.</summary>
    private void RevealDetails()
    {
        _revealStory?.Stop();
        if (_infoReturnAt > 0)
        {
            ScrollInfoTo(_infoReturnAt);
            _infoReturnAt = 0;
        }
        DownToMembers();
        int dir = _detailsDrillDirection;
        _detailsDrillDirection = 0;
        if (!Motion.Enabled || (dir == 0 && Environment.TickCount64 - _detailsOpenedAt < Motion.Normal))
        {
            // Ready while the pane is still sliding in: it comes in with
            // the pane, not moving on its own inside a moving pane.
            StopReveal();
            return;
        }
        string property = dir != 0 ? "X" : "Y";
        double from = dir != 0 ? dir * DrillAcross : RiseBy;
        var story = new Storyboard();
        foreach (FrameworkElement part in Revealed)
        {
            if (part.RenderTransform is not TranslateTransform move)
            {
                move = new TranslateTransform();
                part.RenderTransform = move;
            }
            // Its own values are where it rests; the storyboard holds where it
            // starts until it runs, so a reveal cut short never leaves it there.
            move.X = 0;
            move.Y = 0;
            part.Opacity = 1;
            story.Children.Add(Motion.Tween(part, "Opacity", 0, 1, Motion.Normal, Motion.DecelerateMin));
            story.Children.Add(Motion.Tween(move, property, from, 0, Motion.Slow, Motion.DecelerateMax));
        }
        story.Completed += (_, _) =>
        {
            if (_revealStory == story)
            {
                _revealStory = null;
            }
            story.Stop();
        };
        _revealStory = story;
        Motion.BeginAfterLayout(_detailsBody, story, () => _revealStory == story);
    }
}
