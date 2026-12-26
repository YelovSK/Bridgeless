using System.Text;
using Avalonia.Media;

namespace Bridgeless.Services;

/// <summary>
/// Sets each light to the average color of its zone of the screen. Every light runs its own loop: get a frame, and if
/// the color changed noticeably, send it and wait for the light's confirmation, so the light sets the pace and always
/// gets the newest frame it can take. Only used from the UI thread.
/// </summary>
internal sealed class ScreenSync
{
    // How long to leave a display that can't be captured, or a light that can't be reached, alone.
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(500);

    private readonly Dictionary<HueLight, Task> _blinks = [];
    private IReadOnlyList<HueLight> _lights = [];
    private CancellationTokenSource? _running;
    private Task _run = Task.CompletedTask;
    private FrameSource? _frames;

    public bool IsRunning => _running != null;

    /// <summary>Starts syncing the given lights to the display chosen in the settings, replacing any sync already running.</summary>
    public void Start(IReadOnlyList<HueLight> lights)
    {
        Stop();
        _lights = lights;
        _running = new CancellationTokenSource();
        _run = RunAsync(_run, lights, _running.Token);
    }

    public void Stop()
    {
        _running?.Cancel();
        _running = null;
    }

    /// <summary>Blinks the light, holding off screen updates to it meanwhile so they don't hide the blink.</summary>
    public async Task IdentifyAsync(HueLight light)
    {
        if (_blinks.ContainsKey(light))
        {
            return;
        }

        Task blink = _blinks[light] = light.BlinkAsync();
        await blink;
        _blinks.Remove(light);
    }

    /// <summary>Capture and per-light write timings since the last call.</summary>
    public string TakeStats()
    {
        var report = new StringBuilder($"Capture: {_frames?.Stats.Take() ?? "unavailable"}");
        for (int i = 0; i < _lights.Count; i++)
        {
            report.Append($"\nLight {i + 1}: {_lights[i].Stats.Take()}");
            report.Append($"\n    {_lights[i].DescribeConnection()}");
        }

        return report.ToString();
    }

    private async Task RunAsync(Task previous, IReadOnlyList<HueLight> lights, CancellationToken token)
    {
        // Windows refuses to duplicate a display twice from one process.
        await previous;
        while (!token.IsCancellationRequested)
        {
            try
            {
                string? displayName = Settings.Display;
                using FrameSource frames = await Task.Run(() => new FrameSource(displayName), token);
                _frames = frames;
                await Task.WhenAll(lights.Select(light => SyncLightAsync(light, frames, token)));
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception)
            {
                // Losing the display is routine (see DesktopCapture), and it usually comes back.
                await Task.Delay(RetryInterval, token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            }
            finally
            {
                _frames = null;
            }
        }
    }

    private async Task SyncLightAsync(HueLight light, FrameSource frames, CancellationToken token)
    {
        ZoneColor? sent = null;
        int seen = 0;
        while (true)
        {
            Frame? frame = await frames.NextAsync(seen);
            token.ThrowIfCancellationRequested();
            if (frame == null)
            {
                continue;
            }

            if (_blinks.TryGetValue(light, out Task? blink))
            {
                await blink;
                continue;
            }

            ZoneColor target = frame.Colors[Settings.GetZone(light.Id)];
            target = target with { Brightness = (byte)Math.Max(1, target.Brightness * Settings.ScreenBrightness / 100) };
            if (light.State is not { On: true } || sent is not { } last || IsNoticeableChange(last, target))
            {
                if (!await light.SetAsync(new LightState(true, target.Brightness, Xy: ColorMath.ColorToXy(target.Color))))
                {
                    await Task.Delay(RetryInterval, token);
                    continue;
                }

                sent = target;
            }

            seen = frame.Number;
        }
    }

    /// <summary>
    /// Compares against what was last sent rather than the previous frame, so a slow fade made of tiny steps still
    /// goes out once it adds up.
    /// </summary>
    private static bool IsNoticeableChange(ZoneColor sent, ZoneColor target)
    {
        (Color a, Color b) = (sent.Color, target.Color);
        int colorChange = Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));
        return colorChange > 4 || Math.Abs(sent.Brightness - target.Brightness) > 2;
    }
}
