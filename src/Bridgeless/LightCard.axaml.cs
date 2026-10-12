using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;

namespace Bridgeless;

/// <summary>Controls one light, or several in lockstep.</summary>
public partial class LightCard : UserControl
{
    const string ColorModeSetting = "color-mode";
    readonly IReadOnlyList<HueLight> lights;
    readonly bool hasTemperature, hasColor;
    // Set while copying state into the controls, so it doesn't echo back as writes. Starts set because Avalonia
    // coerces slider values late (on first show), and nothing should be sent before the real state is known.
    bool syncing = true;

    public LightCard(string name, IReadOnlyList<HueLight> lights)
    {
        InitializeComponent();
        this.lights = lights;
        LightName.Text = name;
        hasTemperature = lights.Any(l => l.SupportsTemperature);
        hasColor = lights.Any(l => l.SupportsColor);
        Mode.IsVisible = hasTemperature && hasColor;
        Mode.SelectedIndex = hasColor && (!hasTemperature || Settings.Get(ColorModeSetting)) ? 1 : 0;
        ShowMode();
        Mode.SelectionChanged += OnModeChanged;
        // Writes stay off until RefreshAsync confirms it, but showing the last known state avoids a blank card.
        if (lights.Select(l => l.State).FirstOrDefault(s => s != null) is { } known)
            Show(known);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        foreach (var light in lights)
            light.ReachableChanged += ShowReachability;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        foreach (var light in lights)
            light.ReachableChanged -= ShowReachability;
    }

    public async Task RefreshAsync()
    {
        if (lights.Any(l => l.State == null))
            Status.Text = "Connecting…";
        var states = await Task.WhenAll(lights.Select(l => l.ReadStateAsync()));
        ShowReachability();
        var state = states.FirstOrDefault(s => s != null);
        Power.IsEnabled = Controls.IsEnabled = state != null;
        if (state == null)
            return;

        syncing = true;
        Show(state);
        syncing = false;
    }

    /// <summary>Sends the card's own settings back to its lights, to take over again after screen sync.</summary>
    public Task RestoreAsync()
    {
        // Never got the lights' real state, so there are no settings of ours to restore.
        if (syncing)
            return RefreshAsync();

        foreach (var light in lights)
        {
            light.SetPower(Power.IsChecked == true);
            light.SetBrightness((byte)Brightness.Value);
        }
        if (ColorMode)
            SendColor();
        else
            SendTemperature();
        return Task.CompletedTask;
    }

    void Show(LightState state)
    {
        Power.IsChecked = state.On;
        Brightness.Value = state.Brightness;
    }

    void ShowReachability()
    {
        var unreachable = lights.Count(l => l.Reachable == false);
        Status.Text = unreachable == 0 ? ""
            : lights.Count == 1 ? "Unreachable"
            : $"{unreachable} of {lights.Count} unreachable";
    }

    void OnPowerChanged(object? sender, RoutedEventArgs e)
    {
        if (syncing)
            return;
        foreach (var light in lights)
            light.SetPower(Power.IsChecked == true);
    }

    void OnBrightnessChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (syncing)
            return;
        foreach (var light in lights)
            light.SetBrightness((byte)e.NewValue);
    }

    bool ColorMode => Mode.SelectedIndex == 1;

    void ShowMode()
    {
        TemperaturePanel.IsVisible = hasTemperature && !ColorMode;
        ColorPanel.IsVisible = ColorMode;
    }

    void OnModeChanged(object? sender, SelectionChangedEventArgs e)
    {
        ShowMode();
        Settings.Set(ColorModeSetting, ColorMode);
        // Switching mode should switch the light right away, not on the next slider drag.
        if (ColorMode)
            SendColor();
        else
            SendTemperature();
    }

    void OnTemperatureChanged(object? sender, RangeBaseValueChangedEventArgs e) => SendTemperature();

    void OnHueChanged(object? sender, RangeBaseValueChangedEventArgs e) => SendColor();

    void SendTemperature()
    {
        if (syncing)
            return;
        foreach (var light in lights)
            light.SetTemperature((int)Temperature.Value);
    }

    void SendColor()
    {
        if (syncing)
            return;
        var color = ColorMath.HueToColor(Hue.Value);
        foreach (var light in lights)
            light.SetRgb(color);
    }
}
