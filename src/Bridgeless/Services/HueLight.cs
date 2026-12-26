using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Avalonia.Media;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;

namespace Bridgeless.Services;

/// <summary>
/// A bridgeless Hue light, controlled through its combined control characteristic: it takes and reports all settings
/// as [id][length][value] entries, a format documented by the HueBLE project.
/// </summary>
public sealed class HueLight : IDisposable
{
    private static readonly Guid LightService = Guid.Parse("932c32bd-0000-47a2-835a-a8d455b859dd");
    // Only checked for existence, to tell which kinds of color a light supports.
    private static readonly Guid TemperatureChar = Guid.Parse("932c32bd-0004-47a2-835a-a8d455b859dd");
    private static readonly Guid ColorChar = Guid.Parse("932c32bd-0005-47a2-835a-a8d455b859dd");
    private static readonly Guid CombinedChar = Guid.Parse("932c32bd-0007-47a2-835a-a8d455b859dd");

    private const int MaxWriteAttempts = 3;

    private const byte PowerEntry = 0x01, BrightnessEntry = 0x02, TemperatureEntry = 0x03, ColorEntry = 0x04, TransitionEntry = 0x05;

    private readonly BluetoothLEDevice _device;
    private readonly GattDeviceService _service;
    private readonly GattSession _session;
    private readonly GattCharacteristic _combined;
    private readonly BluetoothLEPreferredConnectionParametersRequest _fastConnection;
    private bool _writing;
    private byte[]? _pending;

    private HueLight(string name, BluetoothLEDevice device, GattDeviceService service, GattSession session, GattCharacteristic combined, bool supportsTemperature, bool supportsColor)
    {
        Name = name;
        Id = device.BluetoothAddress.ToString("X12");
        SupportsTemperature = supportsTemperature;
        SupportsColor = supportsColor;
        _device = device;
        _service = service;
        _session = session;
        _combined = combined;
        _fastConnection = device.RequestPreferredConnectionParameters(BluetoothLEPreferredConnectionParameters.ThroughputOptimized);
    }

    /// <summary>Raised on the UI thread whenever any light's <see cref="State"/> changes.</summary>
    public static event Action? AnyChanged;

    /// <summary>Raised on the UI thread when <see cref="Reachable"/> changes.</summary>
    public event Action? ReachableChanged;

    public string Name { get; }

    /// <summary>Stable across runs (the Bluetooth address), unlike <see cref="Name"/>, which lights can share.</summary>
    public string Id { get; }

    public bool SupportsTemperature { get; }

    public bool SupportsColor { get; }

    public TimingStats Stats { get; } = new();

