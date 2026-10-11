using System.Windows;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace PhilipsBT;

public partial class App : Application
{
    Forms.NotifyIcon? tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ColorMath.SelfCheck();

        var flyout = new FlyoutWindow();
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Rescan lights", null, async (_, _) => await flyout.RescanAsync());
        menu.Items.Add("Exit", null, (_, _) => Shutdown());

        tray = new Forms.NotifyIcon
        {
            Icon = CreateIcon(),
            Text = "Hue lights",
            ContextMenuStrip = menu,
            Visible = true,
        };
        tray.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
                flyout.Toggle();
        };

        _ = flyout.RescanAsync();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        tray?.Dispose();
        base.OnExit(e);
    }

    static Drawing.Icon CreateIcon()
    {
        using var bitmap = new Drawing.Bitmap(32, 32);
        using (var g = Drawing.Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.FillEllipse(Drawing.Brushes.Gold, 4, 4, 24, 24);
        }
        return Drawing.Icon.FromHandle(bitmap.GetHicon());
    }
}
