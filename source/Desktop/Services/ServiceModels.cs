using System.Collections.Generic;

using MROToolkit.Desktop.Resources;
namespace MROToolkit.Desktop.Services;

internal readonly record struct ServiceResult(bool Ok, string Detail = "")
{
    internal static ServiceResult Success(string detail = "") => new(true, detail);

    internal static ServiceResult Fail(string detail) => new(false, detail);
}

internal sealed record SensorSnapshot(
    bool HardwareAvailable,
    int CpuTempC,
    int GpuTempC,
    int CpuFanRpm,
    int GpuFanRpm,
    int CpuUsagePercent,
    int GpuUsagePercent,
    int CpuFanDutyPercent,
    int GpuFanDutyPercent,
    int CpuFrequencyMhz,
    int GpuCoreFrequencyMhz,
    int FanRpmMaxForPercent,
    double? CpuPowerWatts,
    double? GpuPowerWatts,
    int? GpuMemoryClockMhz,
    int GpuVramUsagePercent,
    int GpuVramUsedMb,
    int RamUsagePercent,
    int RamUsedMb)
{
    internal bool PreferIntegratedGpu { get; init; }
    /// <summary>未连接/读取异常时的空快照（数值全 0、功耗全 null）。</summary>
    internal static SensorSnapshot Empty { get; } = new(
        HardwareAvailable: false,
        CpuTempC: 0,
        GpuTempC: 0,
        CpuFanRpm: 0,
        GpuFanRpm: 0,
        CpuUsagePercent: 0,
        GpuUsagePercent: 0,
        CpuFanDutyPercent: 0,
        GpuFanDutyPercent: 0,
        CpuFrequencyMhz: 0,
        GpuCoreFrequencyMhz: 0,
        FanRpmMaxForPercent: 0,
        CpuPowerWatts: null,
        GpuPowerWatts: null,
        GpuMemoryClockMhz: null,
        GpuVramUsagePercent: -1,
        GpuVramUsedMb: -1,
        RamUsagePercent: -1,
        RamUsedMb: -1);
}

internal sealed record BatterySnapshot(
    bool HardwareAvailable,
    int Percent,
    int ProtectionMode,
    int CycleCount,
    string CapacityText,
    bool Abnormal,
    bool AcOnline,
    bool Charging)
{
    internal static BatterySnapshot Empty { get; } = new(
        HardwareAvailable: false,
        Percent: -1,
        ProtectionMode: -1,
        CycleCount: -1,
        CapacityText: "",
        Abnormal: false,
        AcOnline: false,
        Charging: false);
}

internal sealed record DisplaySnapshot(
    int ScreenWidth,
    int ScreenHeight,
    int CurrentRefreshHz,
    int MaxRefreshHz,
    int MinRefreshHz,
    bool AutoRefresh,
    int Brightness,
    bool BrightnessSupported,
    bool LcdOverdriveSupported,
    bool LcdOverdrive,
    bool LocalDimmingSupported,
    bool LocalDimming,
    bool FhdSupported,
    bool FhdOn,
    bool HdrSupported,
    bool HdrOn,
    int ColorCalibrationLevel,
    bool ColorCalibrationSupported);

internal sealed record CalibrationOption(int Mode, string Label, bool Custom);

internal sealed record DisplayEffectOption(string Mode, string Label);

internal sealed record QuickSwitchItem(string Key, string Label);

internal sealed record QuickSwitchGroup(string Title, IReadOnlyList<QuickSwitchItem> Items);

internal sealed record LightIdleOption(string Label, int Minutes, int IdleSeconds);

internal sealed record TrayMenuItem(string Key, string Label);

internal sealed record ChargeLimitState(
    bool Supported,
    bool Enabled,
    int LowPercent,
    int HighPercent,
    int Mode,
    bool SliderEnabled,
    int DisplayLimitPercent,
    int SelectedModePercent);

internal static class PerformanceModeLabel
{
    internal static string Of(int mode) => mode switch
    {
        2 => WpfStrings.OriginalStyleWindow_Text_23,
        1 => WpfStrings.OriginalStyleWindow_Text_22,
        0 => WpfStrings.CustomModeWindow_Content_13,
        3 or 4 => WpfStrings.NavCustom_Content,
        _ => "—"
    };
}

internal sealed record PeripheralBatteryInfo(string Name, string Source, int Percent);
