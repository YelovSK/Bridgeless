using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace PhilipsBT;

public partial class FlyoutWindow : Window
{
    const int ScreenGap = 12;
    const string SyncSetting = "sync-enabled";
    readonly ScreenSync screenSync;
    List<HueLight> lights = [];
    DateTime hiddenAt;

    public IReadOnlyList<HueLight> Lights => lights;

    public FlyoutWindow()
    {
        InitializeComponent();
        Sync.IsChecked = Settings.Get(SyncSetting);
        Sync.IsCheckedChanged += OnSyncChanged;
        screenSync = new ScreenSync(() => lights);
        ScreenSyncSwitch.IsCheckedChanged += (_, _) =>
        {
            screenSync.IsRunning = ScreenSyncSwitch.IsChecked == true;
            Cards.IsEnabled = !screenSync.IsRunning;
            ScreenSyncOptions.IsVisible = screenSync.IsRunning;
            ScreenSyncStats.Text = "Measuring…";
        };
        ScreenSyncBrightness.Value = screenSync.BrightnessPercent;
        ScreenSyncBrightness.ValueChanged += (_, e) => screenSync.BrightnessPercent = (int)e.NewValue;
        ScreenSyncSpeed.SelectedIndex = screenSync.Instant ? 1 : 0;
        ScreenSyncSpeed.SelectionChanged += (_, _) => screenSync.Instant = ScreenSyncSpeed.SelectedIndex == 1;
        screenSync.Measured += stats => ScreenSyncStats.Text = stats;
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
        SyncRow.IsVisible = lights.Count > 1;
        ScreenSyncRow.IsVisible = lights.Count > 0;
        BuildZoneRows();

        if (lights.Count == 0)
            Status.Text = "No paired Hue lights found. Make the light discoverable in the Hue app, pair it in Windows Bluetooth settings, then rescan from the tray menu.";
        else
            Status.IsVisible = false;

        await RebuildCardsAsync();
    }

    /// <summary>One row per light to pick which part of the screen it follows, numbered like the stats readout.</summary>
    void BuildZoneRows()
    {
        Zones.Children.Clear();
        for (var i = 0; i < lights.Count; i++)
        {
            var light = lights[i];
            var zone = new TabStrip { ItemsSource = Enum.GetValues<ScreenZone>(), SelectedItem = screenSync.GetZone(light) };
            zone.SelectionChanged += (_, _) => screenSync.SetZone(light, (ScreenZone)zone.SelectedItem!);
            var identify = new Button { Content = "Identify", Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            identify.Click += async (_, _) => await screenSync.IdentifyAsync(light);
            DockPanel.SetDock(zone, Dock.Right);
            DockPanel.SetDock(identify, Dock.Right);

            var row = new DockPanel();
            row.Children.Add(zone);
            row.Children.Add(identify);
            row.Children.Add(new TextBlock { Text = $"Light {i + 1}", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 });
            Zones.Children.Add(row);
        }
    }

    async Task RebuildCardsAsync()
    {
        Cards.Children.Clear();
        if (Sync.IsChecked == true && lights.Count > 1)
            Cards.Children.Add(new LightCard("All lights", lights));
        else
            foreach (var light in lights)
                Cards.Children.Add(new LightCard(light.Name, [light]));

        if (IsVisible)
            await RefreshCardsAsync();
    }

    async void OnSyncChanged(object? sender, RoutedEventArgs e)
    {
        Settings.Set(SyncSetting, Sync.IsChecked == true);
        await RebuildCardsAsync();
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
            // The taskbar is on whichever side the work area falls short of the full screen.
            var area = screen.WorkingArea;
            var size = PixelSize.FromSize(Bounds.Size, screen.Scaling);
            var gap = (int)(ScreenGap * screen.Scaling);
            var x = area.X > screen.Bounds.X ? area.X + gap : area.Right - size.Width - gap;
            var y = area.Y > screen.Bounds.Y ? area.Y + gap : area.Bottom - size.Height - gap;
            Position = new PixelPoint(x, y);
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
