using System.Diagnostics;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using ResultCode = Vortice.DXGI.ResultCode;

namespace Bridgeless.Services;

/// <summary>
/// Captures one display through DXGI desktop duplication, shrunk on the GPU. Windows takes the duplication away when
/// the desktop changes under it (resolution change, lock screen, exclusive fullscreen); every call then throws, and the
/// owner has to open a new capture.
/// </summary>
internal sealed class DesktopCapture : IDisposable
{
    // The GPU halves the image this many times before it's copied back: 80×45 at 1440p, plenty for averages.
    private const uint DownscaleLevel = 5;

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly IDXGIOutputDuplication _duplication;
    private readonly ModeRotation _rotation;
    private Textures? _textures;

    /// <param name="displayName">See <see cref="Displays.Resolve"/>.</param>
    public DesktopCapture(string? displayName)
    {
        using IDXGIOutput1 output = Displays.Open(displayName);
        using IDXGIAdapter adapter = output.GetParent<IDXGIAdapter>();
        D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.None, [], out _device, out _context).CheckError();
        try
        {
            _duplication = output.DuplicateOutput(_device);
            _rotation = _duplication.Description.Rotation;
        }
        catch
        {
            _context.Dispose();
            _device.Dispose();
            throw;
        }
    }

    /// <summary>Waits for the screen's content to change and starts shrinking the new image.</summary>
    /// <returns>false if nothing changed before the timeout.</returns>
    public bool WaitForChange(TimeSpan timeout)
    {
        long started = Stopwatch.GetTimestamp();
        TimeSpan left = timeout;
        while (left > TimeSpan.Zero)
        {
            Result result = _duplication.AcquireNextFrame((uint)Math.Ceiling(left.TotalMilliseconds), out OutduplFrameInfo info, out IDXGIResource? desktop);
            if (result == ResultCode.WaitTimeout)
            {
                return false;
            }

            result.CheckError();
            using (desktop)
            {
                try
                {
                    // No present time means only the mouse pointer moved, which isn't part of the image.
                    if (info.LastPresentTime != 0)
                    {
                        Shrink(desktop!);
                        return true;
                    }
                }
                finally
                {
                    _duplication.ReleaseFrame();
                }
            }

            left = timeout - Stopwatch.GetElapsedTime(started);
        }

        return false;
    }

    /// <summary>Colors of the last image <see cref="WaitForChange"/> got.</summary>
    public ZoneColors ReadColors()
    {
        (ID3D11Texture2D staging, int width, int height) = (_textures!.Staging, _textures.Width, _textures.Height);
        MappedSubresource mapped = _context.Map(staging, 0);
        try
        {
            int stride = (int)mapped.RowPitch / sizeof(uint);
            return Average(mapped.AsSpan<uint>(stride * height), stride, width, height, _rotation);
        }
        finally
        {
            _context.Unmap(staging, 0);
        }
    }

    public void Dispose()
    {
        _textures?.Dispose();
        _duplication.Dispose();
        _context.Dispose();
        _device.Dispose();
    }

    /// <summary>Duplicated images come unrotated, so on a portrait display the left and right halves are rows.</summary>
    private static ZoneColors Average(ReadOnlySpan<uint> pixels, int stride, int width, int height, ModeRotation rotation)
    {
        PixelSum first, second;
        if (rotation is ModeRotation.Rotate90 or ModeRotation.Rotate270)
        {
            int half = height / 2;
            first = PixelSum.Of(pixels, stride, width, half);
            second = PixelSum.Of(pixels[(half * stride)..], stride, width, height - half);
        }
        else
        {
            int half = width / 2;
            first = PixelSum.Of(pixels, stride, half, height);
            second = PixelSum.Of(pixels[half..], stride, width - half, height);
        }

        (PixelSum left, PixelSum right) = rotation is ModeRotation.Rotate90 or ModeRotation.Rotate180 ? (second, first) : (first, second);
        return new ZoneColors(left.ToZoneColor(), (left + right).ToZoneColor(), right.ToZoneColor());
    }

    private void Shrink(IDXGIResource desktop)
    {
        using ID3D11Texture2D image = desktop.QueryInterface<ID3D11Texture2D>();
        _textures ??= new Textures(_device, image.Description);
        _context.CopySubresourceRegion(_textures.Mips, 0, 0, 0, 0, image, 0);
        _context.GenerateMips(_textures.MipsView);
        _context.CopySubresourceRegion(_textures.Staging, 0, 0, 0, 0, _textures.Mips, DownscaleLevel);
    }

    private sealed class Textures : IDisposable
    {
        public Textures(ID3D11Device device, Texture2DDescription image)
        {
            Mips = device.CreateTexture2D(new Texture2DDescription(
                image.Format, image.Width, image.Height, mipLevels: DownscaleLevel + 1,
                bindFlags: BindFlags.ShaderResource | BindFlags.RenderTarget, miscFlags: ResourceOptionFlags.GenerateMips));
            MipsView = device.CreateShaderResourceView(Mips);
            (uint width, uint height) = (image.Width >> (int)DownscaleLevel, image.Height >> (int)DownscaleLevel);
            Staging = device.CreateTexture2D(new Texture2DDescription(
                image.Format, width, height, mipLevels: 1,
                bindFlags: BindFlags.None, usage: ResourceUsage.Staging, cpuAccessFlags: CpuAccessFlags.Read));
            (Width, Height) = ((int)width, (int)height);
        }

        public ID3D11Texture2D Mips { get; }

        public ID3D11ShaderResourceView MipsView { get; }

        /// <summary>CPU-readable copy of the smallest mip.</summary>
        public ID3D11Texture2D Staging { get; }

        public int Width { get; }

        public int Height { get; }

        public void Dispose()
        {
            Staging.Dispose();
            MipsView.Dispose();
            Mips.Dispose();
        }
    }
}
