using Avalonia;
using Avalonia.Controls;

namespace Bridgeless;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args) =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] })
            .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
}
