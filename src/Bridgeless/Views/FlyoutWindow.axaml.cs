using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Bridgeless.Services;

namespace Bridgeless.Views;

public partial class FlyoutWindow : Window
{
    private const int ScreenGap = 12;
    private readonly ScreenSync _screenSync = new();
    private readonly DispatcherTimer _statsTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private List<HueLight> _lights = [];
    private IReadOnlyList<Display> _displays = [];
    private bool _buildingDisplayPicker;
    private bool _scanning;
    private DateTime _hiddenAt;

    public FlyoutWindow()
    {
        InitializeComponent();
        _statsTimer.Tick += (_, _) => ScreenStats.Text = _screenSync.TakeStats();

        Mode.SelectedIndex = Settings.ScreenMode ? 1 : 0;
        Mode.SelectionChanged += (_, _) =>
        {
            Settings.ScreenMode = IsScreenMode;
            ApplyMode();
        };
        Together.IsChecked = Settings.ControlTogether;
        Together.IsCheckedChanged += OnTogetherChanged;
        DisplayPicker.SelectionChanged += OnDisplayPicked;
        ScreenBrightness.Value = Settings.ScreenBrightness;
        ScreenBrightness.ValueChanged += (_, e) => Settings.ScreenBrightness = (int)e.NewValue;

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
        // Connecting, removing or rearranging monitors can change which one screen sync should follow.
        Screens.Changed += (_, _) =>
        {
            BuildDisplayPicker();
            ApplyMode();
        };
    }

    public IReadOnlyList<HueLight> Lights => _lights;

    private bool IsScreenMode => Mode.SelectedIndex == 1;

    private IEnumerable<LightCard> LightCards => Cards.Children.OfType<LightCard>();

    public async Task RescanAsync()
    {
        if (_scanning)
        {
            return;
        }

        _scanning = true;
        // Screen sync works on a fixed set of lights, so it restarts with the new ones.
        ReleaseLights();
        Cards.Children.Clear();
        Zones.Children.Clear();
        Status.Text = "Looking for paired Hue lights…";
        Status.IsVisible = true;

        try
        {
            _lights = await HueLight.FindPairedAsync();
        }
        finally
        {
            _scanning = false;
        }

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

    public void ReleaseLights()
    {
        _screenSync.Stop();
        foreach (HueLight light in _lights)
        {
            light.Dispose();
        }

        _lights = [];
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

    /// <summary>The selected mode is also what drives the lights: Screen mode runs screen sync, Manual stops it.</summary>
    private void ApplyMode()
    {
        ManualPanel.IsVisible = !IsScreenMode;
        ScreenPanel.IsVisible = IsScreenMode;
        if (IsScreenMode && _lights.Count > 0)
        {
            if (!_screenSync.IsRunning)
            {
                foreach (LightCard card in LightCards)
                {
                    card.Save();
                }
            }

            _screenSync.Start(_lights);
        }
        else if (_screenSync.IsRunning)
        {
            _screenSync.Stop();
            _ = Task.WhenAll(LightCards.Select(card => card.RestoreAsync()));
        }

        UpdateStatsTimer();
    }

    /// <summary>Stats are only collected while they can be seen.</summary>
    private void UpdateStatsTimer()
    {
        bool show = IsVisible && _screenSync.IsRunning;
        if (show && !_statsTimer.IsEnabled)
        {
            ScreenStats.Text = "Measuring…";
            // Starts the first interval now, rather than when the flyout was last open.
            _screenSync.TakeStats();
        }

        _statsTimer.IsEnabled = show;
    }

    /// <summary>Lets screen sync follow another monitor; only shown when there's more than one.</summary>
    private void BuildDisplayPicker()
    {
        _buildingDisplayPicker = true;
        _displays = Displays.All();
        DisplayRow.IsVisible = _displays.Count > 1;
        DisplayPicker.ItemsSource = _displays.Select(DisplayLabel).ToList();
        Display? followed = Displays.Resolve(_displays, Settings.Display);
        DisplayPicker.SelectedIndex = _displays.TakeWhile(d => d != followed).Count();
        _buildingDisplayPicker = false;
    }

    /// <summary>Windows numbers displays in their device names, like \\.\DISPLAY2, so that becomes "2".</summary>
    private static string DisplayLabel(Display display)
    {
        string number = display.DeviceName.Replace(@"\\.\DISPLAY", "");
        return display.IsPrimary ? $"{number} (main)" : number;
    }

    private void OnDisplayPicked(object? sender, SelectionChangedEventArgs e)
    {
        // Replacing the items selects one on its own; only a click should change the setting.
        if (!_buildingDisplayPicker && DisplayPicker.SelectedIndex >= 0)
        {
            Settings.Display = _displays[DisplayPicker.SelectedIndex].DeviceName;
            ApplyMode();
        }
    }

    /// <summary>One row per light to pick which part of the screen it follows, numbered like the stats readout.</summary>
    private void BuildZoneRows()
    {
        Zones.Children.Clear();
        for (int i = 0; i < _lights.Count; i++)
        {
            HueLight light = _lights[i];
            var zone = new TabStrip { ItemsSource = Enum.GetValues<ScreenZone>(), SelectedItem = Settings.GetZone(light.Id) };
            zone.SelectionChanged += (_, _) => Settings.SetZone(light.Id, (ScreenZone)zone.SelectedItem!);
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

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty)
        {
            UpdateStatsTimer();
        }
    }

    private async void OnTogetherChanged(object? sender, RoutedEventArgs e)
    {
        Settings.ControlTogether = Together.IsChecked == true;
        await RebuildCardsAsync();
    }

    private Task RefreshCardsAsync() =>
        Task.WhenAll(LightCards.Select(card => card.RefreshAsync()));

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
