using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;

namespace WinZap;

public partial class App : Application
{
    private static MainWindow? _window;

    /// <summary>Where the session, the archive and the settings are kept.</summary>
    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Demo ? "WinZap-Demo" : "WinZap");

    /// <summary>Built to show invented chats (build.ps1 -Demo): it has a
    /// folder of its own, runs beside WinZap, and leaves Windows' links,
    /// "Send to" and startup entries to it.</summary>
    public static bool Demo =>
#if DEMO
        true;
#else
        false;
#endif

    /// <summary>Where a file made here (a photo made smaller, a sticker, a
    /// sound) waits to be sent.</summary>
    public static string Outbox => Path.Combine(DataDir, "outbox");

    public App()
    {
        InitializeComponent();
        // Menus and dialogs open in the chosen theme from the start (the
        // window itself follows Windows live; see MainWindow.Theme).
        try
        {
            Settings saved = Settings.Load();
            // The language first: lists of words made once take it from the start.
            saved.UseLanguage();
            switch (saved.Theme)
            {
                case "light":
                    RequestedTheme = ApplicationTheme.Light;
                    break;
                case "dark":
                    RequestedTheme = ApplicationTheme.Dark;
                    break;
            }
        }
        catch (Exception)
        {
            // Settings unreadable: Windows' theme.
        }
        // An error nothing caught: logged, shown, and survived where possible.
        void Say(Exception error) =>
            _window?.ShowError(Strings.F($"Something went wrong: {error.Message} (details in crash.log)"));
        UnhandledException += (_, args) =>
        {
            CrashLog.Write("unhandled", args.Exception);
            args.Handled = true;
            Say(args.Exception);
        };
        WindowContext.Failed = Say;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception error)
            {
                CrashLog.Write("fatal", error);
            }
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            CrashLog.Write("background task", args.Exception);
            args.SetObserved();
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // What fails while the window is made goes into crash.log in full.
        CrashLog.WatchStart();
        string[] given = Environment.GetCommandLineArgs().Skip(1).ToArray();
        string? link = WhatsAppLinks.Find(given);
        string[] sendFiles = link is null ? SendTo.FindFiles(given) : [];
        AppNotificationActivatedEventArgs? notification =
            AppInstance.GetCurrent().GetActivatedEventArgs() is { Kind: ExtendedActivationKind.AppNotification } activation
            && activation.Data is AppNotificationActivatedEventArgs notif
                ? notif
                : null;
        bool startInTray = link is null && sendFiles.Length == 0 && notification is null
            && given.Any(arg => string.Equals(arg, Startup.TrayArg, StringComparison.OrdinalIgnoreCase));

        _window = new MainWindow();
        if (startInTray && _window.CanHideToTray)
        {
            _window.StartHiddenInTray();
        }
        else
        {
            _window.ShowInitialWindow();
        }
        CrashLog.EndStart();
        _ = Task.Run(Leftovers.ClearAsync);
        // WinZap opens WhatsApp's links (registered for this user, each
        // start, from where it runs now), and keeps Explorer's "Send to" entry current.
        string? exe = Environment.ProcessPath;
        if (exe is not null && !Demo)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    WhatsAppLinks.Register(exe);
                }
                catch (Exception error)
                {
                    CrashLog.Write("links not registered", error);
                }
            });
            _window.SyncSendToOnStartup(exe);
        }
        string[] nonTrayArgs = given.Where(arg => !string.Equals(arg, Startup.TrayArg, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (nonTrayArgs.Length > 0 && sendFiles.Length == 0)
        {
            WhatsAppLinks.Log("started with", string.Join(" ", nonTrayArgs));
        }
        if (sendFiles.Length > 0)
        {
            _window.SendFilesWhenReady(sendFiles);
        }
        else if (link is not null)
        {
            _window.OpenLinkWhenReady(link);
        }
        // Started by a click on a notification left from an earlier run.
        if (notification is not null)
        {
            Notifier.Handle(notification);
        }
    }

    /// <summary>WinZap was started again while running: show this one.
    /// Called on a background thread.</summary>
    public static void ActivatedAgain(AppActivationArguments _)
    {
        _window?.DispatcherQueue.TryEnqueue(() =>
        {
            _window.ShowFromBackground();
            if (SendTo.TakeHandoff() is string[] files)
            {
                _window.SendFilesWhenReady(files);
                return;
            }
            // Started again by a WhatsApp link: it opens here.
            if (WhatsAppLinks.TakeHandoff() is string link)
            {
                WhatsAppLinks.Log("handed over", link);
                _window.OpenLinkWhenReady(link);
            }
        });
    }
}
