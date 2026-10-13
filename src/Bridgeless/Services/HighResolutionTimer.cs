using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Bridgeless.Services;

/// <summary>
/// Waits with sub-millisecond precision. .NET's timers follow the system timer resolution, ~15.6 ms by default, and
/// Windows ignores requests to raise it from processes without a visible window, which a tray app mostly is.
/// </summary>
internal sealed partial class HighResolutionTimer : IDisposable
{
    private readonly TimerWaitHandle _timer = new();

    public HighResolutionTimer()
    {
        const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x2, TIMER_ALL_ACCESS = 0x1F0003;
        nint handle = CreateWaitableTimerExW(0, null, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
        if (handle == 0)
        {
            throw new Win32Exception();
        }

        _timer.SafeWaitHandle = new SafeWaitHandle(handle, ownsHandle: true);
    }

    public async Task DelayAsync(TimeSpan delay, CancellationToken token)
    {
        // Negative means relative to now, in 100 ns units.
        long due = -delay.Ticks;
        if (!SetWaitableTimer(_timer.SafeWaitHandle, ref due, 0, 0, 0, false))
        {
            throw new Win32Exception();
        }

        var elapsed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        RegisteredWaitHandle wait = ThreadPool.RegisterWaitForSingleObject(_timer, (_, _) => elapsed.TrySetResult(), null, Timeout.Infinite, executeOnlyOnce: true);
        using CancellationTokenRegistration cancel = token.Register(() => elapsed.TrySetCanceled(token));
        try
        {
            await elapsed.Task;
        }
        finally
        {
            wait.Unregister(null);
        }
    }

    public void Dispose() => _timer.Dispose();

    private sealed class TimerWaitHandle : WaitHandle;

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWaitableTimerExW(nint attributes, string? name, uint flags, uint access);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWaitableTimer(SafeWaitHandle timer, ref long dueTime, int period, nint completionRoutine, nint argument, [MarshalAs(UnmanagedType.Bool)] bool resume);
}
