using System.Diagnostics;
using Avalonia.Media;

namespace Bridgeless;

static class ColorMath
{
    /// <summary>sRGB color to CIE xy, which is what Hue lights take as color.</summary>
    public static (double X, double Y) ColorToXy(Color color)
    {
        var (r, g, b) = (Linearize(color.R / 255.0), Linearize(color.G / 255.0), Linearize(color.B / 255.0));

        // Wide-gamut RGB → XYZ matrix from Philips' own color conversion notes.
        var x = r * 0.664511 + g * 0.154324 + b * 0.162028;
        var y = r * 0.283881 + g * 0.668433 + b * 0.047685;
        var z = r * 0.000088 + g * 0.072310 + b * 0.986039;
        var sum = x + y + z;
        // Black has no chromaticity; use the D65 white point.
        return sum == 0 ? (0.3127, 0.3290) : (x / sum, y / sum);
    }

    /// <summary>CIE xy back to an sRGB color at full brightness, the inverse of <see cref="ColorToXy"/>.</summary>
    public static Color XyToColor(double x, double y)
    {
        if (y <= 0)
            return Colors.White;
        var (cx, cy, cz) = (x / y, 1.0, (1 - x - y) / y);

        // Inverse of the wide-gamut matrix in ColorToXy. Colors outside the RGB range come out negative; clip them.
        var r = Math.Max(0, cx * 1.656492 - cy * 0.354851 - cz * 0.255038);
        var g = Math.Max(0, -cx * 0.707196 + cy * 1.655397 + cz * 0.036152);
        var b = Math.Max(0, cx * 0.051713 - cy * 0.121364 + cz * 1.011530);
        var max = Math.Max(r, Math.Max(g, b));
        if (max == 0)
            return Colors.White;
        return Color.FromRgb(Encode(r / max), Encode(g / max), Encode(b / max));
    }

    /// <summary>Fully saturated hue (0–360°) to color.</summary>
    public static Color HueToColor(double hue)
    {
        var h = hue / 60;
        var mid = (byte)((1 - Math.Abs(h % 2 - 1)) * 255);
        return (int)h switch
        {
            0 => Color.FromRgb(255, mid, 0),
            1 => Color.FromRgb(mid, 255, 0),
            2 => Color.FromRgb(0, 255, mid),
            3 => Color.FromRgb(0, mid, 255),
            4 => Color.FromRgb(mid, 0, 255),
            _ => Color.FromRgb(255, 0, mid),
        };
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

    static double Linearize(double c) => c > 0.04045 ? Math.Pow((c + 0.055) / 1.055, 2.4) : c / 12.92;

    /// <summary>Linear 0–1 back to an sRGB byte, the inverse of <see cref="Linearize"/>.</summary>
    static byte Encode(double c) => ToByte(255 * (c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055));

    static byte ToByte(double c) => (byte)Math.Clamp(c, 0, 255);

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        var (x, y) = ColorToXy(Colors.Red);
        Debug.Assert(Math.Abs(x - 0.7006) < 0.001 && Math.Abs(y - 0.2993) < 0.001, "red");
        Debug.Assert(HueToColor(360) == HueToColor(0), "hue wraps");
        Debug.Assert(ColorToXy(Colors.Black) == (0.3127, 0.3290), "black doesn't divide by zero");
        Debug.Assert(KelvinToColor(6600) == Color.FromRgb(255, 255, 255), "6600K is white");
        foreach (var hue in new[] { 0.0, 60, 120, 200, 300 })
        {
            var (hx, hy) = ColorToXy(HueToColor(hue));
            var roundTrip = XyToColor(hx, hy).ToHsv().H;
            Debug.Assert(Math.Abs((roundTrip - hue + 540) % 360 - 180) < 2, $"hue {hue} survives xy and back");
        }
    }
}
