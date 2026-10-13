using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Bridgeless.Services;
using Bridgeless.Views;
using Microsoft.Win32;

namespace Bridgeless;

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

        var tray = new TrayIcon { Icon = CreateIcon(flyout.Lights), ToolTipText = "Hue lights", Menu = menu };
        tray.Clicked += (_, _) => flyout.Toggle();
        // Lights change up to ~60 times a second during screen sync, and each redraw costs almost a millisecond, so
        // the first change schedules one redraw a moment later and any changes until then ride along with it.
        bool iconRedrawPending = false;
        HueLight.AnyChanged += () =>
        {
            if (iconRedrawPending)
            {
                return;
            }

            iconRedrawPending = true;
            DispatcherTimer.RunOnce(() =>
            {
                iconRedrawPending = false;
                tray.Icon = CreateIcon(flyout.Lights);
            }, TimeSpan.FromMilliseconds(100));
        };
        TrayIcon.SetIcons(this, [tray]);

        _ = flyout.RescanAsync();
        base.OnFrameworkInitializationCompleted();
    }

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    // ponytail: stores the exe's current path; moving the exe means toggling this off and on again.
    private static bool StartsWithWindows
    {
        get
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(nameof(Bridgeless)) != null;
        }
        set
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value)
            {
                key.SetValue(nameof(Bridgeless), $"\"{Environment.ProcessPath}\"");
            }
            else
            {
                key.DeleteValue(nameof(Bridgeless), throwOnMissingValue: false);
            }
        }
    }

    /// <summary>A circle in the lights' current color, split into one vertical slice per light.</summary>
    private static WindowIcon CreateIcon(IReadOnlyList<HueLight> lights)
    {
        var bitmap = new RenderTargetBitmap(new PixelSize(32, 32));
        var circle = new Rect(4, 4, 24, 24);
        using (DrawingContext context = bitmap.CreateDrawingContext())
        {
            if (lights.Count == 0)
            {
                context.DrawEllipse(Brushes.Gold, null, circle);
            }

            for (int i = 0; i < lights.Count; i++)
            {
                HueLight light = lights[i];
                double sliceWidth = circle.Width / lights.Count;
                using DrawingContext.PushedState clip = context.PushClip(new Rect(circle.X + sliceWidth * i, 0, sliceWidth, 32));
                if (light.State?.On == false)
                {
                    context.DrawEllipse(null, new Pen(Brushes.Gray, 2), circle.Deflate(1));
                    continue;
                }
                // Brightness only dims the circle partway, so a light at minimum still reads as on.
                double level = (light.State?.Brightness ?? 254) / 254.0;
                context.DrawEllipse(new SolidColorBrush(light.Tint ?? Colors.Gold, 0.35 + 0.65 * level), null, circle);
            }
        }
        return new WindowIcon(bitmap);
    }
}
