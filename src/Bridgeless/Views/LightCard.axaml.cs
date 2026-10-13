using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;

using Bridgeless.Services;

namespace Bridgeless.Views;

/// <summary>Controls one light, or several in lockstep.</summary>
public partial class LightCard : UserControl
{
    private readonly IReadOnlyList<HueLight> _lights;
    private readonly bool _hasTemperature, _hasColor;
    // Set while copying state into the controls, so it doesn't echo back as writes. Starts set because Avalonia
    // coerces slider values late (on first show), and nothing should be sent before the real state is known.
    private bool _syncing = true;

    public LightCard(string name, IReadOnlyList<HueLight> lights)
    {
        InitializeComponent();
        _lights = lights;
        LightName.Text = name;
        _hasTemperature = lights.Any(l => l.SupportsTemperature);
        _hasColor = lights.Any(l => l.SupportsColor);
        Mode.IsVisible = _hasTemperature && _hasColor;
        // Until the light reports its mode.
        Mode.SelectedIndex = _hasTemperature || !_hasColor ? 0 : 1;
        ShowMode();
        Mode.SelectionChanged += OnModeChanged;
        // Writes stay off until RefreshAsync confirms it, but showing the last known state avoids a blank card.
        if (lights.Select(l => l.State).FirstOrDefault(s => s != null) is { } known)
        {
            Show(known);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        foreach (HueLight light in _lights)
        {
            light.ReachableChanged += ShowReachability;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        foreach (HueLight light in _lights)
        {
            light.ReachableChanged -= ShowReachability;
        }
    }

    public async Task RefreshAsync()
    {
        if (_lights.Any(l => l.State == null))
        {
            Status.Text = "Connecting…";
        }

        LightState?[] states = await Task.WhenAll(_lights.Select(l => l.ReadStateAsync()));
        ShowReachability();
        LightState? state = states.FirstOrDefault(s => s != null);
        Power.IsEnabled = Controls.IsEnabled = state != null;
        if (state == null)
        {
            return;
        }

        _syncing = true;
        Show(state);
        _syncing = false;
    }

    /// <summary>Sends the card's own settings back to its lights, to take over again after screen sync.</summary>
    public Task RestoreAsync()
    {
        // Never got the lights' real state, so there are no settings of ours to restore.
        if (_syncing)
        {
            return RefreshAsync();
        }

        SendAll();
        return Task.CompletedTask;
    }

    private void Show(LightState state)
    {
        Power.IsChecked = state.On;
        Brightness.Value = state.Brightness;
        if (state.Kelvin is { } kelvin && _hasTemperature)
        {
            Mode.SelectedIndex = 0;
            Temperature.Value = kelvin;
        }
        else if (state.Xy is var (x, y) && _hasColor)
        {
            Mode.SelectedIndex = 1;
            Hue.Value = ColorMath.XyToColor(x, y).ToHsv().H;
        }
    }

    private void ShowReachability()
    {
        int unreachable = _lights.Count(l => l.Reachable == false);
        Status.Text = unreachable == 0 ? ""
            : _lights.Count == 1 ? "Unreachable"
            : $"{unreachable} of {_lights.Count} unreachable";
    }

    private void OnPowerChanged(object? sender, RoutedEventArgs e) => SendAll();

    private void OnBrightnessChanged(object? sender, RangeBaseValueChangedEventArgs e) => SendAll();

    private void OnTemperatureChanged(object? sender, RangeBaseValueChangedEventArgs e) => SendAll();

    private void OnHueChanged(object? sender, RangeBaseValueChangedEventArgs e) => SendAll();

    private bool ColorMode => Mode.SelectedIndex == 1;

    private void ShowMode()
    {
        TemperaturePanel.IsVisible = _hasTemperature && !ColorMode;
        ColorPanel.IsVisible = ColorMode;
    }

    private void OnModeChanged(object? sender, SelectionChangedEventArgs e)
    {
        ShowMode();
        SendAll();
    }

    /// <summary>Sends the whole card state on any change, so the light can fade quickly into it in one write.</summary>
    private void SendAll()
    {
        if (_syncing)
        {
            return;
        }

        bool on = Power.IsChecked == true;
        byte brightness = (byte)Brightness.Value;
        var transition = TimeSpan.FromMilliseconds(100);
        foreach (HueLight light in _lights)
        {
            if (ColorMode)
            {
                light.SetAll(on, brightness, ColorMath.HueToColor(Hue.Value), transition);
            }
            else
            {
                light.SetAll(on, brightness, (int)Temperature.Value, transition);
            }
        }
    }
}
