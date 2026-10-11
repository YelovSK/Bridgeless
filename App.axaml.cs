using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace PhilipsBT;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        ColorMath.SelfCheck();
        var flyout = new FlyoutWindow();

        var rescan = new NativeMenuItem("Rescan lights");
        rescan.Click += async (_, _) => await flyout.RescanAsync();
        var exit = new NativeMenuItem("Exit");
        exit.Click += (_, _) => ((IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!).Shutdown();
        var menu = new NativeMenu();
        menu.Items.Add(rescan);
        menu.Items.Add(exit);

        var tray = new TrayIcon { Icon = CreateIcon(), ToolTipText = "Hue lights", Menu = menu };
        tray.Clicked += (_, _) => flyout.Toggle();
        TrayIcon.SetIcons(this, [tray]);

        _ = flyout.RescanAsync();
        base.OnFrameworkInitializationCompleted();
    }

    static WindowIcon CreateIcon()
    {
        var bitmap = new RenderTargetBitmap(new PixelSize(32, 32));
        using (var context = bitmap.CreateDrawingContext())
            context.DrawEllipse(Brushes.Gold, null, new Rect(4, 4, 24, 24));
        return new WindowIcon(bitmap);
    }
}
