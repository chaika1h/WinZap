using Microsoft.UI.Dispatching;

namespace WinZap;

/// <summary>
/// Where what was awaited goes on: the window's thread. As the Windows App
/// SDK's own context, but for an error nothing caught, above all one that left
/// an <c>async void</c>: thrown on the dispatcher it ended WinZap there and
/// then, past every handler and with nothing in crash.log.
/// </summary>
internal sealed class WindowContext(DispatcherQueue queue) : SynchronizationContext
{
    /// <summary>What says so to the user, once there is a window.</summary>
    public static Action<Exception>? Failed { get; set; }

    public override void Post(SendOrPostCallback callback, object? state) => queue.TryEnqueue(() =>
    {
        try
        {
            callback(state);
        }
        catch (Exception error)
        {
            CrashLog.Write("unhandled, awaited", error);
            try
            {
                Failed?.Invoke(error);
            }
            catch (Exception)
            {
            }
        }
    });

    public override void Send(SendOrPostCallback callback, object? state) => throw new NotSupportedException();

    public override SynchronizationContext CreateCopy() => new WindowContext(queue);
}
