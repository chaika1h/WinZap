using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace WinZap;

/// <summary>
/// Watches Windows power sleep/wake events (both traditional S3 sleep and
/// Windows 10/11 Modern Standby via RegisterSuspendResumeNotification) and
/// network interface recovery so WinZap pauses cleanly before sleep and
/// reconnects immediately upon wake or Wi-Fi/Ethernet recovery instead of
/// sitting in long reconnect backoff or waiting on a dead half-open socket.
/// </summary>
internal sealed class PowerWatch : IDisposable
{
    private const uint WmPowerBroadcast = 0x0218;
    private const uint WmEndSession = 0x0016;
    private const int PbtApmSuspend = 0x0004;
    private const int PbtApmResumeSuspend = 0x0007;
    private const int PbtApmResumeAutomatic = 0x0012;
    private const uint DeviceNotifyWindowHandle = 0x00000000;
    private static readonly UIntPtr SubclassId = new(2);

    private readonly IntPtr _window;
    private readonly SubclassProc _proc;
    private readonly Action _onSuspend;
    private readonly Action _onResume;
    private readonly Action _onNetworkUp;
    private readonly Action _onSessionEnds;
    private IntPtr _powerNotify;
    private bool _disposed;
    private bool _suspended;
    private long _lastResumeTick;

    public PowerWatch(IntPtr window, Action onSuspend, Action onResume, Action onNetworkUp, Action onSessionEnds)
    {
        _window = window;
        _onSuspend = onSuspend;
        _onResume = onResume;
        _onNetworkUp = onNetworkUp;
        _onSessionEnds = onSessionEnds;
        _proc = WindowProc;
        SetWindowSubclass(_window, _proc, SubclassId, IntPtr.Zero);
        try
        {
            // Ensures WM_POWERBROADCAST is delivered on Modern Standby (S0ix) laptops as well as S3 sleep.
            _powerNotify = RegisterSuspendResumeNotification(_window, DeviceNotifyWindowHandle);
        }
        catch (Exception)
        {
            _powerNotify = IntPtr.Zero;
        }
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs args)
    {
        if (!_disposed && args.IsAvailable)
        {
            _onNetworkUp();
        }
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs args)
    {
        if (!_disposed && NetworkInterface.GetIsNetworkAvailable())
        {
            _onNetworkUp();
        }
    }

    private IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data)
    {
        if (message == WmPowerBroadcast)
        {
            int powerEvent = (int)(wParam.ToInt64() & 0xFFFF);
            if (powerEvent == PbtApmSuspend)
            {
                _suspended = true;
                _onSuspend();
            }
            else if (powerEvent is PbtApmResumeAutomatic or PbtApmResumeSuspend)
            {
                // Windows fires PBT_APMRESUMEAUTOMATIC followed shortly by PBT_APMRESUMESUSPEND
                // on user wake; coalesce them so we never tear down the fresh reconnect mid-offline-sync.
                long now = Environment.TickCount64;
                if (_suspended || now - _lastResumeTick >= 15_000)
                {
                    _suspended = false;
                    _lastResumeTick = now;
                    _onResume();
                }
            }
        }
        else if (message == WmEndSession && wParam != IntPtr.Zero)
        {
            // Windows closes: there is no other word of it, and little time.
            _onSessionEnds();
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        if (_powerNotify != IntPtr.Zero)
        {
            UnregisterSuspendResumeNotification(_powerNotify);
            _powerNotify = IntPtr.Zero;
        }
        RemoveWindowSubclass(_window, _proc, SubclassId);
    }

    private delegate IntPtr SubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, IntPtr data);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr RegisterSuspendResumeNotification(IntPtr hRecipient, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterSuspendResumeNotification(IntPtr registrationHandle);
}
