using Avalonia.Media;

namespace Bridgeless.Services;

/// <param name="Brightness">1–254, from how bright the zone is.</param>
internal readonly record struct ZoneColor(Color Color, byte Brightness);

/// <summary>The color of each <see cref="ScreenZone"/> in one captured frame.</summary>
internal readonly record struct ZoneColors(ZoneColor Left, ZoneColor Whole, ZoneColor Right)
{
    public ZoneColor this[ScreenZone zone] => zone switch
    {
        ScreenZone.Left => Left,
        ScreenZone.Right => Right,
        _ => Whole,
    };
}
