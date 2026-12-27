using Microsoft.UI.Xaml;

namespace WinZap;

/// <summary>
/// The first start after linking, as WhatsApp's: the start screen stays,
/// with "Loading your chats" and how far it has come, while the phone sends
/// the chats and their latest messages; the chats show once they are here.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>A code was shown this run: the account was linked just now.</summary>
    private bool _justPaired;
    private bool _warming;
    private bool _warmedUp;
    private DispatcherTimer? _warmTimer;
    private DateTime _warmSince, _warmHeard;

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
        // The title says it ("Loading your chats"); its percentage follows.
        LoadingText.Visibility = Visibility.Collapsed;
        LoadingBar.IsIndeterminate = true;
        LoadingBar.Visibility = Visibility.Visible;
        Show(LoadingView);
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
        percent = Math.Clamp(percent, 0, 100);
        LoadingBar.IsIndeterminate = false;
        // Never backwards, though batches may come out of order.
        LoadingBar.Value = Math.Max(LoadingBar.Value, percent);
        LoadingTitle.Text = Strings.F($"Loading your chats  {LoadingBar.Value:0}%");
        if (percent >= 100)
        {
            FinishWarmUpSoon();
        }
    }

    private bool _finishingWarmUp;

    /// <summary>A brief settle once the bootstrap batch is stored, then the chats.</summary>
    private void FinishWarmUpSoon()
    {
        if (_finishingWarmUp)
        {
            return;
        }
        _finishingWarmUp = true;
        DispatcherQueue.TryEnqueue(async () =>
        {
            await Task.Delay(50);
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
    }

    private void StopWarmUp()
    {
        _warming = false;
        _finishingWarmUp = false;
        _warmTimer?.Stop();
        LoadingBar.IsIndeterminate = false;
        LoadingBar.Value = 0;
        LoadingTitle.Text = Strings.T("Loading your chats");
    }
}
