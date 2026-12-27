using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinZap;

/// <summary>
/// What WinZap's memory goes to, in one line of memory.log each time it is
/// tidied up: .NET's own, Windows' heaps (WinUI, the engine) and how much of
/// either is in use, and the rest, which is mostly pictures and drawing. Only
/// numbers, and names of libraries.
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

    private const uint ThreadQueryInformation = 0x40;
    private const int ThreadStartAddress = 9;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenThread(uint access, bool inherit, uint thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationThread(IntPtr thread, int informationClass, out nint information, uint size, IntPtr returned);

    private static readonly object LogLock = new();

    private static string FilePath => Path.Combine(App.DataDir, "memory.log");

    /// <summary>A line of the log.</summary>
    /// <param name="when">What was just done.</param>
    /// <param name="made">How much of what is on screen there is.</param>
    /// <param name="threads">Whose threads there are, too.</param>
    public static void Note(string when, string made, bool threads)
    {
        try
        {
            using Process self = Process.GetCurrentProcess();
            GCMemoryInfo net = GC.GetGCMemoryInfo(GCKind.Any);
            (double used, double held) = Heaps();
            double all = self.PrivateMemorySize64 / Mb;
            double ours = net.TotalCommittedBytes / Mb;
            string line = FormattableString.Invariant(
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {when}: {all:0} MB, of it .NET {ours:0} ({GC.GetTotalMemory(false) / Mb:0} in use), heaps {held:0} ({used:0} in use), the rest {all - ours - held:0}; in RAM {self.WorkingSet64 / Mb:0}, handles {self.HandleCount}, threads {self.Threads.Count}{(threads ? $" ({Threads(self)})" : "")}, {made}")
                + Environment.NewLine;
            lock (LogLock)
            {
                if (new FileInfo(FilePath) is { Exists: true, Length: > MaxLogBytes })
                {
                    File.Delete(FilePath);
                }
                File.AppendAllText(FilePath, line);
            }
        }
        catch (Exception)
        {
            // Only a log.
        }
    }

    /// <summary>The threads by the library that started them, most first.</summary>
    private static string Threads(Process self)
    {
        try
        {
            var libraries = new List<(nint From, nint To, string Name)>();
            foreach (ProcessModule library in self.Modules)
            {
                libraries.Add((library.BaseAddress, library.BaseAddress + library.ModuleMemorySize, library.ModuleName));
            }
            var count = new Dictionary<string, int>();
            foreach (ProcessThread thread in self.Threads)
            {
                string of = "?";
                IntPtr handle = OpenThread(ThreadQueryInformation, false, (uint)thread.Id);
                if (handle != IntPtr.Zero)
                {
                    if (NtQueryInformationThread(handle, ThreadStartAddress, out nint start, (uint)IntPtr.Size, IntPtr.Zero) == 0)
                    {
                        of = libraries.Find(library => start >= library.From && start < library.To).Name ?? "?";
                    }
                    CloseHandle(handle);
                }
                count[of] = count.GetValueOrDefault(of) + 1;
            }
            return string.Join(", ", count.OrderByDescending(each => each.Value).Take(8).Select(each => $"{each.Key} {each.Value}"));
        }
        catch (Exception)
        {
            return "?";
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
