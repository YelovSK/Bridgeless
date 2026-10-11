using System.Windows;
using System.Windows.Controls;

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
        TemperaturePanel.Visibility = light.SupportsTemperature ? Visibility.Visible : Visibility.Collapsed;
        ColorPanel.Visibility = light.SupportsColor ? Visibility.Visible : Visibility.Collapsed;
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
        Power.Content = state.On ? "On" : "Off";
        Brightness.Value = state.Brightness;
        syncing = false;
    }

    void SetReachable(bool reachable)
    {
        Status.Text = reachable ? "" : "Unreachable";
        Power.IsEnabled = reachable;
        Controls.IsEnabled = reachable;
    }

    void OnPowerClick(object sender, RoutedEventArgs e)
    {
        var on = Power.IsChecked == true;
        Power.Content = on ? "On" : "Off";
        light.SetPower(on);
    }

    void OnBrightnessChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!syncing)
            light.SetBrightness((byte)e.NewValue);
    }

    void OnTemperatureChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!syncing)
            light.SetTemperature((int)e.NewValue);
    }

    void OnHueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (syncing)
            return;
        var (x, y) = ColorMath.HueToXy(e.NewValue);
        light.SetColor(x, y);
    }
}
