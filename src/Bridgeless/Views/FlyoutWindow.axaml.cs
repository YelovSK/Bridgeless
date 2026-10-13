using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Bridgeless.Services;
using ScreenCapture.NET;

namespace Bridgeless.Views;

public partial class FlyoutWindow : Window
{
    private const int ScreenGap = 12;
    private const string TogetherSetting = "control-together";
    private const string ScreenModeSetting = "screen-mode";
    private readonly ScreenSync _screenSync;
    private List<HueLight> _lights = [];
    private IReadOnlyList<Display> _displays = [];
    private bool _buildingDisplayPicker;
    private DateTime _hiddenAt;

    public IReadOnlyList<HueLight> Lights => _lights;

    public FlyoutWindow()
    {
        InitializeComponent();
        _screenSync = new ScreenSync(() => _lights);
        _screenSync.Measured += stats => ScreenStats.Text = stats;

        Mode.SelectedIndex = Settings.Get(ScreenModeSetting) ? 1 : 0;
        Mode.SelectionChanged += (_, _) =>
        {
            Settings.Set(ScreenModeSetting, IsScreenMode);
            ApplyMode();
        };
        Together.IsChecked = Settings.Get(TogetherSetting);
        Together.IsCheckedChanged += OnTogetherChanged;
        DisplayPicker.SelectionChanged += OnDisplayPicked;
        ScreenBrightness.Value = _screenSync.BrightnessPercent;
        ScreenBrightness.ValueChanged += (_, e) => _screenSync.BrightnessPercent = (int)e.NewValue;

        Deactivated += (_, _) =>
        {
            Hide();
            _hiddenAt = DateTime.Now;
        };
        Opened += (_, _) => RoundCorners();
        // Keeps the flyout against the taskbar when switching modes or cards changes its height.
        SizeChanged += (_, _) =>
        {
            if (IsVisible)
            {
                PlaceNearTaskbar();
            }
        };
    }

    private bool IsScreenMode => Mode.SelectedIndex == 1;

    /// <summary>The selected mode is also what drives the lights: Screen mode runs screen sync, Manual stops it.</summary>
    private void ApplyMode()
    {
        ManualPanel.IsVisible = !IsScreenMode;
        ScreenPanel.IsVisible = IsScreenMode;
        bool run = IsScreenMode && _lights.Count > 0;
        if (run && !_screenSync.IsRunning)
        {
            ScreenStats.Text = "Measuring…";
        }

        if (!run && _screenSync.IsRunning)
        {
            _ = Task.WhenAll(Cards.Children.OfType<LightCard>().Select(card => card.RestoreAsync()));
        }

        _screenSync.IsRunning = run;
    }

    public async Task RescanAsync()
    {
        // Screen sync holds per-light connection requests, so it restarts with the new set of lights.
        _screenSync.IsRunning = false;
        foreach (HueLight light in _lights)
        {
            light.Dispose();
        }

        Cards.Children.Clear();
        Status.Text = "Looking for paired Hue lights…";
        Status.IsVisible = true;

        _lights = await HueLight.FindPairedAsync();
        Mode.IsVisible = _lights.Count > 0;
        TogetherRow.IsVisible = _lights.Count > 1;
        BuildDisplayPicker();
        BuildZoneRows();
        ApplyMode();

        if (_lights.Count == 0)
        {
            Status.Text = "No paired Hue lights found. Make the light discoverable in the Hue app, pair it in Windows Bluetooth settings, then rescan from the tray menu.";
        }
        else
        {
            Status.IsVisible = false;
        }

        await RebuildCardsAsync();
    }

    /// <summary>Lets screen sync follow another monitor; only shown when there's more than one.</summary>
    private void BuildDisplayPicker()
    {
        _buildingDisplayPicker = true;
        _displays = ScreenSync.GetDisplays();
        DisplayRow.IsVisible = _displays.Count > 1;
        Display current = ScreenSync.ResolveDisplay(_displays, _screenSync.DisplayName);
        Display primary = ScreenSync.ResolveDisplay(_displays, null);
        // Windows numbers displays in their device names, like \\.\DISPLAY2.
        DisplayPicker.ItemsSource = _displays.Select(d => d.DeviceName.TrimStart('\\', '.').Replace("DISPLAY", "") + (d == primary ? " (main)" : "")).ToList();
        DisplayPicker.SelectedIndex = _displays.ToList().IndexOf(current);
        _buildingDisplayPicker = false;
    }

