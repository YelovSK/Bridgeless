using System.Diagnostics;
using System.Text;
using Avalonia.Media;
using ScreenCapture.NET;

namespace Bridgeless.Services;

/// <summary>
/// Sets each light to the average color of its zone of the screen. Every light runs its own loop: capture, and if the
/// color changed noticeably, send it and wait for the light's confirmation, so the light sets the pace and always
/// gets the newest frame it can take.
/// </summary>
internal sealed class ScreenSync
{
    // How long a light's loop waits when there was nothing worth sending; this bounds how late a change gets picked up.
    private static readonly TimeSpan IdleInterval = TimeSpan.FromMilliseconds(5);

    // The GPU halves the image this many times before it's copied back: 80×45 at 1440p, plenty for averages.
    private const int DownscaleLevel = 5;

    // What screen sync last sent each light, to skip frames that wouldn't visibly change it.
    private readonly Dictionary<HueLight, (Color Color, byte Brightness)> _lastSent = [];
    private IReadOnlyList<HueLight> _lights = [];
    private CancellationTokenSource? _running;
    private HueLight? _identifying;
    private long _lastReport = Stopwatch.GetTimestamp();
    private TimeSpan _captureTotal;
    private int _captures;

    // The capture shared by all lights' loops for the display being followed; see NextFrameAsync.
    private IScreenCapture? _capture;
    private ICaptureZone? _screen;
    private Frame _latest;
    private Task<Frame>? _capturing;

    /// <summary>Raised about once a second with capture and per-light write timings.</summary>
    public event Action<string>? Measured;

    public bool IsRunning => _running != null;

    /// <summary>Starts syncing the given lights; call from the UI thread, where the lights must be used.</summary>
    public void Start(IReadOnlyList<HueLight> lights)
    {
        if (IsRunning)
        {
            return;
        }

        _lights = lights;
        // The lights may have been changed outside screen sync since it last ran.
        _lastSent.Clear();
        foreach (HueLight light in lights)
        {
            light.RequestFastConnection();
        }

        _running = new CancellationTokenSource();
        _ = RunAsync(_running.Token);
    }

    public void Stop()
    {
        if (_running == null)
        {
            return;
        }

        _running.Cancel();
        _running = null;
        foreach (HueLight light in _lights)
        {
            light.ReleaseFastConnection();
        }
    }

    /// <summary>Blinks the light, holding off screen updates to it meanwhile so they don't hide the blink.</summary>
    public async Task IdentifyAsync(HueLight light)
    {
        _identifying = light;
        await light.BlinkAsync();
        _identifying = null;
    }

