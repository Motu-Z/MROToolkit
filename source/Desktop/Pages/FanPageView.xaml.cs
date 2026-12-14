using System.Globalization;
using System.Linq;
using System.Windows.Controls;
using MROToolkit.Desktop.Resources;
using MROToolkit.Desktop.Services;

namespace MROToolkit.Desktop.Pages;

public partial class FanPageView : UserControl
{
    public FanPageView()
    {
        InitializeComponent();
        SensorTitle.Text = WpfStrings.L("实时状态", "Live status");
        ConfigLabel.Text = WpfStrings.L("配置", "Configuration");
        CpuLegend.Text = GpuLegend.Text = $"{WpfStrings.SensorTemp} / {WpfStrings.SensorPower}";
        CurveScroll.PreviewMouseWheel += CustomPageView.ForwardMouseWheel;
        UpdateSensors(SensorSnapshot.Empty);
    }

    internal void SetConfigurations(CustomModeWindow.ConfigOption[] options, string modeId)
    {
        if (ConfigCombo.ItemsSource is not CustomModeWindow.ConfigOption[] previous || !previous.SequenceEqual(options))
        {
            ConfigCombo.ItemsSource = options;
        }
        ConfigCombo.SelectedValue = modeId;
        ConfigCombo.IsEnabled = options.Length > 1;
    }

    internal void UpdateSensors(SensorSnapshot snapshot)
    {
        CpuReading.Text = FormatTemperaturePower(snapshot.CpuTempC, snapshot.CpuPowerWatts);
        GpuReading.Text = FormatTemperaturePower(snapshot.GpuTempC, snapshot.GpuPowerWatts);
        FanReading.Text = snapshot.HardwareAvailable
            ? $"{FormatRpm(snapshot.CpuFanRpm)} / {FormatRpm(snapshot.GpuFanRpm)} RPM"
            : "— / — RPM";
    }

    private static string FormatTemperaturePower(int temperature, double? watts)
    {
        string temp = temperature > 0 ? $"{temperature} °C" : "—";
        string power = watts is double value && double.IsFinite(value) && value >= 0
            ? $"{value.ToString("0.0", CultureInfo.CurrentCulture)} W"
            : "—";
        return $"{temp} · {power}";
    }

    private static string FormatRpm(int rpm) => rpm >= 0 ? rpm.ToString(CultureInfo.CurrentCulture) : "—";
}
