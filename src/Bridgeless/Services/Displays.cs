using Vortice.DXGI;

namespace Bridgeless.Services;

/// <param name="DeviceName">Windows' name for the display, like \\.\DISPLAY2.</param>
internal sealed record Display(string DeviceName, bool IsPrimary);

/// <summary>The monitors screen sync can follow.</summary>
internal static class Displays
{
    public static IReadOnlyList<Display> All()
    {
        var displays = new List<Display>();
        foreach (IDXGIOutput output in Outputs())
        {
            using (output)
            {
                displays.Add(Describe(output));
            }
        }

        return displays;
    }

    /// <summary>The display with the given name, else the primary one, e.g. after the chosen monitor was unplugged.</summary>
    /// <returns>null when no display is connected.</returns>
    public static Display? Resolve(IReadOnlyList<Display> displays, string? name) =>
        displays.FirstOrDefault(d => d.DeviceName == name)
        ?? displays.FirstOrDefault(d => d.IsPrimary)
        ?? displays.FirstOrDefault();

    /// <summary>Opens the display <see cref="Resolve"/> picks for the given name; the caller disposes it.</summary>
    public static IDXGIOutput1 Open(string? name)
    {
        Display? display = Resolve(All(), name);
        foreach (IDXGIOutput output in Outputs())
        {
            using (output)
            {
                if (output.Description.DeviceName == display?.DeviceName)
                {
                    return output.QueryInterface<IDXGIOutput1>();
                }
            }
        }

        throw new InvalidOperationException("No display is connected.");
    }

    private static Display Describe(IDXGIOutput output)
    {
        OutputDescription description = output.Description;
        // The primary display is by definition the one at the desktop's origin.
        return new Display(description.DeviceName, description.DesktopCoordinates is { Left: 0, Top: 0 });
    }

    private static IEnumerable<IDXGIOutput> Outputs()
    {
        using IDXGIFactory1 factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; factory.EnumAdapters1(a, out IDXGIAdapter1 adapter).Success; a++)
        {
            using (adapter)
            {
                for (uint o = 0; adapter.EnumOutputs(o, out IDXGIOutput output).Success; o++)
                {
                    yield return output;
                }
            }
        }
    }
}
