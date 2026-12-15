using System;
using MROToolkit;
using MROToolkit.Hardware;
using MROToolkit.Desktop.Resources;

namespace MROToolkit.Desktop.Services;

/// <summary>电源/电池元数据快照（WPF 与迷你窗共用；⛔ 不含 UI 文案）。</summary>
internal sealed record PowerStatusSnapshot(
    PowerInputSample? Input,
    decimal? BatteryRateWatts,
    int Percent,
    bool AcOnline,
    bool Charging,
    bool LocalSamplingUnavailable,
    bool SourceKnown = true);

/// <summary>
/// ⭐ 电源/电池静态采样的唯一 WPF 服务入口（P0-3 的补充）。
/// <para>旧 <c>HardwareControl</c> 的采样 API 仍属业务程序集；窗口不再直接散读静态字段。</para>
/// </summary>
internal static class PowerStatusService
{
    private static long _lastPowerInputKick = -5000;
    private static int _refreshPending;

    private static void QueueRefresh()
    {
        long now = Environment.TickCount64;
        if (now - Volatile.Read(ref _lastPowerInputKick) < 5000 ||
            Interlocked.CompareExchange(ref _refreshPending, 1, 0) != 0) return;

        Volatile.Write(ref _lastPowerInputKick, now);
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            try { HardwareControl.RefreshBatteryRate(); } catch { }
            try { HardwareControl.RefreshPowerInput(); } catch { }
            finally { Volatile.Write(ref _refreshPending, 0); }
        });
    }

    internal static PowerStatusSnapshot Read()
    {
        try
        {
            QueueRefresh();
            var status = System.Windows.Forms.SystemInformation.PowerStatus;
            var line = status.PowerLineStatus;
            var charge = status.BatteryChargeStatus;
            int percent = WindowsBattery.ReadPercent();
            if (percent < 0)
            {
                int cached = HardwareControl.GetBatteryChargePercentage();
                if (cached is > 0 and <= 100) percent = cached;
            }
            return new PowerStatusSnapshot(
                HardwareControl.PowerInput,
                HardwareControl.batteryRate,
                percent,
                line == System.Windows.Forms.PowerLineStatus.Online,
                charge != System.Windows.Forms.BatteryChargeStatus.Unknown && charge.HasFlag(System.Windows.Forms.BatteryChargeStatus.Charging),
                HardwareControl.LocalPowerSamplingUnavailable,
                line != System.Windows.Forms.PowerLineStatus.Unknown);
        }
        catch
        {
            return new PowerStatusSnapshot(null, null, -1, false, false, true, false);
        }
    }

    internal static (int Percent, string Source, string Details) ReadBatterySummary()
    {
        var power = Read();
        int percent = power.Percent >= 0 ? power.Percent : WpfBackend.OverlayBatteryPercent(power);
        if (percent is < 0 or > 100) percent = -1;
        string source = !power.SourceKnown ? WpfStrings.L("供电状态未知", "Power source unknown")
            : power.AcOnline ? WpfStrings.OverlayAcPower : WpfStrings.OverlayBatteryPower;
        if (power.AcOnline)
        {
            var adapter = WpfBackend.DescribePowerInput(true, power);
            if (adapter.Kind == WpfBackend.PowerInputKindTypeC)
                source = WpfStrings.OverlayUsbCPower;
            else if (adapter.Kind == WpfBackend.PowerInputKindBarrel && adapter.Watts > 0)
                source = string.Format(WpfStrings.OverlayBarrelWattsFormat, adapter.Watts);
            if (power.Charging) source += " · " + WpfStrings.OverlayCharging;
        }
        var details = new List<string>();
        if (power.BatteryRateWatts is decimal watts && watts != 0 && (watts > 0) == power.Charging)
        {
            string label = watts > 0 ? WpfStrings.L("充电", "Charging") : WpfStrings.L("放电", "Discharging");
            details.Add($"{label} {Math.Abs(watts):0.#} W");
        }
        if (HardwareControl.BatteryStatus?.VoltageMillivolts is > 0 and < 100000 and var voltage)
            details.Add($"{voltage / 1000.0:0.##} V");
        string health = SettingsText.BatteryHealthText(WpfBackend.HwOrProgram);
        if (!string.IsNullOrWhiteSpace(health)) details.Add(health);
        return (percent, source, string.Join("  ·  ", details));
    }

    internal static void ObservePowerWall()
    {
        try { HardwareControl.ObservePowerWall(); } catch { }
    }

    internal static string ReadPowerWallText()
    {
        try
        {
            if (HardwareControl.LocalPowerSamplingUnavailable)
            {
                return PowerWallVerifier.UnavailableText;
            }
            PowerWallVerdict verdict = HardwareControl.powerWall.Evaluate(DateTime.Now);
            return verdict is PowerWallVerdict.Enforced or PowerWallVerdict.NotEnforced
                ? HardwareControl.powerWall.Describe(DateTime.Now)
                : "";
        }
        catch
        {
            return "";
        }
    }
}