    private void OnDisplayPicked(object? sender, SelectionChangedEventArgs e)
    {
        // Replacing the items selects one on its own; only a click should change the setting.
        if (!_buildingDisplayPicker && DisplayPicker.SelectedIndex >= 0)
        {
            _screenSync.DisplayName = _displays[DisplayPicker.SelectedIndex].DeviceName;
        }
    }

    /// <summary>One row per light to pick which part of the screen it follows, numbered like the stats readout.</summary>
    private void BuildZoneRows()
    {
        Zones.Children.Clear();
        for (int i = 0; i < _lights.Count; i++)
        {
            HueLight light = _lights[i];
            var zone = new TabStrip { ItemsSource = Enum.GetValues<ScreenZone>(), SelectedItem = _screenSync.GetZone(light) };
            zone.SelectionChanged += (_, _) => _screenSync.SetZone(light, (ScreenZone)zone.SelectedItem!);
            var identify = new Button { Content = "Identify", Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            identify.Click += async (_, _) => await _screenSync.IdentifyAsync(light);
            DockPanel.SetDock(zone, Dock.Right);
            DockPanel.SetDock(identify, Dock.Right);

            var row = new DockPanel();
            row.Children.Add(zone);
            row.Children.Add(identify);
            row.Children.Add(new TextBlock { Text = $"Light {i + 1}", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 });
            Zones.Children.Add(row);
        }
    }

    private async Task RebuildCardsAsync()
    {
        Cards.Children.Clear();
        if (Together.IsChecked == true && _lights.Count > 1)
        {
            Cards.Children.Add(new LightCard("All lights", _lights));
        }
        else
        {
            foreach (HueLight light in _lights)
            {
                Cards.Children.Add(new LightCard(light.Name, [light]));
            }
        }

        // Also while hidden, so the tray icon shows the lights' real colors from startup.
        if (!IsScreenMode)
        {
            await RefreshCardsAsync();
        }
    }

    private async void OnTogetherChanged(object? sender, RoutedEventArgs e)
    {
        Settings.Set(TogetherSetting, Together.IsChecked == true);
        await RebuildCardsAsync();
    }

    public void Toggle()
    {
        // Clicking the tray icon deactivates the flyout first, so without this the click would just reopen it.
        if (IsVisible || DateTime.Now - _hiddenAt < TimeSpan.FromMilliseconds(300))
        {
            Hide();
            return;
        }

        Show();
        PlaceNearTaskbar();
        Activate();
        // In Screen mode the lights show screen colors, which would overwrite the cards' own settings.
        if (!IsScreenMode)
        {
            _ = RefreshCardsAsync();
        }
    }

    private void PlaceNearTaskbar()
    {
        if (Screens.ScreenFromWindow(this) is not { } screen)
        {
            return;
        }
        // The taskbar is on whichever side the work area falls short of the full screen.
        PixelRect area = screen.WorkingArea;
        var size = PixelSize.FromSize(Bounds.Size, screen.Scaling);
        int gap = (int)(ScreenGap * screen.Scaling);
        int x = area.X > screen.Bounds.X ? area.X + gap : area.Right - size.Width - gap;
        int y = area.Y > screen.Bounds.Y ? area.Y + gap : area.Bottom - size.Height - gap;
        Position = new PixelPoint(x, y);
    }

    private Task RefreshCardsAsync() =>
        Task.WhenAll(Cards.Children.OfType<LightCard>().Select(card => card.RefreshAsync()));

    private void RoundCorners()
    {
        if (TryGetPlatformHandle()?.Handle is not { } hwnd)
        {
            return;
        }

        const int DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2;
        int preference = DWMWCP_ROUND;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
