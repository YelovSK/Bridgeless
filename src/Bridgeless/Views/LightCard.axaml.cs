using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Bridgeless.Services;

namespace Bridgeless.Views;

/// <summary>Controls one light, or several in lockstep.</summary>
public partial class LightCard : UserControl
{
    private readonly IReadOnlyList<HueLight> _lights;
    private readonly bool _hasTemperature, _hasColor;
    // What the card's controls stand for. Null until the lights report their real state; nothing is sent before that.
    private LightState? _state;
    // Set while showing a state in the controls, so it doesn't echo back as writes.
    private bool _showing;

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
        Mode.SelectionChanged += (_, _) =>
        {
            ShowMode();
            SendColor();
        };
        // Not confirmed by the lights yet, but showing the last known state avoids a blank card.
        if (lights.FirstOrDefault(l => l.State != null)?.State is { } known)
        {
            Show(known);
        }

        Power.IsEnabled = Controls.IsEnabled = false;
    }

    private bool ColorMode => Mode.SelectedIndex == 1;

    public async Task RefreshAsync()
    {
        if (_lights.Any(l => l.State == null))
        {
            Status.Text = "Connecting…";
        }

        LightState? before = _state;
        LightState?[] states = await Task.WhenAll(_lights.Select(l => l.ReadStateAsync()));
        ShowReachability();
        LightState? state = states.FirstOrDefault(s => s != null);
        Power.IsEnabled = Controls.IsEnabled = state != null;
        // A control changed during the read is newer than what was read.
        if (state != null && _state == before)
        {
            _state = state;
            Show(state);
        }
    }

    /// <summary>Remembers the card's settings before screen sync takes over the lights.</summary>
    public void Save()
    {
        if (_state != null)
        {
            foreach (HueLight light in _lights)
            {
                Settings.SetManualState(light.Id, _state);
            }
        }
    }

    /// <summary>Sends the card's own settings back to its lights, to take over again after screen sync.</summary>
    public async Task RestoreAsync()
    {
        _state ??= Settings.GetManualState(_lights[0].Id);
        if (_state == null)
        {
            await RefreshAsync();
            // The lights still show screen colors, each its own and not all possible with the sliders.
            SendColor();
            return;
        }

        Show(_state);
        Power.IsEnabled = Controls.IsEnabled = true;
        Send(_state);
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

    private void Show(LightState state)
    {
        _showing = true;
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

        _showing = false;
    }

    private void ShowMode()
    {
        TemperaturePanel.IsVisible = _hasTemperature && !ColorMode;
        ColorPanel.IsVisible = ColorMode;
    }

    private void ShowReachability()
    {
        int unreachable = _lights.Count(l => l.Reachable == false);
        Status.Text = unreachable == 0 ? ""
            : _lights.Count == 1 ? "Unreachable"
            : $"{unreachable} of {_lights.Count} unreachable";
    }

    // Leaves the color as the light reported it, since the sliders can't represent every color, like pastels.
    private void OnLevelChanged(object? sender, RoutedEventArgs e) =>
        Change(state => state with { On = Power.IsChecked == true, Brightness = (byte)Brightness.Value });

    private void OnColorChanged(object? sender, RoutedEventArgs e) => SendColor();

    private void SendColor() =>
        Change(state => ColorMode
            ? state with { Kelvin = null, Xy = ColorMath.ColorToXy(ColorMath.HueToColor(Hue.Value)) }
            : state with { Kelvin = (int)Temperature.Value, Xy = null });

    private void Change(Func<LightState, LightState> change)
    {
        if (!_showing && _state != null)
        {
            _state = change(_state);
            Send(_state);
        }
    }

    private void Send(LightState state)
    {
        foreach (HueLight light in _lights)
        {
            light.Set(state);
        }
    }
}
