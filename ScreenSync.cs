using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Media;
using ScreenCapture.NET;

namespace PhilipsBT;

public enum ScreenZone { Left, Whole, Right }

/// <summary>
/// Repeatedly captures the screen, shrunk to a few pixels on the GPU, and sets each light to the average color of its
/// zone of the screen.
/// </summary>
sealed class ScreenSync
{
    readonly Dictionary<string, ScreenZone> zones = [];
    HueLight? identifying;
    const string InstantSetting = "screen-instant";
    // Short, because the bars set the actual pace: a tick only captures when some bar can take a new color, so this
    // bounds how stale the color is when it's sent.
    static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(5);
    readonly Func<IReadOnlyList<HueLight>> getLights;
    CancellationTokenSource? running;
    long lastReport = Stopwatch.GetTimestamp();
    TimeSpan captureTotal;
    int captures;

    /// <summary>Raised about once a second with capture and per-light write timings.</summary>
    public event Action<string>? Measured;

    public ScreenSync(Func<IReadOnlyList<HueLight>> getLights) => this.getLights = getLights;

    public bool IsRunning
    {
        get => running != null;
        set
        {
            if (value == IsRunning)
                return;
            foreach (var light in getLights())
                if (value)
                    light.RequestFastConnection();
                else
                    light.ReleaseFastConnection();

            if (value)
            {
                running = new CancellationTokenSource();
                _ = RunAsync(running.Token);
            }
            else
            {
                running!.Cancel();
                running = null;
            }
        }
    }

