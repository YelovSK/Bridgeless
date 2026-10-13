using Microsoft.Win32;

namespace Bridgeless.Services;

/// <summary>
/// App settings, each stored as a small file in %LocalAppData%\Bridgeless holding its value. Values are cached, since
/// screen sync reads some of them for every frame. Only used from the UI thread.
/// </summary>
internal static class Settings
{
    private static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bridgeless");

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private static readonly Dictionary<string, string?> Cache = [];

    /// <summary>Whether Manual mode shows one card for all lights.</summary>
    public static bool ControlTogether
    {
        get => Read("control-together") != null;
        set => Write("control-together", value ? "" : null);
    }

    /// <summary>Whether the flyout is in Screen mode, which runs screen sync.</summary>
    public static bool ScreenMode
    {
        get => Read("screen-mode") != null;
        set => Write("screen-mode", value ? "" : null);
    }

    /// <summary>Scales the brightness taken from the screen, 5–100.</summary>
    public static int ScreenBrightness
    {
        get => int.TryParse(Read("screen-brightness"), out int percent) ? percent : 100;
        set => Write("screen-brightness", value.ToString());
    }

    /// <summary>Windows device name of the display screen sync follows, like \\.\DISPLAY2; null means the primary.</summary>
    public static string? Display
    {
        get => Read("screen-display");
        set => Write("screen-display", value);
    }

    public static ScreenZone GetZone(string lightId) =>
        Enum.TryParse(Read($"zone-{lightId}"), out ScreenZone zone) ? zone : ScreenZone.Whole;

    public static void SetZone(string lightId, ScreenZone zone) => Write($"zone-{lightId}", zone.ToString());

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
        if (!Cache.TryGetValue(name, out string? value))
        {
            string path = Path.Combine(Dir, name);
            Cache[name] = value = File.Exists(path) ? File.ReadAllText(path) : null;
        }

        return value;
    }

    /// <param name="value">null removes the setting.</param>
    private static void Write(string name, string? value)
    {
        Cache[name] = value;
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
