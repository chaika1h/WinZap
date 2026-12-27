using Microsoft.UI.Xaml;

namespace WinZap;

/// <summary>
/// The first start after linking: the card that linked it stays, with how far
/// it has come and the chats as they come, while the phone sends them; the
/// chat list shows once they are here.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>A code was shown this run: the account was linked just now.</summary>
    private bool _justPaired;
    private bool _warming;
    private bool _warmedUp;
    private DispatcherTimer? _warmTimer;
    private DateTime _warmSince, _warmHeard;
    private int _warmPercent;

    /// <summary>Waits for the first chats when just linked; false when there
    /// is nothing to wait for and the chats show at once.</summary>
    private bool StartWarmUp()
    {
        if (_warming)
        {
            return true;
        }
        if (_warmedUp || !_justPaired)
        {
            return false;
        }
        _warming = true;
        Show(PairingView);
        // That it is linked is there to be read first.
        Ui.Later(LinkedLeftMs, () =>
        {
            if (_warming)
            {
                Link().WaitForChats();
                Link().Progress(_warmPercent);
            }
        });
        _warmSince = _warmHeard = DateTime.UtcNow;
        if (_warmTimer is null)
        {
            _warmTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _warmTimer.Tick += (_, _) =>
            {
                if (WaitedLongEnough())
                {
                    FinishWarmUp();
                }
            };
        }
        _warmTimer.Start();
        return true;
    }

    /// <summary>Not for ever, should the phone say no more. With some chats
    /// here they show soon, the rest coming under the search box. With none
    /// (a slow phone, or an account with no chats) there would only be an
    /// empty list to see, and nothing to say why: a while longer.</summary>
    private bool WaitedLongEnough()
    {
        DateTime now = DateTime.UtcNow;
        (int quiet, int all) = _allChats.Count > 0 ? (12, 20) : (30, 240);
        return (now - _warmHeard).TotalSeconds > quiet || (now - _warmSince).TotalSeconds > all;
    }

    /// <summary>The history's progress: the splash stays only for the initial
    /// bootstrap batch, then hands off to the chat list and its sync card.</summary>
    private void WarmUpProgress(int percent, string stage)
    {
        if (!_warming)
        {
            return;
        }
        _warmHeard = DateTime.UtcNow;
        if (stage.Length > 0 && stage != "bootstrap")
        {
            FinishWarmUpSoon();
            return;
        }
        _warmPercent = Math.Max(_warmPercent, percent);
        _link?.Progress(_warmPercent);
        if (percent >= 100)
        {
            FinishWarmUpSoon();
        }
    }

    private bool _finishingWarmUp;

    /// <summary>For how long the chats' names are waited for, once the chats
    /// are here: they come with the address book.</summary>
    private const int NamesMs = 2500;

    /// <summary>The first chats are stored: they come in on the card, seen by
    /// name, and then the chat list shows.</summary>
    private void FinishWarmUpSoon()
    {
        if (_finishingWarmUp)
        {
            return;
        }
        _finishingWarmUp = true;
        DispatcherQueue.TryEnqueue(async () =>
        {
            await Task.Delay(LinkedLeftMs + 50);
            const int look = 100;
            for (int waited = 0; _warming; waited += look)
            {
                LinkCard card = Link();
                card.WaitForChats();
                if (card.Came(_allChats, all: waited >= NamesMs))
                {
                    await Task.Delay(card.ArrivalMs);
                    break;
                }
                await Task.Delay(look);
            }
            FinishWarmUp();
        });
    }

    private void FinishWarmUp()
    {
        if (!_warming)
        {
            return;
        }
        StopWarmUp();
        _warmedUp = true;
        Show(ChatView);
        Motion.TakePlace(_nav);
        EndLinking();
    }

    private void StopWarmUp()
    {
        _warming = false;
        _finishingWarmUp = false;
        _warmTimer?.Stop();
        _warmPercent = 0;
    }
}