    private async Task RunAsync(CancellationToken token)
    {
        using var service = new DX11ScreenCaptureService();
        try
        {
            // Each pass follows one display, until the user picks another.
            while (true)
            {
                string? displayName = Settings.Display;
                Display display = Displays.Resolve(Displays.All(service), displayName);
                DX11ScreenCapture capture = service.GetScreenCapture(display);
                // A capture waits for the screen to change, up to this long; short, so stopping or switching displays
                // doesn't hang on an unchanging screen.
                capture.Timeout = 100;
                CaptureZone<HPPH.ColorBGRA> screen = capture.RegisterCaptureZone(0, 0, display.Width, display.Height, DownscaleLevel);
                (_capture, _screen, _latest) = (capture, screen, new Frame(0, []));
                try
                {
                    Task SyncLight(HueLight light) => SyncLightAsync(light, displayName, token);
                    await Task.WhenAll(_lights.Select(SyncLight));
                }
                finally
                {
                    // The service keeps one capture per display, so a later switch back reuses it without this zone.
                    capture.UnregisterCaptureZone(screen);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task SyncLightAsync(HueLight light, string? displayName, CancellationToken token)
    {
        using var timer = new HighResolutionTimer();
        int seen = 0;
        while (Settings.Display == displayName)
        {
            token.ThrowIfCancellationRequested();
            Report();
            if (light != _identifying)
            {
                Frame frame = await NextFrameAsync(seen);
                seen = frame.Number;
                (Color color, byte screenBrightness) = frame.Averages[(int)Settings.GetZone(light.Id)];
                byte brightness = (byte)Math.Max(1, screenBrightness * Settings.ScreenBrightness / 100);
                if (IsNoticeableChange(light, color, brightness)
                    && await light.SetAsync(new LightState(true, brightness, Xy: ColorMath.ColorToXy(color)), TimeSpan.Zero))
                {
                    _lastSent[light] = (color, brightness);
                    continue;
                }
            }

            // Nothing sent (or the write failed), so wait a moment rather than capturing again straight away.
            await timer.DelayAsync(IdleInterval, token);
        }
    }

    /// <summary>
    /// Compares against what was last sent rather than the previous frame, so a slow fade made of tiny steps still
    /// goes out once it adds up.
    /// </summary>
    private bool IsNoticeableChange(HueLight light, Color color, byte brightness)
    {
        if (light.State is not { On: true })
        {
            return true;
        }

        if (!_lastSent.TryGetValue(light, out (Color Color, byte Brightness) sent))
        {
            return true;
        }

        int brightnessChange = Math.Abs(sent.Brightness - brightness);
        int redChange = Math.Abs(sent.Color.R - color.R);
        int greenChange = Math.Abs(sent.Color.G - color.G);
        int blueChange = Math.Abs(sent.Color.B - color.B);
        int colorChange = Math.Max(redChange, Math.Max(greenChange, blueChange));
        return brightnessChange > 2 || colorChange > 4;
    }

    /// <summary>
    /// The newest frame for a light that has seen frame number <paramref name="seen"/>. A capture only reports each
    /// screen change once, so the lights share captures: a light that missed a frame while busy gets it right away,
    /// otherwise it joins the capture in progress (or starts one), which waits for the screen to change. Separate
    /// captures would let one light take a change the other then waits for. UI thread only, so no locking needed.
    /// </summary>
    private Task<Frame> NextFrameAsync(int seen)
    {
        if (_latest.Number > seen)
        {
            return Task.FromResult(_latest);
        }

        return _capturing ??= CaptureAsync();
    }

    private async Task<Frame> CaptureAsync()
    {
        try
        {
            long started = Stopwatch.GetTimestamp();
            (Color, byte)[] averages = await Task.Run(() => CaptureAverages(_capture!, _screen!));
            _captureTotal += Stopwatch.GetElapsedTime(started);
            _captures++;
            return _latest = new Frame(_latest.Number + 1, averages);
        }
        finally
        {
            _capturing = null;
        }
    }

    /// <returns>Average color and brightness of each zone, indexed by <see cref="ScreenZone"/>.</returns>
    private static (Color, byte)[] CaptureAverages(IScreenCapture capture, ICaptureZone screen)
    {
        capture.CaptureScreen();
        using IDisposable _ = screen.Lock();
        ReadOnlySpan<byte> pixels = screen.RawBuffer;
        (int stride, int width, int height) = (screen.Stride, screen.Width, screen.Height);
        return
        [
            Average(pixels, stride, height, 0, width / 2),
            Average(pixels, stride, height, 0, width),
            Average(pixels, stride, height, width / 2, width),
        ];
    }

    /// <returns>Average color of columns [x0, x1), and a brightness (1–254) from how bright that area is.</returns>
    private static (Color Color, byte Brightness) Average(ReadOnlySpan<byte> bgra, int stride, int height, int x0, int x1)
    {
        double r = 0, g = 0, b = 0, level = 0;
        int lit = 0, total = 0;
        for (int y = 0; y < height; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                int i = y * stride + x * 4;
                byte max = Math.Max(bgra[i + 2], Math.Max(bgra[i + 1], bgra[i]));
                level += max;
                total++;
                // Near-black pixels (letterboxing, dark UI) would drag every color toward grey.
                if (max < 16)
                {
                    continue;
                }

                b += bgra[i];
                g += bgra[i + 1];
                r += bgra[i + 2];
                lit++;
            }
        }

        byte brightness = (byte)Math.Clamp(level / total / 255 * 254, 1, 254);
        if (lit == 0)
        {
            return (Colors.White, brightness);
        }

        // A raw screen average comes out muddy, so push it away from grey.
        (r, g, b) = (r / lit, g / lit, b / lit);
        double gray = (r + g + b) / 3;
        byte Boost(double c) => (byte)Math.Clamp(gray + (c - gray) * 1.6, 0, 255);
        return (Color.FromRgb(Boost(r), Boost(g), Boost(b)), brightness);
    }

    private void Report()
    {
        TimeSpan elapsed = Stopwatch.GetElapsedTime(_lastReport);
        if (elapsed < TimeSpan.FromSeconds(1))
        {
            return;
        }

        var report = new StringBuilder();
        report.Append(_captures == 0
            ? "Capture: none"
            : $"Capture: {_captures / elapsed.TotalSeconds:0}/s · avg {_captureTotal.TotalMilliseconds / _captures:0.0} ms");
        (_captureTotal, _captures) = (TimeSpan.Zero, 0);

        for (int i = 0; i < _lights.Count; i++)
        {
            report.Append($"\nLight {i + 1}: {_lights[i].Stats.Take()}");
            report.Append($"\n    {_lights[i].DescribeConnection()}");
        }

        _lastReport = Stopwatch.GetTimestamp();
        Measured?.Invoke(report.ToString());
    }

    /// <param name="Number">Counts captures since following the current display, so a light knows what it has seen.</param>
    /// <param name="Averages">Average color and brightness of each zone, indexed by <see cref="ScreenZone"/>.</param>
    private readonly record struct Frame(int Number, (Color Color, byte Brightness)[] Averages);
}
