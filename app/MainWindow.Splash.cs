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
    /// <summary>The phone's first batch (the chats) has reported progress.</summary>
    private bool _sawBootstrap;
    private DispatcherTimer? _warmQuiet;
    private DispatcherTimer? _warmCap;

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
        // The phone may say nothing (an account with no chats, or it went
        // offline): the chats show after a quiet half minute either way, and
        // after a few minutes at most.
        _warmQuiet ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _warmQuiet.Tick -= WarmUpTimedOut;
        _warmQuiet.Tick += WarmUpTimedOut;
        _warmQuiet.Start();
        _warmCap ??= new DispatcherTimer { Interval = TimeSpan.FromMinutes(4) };
        _warmCap.Tick -= WarmUpTimedOut;
        _warmCap.Tick += WarmUpTimedOut;
        _warmCap.Start();
        return true;
    }

    /// <summary>The history's progress: the bar and the percentage follow the
    /// first batch; when it is complete (or the next one starts), the chats
    /// show.</summary>
    private void WarmUpProgress(int percent, string stage)
    {
        if (!_warming)
        {
            return;
        }
        _warmQuiet?.Stop();
        _warmQuiet?.Start();
        if (stage != "bootstrap" && _sawBootstrap)
        {
            FinishWarmUpSoon();
            return;
        }
        _sawBootstrap |= stage == "bootstrap";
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
            await Task.Delay(150);
            FinishWarmUp();
        });
    }

    private void WarmUpTimedOut(object? sender, object args) => FinishWarmUp();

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
        _warmQuiet?.Stop();
        _warmCap?.Stop();
        LoadingBar.IsIndeterminate = false;
        LoadingBar.Value = 0;
        LoadingTitle.Text = Strings.T("Loading your chats");
    }
}
