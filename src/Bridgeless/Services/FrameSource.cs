using System.Diagnostics;

namespace Bridgeless.Services;

/// <param name="Number">Counts up with every screen change.</param>
internal sealed record Frame(int Number, ZoneColors Colors);

/// <summary>
/// Shares one display's captures between several lights. A capture only reports each screen change once, so separate
/// captures would let one light take a change the other then waits for. Only used from the UI thread.
/// </summary>
/// <param name="displayName">See <see cref="Displays.Resolve"/>.</param>
internal sealed class FrameSource(string? displayName) : IDisposable
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromMilliseconds(100);

    private readonly DesktopCapture _capture = new(displayName);
    private Frame? _latest;
    private Task<Frame?>? _capturing;

    public TimingStats Stats { get; } = new();

    /// <summary>
    /// The newest frame, for a light that has handled frame number <paramref name="seen"/>. One that missed a frame while
    /// busy gets it right away; otherwise this waits for the screen to change. It doesn't wait long though, so that on
    /// a still screen the caller gets to notice changed settings.
    /// </summary>
    /// <returns>The frame already seen if the screen didn't change; null if there hasn't been any frame yet.</returns>
    public Task<Frame?> NextAsync(int seen) =>
        _latest?.Number > seen ? Task.FromResult<Frame?>(_latest)
        : _capturing is { IsCompleted: false } ? _capturing
        : _capturing = CaptureAsync();

    /// <summary>Must not be called while a <see cref="NextAsync"/> is still waiting.</summary>
    public void Dispose() => _capture.Dispose();

    private async Task<Frame?> CaptureAsync()
    {
        if (await Task.Run(Capture) is var (colors, elapsed))
        {
            Stats.Add(elapsed);
            _latest = new Frame((_latest?.Number ?? 0) + 1, colors);
        }

        return _latest;
    }

    private (ZoneColors Colors, TimeSpan Elapsed)? Capture()
    {
        if (!_capture.WaitForChange(WaitLimit))
        {
            return null;
        }

        long started = Stopwatch.GetTimestamp();
        return (_capture.ReadColors(), Stopwatch.GetElapsedTime(started));
    }
}
