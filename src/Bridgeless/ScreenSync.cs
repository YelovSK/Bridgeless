using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia.Media;
using ScreenCapture.NET;

namespace Bridgeless;

public enum ScreenZone { Left, Whole, Right }

/// <summary>
/// Repeatedly captures the screen, shrunk to a few pixels on the GPU, and sets each light to the average color of its
/// zone of the screen.
/// </summary>
sealed partial class ScreenSync
{
    readonly Dictionary<string, ScreenZone> zones = [];
    HueLight? identifying;
    // How long a light's loop waits when there was nothing worth sending; this bounds how late a change gets picked up.
    static readonly TimeSpan IdleInterval = TimeSpan.FromMilliseconds(5);
    readonly Func<IReadOnlyList<HueLight>> getLights;
    CancellationTokenSource? running;
    long lastReport = Stopwatch.GetTimestamp();
    readonly Lock captureLock = new();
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

    const string DisplaySetting = "screen-display";

    /// <summary>Windows device name of the display to follow, like \\.\DISPLAY2; null means the primary display.</summary>
    public string? DisplayName
    {
        get;
        set
        {
            field = value;
            Settings.Write(DisplaySetting, value);
        }
    } = Settings.Read(DisplaySetting);

    public static IReadOnlyList<Display> GetDisplays()
    {
        using var service = new DX11ScreenCaptureService();
        return [.. service.GetGraphicsCards().SelectMany(service.GetDisplays)];
    }

    /// <summary>The display with the given name, else the primary one, e.g. after the chosen monitor was unplugged.</summary>
    public static Display ResolveDisplay(IReadOnlyList<Display> displays, string? name)
    {
        var primary = PrimaryDeviceName();
        return displays.Where(d => d.DeviceName == name).Concat(displays.Where(d => d.DeviceName == primary)).Concat(displays).First();
    }

    // Started from the UI thread, so everything except capturing and averaging runs there, as HueLight requires.
    async Task RunAsync(CancellationToken token)
    {
        try
        {
            while (true)
                await CaptureDisplayAsync(DisplayName, token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Syncs from one display until cancelled or <see cref="DisplayName"/> changes.</summary>
    async Task CaptureDisplayAsync(string? displayName, CancellationToken token)
    {
        using var service = new DX11ScreenCaptureService();
        var display = ResolveDisplay([.. service.GetGraphicsCards().SelectMany(service.GetDisplays)], displayName);
        var capture = service.GetScreenCapture(display);
        // The GPU halves the image this many times before it's copied back; ~64 px wide is plenty for averages.
        var downscale = Math.Max(0, (int)Math.Round(Math.Log2(display.Width / 64.0)));
        var screen = capture.RegisterCaptureZone(0, 0, display.Width, display.Height, downscale);

        await Task.WhenAll(getLights().Select(light => SyncLightAsync(light, () => CaptureAverages(capture, screen), displayName, token)));
    }

    /// <summary>
    /// Each light runs its own loop, so it's paced by its own confirmations and always gets a frame captured right
    /// when it can take a new color.
    /// </summary>
    async Task SyncLightAsync(HueLight light, Func<(Color Color, byte Brightness)[]> captureAverages, string? displayName, CancellationToken token)
    {
        using var timer = new HighResolutionTimer();
        while (DisplayName == displayName)
        {
            token.ThrowIfCancellationRequested();
            Report();
            if (light != identifying)
            {
                var (color, screenBrightness) = (await Task.Run(captureAverages, token))[(int)GetZone(light)];
                var brightness = (byte)Math.Max(1, screenBrightness * BrightnessPercent / 100);
                if (IsNoticeableChange(light, brightness, color) && await light.SetAllAsync(true, brightness, color, TimeSpan.Zero))
                    continue;
            }
            // Nothing sent (or the write failed), so wait a moment rather than capturing again straight away.
            await timer.DelayAsync(IdleInterval, token);
        }
    }

    /// <returns>Average color and brightness of each zone, indexed by <see cref="ScreenZone"/>.</returns>
    (Color, byte)[] CaptureAverages(IScreenCapture capture, ICaptureZone screen)
    {
        // The lights' loops capture from background threads, and the capture isn't safe to use from two at once.
        lock (captureLock)
        {
            var started = Stopwatch.GetTimestamp();
            capture.CaptureScreen();
            using var _ = screen.Lock();
            var pixels = screen.RawBuffer;
            var (stride, width, height) = (screen.Stride, screen.Width, screen.Height);
            (Color, byte)[] averages =
            [
                Average(pixels, stride, height, 0, width / 2),
                Average(pixels, stride, height, 0, width),
                Average(pixels, stride, height, width / 2, width),
            ];
            captureTotal += Stopwatch.GetElapsedTime(started);
            captures++;
            return averages;
        }
    }

    void Report()
    {
        var elapsed = Stopwatch.GetElapsedTime(lastReport);
        if (elapsed < TimeSpan.FromSeconds(1))
            return;
        string capture;
        lock (captureLock)
        {
            capture = captures == 0 ? "no captures" : $"{captures / elapsed.TotalSeconds:0}/s · avg {captureTotal.TotalMilliseconds / captures:0.0} ms";
            (captureTotal, captures) = (TimeSpan.Zero, 0);
        }
        lastReport = Stopwatch.GetTimestamp();
        var lines = getLights().Select((l, i) => $"Light {i + 1}: {l.Stats.Take()}\n    {l.DescribeConnection()}").Prepend($"Capture: {capture}");
        Measured?.Invoke(string.Join("\n", lines));
    }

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

    /// <summary>Device name of the primary display, which always contains the desktop origin.</summary>
    static string? PrimaryDeviceName()
    {
        const uint MONITOR_DEFAULTTOPRIMARY = 1;
        var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
        if (!GetMonitorInfoW(MonitorFromPoint(new Point(0, 0), MONITOR_DEFAULTTOPRIMARY), ref info))
            return null;
        ReadOnlySpan<ushort> device = info.Device;
        var name = MemoryMarshal.Cast<ushort, char>(device);
        return new string(name[..name.IndexOf('\0')]);
    }

    struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfoEx
    {
        public int Size;
        public Rect Monitor, Work;
        public int Flags;
        public DeviceNameBuffer Device;
    }

    // ushort rather than char keeps the struct blittable, so it marshals without runtime-generated code.
    [InlineArray(32)]
    struct DeviceNameBuffer { ushort first; }

    readonly record struct Point(int X, int Y);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromPoint(Point point, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(nint monitor, ref MonitorInfoEx info);
}
