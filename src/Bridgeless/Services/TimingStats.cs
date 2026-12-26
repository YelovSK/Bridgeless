using System.Diagnostics;

namespace Bridgeless.Services;

/// <summary>Durations of a repeated operation, collected until the next <see cref="Take"/>.</summary>
public sealed class TimingStats
{
    private int _count;
    private TimeSpan _total, _max;
    private long _since = Stopwatch.GetTimestamp();

    public void Add(TimeSpan elapsed)
    {
        _count++;
        _total += elapsed;
        _max = elapsed > _max ? elapsed : _max;
    }

    /// <summary>Summarizes and resets.</summary>
    public string Take()
    {
        double seconds = Stopwatch.GetElapsedTime(_since).TotalSeconds;
        string summary = _count == 0
            ? "none"
            : $"{_count / seconds:0.#}/s · avg {_total.TotalMilliseconds / _count:0.#} ms · max {_max.TotalMilliseconds:0.#} ms";
        (_count, _total, _max, _since) = (0, TimeSpan.Zero, TimeSpan.Zero, Stopwatch.GetTimestamp());
        return summary;
    }
}
