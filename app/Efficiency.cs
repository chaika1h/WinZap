using System.Runtime.InteropServices;

namespace WinZap;

/// <summary>
/// Windows' efficiency mode, as Task Manager turns it on for a process:
/// Windows runs it on the slow, frugal cores at low clock (EcoQoS) and below
/// everything else in line for the processor. And the memory it isn't
/// using handed back to Windows.
/// </summary>
internal static class Efficiency
{
    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    private const int ProcessPowerThrottling = 4;
    private const uint ThrottlingVersion = 1;
    private const uint ExecutionSpeed = 0x1;
    /// <summary>Windows 11: its timers may also run late, as the system's.</summary>
    private const uint IgnoreTimerResolution = 0x4;
    private const uint IdlePriorityClass = 0x40;
    private const uint NormalPriorityClass = 0x20;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr process, int informationClass, ref PowerThrottlingState information, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetPriorityClass(IntPtr process, uint priorityClass);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", EntryPoint = "K32EmptyWorkingSet", SetLastError = true)]
    private static extern bool EmptyWorkingSetNative(IntPtr process);

    [StructLayout(LayoutKind.Sequential)]
    private struct HeapOptimizeResourcesInformation
    {
        public uint Version;
        public uint Flags;
    }

    private const int HeapOptimizeResources = 3;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool HeapSetInformation(IntPtr heap, int informationClass, ref HeapOptimizeResourcesInformation information, nuint size);

    /// <summary>Efficiency mode on or off (off: Windows decides again).</summary>
    public static void Set(bool on)
    {
        try
        {
            IntPtr process = GetCurrentProcess();
            uint size = (uint)Marshal.SizeOf<PowerThrottlingState>();
            var state = new PowerThrottlingState
            {
                Version = ThrottlingVersion,
                ControlMask = on ? ExecutionSpeed | IgnoreTimerResolution : 0,
                StateMask = on ? ExecutionSpeed | IgnoreTimerResolution : 0,
            };
            if (!SetProcessInformation(process, ProcessPowerThrottling, ref state, size) && on)
            {
                // Windows 10 knows only the speed part.
                state.ControlMask = state.StateMask = ExecutionSpeed;
                SetProcessInformation(process, ProcessPowerThrottling, ref state, size);
            }
            SetPriorityClass(process, on ? IdlePriorityClass : NormalPriorityClass);
        }
        catch (Exception)
        {
            // An older Windows: WinZap simply runs as it is.
        }
    }

    /// <summary>What was freed in Windows' heaps (WinUI's and the engine's
    /// memory), but is kept at hand by them for the next one who asks: given
    /// up, all of them at once.</summary>
    public static void TidyHeaps()
    {
        try
        {
            var kept = new HeapOptimizeResourcesInformation { Version = 1 };
            HeapSetInformation(IntPtr.Zero, HeapOptimizeResources, ref kept, (nuint)Marshal.SizeOf<HeapOptimizeResourcesInformation>());
        }
        catch (Exception)
        {
            // A Windows that can't: they keep it.
        }
    }

    /// <summary>The pages WinZap holds but isn't using go back to Windows;
    /// the ones it touches again come back by themselves.</summary>
    public static void EmptyWorkingSet()
    {
        try
        {
            EmptyWorkingSetNative(GetCurrentProcess());
        }
        catch (Exception)
        {
            // Nothing to give back.
        }
    }
}
