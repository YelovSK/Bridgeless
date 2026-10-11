using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;

namespace PhilipsBT;

public partial class LightCard : UserControl
{
    readonly HueLight light;
    // Set while copying state into the controls (including XAML defaults during init), so it doesn't echo back as writes.
    bool syncing = true;

    public LightCard(HueLight light)
    {
        InitializeComponent();
        this.light = light;
        LightName.Text = light.Name;
        TemperaturePanel.IsVisible = light.SupportsTemperature;
        ColorPanel.IsVisible = light.SupportsColor;
        light.Unreachable += () => SetReachable(false);
        syncing = false;
    }

    public async Task RefreshAsync()
    {
        Status.Text = "Connecting…";
        var state = await light.ReadStateAsync();
        SetReachable(state != null);
        if (state == null)
            return;

        syncing = true;
        Power.IsChecked = state.On;
        Brightness.Value = state.Brightness;
        syncing = false;
    }

    void SetReachable(bool reachable)
    {
        Status.Text = reachable ? "" : "Unreachable";
        Power.IsEnabled = reachable;
        Controls.IsEnabled = reachable;
    }

    void OnPowerChanged(object? sender, RoutedEventArgs e)
    {
        if (!syncing)
            light.SetPower(Power.IsChecked == true);
    }

    void OnBrightnessChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (!syncing)
            light.SetBrightness((byte)e.NewValue);
    }

    void OnTemperatureChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (!syncing)
            light.SetTemperature((int)e.NewValue);
    }

    void OnHueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (syncing)
            return;
        var (x, y) = ColorMath.HueToXy(e.NewValue);
        light.SetColor(x, y);
    }
}
