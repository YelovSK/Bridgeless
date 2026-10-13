namespace Bridgeless.Services;

/// <param name="Kelvin">Set in white mode.</param>
/// <param name="Xy">Set in color mode, as CIE xy.</param>
public record LightState(bool On, byte Brightness, int? Kelvin = null, (double X, double Y)? Xy = null);
