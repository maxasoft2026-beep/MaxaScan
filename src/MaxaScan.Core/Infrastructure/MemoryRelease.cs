using System.Runtime;

namespace MaxaScan.Core.Infrastructure;

/// <summary>Gives the memory of a finished piece of work back to Windows; .NET alone collects only when something new is asked for.</summary>
public static class MemoryRelease
{
    public static void AfterWork()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }
}

/// <summary>
/// Low priority for the disk, the processor and the memory, for one thread. Not for the whole process: there Windows
/// also holds the memory of the process to 32 MB, and a list of millions of files was moved to the disk and back all the time.
/// </summary>
public static class QuietThread
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetThreadPriority(IntPtr thread, int priority);
    private const int Begin = 0x00010000, End = 0x00020000;

    public static void Run(bool quiet, Action work)
    {
        var on = quiet && SetThreadPriority(GetCurrentThread(), Begin);
        try { work(); }
        finally { if (on) SetThreadPriority(GetCurrentThread(), End); }
    }
}
