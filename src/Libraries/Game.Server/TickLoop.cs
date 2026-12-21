using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace QuantumCore.Game;

/// <summary>
/// Fixed-rate loop of the world tick (ADR-001), run on the dedicated tick thread.
/// <para>
/// Deadline-based: tick k is due at <c>start + k × period</c>, so waking up a little late never shifts the
/// following ticks (no drift). A tick that starts one or more periods after its deadline runs <b>once</b>, with a
/// delta that covers the missed periods (capped at <c>maxDelta</c>), and the next deadline jumps to the first slot
/// still in the future: no burst of catch-up ticks. So the delta is exactly one period when the tick is on time
/// and more than one period only when it is late.
/// </para>
/// </summary>
internal sealed class TickLoop(TimeProvider time, TimeSpan period, TimeSpan maxDelta, Action<TimeSpan> sleep)
{
    public void Run(Action<TimeSpan> tick, CancellationToken stoppingToken)
    {
        var periodStamps = period.Ticks * time.TimestampFrequency / TimeSpan.TicksPerSecond;
        var origin = time.GetTimestamp();
        var next = 0L; // slot of the next tick
        var last = -1L; // slot of the last tick

        while (!stoppingToken.IsCancellationRequested)
        {
            var now = time.GetTimestamp();
            var due = origin + next * periodStamps;
            if (now < due)
            {
                sleep(time.GetElapsedTime(now, due));
                continue; // a wait may end early: check the deadline again
            }

            var current = (now - origin) / periodStamps; // >= next; > next when late
            var delta = last < 0
                ? period
                : TimeSpan.FromTicks(Math.Min((current - last) * period.Ticks, maxDelta.Ticks));
            last = current;
            next = current + 1;
            tick(delta);
        }
    }
}

/// <summary>
/// Sleeps the tick thread with ~1 ms precision. On Windows (10 1803+) it waits on a high resolution waitable timer,
/// because <c>Thread.Sleep</c>, <c>Task.Delay</c> and timers follow the ~15.6 ms system clock there. Elsewhere
/// <c>Thread.Sleep</c> (nanosleep) is already ~1 ms precise. Owned by the tick thread: not thread safe.
/// </summary>
internal sealed partial class TickSleeper : IDisposable
{
    private const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x2;
    private const uint TIMER_ALL_ACCESS = 0x1F0003;
    private const uint INFINITE = 0xFFFFFFFF;

    private readonly ILogger _logger;
    private SafeWaitHandle? _timer; // null: Thread.Sleep

    internal TickSleeper(ILogger logger, SafeWaitHandle timer)
    {
        _logger = logger;
        _timer = timer;
    }

    public TickSleeper(ILogger logger)
    {
        _logger = logger;
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134)) return;
        var timer = CreateWaitableTimerExW(0, 0, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
        if (timer.IsInvalid)
        {
            _logger.LogWarning(
                "High resolution tick timer unavailable (Win32 error {Error}): falling back to Thread.Sleep (~15.6 ms)",
                Marshal.GetLastPInvokeError());
            timer.Dispose();
        }
        else _timer = timer;
    }

    public bool HighResolution => _timer is not null;

    public void Sleep(TimeSpan duration)
    {
        if (_timer is not null)
        {
            var dueTime = -Math.Max(1, duration.Ticks); // relative, in 100 ns units
            if (SetWaitableTimer(_timer, in dueTime, 0, 0, 0, false) && WaitForSingleObject(_timer, INFINITE) == 0)
                return;

            // off for good: a timer that failed once would fail (or log) again on every tick
            var error = Marshal.GetLastPInvokeError();
            _timer.Dispose();
            _timer = null;
            _logger.LogWarning(
                "High resolution tick timer failed (Win32 error {Error}): sleeping with Thread.Sleep (~15.6 ms) from now on",
                error);
        }

        // round up: waking early only costs another check, but a 0 ms sleep would spin
        Thread.Sleep((int)Math.Max(1, Math.Ceiling(duration.TotalMilliseconds)));
    }

    public void Dispose() => _timer?.Dispose();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeWaitHandle CreateWaitableTimerExW(nint attributes, nint name, uint flags,
        uint desiredAccess);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWaitableTimer(SafeWaitHandle timer, in long dueTime, int period,
        nint completionRoutine, nint completionArg, [MarshalAs(UnmanagedType.Bool)] bool resume);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);
}
