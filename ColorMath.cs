using System.Diagnostics;

namespace PhilipsBT;

static class ColorMath
{
    /// <summary>Fully saturated hue (0–360°) to CIE xy, which is what Hue lights take as color.</summary>
    public static (double X, double Y) HueToXy(double hue)
    {
        var h = hue / 60;
        var mid = Linearize(1 - Math.Abs(h % 2 - 1));
        (double r, double g, double b) = (int)h switch
        {
            0 => (1.0, mid, 0.0),
            1 => (mid, 1, 0),
            2 => (0, 1, mid),
            3 => (0, mid, 1),
            4 => (mid, 0, 1),
            _ => (1, 0, mid),
        };

        // Wide-gamut RGB → XYZ matrix from Philips' own color conversion notes.
        var x = r * 0.664511 + g * 0.154324 + b * 0.162028;
        var y = r * 0.283881 + g * 0.668433 + b * 0.047685;
        var z = r * 0.000088 + g * 0.072310 + b * 0.986039;
        var sum = x + y + z;
        return (x / sum, y / sum);
    }

    static double Linearize(double c) => c > 0.04045 ? Math.Pow((c + 0.055) / 1.055, 2.4) : c / 12.92;

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        var (x, y) = HueToXy(0);
        Debug.Assert(Math.Abs(x - 0.7006) < 0.001 && Math.Abs(y - 0.2993) < 0.001, "red");
        Debug.Assert(HueToXy(360) == HueToXy(0), "hue wraps");
    }
}
