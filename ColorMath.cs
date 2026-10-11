using System.Diagnostics;
using Avalonia.Media;

namespace PhilipsBT;

static class ColorMath
{
    /// <summary>Fully saturated hue (0–360°) to CIE xy, which is what Hue lights take as color.</summary>
    public static (double X, double Y) HueToXy(double hue)
    {
        var (r, g, b) = HueToRgb(hue);
        (r, g, b) = (Linearize(r), Linearize(g), Linearize(b));

        // Wide-gamut RGB → XYZ matrix from Philips' own color conversion notes.
        var x = r * 0.664511 + g * 0.154324 + b * 0.162028;
        var y = r * 0.283881 + g * 0.668433 + b * 0.047685;
        var z = r * 0.000088 + g * 0.072310 + b * 0.986039;
        var sum = x + y + z;
        return (x / sum, y / sum);
    }

    public static Color HueToColor(double hue)
    {
        var (r, g, b) = HueToRgb(hue);
        return Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
    }

    /// <summary>Approximate on-screen color of a white light at the given temperature (Tanner Helland's curve fit).</summary>
    public static Color KelvinToColor(int kelvin)
    {
        var t = kelvin / 100.0;
        var r = t <= 66 ? 255 : 329.698727446 * Math.Pow(t - 60, -0.1332047592);
        var g = t <= 66 ? 99.4708025861 * Math.Log(t) - 161.1195681661 : 288.1221695283 * Math.Pow(t - 60, -0.0755148492);
        var b = t >= 66 ? 255 : t <= 19 ? 0 : 138.5177312231 * Math.Log(t - 10) - 305.0447927307;
        return Color.FromRgb(ToByte(r), ToByte(g), ToByte(b));
    }

    /// <summary>Fully saturated hue (0–360°) to sRGB components in 0–1.</summary>
    static (double R, double G, double B) HueToRgb(double hue)
    {
        var h = hue / 60;
        var mid = 1 - Math.Abs(h % 2 - 1);
        return (int)h switch
        {
            0 => (1, mid, 0),
            1 => (mid, 1, 0),
            2 => (0, 1, mid),
            3 => (0, mid, 1),
            4 => (mid, 0, 1),
            _ => (1, 0, mid),
        };
    }

    static double Linearize(double c) => c > 0.04045 ? Math.Pow((c + 0.055) / 1.055, 2.4) : c / 12.92;

    static byte ToByte(double c) => (byte)Math.Clamp(c, 0, 255);

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        var (x, y) = HueToXy(0);
        Debug.Assert(Math.Abs(x - 0.7006) < 0.001 && Math.Abs(y - 0.2993) < 0.001, "red");
        Debug.Assert(HueToXy(360) == HueToXy(0), "hue wraps");
        Debug.Assert(KelvinToColor(6600) == Color.FromRgb(255, 255, 255), "6600K is white");
    }
}