    /// <summary>Last state read from or sent to the light; null until the first successful read.</summary>
    public LightState? State
    {
        get;
        private set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            AnyChanged?.Invoke();
        }
    }

    /// <summary>Approximate on-screen color of <see cref="State"/>, at full brightness.</summary>
    public Color? Tint =>
        State?.Kelvin is { } kelvin ? ColorMath.KelvinToColor(kelvin)
        : State?.Xy is var (x, y) ? ColorMath.XyToColor(x, y)
        : null;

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

    public static async Task<List<HueLight>> FindPairedAsync()
    {
        DeviceInformationCollection infos = await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true));
        HueLight?[] lights = await Task.WhenAll(infos.Select(TryOpenAsync));
        return [.. lights.OfType<HueLight>()];
    }

    /// <returns>null if the device isn't a Hue light, or can't be opened, e.g. because Bluetooth is off.</returns>
    private static async Task<HueLight?> TryOpenAsync(DeviceInformation info)
    {
        BluetoothLEDevice? device = null;
        GattDeviceService? service = null;
        HueLight? light = null;
        try
        {
            device = await BluetoothLEDevice.FromIdAsync(info.Id);
            if (device == null)
            {
                return null;
            }

            // Uses the GATT cache Windows fills at pairing, so a light paired but never connected won't show up.
            GattDeviceServicesResult services = await device.GetGattServicesForUuidAsync(LightService);
            service = services.Status == GattCommunicationStatus.Success ? services.Services.FirstOrDefault() : null;
            if (service == null)
            {
                return null;
            }

            // Windows keeps the lights reserved for a while after a process dies, which would lock out the next one.
            await service.OpenAsync(GattSharingMode.SharedReadAndWrite);
            GattCharacteristicsResult characteristics = await service.GetCharacteristicsAsync();
            var chars = characteristics.Characteristics.ToDictionary(c => c.Uuid);
            if (!chars.TryGetValue(CombinedChar, out GattCharacteristic? combined))
            {
                return null;
            }

            GattSession session = await GattSession.FromDeviceIdAsync(device.BluetoothDeviceId);
            session.MaintainConnection = true;
            return light = new HueLight(info.Name, device, service, session, combined, chars.ContainsKey(TemperatureChar), chars.ContainsKey(ColorChar));
        }
        catch (Exception e) when (IsBluetoothFailure(e))
        {
            return null;
        }
        finally
        {
            if (light == null)
            {
                service?.Dispose();
                device?.Dispose();
            }
        }
    }

    public async Task<LightState?> ReadStateAsync()
    {
        try
        {
            GattReadResult result = await _combined.ReadValueAsync(BluetoothCacheMode.Uncached);
            Reachable = result.Status == GattCommunicationStatus.Success;
            if (Reachable == false || Parse(result.Value.ToArray()) is not { } state)
            {
                return null;
            }

            return State = state;
        }
        catch (Exception e) when (IsBluetoothFailure(e))
        {
            Reachable = false;
            return null;
        }
    }

    /// <summary>
    /// Sends the state. While a write is in flight, only the newest state is kept to send next, since sliders change
    /// far faster than the light can take writes, and each write carries the complete state anyway.
    /// </summary>
    public void Set(LightState state)
    {
        State = state;
        Send(Encode(state));
    }

    /// <summary>Like <see cref="Set"/>, but writes right away and completes once the light confirms.</summary>
    /// <returns>Whether the light confirmed the write.</returns>
    public Task<bool> SetAsync(LightState state)
    {
        State = state;
        return WriteAsync(Encode(state));
    }

    /// <summary>Blinks the light twice so it can be told apart from others with the same name.</summary>
    public async Task BlinkAsync()
    {
        bool wasOn = State?.On ?? true;
        for (int i = 0; i < 2; i++)
        {
            Send([PowerEntry, 1, (byte)(wasOn ? 0 : 1)]);
            await Task.Delay(500);
            Send([PowerEntry, 1, (byte)(wasOn ? 1 : 0)]);
            await Task.Delay(500);
        }
    }

    /// <summary>The fast-connection request's status and the connection interval Windows actually negotiated.</summary>
    public string DescribeConnection()
    {
        string request = _fastConnection.Status.ToString();
        try
        {
            // The interval is in units of 1.25 ms.
            return $"fast: {request} · interval {_device.GetConnectionParameters().ConnectionInterval * 1.25:0.#} ms";
        }
        catch (Exception e) when (IsBluetoothFailure(e))
        {
            return $"fast: {request} · interval unknown";
        }
    }

    public void Dispose()
    {
        _fastConnection.Dispose();
        _session.Dispose();
        // Windows keeps the connection open for as long as the service isn't disposed too.
        _service.Dispose();
        _device.Dispose();
    }

    /// <summary>Windows reports a lost connection as any of these, including a cancellation nobody asked for.</summary>
    private static bool IsBluetoothFailure(Exception e) =>
        e is COMException or ObjectDisposedException or OperationCanceledException;

    private byte[] Encode(LightState state)
    {
        byte[] color = [];
        if (state.Kelvin is { } kelvin && SupportsTemperature)
        {
            ushort mired = (ushort)(1_000_000 / kelvin);
            color = [TemperatureEntry, 2, (byte)mired, (byte)(mired >> 8)];
        }
        else if (state.Xy is var (x, y) && SupportsColor)
        {
            (ushort cx, ushort cy) = ((ushort)(x * 0xFFFF), (ushort)(y * 0xFFFF));
            color = [ColorEntry, 4, (byte)cx, (byte)(cx >> 8), (byte)cy, (byte)(cy >> 8)];
        }

        return
        [
            PowerEntry, 1, (byte)(state.On ? 1 : 0),
            BrightnessEntry, 1, state.Brightness,
            .. color,
            // Without a transition of its own, the light fades slowly into every change.
            TransitionEntry, 2, 0, 0,
        ];
    }

    /// <summary>Parses the entries the light reports; ones it doesn't know, like effects, are skipped.</summary>
    private static LightState? Parse(byte[] data)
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
                case PowerEntry when length == 1:
                    on = value[0] == 1;
                    break;
                case BrightnessEntry when length == 1:
                    brightness = value[0];
                    break;
                case TemperatureEntry when length == 2 && BitConverter.ToUInt16(value) is > 0 and var mired:
                    kelvin = 1_000_000 / mired;
                    break;
                case ColorEntry when length == 4:
                    xy = (BitConverter.ToUInt16(value[..2]) / (double)0xFFFF, BitConverter.ToUInt16(value[2..]) / (double)0xFFFF);
                    break;
            }

            i += 2 + length;
        }

        return on is { } o && brightness is { } b ? new LightState(o, b, kelvin, xy) : null;
    }

    private async void Send(byte[] value)
    {
        if (_writing)
        {
            _pending = value;
            return;
        }

        _writing = true;
        try
        {
            // Retries because the controls already show the new state, but not forever: the light may be unreachable.
            int attemptsLeft = MaxWriteAttempts;
            while (attemptsLeft > 0)
            {
                bool sent = await WriteAsync(value);
                attemptsLeft = sent ? MaxWriteAttempts : attemptsLeft - 1;
                if (_pending != null)
                {
                    (value, _pending) = (_pending, null);
                }
                else if (sent)
                {
                    break;
                }
            }
        }
        finally
        {
            _pending = null;
            _writing = false;
        }
    }

    /// <returns>Whether the light confirmed the write.</returns>
    private async Task<bool> WriteAsync(byte[] value)
    {
        long started = Stopwatch.GetTimestamp();
        try
        {
            GattCommunicationStatus status = await _combined.WriteValueAsync(value.AsBuffer());
            Reachable = status == GattCommunicationStatus.Success;
            if (Reachable == true)
            {
                Stats.Add(Stopwatch.GetElapsedTime(started));
            }
        }
        catch (Exception e) when (IsBluetoothFailure(e))
        {
            Reachable = false;
        }

        return Reachable == true;
    }
}