    // Started from the UI thread, so everything except capturing and averaging runs there, as HueLight requires.
    async Task RunAsync(CancellationToken token)
    {
        using var service = new DX11ScreenCaptureService();
        var display = service.GetGraphicsCards().SelectMany(service.GetDisplays).First();
        var capture = service.GetScreenCapture(display);
        // The GPU halves the image this many times before it's copied back; ~64 px wide is plenty for averages.
        var downscale = Math.Max(0, (int)Math.Round(Math.Log2(display.Width / 64.0)));
        var screen = capture.RegisterCaptureZone(0, 0, display.Width, display.Height, downscale);

        using var timer = new PeriodicTimer(Interval);
        // Windows timers tick every ~15.6 ms unless a process asks for finer resolution.
        timeBeginPeriod(1);
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                Report();
                if (!getLights().Any(IsReady))
                    continue;

                var averages = await Task.Run(() =>
                {
                    var started = Stopwatch.GetTimestamp();
                    capture.CaptureScreen();
                    using var _ = screen.Lock();
                    var pixels = screen.RawBuffer;
                    var (stride, width, height) = (screen.Stride, screen.Width, screen.Height);
                    // Indexed by ScreenZone.
                    (Color, byte)[] averages =
                    [
                        Average(pixels, stride, height, 0, width / 2),
                        Average(pixels, stride, height, 0, width),
                        Average(pixels, stride, height, width / 2, width),
                    ];
                    captureTotal += Stopwatch.GetElapsedTime(started);
                    captures++;
                    return averages;
                }, token);
                Apply(averages);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            timeEndPeriod(1);
        }
    }

    bool IsReady(HueLight light) => !light.IsBusy && light != identifying;

    void Apply((Color Color, byte Brightness)[] averages)
    {
        foreach (var light in getLights())
        {
            if (!IsReady(light))
                continue;
            var (color, screenBrightness) = averages[(int)GetZone(light)];
            var brightness = (byte)Math.Max(1, screenBrightness * BrightnessPercent / 100);
            if (IsNoticeableChange(light, brightness, color))
                light.SetOnBrightnessColor(brightness, color, fade: !Instant);
        }
    }

    void Report()
    {
        var elapsed = Stopwatch.GetElapsedTime(lastReport);
        if (elapsed < TimeSpan.FromSeconds(1))
            return;
        var capture = captures == 0 ? "no captures" : $"{captures / elapsed.TotalSeconds:0}/s · avg {captureTotal.TotalMilliseconds / captures:0.0} ms";
        var lines = getLights().Select((l, i) => $"Light {i + 1}: {l.Stats.Take()}\n    {l.DescribeConnection()}").Prepend($"Capture: {capture}");
        Measured?.Invoke(string.Join("\n", lines));
        (lastReport, captureTotal, captures) = (Stopwatch.GetTimestamp(), TimeSpan.Zero, 0);
    }

    /// <summary>Instant: colors switch without fading. Otherwise the light's own 100 ms fade smooths the steps.</summary>
    public bool Instant
    {
        get;
        set
        {
            field = value;
            Settings.Set(InstantSetting, value);
        }
    } = Settings.Get(InstantSetting);

    const string BrightnessSetting = "screen-brightness";

    /// <summary>Scales the brightness taken from the screen, 5–100.</summary>
    public int BrightnessPercent
    {
        get;
        set
        {
            field = value;
            Settings.Write(BrightnessSetting, value.ToString());
        }
    } = int.TryParse(Settings.Read(BrightnessSetting), out var saved) ? saved : 100;

    public ScreenZone GetZone(HueLight light)
    {
        if (!zones.TryGetValue(light.Id, out var zone))
            zones[light.Id] = zone = Enum.TryParse<ScreenZone>(Settings.Read(ZoneSetting(light)), out var saved) ? saved : ScreenZone.Whole;
        return zone;
    }

    public void SetZone(HueLight light, ScreenZone zone)
    {
        zones[light.Id] = zone;
        Settings.Write(ZoneSetting(light), zone.ToString());
    }

    static string ZoneSetting(HueLight light) => $"zone-{light.Id}";

    /// <summary>Blinks the light, holding off screen updates to it meanwhile so they don't hide the blink.</summary>
    public async Task IdentifyAsync(HueLight light)
    {
        identifying = light;
        await light.BlinkAsync();
        identifying = null;
    }

    /// <summary>
    /// Compares against what the light was last sent rather than the previous frame, so a slow fade made of tiny
    /// steps still goes out once it adds up.
    /// </summary>
    static bool IsNoticeableChange(HueLight light, byte brightness, Color color)
    {
        if (light.State is not { On: true } state || light.Tint is not { } tint)
            return true;
        static bool Near(byte a, byte b, int tolerance) => Math.Abs(a - b) <= tolerance;
        return !(Near(state.Brightness, brightness, 2) && Near(tint.R, color.R, 4) && Near(tint.G, color.G, 4) && Near(tint.B, color.B, 4));
    }

    /// <returns>Average color of columns [x0, x1), and a brightness (1–254) from how bright that area is.</returns>
    static (Color Color, byte Brightness) Average(ReadOnlySpan<byte> bgra, int stride, int height, int x0, int x1)
    {
        double r = 0, g = 0, b = 0, level = 0;
        int lit = 0, total = 0;
        for (var y = 0; y < height; y++)
        for (var x = x0; x < x1; x++)
        {
            var i = y * stride + x * 4;
            var max = Math.Max(bgra[i + 2], Math.Max(bgra[i + 1], bgra[i]));
            level += max;
            total++;
            // Near-black pixels (letterboxing, dark UI) would drag every color toward grey.
            if (max < 16)
                continue;
            b += bgra[i];
            g += bgra[i + 1];
            r += bgra[i + 2];
            lit++;
        }

        var brightness = (byte)Math.Clamp(level / total / 255 * 254, 1, 254);
        if (lit == 0)
            return (Colors.White, brightness);

        // A raw screen average comes out muddy, so push it away from grey.
        (r, g, b) = (r / lit, g / lit, b / lit);
        var gray = (r + g + b) / 3;
        byte Boost(double c) => (byte)Math.Clamp(gray + (c - gray) * 1.6, 0, 255);
        return (Color.FromRgb(Boost(r), Boost(g), Boost(b)), brightness);
    }

    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint milliseconds);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint milliseconds);
}
