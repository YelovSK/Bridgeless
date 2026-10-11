using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Avalonia.Media;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;

namespace PhilipsBT;

public record LightState(bool On, byte Brightness);

/// <summary>A bridgeless Hue light, talking to its Bluetooth LE light-control service.</summary>
public sealed class HueLight : IDisposable
{
    static readonly Guid LightService = Guid.Parse("932c32bd-0000-47a2-835a-a8d455b859dd");
    static readonly Guid PowerChar = Guid.Parse("932c32bd-0002-47a2-835a-a8d455b859dd");
    static readonly Guid BrightnessChar = Guid.Parse("932c32bd-0003-47a2-835a-a8d455b859dd");
    static readonly Guid TemperatureChar = Guid.Parse("932c32bd-0004-47a2-835a-a8d455b859dd");
    static readonly Guid ColorChar = Guid.Parse("932c32bd-0005-47a2-835a-a8d455b859dd");

    readonly BluetoothLEDevice device;
    readonly GattSession session;
    readonly Dictionary<Guid, GattCharacteristic> chars;
    readonly Dictionary<Guid, byte[]> pending = [];
    readonly HashSet<Guid> writing = [];

    public string Name { get; }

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

    /// <summary>Raised on the UI thread when a write doesn't reach the light.</summary>
    public event Action<HueLight>? Unreachable;

    HueLight(string name, BluetoothLEDevice device, GattSession session, Dictionary<Guid, GattCharacteristic> chars)
    {
        Name = name;
        this.device = device;
        this.session = session;
        this.chars = chars;
    }

    public static async Task<List<HueLight>> FindPairedAsync()
    {
        var infos = await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true));
        var lights = new List<HueLight>();
        foreach (var info in infos)
            if (await TryOpenAsync(info) is { } light)
                lights.Add(light);
        return lights;
    }

    static async Task<HueLight?> TryOpenAsync(DeviceInformation info)
    {
        var device = await BluetoothLEDevice.FromIdAsync(info.Id);
        if (device == null)
            return null;

        // ponytail: uses the GATT cache Windows fills at pairing; a light paired but never connected won't show up.
        var services = await device.GetGattServicesForUuidAsync(LightService);
        if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0)
        {
            device.Dispose();
            return null;
        }

        var characteristics = await services.Services[0].GetCharacteristicsAsync();
        var chars = characteristics.Characteristics.ToDictionary(c => c.Uuid);
        if (!chars.ContainsKey(PowerChar) || !chars.ContainsKey(BrightnessChar))
        {
            device.Dispose();
            return null;
        }

        var session = await GattSession.FromDeviceIdAsync(device.BluetoothDeviceId);
        session.MaintainConnection = true;
        return new HueLight(info.Name, device, session, chars);
    }

    public bool SupportsTemperature => chars.ContainsKey(TemperatureChar);
    public bool SupportsColor => chars.ContainsKey(ColorChar);

    public async Task<LightState?> ReadStateAsync()
    {
        try
        {
            var power = await chars[PowerChar].ReadValueAsync(BluetoothCacheMode.Uncached);
            var brightness = await chars[BrightnessChar].ReadValueAsync(BluetoothCacheMode.Uncached);
            if (power.Status != GattCommunicationStatus.Success || brightness.Status != GattCommunicationStatus.Success)
                return null;
            return State = new LightState(power.Value.ToArray()[0] == 1, brightness.Value.ToArray()[0]);
        }
        catch (Exception e) when (e is COMException or ObjectDisposedException)
        {
            return null;
        }
    }

    public void SetPower(bool on)
    {
        if (State != null)
            State = State with { On = on };
        Send(PowerChar, [(byte)(on ? 1 : 0)]);
    }

    /// <param name="brightness">1–254</param>
    public void SetBrightness(byte brightness)
    {
        if (State != null)
            State = State with { Brightness = brightness };
        Send(BrightnessChar, [brightness]);
    }

    public void SetTemperature(int kelvin)
    {
        Tint = ColorMath.KelvinToColor(kelvin);
        var mired = (ushort)(1_000_000 / kelvin);
        Send(TemperatureChar, BitConverter.GetBytes(mired));
    }

    /// <param name="hue">0–360°, fully saturated</param>
    public void SetHue(double hue)
    {
        Tint = ColorMath.HueToColor(hue);
        var (x, y) = ColorMath.HueToXy(hue);
        var bytes = new byte[4];
        BitConverter.TryWriteBytes(bytes.AsSpan(0, 2), (ushort)(x * 0xFFFF));
        BitConverter.TryWriteBytes(bytes.AsSpan(2, 2), (ushort)(y * 0xFFFF));
        Send(ColorChar, bytes);
    }

    // Sliders fire far faster than BLE writes complete, so only the latest value per characteristic is kept.
    async void Send(Guid id, byte[] value)
    {
        if (!chars.TryGetValue(id, out var characteristic))
            return;
        if (!writing.Add(id))
        {
            pending[id] = value;
            return;
        }

        try
        {
            do
            {
                var status = await characteristic.WriteValueAsync(value.AsBuffer());
                if (status != GattCommunicationStatus.Success)
                {
                    pending.Remove(id);
                    Unreachable?.Invoke(this);
                    return;
                }
            } while (pending.Remove(id, out value!));
        }
        catch (Exception e) when (e is COMException or ObjectDisposedException)
        {
            pending.Remove(id);
            Unreachable?.Invoke(this);
        }
        finally
        {
            writing.Remove(id);
        }
    }

    public void Dispose()
    {
        session.Dispose();
        device.Dispose();
    }
}
