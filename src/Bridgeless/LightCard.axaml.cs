using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;

namespace Bridgeless;

/// <summary>Controls one light, or several in lockstep.</summary>
public partial class LightCard : UserControl
{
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
        // Until the light reports its mode.
        Mode.SelectedIndex = hasTemperature || !hasColor ? 0 : 1;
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
        SendAll();
        return Task.CompletedTask;
    }

    void Show(LightState state)
    {
        Power.IsChecked = state.On;
        Brightness.Value = state.Brightness;
        if (state.Kelvin is { } kelvin && hasTemperature)
        {
            Mode.SelectedIndex = 0;
            Temperature.Value = kelvin;
        }
        else if (state.Xy is var (x, y) && hasColor)
        {
            Mode.SelectedIndex = 1;
            Hue.Value = ColorMath.XyToColor(x, y).ToHsv().H;
        }
    }

    void ShowReachability()
    {
        var unreachable = lights.Count(l => l.Reachable == false);
        Status.Text = unreachable == 0 ? ""
            : lights.Count == 1 ? "Unreachable"
            : $"{unreachable} of {lights.Count} unreachable";
    }

    void OnPowerChanged(object? sender, RoutedEventArgs e) => SendAll();

    void OnBrightnessChanged(object? sender, RangeBaseValueChangedEventArgs e) => SendAll();

    void OnTemperatureChanged(object? sender, RangeBaseValueChangedEventArgs e) => SendAll();

    void OnHueChanged(object? sender, RangeBaseValueChangedEventArgs e) => SendAll();

    bool ColorMode => Mode.SelectedIndex == 1;

    void ShowMode()
    {
        TemperaturePanel.IsVisible = hasTemperature && !ColorMode;
        ColorPanel.IsVisible = ColorMode;
    }

    void OnModeChanged(object? sender, SelectionChangedEventArgs e)
    {
        ShowMode();
        SendAll();
    }

    /// <summary>Sends the whole card state on any change, so the light can fade quickly into it in one write.</summary>
    void SendAll()
    {
        if (syncing)
            return;
        var on = Power.IsChecked == true;
        var brightness = (byte)Brightness.Value;
        var transition = TimeSpan.FromMilliseconds(100);
        foreach (var light in lights)
            if (ColorMode)
                light.SetAll(on, brightness, ColorMath.HueToColor(Hue.Value), transition);
            else
                light.SetAll(on, brightness, (int)Temperature.Value, transition);
    }
}
