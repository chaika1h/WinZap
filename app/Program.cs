using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace WinZap;

/// <summary>
/// The entry point, instead of the one XAML generates: a second WinZap
/// (started again, or by a notification click) hands its start over to the
/// one already running and exits.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // The process voice messages are transcribed in: no window, no XAML.
        if (args.Length > 1 && args[0] == SpeechWorker.Argument)
        {
            return SpeechWorker.Run(args[1..]);
        }
        WinRT.ComWrappersSupport.InitializeComWrappers();
        if (HandedToRunningInstance())
        {
            return 0;
        }
        Application.Start(started =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
        return 0;
    }

    private static bool HandedToRunningInstance()
    {
        AppActivationArguments activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        AppInstance main = AppInstance.FindOrRegisterForKey(App.Demo ? "WinZap.Demo" : "WinZap.Main");
        if (main.IsCurrent)
        {
            main.Activated += (_, again) => App.ActivatedAgain(again);
            return false;
        }
        // Started by Explorer "Send to -> WinZap" or a WhatsApp link: hand
        // over to the running instance, ignoring --tray.
        string[] given = Environment.GetCommandLineArgs().Skip(1)
            .Where(arg => !string.Equals(arg, Startup.TrayArg, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        string[] sendFiles = SendTo.FindFiles(given);
        if (sendFiles.Length > 0)
        {
            SendTo.HandOff(sendFiles);
        }
        else if (given.Length > 0)
        {
            // What else it was started with, to be logged (links.log).
            WhatsAppLinks.HandOff(WhatsAppLinks.Find(given) ?? string.Join(" ", given));
        }
        // Off this thread: it must not wait on itself.
        Task.Run(() => main.RedirectActivationToAsync(activation).AsTask()).Wait();
        return true;
    }
}
