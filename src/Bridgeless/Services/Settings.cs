using System.Globalization;
using Microsoft.Win32;

namespace Bridgeless.Services;

/// <summary>
/// App settings, each stored as a small file in %LocalAppData%\Bridgeless holding its value. Read once and kept in
/// memory, since screen sync checks some of them for every frame. Only used from the UI thread.
/// </summary>
internal static class Settings
{
    // Above the settings, whose initializers read from it.
    private static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bridgeless");

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private static readonly Dictionary<string, ScreenZone> Zones = [];

    /// <summary>Whether Manual mode shows one card for all lights.</summary>
    public static bool ControlTogether
    {
        get;
        set => Write("control-together", (field = value) ? "" : null);
    } = Read("control-together") != null;

    /// <summary>Whether the flyout is in Screen mode, which runs screen sync.</summary>
    public static bool ScreenMode
    {
        get;
        set => Write("screen-mode", (field = value) ? "" : null);
    } = Read("screen-mode") != null;

    /// <summary>Scales the brightness taken from the screen, 5–100.</summary>
    public static int ScreenBrightness
    {
        get;
        set
        {
            // The slider reports every fraction of a step.
            if (field != value)
            {
                field = value;
                Write("screen-brightness", value.ToString());
            }
        }
    } = int.TryParse(Read("screen-brightness"), out int percent) ? percent : 100;

    /// <summary>Windows device name of the display screen sync follows, like \\.\DISPLAY2; null means the primary.</summary>
    public static string? Display
    {
        get;
        set => Write("screen-display", field = value);
    } = Read("screen-display");

    public static ScreenZone GetZone(string lightId)
    {
        if (!Zones.TryGetValue(lightId, out ScreenZone zone))
        {
            zone = Enum.TryParse(Read($"zone-{lightId}"), out ScreenZone saved) ? saved : ScreenZone.Whole;
            Zones[lightId] = zone;
        }

        return zone;
    }

    public static void SetZone(string lightId, ScreenZone zone)
    {
        Zones[lightId] = zone;
        Write($"zone-{lightId}", zone.ToString());
    }

    /// <summary>What Manual mode last set the light to, for returning to it after Screen mode; null if unknown.</summary>
    public static LightState? GetManualState(string lightId)
    {
        string[] parts = Read($"manual-{lightId}")?.Split(' ') ?? [];
        return parts switch
        {
            [var on, var level, var kelvin] when bool.TryParse(on, out bool o) && byte.TryParse(level, out byte b)
                && int.TryParse(kelvin, out int k) && k > 0 => new LightState(o, b, Kelvin: k),
            [var on, var level, var cx, var cy] when bool.TryParse(on, out bool o) && byte.TryParse(level, out byte b)
                && double.TryParse(cx, CultureInfo.InvariantCulture, out double x)
                && double.TryParse(cy, CultureInfo.InvariantCulture, out double y) => new LightState(o, b, Xy: (x, y)),
            _ => null,
        };
    }

    public static void SetManualState(string lightId, LightState state)
    {
        string color = state.Xy is var (x, y) ? string.Create(CultureInfo.InvariantCulture, $"{x} {y}") : $"{state.Kelvin}";
        Write($"manual-{lightId}", $"{state.On} {state.Brightness} {color}");
    }

    /// <summary>Stored in the registry's Run key as the exe's current path, so moving the exe means setting it again.</summary>
    public static bool StartWithWindows
    {
        get
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(nameof(Bridgeless)) != null;
        }
        set
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value)
            {
                key.SetValue(nameof(Bridgeless), $"\"{Environment.ProcessPath}\"");
            }
            else
            {
                key.DeleteValue(nameof(Bridgeless), throwOnMissingValue: false);
            }
        }
    }

    private static string? Read(string name)
    {
        string path = Path.Combine(Dir, name);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    /// <param name="value">null removes the setting.</param>
    private static void Write(string name, string? value)
    {
        string path = Path.Combine(Dir, name);
        if (value == null)
        {
            File.Delete(path);
            return;
        }

        Directory.CreateDirectory(Dir);
        File.WriteAllText(path, value);
    }
}
