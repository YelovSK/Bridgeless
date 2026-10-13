using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Bridgeless.Services;

namespace Bridgeless.Views;

/// <summary>Controls one light, or several in lockstep.</summary>
public partial class LightCard : UserControl
{
    private static readonly TimeSpan Transition = TimeSpan.FromMilliseconds(100);

    private readonly IReadOnlyList<HueLight> _lights;
    private readonly bool _hasTemperature, _hasColor;
    // Set while showing the lights' state in the controls, so it doesn't echo back as writes. Starts set because
    // Avalonia coerces slider values late (on first show), and nothing should be sent before the real state is known.
    private bool _suppressWrites = true;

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
            SendAll();
        };
        // Writes stay off until RefreshAsync confirms it, but showing the last known state avoids a blank card.
        if (lights.FirstOrDefault(l => l.State != null)?.State is { } known)
        {
            Show(known);
        }
    }

    private bool ColorMode => Mode.SelectedIndex == 1;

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

        _suppressWrites = true;
        Show(state);
        _suppressWrites = false;
    }

    /// <summary>Sends the card's own settings back to its lights, to take over again after screen sync.</summary>
    public Task RestoreAsync()
    {
        // Never got the lights' real state, so there are no settings of ours to restore.
        if (_suppressWrites)
        {
            return RefreshAsync();
        }

        SendAll();
        return Task.CompletedTask;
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

    private void OnControlChanged(object? sender, RoutedEventArgs e) => SendAll();

    /// <summary>Sends the whole card state on any change, so the light can fade quickly into it in one write.</summary>
    private void SendAll()
    {
        if (_suppressWrites)
        {
            return;
        }

        bool on = Power.IsChecked == true;
        byte brightness = (byte)Brightness.Value;
        LightState state = ColorMode
            ? new LightState(on, brightness, Xy: ColorMath.ColorToXy(ColorMath.HueToColor(Hue.Value)))
            : new LightState(on, brightness, Kelvin: (int)Temperature.Value);
        foreach (HueLight light in _lights)
        {
            light.Set(state, Transition);
        }
    }
}
