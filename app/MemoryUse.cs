using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinZap;

/// <summary>
/// What WinZap's memory goes to, in one line of memory.log each time it is
/// tidied up: .NET's own, Windows' heaps (WinUI, the engine) and how much of
/// either is in use, and the rest, which is mostly pictures and drawing. Only
/// numbers.
/// </summary>
internal static class MemoryUse
{
    private const long MaxLogBytes = 64 * 1024;
    private const double Mb = 1024 * 1024;

    [StructLayout(LayoutKind.Sequential)]
    private struct HeapSummaryInformation
    {
        public uint Size;
        public nuint Allocated;
        public nuint Committed;
        public nuint Reserved;
        public nuint MaxReserve;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetProcessHeaps(uint count, [Out] IntPtr[] heaps);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool HeapSummary(IntPtr heap, uint flags, ref HeapSummaryInformation summary);

    private static string FilePath => Path.Combine(App.DataDir, "memory.log");

    /// <summary>A line of the log.</summary>
    /// <param name="when">What was just done.</param>
    /// <param name="made">How much of what is on screen there is.</param>
    public static void Note(string when, string made)
    {
        try
        {
            using Process self = Process.GetCurrentProcess();
            GCMemoryInfo net = GC.GetGCMemoryInfo(GCKind.Any);
            (double used, double held) = Heaps();
            double all = self.PrivateMemorySize64 / Mb;
            double ours = net.TotalCommittedBytes / Mb;
            string line = FormattableString.Invariant(
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {when}: {all:0} MB, of it .NET {ours:0} ({GC.GetTotalMemory(false) / Mb:0} in use), heaps {held:0} ({used:0} in use), the rest {all - ours - held:0}; in RAM {self.WorkingSet64 / Mb:0}, handles {self.HandleCount}, threads {self.Threads.Count}, {made}")
                + Environment.NewLine;
            if (new FileInfo(FilePath) is { Exists: true, Length: > MaxLogBytes })
            {
                File.Delete(FilePath);
            }
            File.AppendAllText(FilePath, line);
        }
        catch (Exception)
        {
            // Only a log.
        }
    }

    private static (double Used, double Held) Heaps()
    {
        double used = 0, held = 0;
        try
        {
            var heaps = new IntPtr[256];
            uint count = Math.Min(GetProcessHeaps((uint)heaps.Length, heaps), (uint)heaps.Length);
            for (int index = 0; index < count; index++)
            {
                var summary = new HeapSummaryInformation { Size = (uint)Marshal.SizeOf<HeapSummaryInformation>() };
                if (HeapSummary(heaps[index], 0, ref summary))
                {
                    used += summary.Allocated / Mb;
                    held += summary.Committed / Mb;
                }
            }
        }
        catch (Exception)
        {
            // Not told: they count with the rest.
        }
        return (used, held);
    }
}
