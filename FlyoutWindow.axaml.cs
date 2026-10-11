using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;

namespace PhilipsBT;

public partial class FlyoutWindow : Window
{
    const int ScreenGap = 12;
    List<HueLight> lights = [];
    DateTime hiddenAt;

    public FlyoutWindow()
    {
        InitializeComponent();
        Deactivated += (_, _) =>
        {
            Hide();
            hiddenAt = DateTime.Now;
        };
        Opened += (_, _) => RoundCorners();
    }

    public async Task RescanAsync()
    {
        foreach (var light in lights)
            light.Dispose();
        Cards.Children.Clear();
        Status.Text = "Looking for paired Hue lights…";
        Status.IsVisible = true;

        lights = await HueLight.FindPairedAsync();
        foreach (var light in lights)
            Cards.Children.Add(new LightCard(light));

        if (lights.Count == 0)
            Status.Text = "No paired Hue lights found. Make the light discoverable in the Hue app, pair it in Windows Bluetooth settings, then rescan from the tray menu.";
        else
            Status.IsVisible = false;

        if (IsVisible)
            await RefreshCardsAsync();
    }

    public void Toggle()
    {
        // Clicking the tray icon deactivates the flyout first, so without this the click would just reopen it.
        if (IsVisible || DateTime.Now - hiddenAt < TimeSpan.FromMilliseconds(300))
        {
            Hide();
            return;
        }

        Show();
        if (Screens.ScreenFromWindow(this) is { } screen)
        {
            var area = screen.WorkingArea;
            var size = PixelSize.FromSize(Bounds.Size, screen.Scaling);
            var gap = (int)(ScreenGap * screen.Scaling);
            Position = new PixelPoint(area.Right - size.Width - gap, area.Bottom - size.Height - gap);
        }
        Activate();
        _ = RefreshCardsAsync();
    }

    Task RefreshCardsAsync() =>
        Task.WhenAll(Cards.Children.OfType<LightCard>().Select(card => card.RefreshAsync()));

    void RoundCorners()
    {
        if (TryGetPlatformHandle()?.Handle is not { } hwnd)
            return;
        const int DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2;
        var preference = DWMWCP_ROUND;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
