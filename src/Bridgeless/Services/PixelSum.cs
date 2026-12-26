using System.Numerics;
using System.Runtime.Intrinsics;
using Avalonia.Media;

namespace Bridgeless.Services;

/// <summary>Running totals over an area of the screen. Areas add up, so a whole is the sum of its halves.</summary>
/// <param name="Red">Total over lit pixels only, like <paramref name="Green"/> and <paramref name="Blue"/>.</param>
/// <param name="Peak">Total of every pixel's brightest channel.</param>
internal readonly record struct PixelSum(long Red, long Green, long Blue, long Peak, int Lit, int Total)
    : IAdditionOperators<PixelSum, PixelSum, PixelSum>
{
    // Near-black pixels (letterboxing, dark UI) would drag every color toward grey.
    private const uint LitThreshold = 16;

    /// <param name="bgra">Pixels from the area's top left corner on.</param>
    /// <param name="stride">Pixels from one row to the next.</param>
    public static PixelSum Of(ReadOnlySpan<uint> bgra, int stride, int width, int height)
    {
        Vector128<uint> red = default, green = default, blue = default, peak = default, lit = default;
        Vector128<uint> channel = Vector128.Create(0xFFu), threshold = Vector128.Create(LitThreshold);
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<uint> row = bgra.Slice(y * stride, width);
            for (; !row.IsEmpty; row = row[Math.Min(row.Length, Vector128<uint>.Count)..])
            {
                Vector128<uint> pixels = row.Length >= Vector128<uint>.Count ? Vector128.Create(row) : PadWithBlack(row);
                Vector128<uint> b = pixels & channel;
                Vector128<uint> g = (pixels >>> 8) & channel;
                Vector128<uint> r = (pixels >>> 16) & channel;
                Vector128<uint> max = Vector128.Max(r, Vector128.Max(g, b));
                Vector128<uint> isLit = Vector128.GreaterThanOrEqual(max, threshold);
                red += r & isLit;
                green += g & isLit;
                blue += b & isLit;
                peak += max;
                // A set lane is all ones, which is -1.
                lit -= isLit;
            }
        }

        return new PixelSum(Vector128.Sum(red), Vector128.Sum(green), Vector128.Sum(blue), Vector128.Sum(peak), (int)Vector128.Sum(lit), width * height);
    }

    public static PixelSum operator +(PixelSum a, PixelSum b) =>
        new(a.Red + b.Red, a.Green + b.Green, a.Blue + b.Blue, a.Peak + b.Peak, a.Lit + b.Lit, a.Total + b.Total);

    public ZoneColor ToZoneColor()
    {
        byte brightness = (byte)Math.Clamp((double)Peak / Total / 255 * 254, 1, 254);
        if (Lit == 0)
        {
            return new ZoneColor(Colors.White, brightness);
        }

        // A raw screen average comes out muddy, so push it away from grey.
        (double r, double g, double b) = ((double)Red / Lit, (double)Green / Lit, (double)Blue / Lit);
        double gray = (r + g + b) / 3;
        byte Boost(double c) => (byte)Math.Clamp(gray + (c - gray) * 1.6, 0, 255);
        return new ZoneColor(Color.FromRgb(Boost(r), Boost(g), Boost(b)), brightness);
    }

    /// <summary>Fills up the end of a row; black adds nothing to any of the totals.</summary>
    private static Vector128<uint> PadWithBlack(ReadOnlySpan<uint> pixels)
    {
        Span<uint> padded = stackalloc uint[Vector128<uint>.Count];
        padded.Clear();
        pixels.CopyTo(padded);
        return Vector128.Create<uint>(padded);
    }
}
