using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Microsoft.Win32;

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
        var startup = new NativeMenuItem("Start with Windows")
        {
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = StartsWithWindows,
        };
        // Set IsChecked from the result rather than toggling it, in case the menu already toggled it on click.
        startup.Click += (_, _) => startup.IsChecked = StartsWithWindows = !StartsWithWindows;
        var exit = new NativeMenuItem("Exit");
        exit.Click += (_, _) => ((IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!).Shutdown();
        var menu = new NativeMenu();
        menu.Items.Add(rescan);
        menu.Items.Add(startup);
        menu.Items.Add(exit);

        var tray = new TrayIcon { Icon = CreateIcon(), ToolTipText = "Hue lights", Menu = menu };
        tray.Clicked += (_, _) => flyout.Toggle();
        TrayIcon.SetIcons(this, [tray]);

        _ = flyout.RescanAsync();
        base.OnFrameworkInitializationCompleted();
    }

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    // ponytail: stores the exe's current path; moving the exe means toggling this off and on again.
    static bool StartsWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(nameof(PhilipsBT)) != null;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value)
                key.SetValue(nameof(PhilipsBT), $"\"{Environment.ProcessPath}\"");
            else
                key.DeleteValue(nameof(PhilipsBT), throwOnMissingValue: false);
        }
    }

    static WindowIcon CreateIcon()
    {
        var bitmap = new RenderTargetBitmap(new PixelSize(32, 32));
        using (var context = bitmap.CreateDrawingContext())
            context.DrawEllipse(Brushes.Gold, null, new Rect(4, 4, 24, 24));
        return new WindowIcon(bitmap);
    }
}
