using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ScreenCapture.NET;

namespace Bridgeless.Services;

/// <summary>The monitors screen sync can follow.</summary>
internal static partial class Displays
{
    public static IReadOnlyList<Display> All()
    {
        using var service = new DX11ScreenCaptureService();
        return All(service);
    }

    public static IReadOnlyList<Display> All(DX11ScreenCaptureService service) =>
        [.. service.GetGraphicsCards().SelectMany(service.GetDisplays)];

    /// <summary>The display with the given name, else the primary one, e.g. after the chosen monitor was unplugged.</summary>
    public static Display Resolve(IReadOnlyList<Display> displays, string? name)
    {
        string? primary = PrimaryDeviceName();
        Display fallback = displays.FirstOrDefault(d => d.DeviceName == primary, displays[0]);
        return displays.FirstOrDefault(d => d.DeviceName == name, fallback);
    }

    /// <summary>Device name of the primary display, which always contains the desktop origin.</summary>
    private static string? PrimaryDeviceName()
    {
        const uint MONITOR_DEFAULTTOPRIMARY = 1;
        var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
        if (!GetMonitorInfoW(MonitorFromPoint(new Point(0, 0), MONITOR_DEFAULTTOPRIMARY), ref info))
        {
            return null;
        }

        ReadOnlySpan<ushort> device = info.Device;
        ReadOnlySpan<char> name = MemoryMarshal.Cast<ushort, char>(device);
        return new string(name[..name.IndexOf('\0')]);
    }

    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfoEx
    {
        public int Size;
        public Rect Monitor, Work;
        public int Flags;
        public DeviceNameBuffer Device;
    }

    // ushort rather than char keeps the struct blittable, so it marshals without runtime-generated code.
    [InlineArray(32)]
    private struct DeviceNameBuffer { private ushort _first; }

    private readonly record struct Point(int X, int Y);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromPoint(Point point, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(nint monitor, ref MonitorInfoEx info);
}
