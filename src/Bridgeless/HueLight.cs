using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Avalonia.Media;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;

namespace Bridgeless;

/// <param name="Kelvin">Set in white mode.</param>
/// <param name="Xy">Set in color mode, as CIE xy.</param>
public record LightState(bool On, byte Brightness, int? Kelvin = null, (double X, double Y)? Xy = null);

/// <summary>A bridgeless Hue light, talking to its Bluetooth LE light-control service.</summary>
public sealed class HueLight : IDisposable
{
    private static readonly Guid LightService = Guid.Parse("932c32bd-0000-47a2-835a-a8d455b859dd");
    private static readonly Guid PowerChar = Guid.Parse("932c32bd-0002-47a2-835a-a8d455b859dd");
    private static readonly Guid BrightnessChar = Guid.Parse("932c32bd-0003-47a2-835a-a8d455b859dd");
    private static readonly Guid TemperatureChar = Guid.Parse("932c32bd-0004-47a2-835a-a8d455b859dd");
    private static readonly Guid ColorChar = Guid.Parse("932c32bd-0005-47a2-835a-a8d455b859dd");
    // Takes several settings in one write as [id][length][value] entries; format per the HueBLE library.
    private static readonly Guid CombinedChar = Guid.Parse("932c32bd-0007-47a2-835a-a8d455b859dd");

    private readonly BluetoothLEDevice _device;
    private readonly GattSession _session;
    private BluetoothLEPreferredConnectionParametersRequest? _fastConnection;
    private readonly Dictionary<Guid, GattCharacteristic> _chars;
    private readonly Dictionary<Guid, byte[]> _pending = [];
    private readonly HashSet<Guid> _writing = [];

    public string Name { get; }

    public WriteStats Stats { get; } = new();

    /// <summary>Raised on the UI thread whenever any light's <see cref="State"/> or <see cref="Tint"/> changes.</summary>
    public static event Action? AnyChanged;

    /// <summary>Last state read from or sent to the light; null until the first successful read.</summary>
    public LightState? State
    {
        get;
        private set { field = value; AnyChanged?.Invoke(); }
    }

    /// <summary>Approximate color last sent to the light; null until this app sets one.</summary>
    public Color? Tint
    {
        get;
        private set { field = value; AnyChanged?.Invoke(); }
    }

    /// <summary>Stable across runs (the Bluetooth address), unlike <see cref="Name"/>, which lights can share.</summary>
    public string Id { get; }

