using System.Diagnostics;

namespace Bridgeless.Services;

/// <summary>Bluetooth write timings, collected until the next <see cref="Take"/>.</summary>
public sealed class WriteStats
{
    private int _writes;
    private TimeSpan _total, _max;
    private long _since = Stopwatch.GetTimestamp();

    /// <summary>Values replaced by a newer one before they could be sent.</summary>
    public int Dropped { get; set; }

    public void Add(TimeSpan elapsed)
    {
        _writes++;
        _total += elapsed;
        _max = elapsed > _max ? elapsed : _max;
    }

    /// <summary>Summarizes and resets.</summary>
    public string Take()
    {
        double seconds = Stopwatch.GetElapsedTime(_since).TotalSeconds;
        string summary = _writes == 0
            ? "no writes"
            : $"{_writes / seconds:0.#} writes/s · avg {_total.TotalMilliseconds / _writes:0} ms · max {_max.TotalMilliseconds:0} ms · {Dropped / seconds:0.#} dropped/s";
        (_writes, _total, _max, Dropped, _since) = (0, TimeSpan.Zero, TimeSpan.Zero, 0, Stopwatch.GetTimestamp());
        return summary;
    }
}
