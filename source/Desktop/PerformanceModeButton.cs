using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace MROToolkit.Desktop;

public sealed class PerformanceModeButton : ToggleButton
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(Geometry), typeof(PerformanceModeButton));

    public static readonly DependencyProperty ModeAccentBrushProperty = DependencyProperty.Register(
        nameof(ModeAccentBrush), typeof(Brush), typeof(PerformanceModeButton));

    public static readonly DependencyProperty GpuOverclockStateProperty = DependencyProperty.Register(
        nameof(GpuOverclockState), typeof(bool?), typeof(PerformanceModeButton));

    public static readonly DependencyProperty CustomConfigAvailableProperty = DependencyProperty.Register(
        nameof(CustomConfigAvailable), typeof(bool), typeof(PerformanceModeButton), new PropertyMetadata(false));

    public static readonly DependencyProperty AlwaysShowConfigProperty = DependencyProperty.Register(
        nameof(AlwaysShowConfig), typeof(bool), typeof(PerformanceModeButton));

    public bool AlwaysShowConfig
    {
        get => (bool)GetValue(AlwaysShowConfigProperty);
        set => SetValue(AlwaysShowConfigProperty, value);
    }

    private Button? _gpuOverclockButton;
    private Button? _customConfigButton;
    internal Func<bool, Task>? ChangeGpuOverclockAsync { get; set; }
    internal event RoutedEventHandler? CustomConfigRequested;

    public Geometry? Icon
    {
        get => (Geometry?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public Brush? ModeAccentBrush
    {
        get => (Brush?)GetValue(ModeAccentBrushProperty);
        set => SetValue(ModeAccentBrushProperty, value);
    }

    public bool? GpuOverclockState
    {
        get => (bool?)GetValue(GpuOverclockStateProperty);
        set => SetValue(GpuOverclockStateProperty, value);
    }

    public bool CustomConfigAvailable
    {
        get => (bool)GetValue(CustomConfigAvailableProperty);
        set => SetValue(CustomConfigAvailableProperty, value);
    }

    public override void OnApplyTemplate()
    {
        if (_gpuOverclockButton != null)
            _gpuOverclockButton.Click -= OnGpuOverclockClick;
        if (_customConfigButton != null)
            _customConfigButton.Click -= OnCustomConfigClick;
        base.OnApplyTemplate();
        _gpuOverclockButton = GetTemplateChild("GpuOverclockButton") as Button;
        if (_gpuOverclockButton != null)
            _gpuOverclockButton.Click += OnGpuOverclockClick;
        _customConfigButton = GetTemplateChild("CustomConfigButton") as Button;
        if (_customConfigButton != null)
            _customConfigButton.Click += OnCustomConfigClick;
    }

    private async void OnGpuOverclockClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button button || IsChecked != true || GpuOverclockState is not bool enabled
            || ChangeGpuOverclockAsync is not { } change)
            return;

        bool requested = !enabled;
        GpuOverclockState = requested;
        await change(requested);
    }

    private void OnCustomConfigClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        CustomConfigRequested?.Invoke(this, e);
    }
}
