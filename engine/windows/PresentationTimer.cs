using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace AETHER;

internal sealed class PresentationTimer : WaitHandle
{
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern bool SetWaitableTimer(SafeWaitHandle handle, in long dueTime, int period, nint completion, nint data, bool resume);

    WaitHandle[]? handles;
    PresentationTimer(SafeWaitHandle handle) => SafeWaitHandle = handle;

    internal static PresentationTimer? Create()
    {
        try
        {
            // CREATE_WAITABLE_TIMER_HIGH_RESOLUTION. Synchronize and reset only.
            var handle = CreateWaitableTimerExW(0, 0, 2, 0x100002);
            if (!handle.IsInvalid) return new PresentationTimer(handle);
            handle.Dispose();
        }
        catch (EntryPointNotFoundException) { }
        return null;
    }

    internal bool Wait(AutoResetEvent signal)
    {
        // Relative time in 100 ns units. A new picture always wins over a poll.
        const long twoMilliseconds = -20_000;
        if (!SetWaitableTimer(SafeWaitHandle, twoMilliseconds, 0, 0, 0, false)) return false;
        handles ??= [signal, this];
        WaitAny(handles, 24);
        return true;
    }
}