    /// <summary>Whether the last read or write got through; null before the first attempt.</summary>
    public bool? Reachable
    {
        get;
        private set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            ReachableChanged?.Invoke();
        }
    }

    /// <summary>Raised on the UI thread when <see cref="Reachable"/> changes.</summary>
    public event Action? ReachableChanged;

    private HueLight(string name, BluetoothLEDevice device, GattSession session, Dictionary<Guid, GattCharacteristic> chars)
    {
        Name = name;
        Id = device.BluetoothAddress.ToString("X12");
        _device = device;
        _session = session;
        _chars = chars;
    }

    public static async Task<List<HueLight>> FindPairedAsync()
    {
        DeviceInformationCollection infos = await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true));
        var lights = new List<HueLight>();
        foreach (DeviceInformation? info in infos)
        {
            if (await TryOpenAsync(info) is { } light)
            {
                lights.Add(light);
            }
        }

        return lights;
    }

    private static async Task<HueLight?> TryOpenAsync(DeviceInformation info)
    {
        BluetoothLEDevice device = await BluetoothLEDevice.FromIdAsync(info.Id);
        if (device == null)
        {
            return null;
        }

        // ponytail: uses the GATT cache Windows fills at pairing; a light paired but never connected won't show up.
        GattDeviceServicesResult services = await device.GetGattServicesForUuidAsync(LightService);
        if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0)
        {
            device.Dispose();
            return null;
        }

        GattCharacteristicsResult characteristics = await services.Services[0].GetCharacteristicsAsync();
        var chars = characteristics.Characteristics.ToDictionary(c => c.Uuid);
        if (!chars.ContainsKey(PowerChar) || !chars.ContainsKey(BrightnessChar))
        {
            device.Dispose();
            return null;
        }

        GattSession session = await GattSession.FromDeviceIdAsync(device.BluetoothDeviceId);
        session.MaintainConnection = true;
        return new HueLight(info.Name, device, session, chars);
    }

    public bool SupportsTemperature => _chars.ContainsKey(TemperatureChar);
    public bool SupportsColor => _chars.ContainsKey(ColorChar);

    public async Task<LightState?> ReadStateAsync()
    {
        try
        {
            if (_chars.TryGetValue(CombinedChar, out GattCharacteristic? combined))
            {
                GattReadResult result = await combined.ReadValueAsync(BluetoothCacheMode.Uncached);
                Reachable = result.Status == GattCommunicationStatus.Success;
                if (Reachable == false)
                {
                    return null;
                }

                if (ParseCombined(result.Value.ToArray()) is { } parsed)
                {
                    if (parsed.Kelvin is { } kelvin)
                    {
                        Tint = ColorMath.KelvinToColor(kelvin);
                    }
                    else if (parsed.Xy is var (x, y))
                    {
                        Tint = ColorMath.XyToColor(x, y);
                    }

                    return State = parsed;
                }
            }

            GattReadResult power = await _chars[PowerChar].ReadValueAsync(BluetoothCacheMode.Uncached);
            GattReadResult brightness = await _chars[BrightnessChar].ReadValueAsync(BluetoothCacheMode.Uncached);
            Reachable = power.Status == GattCommunicationStatus.Success && brightness.Status == GattCommunicationStatus.Success;
            if (Reachable == false)
            {
                return null;
            }

            return State = new LightState(power.Value.ToArray()[0] == 1, brightness.Value.ToArray()[0]);
        }
        catch (Exception e) when (e is COMException or ObjectDisposedException)
        {
            Reachable = false;
            return null;
        }
    }

    /// <summary>
    /// Parses the combined characteristic's [id][length][value] entries: on/off, brightness, and either a temperature
    /// (white mode) or an xy color (color mode). Entries it doesn't know, like effects, are skipped.
    /// </summary>
    private static LightState? ParseCombined(byte[] data)
    {
        bool? on = null;
        byte? brightness = null;
        int? kelvin = null;
        (double, double)? xy = null;
        for (int i = 0; i + 2 <= data.Length;)
        {
            (byte id, byte length) = (data[i], data[i + 1]);
            if (i + 2 + length > data.Length)
            {
                break;
            }

            Span<byte> value = data.AsSpan(i + 2, length);
            switch (id)
            {
                case 0x01 when length == 1:
                    on = value[0] == 1;
                    break;
                case 0x02 when length == 1:
                    brightness = value[0];
                    break;
                case 0x03 when length == 2 && BitConverter.ToUInt16(value) is > 0 and var mired:
                    kelvin = 1_000_000 / mired;
                    break;
                case 0x04 when length == 4:
                    xy = (BitConverter.ToUInt16(value[..2]) / (double)0xFFFF, BitConverter.ToUInt16(value[2..]) / (double)0xFFFF);
                    break;
            }
            i += 2 + length;
        }
        return on is { } o && brightness is { } b ? new LightState(o, b, kelvin, xy) : null;
    }

    /// <summary>
    /// Sets everything in one write, which also lets the light fade over <paramref name="transition"/> instead of
    /// its slow default. Each write carries the complete state, so dropping superseded ones loses nothing.
    /// </summary>
    /// <param name="brightness">1–254</param>
    public void SetAll(bool on, byte brightness, Color color, TimeSpan transition)
    {
        if (Combine(on, brightness, color, transition) is { } bytes)
        {
            Send(CombinedChar, bytes);
        }
    }

    /// <summary>
    /// Like <see cref="SetAll(bool, byte, Color, TimeSpan)"/>, but writes right away and completes once the light
    /// confirms, so a caller can pace itself to the light.
    /// </summary>
    /// <returns>Whether the light confirmed the write.</returns>
    public async Task<bool> SetAllAsync(bool on, byte brightness, Color color, TimeSpan transition) =>
        Combine(on, brightness, color, transition) is { } bytes && await WriteAsync(_chars[CombinedChar], bytes);

    /// <inheritdoc cref="SetAll(bool, byte, Color, TimeSpan)"/>
    public void SetAll(bool on, byte brightness, int kelvin, TimeSpan transition)
    {
        byte[] entry = new byte[4];
        (entry[0], entry[1]) = (0x03, 0x02);
        BitConverter.TryWriteBytes(entry.AsSpan(2, 2), (ushort)(1_000_000 / kelvin));
        if (Combine(new LightState(on, brightness, Kelvin: kelvin), TemperatureChar, entry, ColorMath.KelvinToColor(kelvin), transition, () => SetTemperature(kelvin)) is { } bytes)
        {
            Send(CombinedChar, bytes);
        }
    }

    private byte[]? Combine(bool on, byte brightness, Color color, TimeSpan transition)
    {
        (double x, double y) = ColorMath.ColorToXy(color);
        byte[] entry = new byte[6];
        (entry[0], entry[1]) = (0x04, 0x04);
        BitConverter.TryWriteBytes(entry.AsSpan(2, 2), (ushort)(x * 0xFFFF));
        BitConverter.TryWriteBytes(entry.AsSpan(4, 2), (ushort)(y * 0xFFFF));
        return Combine(new LightState(on, brightness, Xy: (x, y)), ColorChar, entry, color, transition, () => SetRgb(color));
    }

    /// <summary>Records the new state and builds the combined write for it.</summary>
    /// <param name="colorChar">The separate characteristic for this kind of color; lights without it don't support it.</param>
    /// <param name="colorEntry">The color or temperature entry, already in [id][length][value] form.</param>
    /// <param name="setColorSeparately">Fallback for lights without the combined characteristic.</param>
    /// <returns>null for lights without the combined characteristic, after sending the separate writes instead.</returns>
    private byte[]? Combine(LightState state, Guid colorChar, byte[] colorEntry, Color tint, TimeSpan transition, Action setColorSeparately)
    {
        State = state;
        if (!_chars.ContainsKey(CombinedChar))
        {
            SetPower(state.On);
            Send(BrightnessChar, [state.Brightness]);
            setColorSeparately();
            return null;
        }

        if (!_chars.ContainsKey(colorChar))
        {
            colorEntry = [];
        }
        else
        {
            Tint = tint;
        }

        ushort steps = (ushort)(transition.TotalMilliseconds / 100);
        return [0x01, 0x01, (byte)(state.On ? 1 : 0), 0x02, 0x01, state.Brightness, .. colorEntry, 0x05, 0x02, (byte)steps, (byte)(steps >> 8)];
    }

    private void SetPower(bool on)
    {
        if (State != null)
        {
            State = State with { On = on };
        }

        Send(PowerChar, [(byte)(on ? 1 : 0)]);
    }

    /// <summary>Blinks the light twice so it can be told apart from others with the same name.</summary>
    public async Task BlinkAsync()
    {
        bool wasOn = State?.On ?? true;
        for (int i = 0; i < 2; i++)
        {
            SetPower(!wasOn);
            await Task.Delay(500);
            SetPower(wasOn);
            await Task.Delay(500);
        }
    }

    private void SetTemperature(int kelvin)
    {
        Tint = ColorMath.KelvinToColor(kelvin);
        ushort mired = (ushort)(1_000_000 / kelvin);
        Send(TemperatureChar, BitConverter.GetBytes(mired));
    }

    private void SetRgb(Color color)
    {
        Tint = color;
        (double x, double y) = ColorMath.ColorToXy(color);
        byte[] bytes = new byte[4];
        BitConverter.TryWriteBytes(bytes.AsSpan(0, 2), (ushort)(x * 0xFFFF));
        BitConverter.TryWriteBytes(bytes.AsSpan(2, 2), (ushort)(y * 0xFFFF));
        Send(ColorChar, bytes);
    }

    // Sliders fire far faster than BLE writes complete, so only the latest value per characteristic is kept.
    private async void Send(Guid id, byte[] value)
    {
        if (!_chars.TryGetValue(id, out GattCharacteristic? characteristic))
        {
            return;
        }

        if (!_writing.Add(id))
        {
            if (_pending.ContainsKey(id))
            {
                Stats.Dropped++;
            }

            _pending[id] = value;
            return;
        }

        try
        {
            while (await WriteAsync(characteristic, value) && _pending.Remove(id, out byte[]? next))
            {
                value = next;
            }
        }
        finally
        {
            // After a failed write, values still waiting are dropped rather than retried into an unreachable light.
            _pending.Remove(id);
            _writing.Remove(id);
        }
    }

    /// <returns>Whether the light confirmed the write.</returns>
    private async Task<bool> WriteAsync(GattCharacteristic characteristic, byte[] value)
    {
        long started = Stopwatch.GetTimestamp();
        try
        {
            GattCommunicationStatus status = await characteristic.WriteValueAsync(value.AsBuffer());
            Stats.Add(Stopwatch.GetElapsedTime(started));
            Reachable = status == GattCommunicationStatus.Success;
        }
        catch (Exception e) when (e is COMException or ObjectDisposedException)
        {
            Reachable = false;
        }
        return Reachable == true;
    }

    /// <summary>
    /// Asks Windows for a short connection interval, which makes writes much faster at some radio power cost.
    /// The request holds until <see cref="ReleaseFastConnection"/>.
    /// </summary>
    public void RequestFastConnection()
    {
        _fastConnection?.Dispose();
        _fastConnection = _device.RequestPreferredConnectionParameters(BluetoothLEPreferredConnectionParameters.ThroughputOptimized);
    }

    /// <summary>The fast-connection request's status and the connection interval Windows actually negotiated.</summary>
    public string DescribeConnection()
    {
        string request = _fastConnection?.Status.ToString() ?? "not requested";
        try
        {
            // The interval is in units of 1.25 ms.
            return $"fast: {request} · interval {_device.GetConnectionParameters().ConnectionInterval * 1.25:0.#} ms";
        }
        catch (COMException)
        {
            return $"fast: {request} · interval unknown";
        }
    }

    public void ReleaseFastConnection()
    {
        _fastConnection?.Dispose();
        _fastConnection = null;
    }

    public void Dispose()
    {
        _fastConnection?.Dispose();
        _session.Dispose();
        _device.Dispose();
    }
}

/// <summary>Bluetooth write timings, collected until the next <see cref="Take"/>.</summary>
public sealed class WriteStats
{
    private int _writes;
    private TimeSpan _total, _max;
    private long _since = Stopwatch.GetTimestamp();

    /// <summary>Values replaced by a newer one before they could be sent.</summary>
    public int Dropped { get; set; }

    public void Add(TimeSpan elapsed)
    {
        _writes++;
        _total += elapsed;
        _max = elapsed > _max ? elapsed : _max;
    }

    /// <summary>Summarizes and resets.</summary>
    public string Take()
    {
        double seconds = Stopwatch.GetElapsedTime(_since).TotalSeconds;
        string summary = _writes == 0
            ? "no writes"
            : $"{_writes / seconds:0.#} writes/s · avg {_total.TotalMilliseconds / _writes:0} ms · max {_max.TotalMilliseconds:0} ms · {Dropped / seconds:0.#} dropped/s";
        (_writes, _total, _max, Dropped, _since) = (0, TimeSpan.Zero, TimeSpan.Zero, 0, Stopwatch.GetTimestamp());
        return summary;
    }
}
