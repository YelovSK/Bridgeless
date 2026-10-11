using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;

namespace PhilipsBT;

/// <summary>Controls one light, or several in lockstep.</summary>
public partial class LightCard : UserControl
{
    readonly IReadOnlyList<HueLight> lights;
    // Set while copying state into the controls, so it doesn't echo back as writes. Starts set because Avalonia
    // coerces slider values late (on first show), and nothing should be sent before the real state is known.
    bool syncing = true;

    public LightCard(string name, IReadOnlyList<HueLight> lights)
    {
        InitializeComponent();
        this.lights = lights;
        LightName.Text = name;
        TemperaturePanel.IsVisible = lights.Any(l => l.SupportsTemperature);
        ColorPanel.IsVisible = lights.Any(l => l.SupportsColor);
        // Writes stay off until RefreshAsync confirms it, but showing the last known state avoids a blank card.
        if (lights.Select(l => l.State).FirstOrDefault(s => s != null) is { } known)
            Show(known);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        foreach (var light in lights)
            light.Unreachable += OnUnreachable;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        foreach (var light in lights)
            light.Unreachable -= OnUnreachable;
    }

    public async Task RefreshAsync()
    {
        if (lights.Any(l => l.State == null))
            Status.Text = "Connecting…";
        var states = await Task.WhenAll(lights.Select(l => l.ReadStateAsync()));
        var unreachable = states.Count(s => s == null);
        Status.Text = unreachable == 0 ? ""
            : lights.Count == 1 ? "Unreachable"
            : $"{unreachable} of {lights.Count} unreachable";
        var state = states.FirstOrDefault(s => s != null);
        Power.IsEnabled = Controls.IsEnabled = state != null;
        if (state == null)
            return;

        syncing = true;
        Show(state);
        syncing = false;
    }

    void Show(LightState state)
    {
        Power.IsChecked = state.On;
        Brightness.Value = state.Brightness;
    }

    void OnUnreachable(HueLight light) =>
        Status.Text = lights.Count == 1 ? "Unreachable" : $"{light.Name} unreachable";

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

    void OnTemperatureChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (syncing)
            return;
        foreach (var light in lights)
            light.SetTemperature((int)e.NewValue);
    }

    void OnHueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (syncing)
            return;
        var (x, y) = ColorMath.HueToXy(e.NewValue);
        foreach (var light in lights)
            light.SetColor(x, y);
    }
}
