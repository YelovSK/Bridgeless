using Avalonia;
using Avalonia.Controls;

namespace Bridgeless;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Two instances would fight over the lights.
        using var instance = new Mutex(initiallyOwned: false, nameof(Bridgeless), out bool isFirst);
        if (!isFirst)
        {
            return;
        }

        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] })
            .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }
}
