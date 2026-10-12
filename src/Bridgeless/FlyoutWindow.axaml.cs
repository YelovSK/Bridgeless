using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using ScreenCapture.NET;

namespace Bridgeless;

public partial class FlyoutWindow : Window
{
    const int ScreenGap = 12;
    const string TogetherSetting = "control-together";
    const string ScreenModeSetting = "screen-mode";
    readonly ScreenSync screenSync;
    List<HueLight> lights = [];
    IReadOnlyList<Display> displays = [];
    bool buildingDisplayPicker;
    DateTime hiddenAt;

    public IReadOnlyList<HueLight> Lights => lights;

    public FlyoutWindow()
    {
        InitializeComponent();
        screenSync = new ScreenSync(() => lights);
        screenSync.Measured += stats => ScreenStats.Text = stats;

        Mode.SelectedIndex = Settings.Get(ScreenModeSetting) ? 1 : 0;
        Mode.SelectionChanged += (_, _) =>
        {
            Settings.Set(ScreenModeSetting, IsScreenMode);
            ApplyMode();
        };
        Together.IsChecked = Settings.Get(TogetherSetting);
        Together.IsCheckedChanged += OnTogetherChanged;
        DisplayPicker.SelectionChanged += OnDisplayPicked;
        ScreenBrightness.Value = screenSync.BrightnessPercent;
        ScreenBrightness.ValueChanged += (_, e) => screenSync.BrightnessPercent = (int)e.NewValue;

        Deactivated += (_, _) =>
        {
            Hide();
            hiddenAt = DateTime.Now;
        };
        Opened += (_, _) => RoundCorners();
        // Keeps the flyout against the taskbar when switching modes or cards changes its height.
        SizeChanged += (_, _) =>
        {
            if (IsVisible)
                PlaceNearTaskbar();
        };
    }

    bool IsScreenMode => Mode.SelectedIndex == 1;

    /// <summary>The selected mode is also what drives the lights: Screen mode runs screen sync, Manual stops it.</summary>
    void ApplyMode()
    {
        ManualPanel.IsVisible = !IsScreenMode;
        ScreenPanel.IsVisible = IsScreenMode;
        var run = IsScreenMode && lights.Count > 0;
        if (run && !screenSync.IsRunning)
            ScreenStats.Text = "Measuring…";
        if (!run && screenSync.IsRunning)
            _ = Task.WhenAll(Cards.Children.OfType<LightCard>().Select(card => card.RestoreAsync()));
        screenSync.IsRunning = run;
    }

    public async Task RescanAsync()
    {
        // Screen sync holds per-light connection requests, so it restarts with the new set of lights.
        screenSync.IsRunning = false;
        foreach (var light in lights)
            light.Dispose();
        Cards.Children.Clear();
        Status.Text = "Looking for paired Hue lights…";
        Status.IsVisible = true;

        lights = await HueLight.FindPairedAsync();
        Mode.IsVisible = lights.Count > 0;
        TogetherRow.IsVisible = lights.Count > 1;
        BuildDisplayPicker();
        BuildZoneRows();
        ApplyMode();

        if (lights.Count == 0)
            Status.Text = "No paired Hue lights found. Make the light discoverable in the Hue app, pair it in Windows Bluetooth settings, then rescan from the tray menu.";
        else
            Status.IsVisible = false;

        await RebuildCardsAsync();
    }

    /// <summary>Lets screen sync follow another monitor; only shown when there's more than one.</summary>
    void BuildDisplayPicker()
    {
        buildingDisplayPicker = true;
        displays = ScreenSync.GetDisplays();
        DisplayRow.IsVisible = displays.Count > 1;
        var current = ScreenSync.ResolveDisplay(displays, screenSync.DisplayName);
        var primary = ScreenSync.ResolveDisplay(displays, null);
        // Windows numbers displays in their device names, like \\.\DISPLAY2.
        DisplayPicker.ItemsSource = displays.Select(d => d.DeviceName.TrimStart('\\', '.').Replace("DISPLAY", "") + (d == primary ? " (main)" : "")).ToList();
        DisplayPicker.SelectedIndex = displays.ToList().IndexOf(current);
        buildingDisplayPicker = false;
    }

    void OnDisplayPicked(object? sender, SelectionChangedEventArgs e)
    {
        // Replacing the items selects one on its own; only a click should change the setting.
        if (!buildingDisplayPicker && DisplayPicker.SelectedIndex >= 0)
            screenSync.DisplayName = displays[DisplayPicker.SelectedIndex].DeviceName;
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
        if (Together.IsChecked == true && lights.Count > 1)
            Cards.Children.Add(new LightCard("All lights", lights));
        else
            foreach (var light in lights)
                Cards.Children.Add(new LightCard(light.Name, [light]));

        // Also while hidden, so the tray icon shows the lights' real colors from startup.
        if (!IsScreenMode)
            await RefreshCardsAsync();
    }

    async void OnTogetherChanged(object? sender, RoutedEventArgs e)
    {
        Settings.Set(TogetherSetting, Together.IsChecked == true);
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
        PlaceNearTaskbar();
        Activate();
        // In Screen mode the lights show screen colors, which would overwrite the cards' own settings.
        if (!IsScreenMode)
            _ = RefreshCardsAsync();
    }

    void PlaceNearTaskbar()
    {
        if (Screens.ScreenFromWindow(this) is not { } screen)
            return;
        // The taskbar is on whichever side the work area falls short of the full screen.
        var area = screen.WorkingArea;
        var size = PixelSize.FromSize(Bounds.Size, screen.Scaling);
        var gap = (int)(ScreenGap * screen.Scaling);
        var x = area.X > screen.Bounds.X ? area.X + gap : area.Right - size.Width - gap;
        var y = area.Y > screen.Bounds.Y ? area.Y + gap : area.Bottom - size.Height - gap;
        Position = new PixelPoint(x, y);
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

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
