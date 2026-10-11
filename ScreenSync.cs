using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Media;

namespace PhilipsBT;

public enum ScreenZone { Left, Whole, Right }

/// <summary>
/// Repeatedly shrinks the primary screen to a few pixels and sets each light to the average color of its
/// zone of the screen.
/// </summary>
sealed class ScreenSync
{
    readonly Dictionary<string, ScreenZone> zones = [];
    HueLight? identifying;
    const int Width = 64, Height = 36;
    const string InstantSetting = "screen-instant";
    PeriodicTimer? timer;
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

    // Started from the UI thread, so everything except the capture itself runs there, as HueLight requires.
    async Task RunAsync(CancellationToken token)
    {
        using var timer = this.timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                var pixels = await Task.Run(() =>
                {
                    var started = Stopwatch.GetTimestamp();
                    var pixels = Capture();
                    captureTotal += Stopwatch.GetElapsedTime(started);
                    captures++;
                    return pixels;
                }, token);
                Apply(pixels);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (this.timer == timer)
                this.timer = null;
        }
    }

    void Apply(byte[] pixels)
    {
        var lights = getLights();
        if (lights.Count == 0)
            return;

        foreach (var light in lights)
        {
            if (light == identifying)
                continue;
            var (x0, x1) = GetZone(light) switch
            {
                ScreenZone.Left => (0, Width / 2),
                ScreenZone.Right => (Width / 2, Width),
                _ => (0, Width),
            };
            var (color, screenBrightness) = Average(pixels, x0, x1);
            var brightness = (byte)Math.Max(1, screenBrightness * BrightnessPercent / 100);
            if (IsNoticeableChange(light, brightness, color))
                light.SetOnBrightnessColor(brightness, color, fade: !Instant);
        }

        if (Stopwatch.GetElapsedTime(lastReport) >= TimeSpan.FromSeconds(1))
        {
            var lines = lights.Select((l, i) => $"Light {i + 1}: {l.Stats.Take()}\n    {l.DescribeConnection()}").Prepend($"Capture: avg {captureTotal.TotalMilliseconds / captures:0.0} ms");
            Measured?.Invoke(string.Join("\n", lines));
            (lastReport, captureTotal, captures) = (Stopwatch.GetTimestamp(), TimeSpan.Zero, 0);
        }
    }

    /// <summary>
    /// Instant: colors switch without fading and update more often, since writes take ~25 ms. Otherwise the light's
    /// own 100 ms fade smooths the steps between updates.
    /// </summary>
    public bool Instant
    {
        get;
        set
        {
            field = value;
            Settings.Set(InstantSetting, value);
            timer?.Period = Interval;
        }
    } = Settings.Get(InstantSetting);

    TimeSpan Interval => TimeSpan.FromMilliseconds(Instant ? 33 : 50);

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
    static (Color Color, byte Brightness) Average(byte[] bgra, int x0, int x1)
    {
        double r = 0, g = 0, b = 0, level = 0;
        int lit = 0, total = 0;
        for (var y = 0; y < Height; y++)
        for (var x = x0; x < x1; x++)
        {
            var i = (y * Width + x) * 4;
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

    static unsafe byte[] Capture()
    {
        var pixels = new byte[Width * Height * 4];
        var screen = GetDC(0);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, Width, Height);
        var previous = SelectObject(memory, bitmap);
        // Samples pixels instead of blending them, which is several times faster; averaging hides the noise.
        SetStretchBltMode(memory, COLORONCOLOR);
        StretchBlt(memory, 0, 0, Width, Height, screen, 0, 0, GetSystemMetrics(SM_CXSCREEN), GetSystemMetrics(SM_CYSCREEN), SRCCOPY);
        SelectObject(memory, previous);

        // Negative height = top-down rows.
        var header = new BitmapInfoHeader { Size = sizeof(BitmapInfoHeader), Width = Width, Height = -Height, Planes = 1, BitCount = 32 };
        fixed (byte* p = pixels)
            GetDIBits(memory, bitmap, 0, Height, p, &header, 0);

        DeleteObject(bitmap);
        DeleteDC(memory);
        ReleaseDC(0, screen);
        return pixels;
    }

    const int SM_CXSCREEN = 0, SM_CYSCREEN = 1, COLORONCOLOR = 3, SRCCOPY = 0x00CC0020;

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfoHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    [DllImport("user32.dll")] static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint hwnd, nint hdc);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint hdc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleBitmap(nint hdc, int width, int height);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint hdc, nint obj);
    [DllImport("gdi32.dll")] static extern int SetStretchBltMode(nint hdc, int mode);
    [DllImport("gdi32.dll")] static extern bool StretchBlt(nint dest, int x, int y, int w, int h, nint src, int sx, int sy, int sw, int sh, int rop);
    [DllImport("gdi32.dll")] static extern unsafe int GetDIBits(nint hdc, nint bitmap, int start, int lines, byte* bits, BitmapInfoHeader* info, int usage);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint hdc);
}