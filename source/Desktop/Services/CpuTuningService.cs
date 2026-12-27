using MROToolkit.Contracts;

namespace MROToolkit.Desktop.Services;

/// <summary>
/// CPU 自定义调校的服务门面：窗口只把「要读哪些项 / 要写哪个值」交下来，
/// 参数判据、寄存器写入、存档落盘全在后端；窗口不再直接引用后端调校对象。
/// </summary>
internal static class CpuTuningService
{
    internal const int IntelVoltageMinMv = MROToolkit.Hardware.RuntimeCpuTuning.IntelVoltageMinMv;
    internal const int IntelVoltageMaxMv = MROToolkit.Hardware.RuntimeCpuTuning.IntelVoltageMaxMv;
    internal static bool IsIntel => MROToolkit.Hardware.RuntimeCpuTuning.IsIntel();
    internal static string? ManualTuningBlockReason() => MROToolkit.Hardware.RuntimeCpuTuning.ManualTuningBlockReason();
    internal static bool HasIntelMsrConflict(out string detail) =>
        MROToolkit.Hardware.RuntimeCpuTuning.HasIntelMsrConflict(out detail);

    internal static bool UsesIntelMsrCustomPower()
    {
        var hw = WpfBackend.HwOrProgram;
        return hw != null
            && MROToolkit.Hardware.CpuVendor.IsIntel
            && !hw.IsNucUmiFamily
            && (!MROToolkit.Hardware.MechrevoHw.IsGcuServiceInstalled || hw.UsesWujie16ProWmi);
    }

    internal static string? ConflictDetail => MROToolkit.Hardware.RuntimeCpuTuning.ConflictDetail;
    internal static CpuTuningProbe RefreshAfterConflict() =>
        MROToolkit.Hardware.RuntimeCpuTuning.Instance.RefreshAfterConflict(IsIntel);

    private const string SkipConflictNoticeKey = "cpu_tuning_skip_conflict_notice";
    internal static bool SkipConflictNotice => MROToolkit.AppConfig.Is(SkipConflictNoticeKey);
    internal static void RememberSkipConflictNotice()
    {
        MROToolkit.AppConfig.Set(SkipConflictNoticeKey, 1);
        MROToolkit.AppConfig.Flush();
    }
    internal static bool HasChanges => MROToolkit.Hardware.RuntimeCpuTuning.Instance.HasChanges;

    /// <summary>逐核自动跟随是否开启。</summary>
    internal static bool PerCoreAutoApplyEnabled => MROToolkit.Hardware.RuntimeCpuTuning.PerCoreAutoApplyEnabled;

    /// <summary>逐核可保存的核数上限。</summary>
    internal static int PerCoreCapacity => MROToolkit.Hardware.RuntimeCpuTuning.PerCoreCapacity;

    /// <summary>探查可调项（含逐核区段与 FMax 段）。</summary>
    internal static CpuTuningProbe Probe() => MROToolkit.Hardware.RuntimeCpuTuning.Instance.Probe();

    internal static CpuTuningProbe ProbeIntelVoltage() => MROToolkit.Hardware.RuntimeCpuTuning.Instance.ProbeIntelVoltage();

    internal static bool IntelVoltageAutoApplyEnabled => MROToolkit.Hardware.RuntimeCpuTuning.IntelVoltageAutoApplyEnabled;

    internal static bool SetIntelVoltageAutoApply(bool enabled) => MROToolkit.Hardware.RuntimeCpuTuning.SetIntelVoltageAutoApply(enabled);

    internal static IReadOnlyDictionary<string, int> LoadSavedIntelVoltage() => MROToolkit.Hardware.RuntimeCpuTuning.LoadSavedIntelVoltage();

    internal static bool SaveIntelVoltage(IReadOnlyDictionary<string, int> offsets) => MROToolkit.Hardware.RuntimeCpuTuning.SaveIntelVoltage(offsets);

    internal static CpuTuningResult ApplyAndSaveIntelVoltage(string id, int offset) => MROToolkit.Hardware.RuntimeCpuTuning.Instance.ApplyAndSaveIntelVoltage(id, offset);

    internal static CpuTuningResult ApplySavedIntelVoltage() => MROToolkit.Hardware.RuntimeCpuTuning.Instance.ApplySavedIntelVoltage();

    /// <summary>核心偏移的可写范围。</summary>
    internal static (int Minimum, int Maximum) CoRange() => MROToolkit.Hardware.RuntimeCpuTuning.CoRange();

    /// <summary>读回已保存的逐核偏移。</summary>
    internal static IReadOnlyList<int?> LoadSavedPerCore(int coreCount) =>
        MROToolkit.Hardware.RuntimeCpuTuning.LoadSavedPerCore(coreCount);

    /// <summary>读回已保存的全核偏移。</summary>
    internal static int? LoadSavedAllCore() => MROToolkit.Hardware.RuntimeCpuTuning.LoadSavedAllCore();

    /// <summary>保存逐核与全核偏移。</summary>
    internal static void SaveSettings(IReadOnlyList<int> perCore, int allCore) =>
        MROToolkit.Hardware.RuntimeCpuTuning.SaveSettings(perCore, allCore);

    /// <summary>逐核自动跟随开关。</summary>
    internal static void SetAutoApply(bool enabled) => MROToolkit.Hardware.RuntimeCpuTuning.SetAutoApply(enabled);

    /// <summary>下发逐核偏移。</summary>
    internal static CpuTuningResult ApplyPerCore(IReadOnlyList<int> margins) =>
        MROToolkit.Hardware.RuntimeCpuTuning.Instance.ApplyPerCore(margins);

    /// <summary>下发单个可调项。</summary>
    internal static CpuTuningResult Apply(string id, decimal value) =>
        MROToolkit.Hardware.RuntimeCpuTuning.Instance.Apply(id, value);

    /// <summary>恢复全部默认。</summary>
    internal static CpuTuningResult ResetAll() => MROToolkit.Hardware.RuntimeCpuTuning.Instance.ResetAll();

    /// <summary>FMax 可写范围。</summary>
    internal static decimal FMaxMinimum => MROToolkit.Hardware.RuntimeCpuTuning.FMaxMinimum;
    internal static decimal FMaxMaximum => MROToolkit.Hardware.RuntimeCpuTuning.FMaxMaximum;

    /// <summary>本次会话 FMax 是否可写。</summary>
    internal static bool FMaxWritableCapability => MROToolkit.Hardware.RuntimeCpuTuning.Instance.FMaxWritableCapability;

    /// <summary>读回已保存的 FMax。</summary>
    internal static int? LoadSavedFMax() => MROToolkit.Hardware.RuntimeCpuTuning.LoadSavedFMax();

    /// <summary>保存 FMax。</summary>
    internal static bool SaveFMax(int mhz) => MROToolkit.Hardware.RuntimeCpuTuning.SaveFMax(mhz);

    /// <summary>休眠唤醒后按本次开机保护状态重放已保存的逐核负压与 FMax。</summary>
    internal static CpuTuningResult ReapplyAfterResume() => MROToolkit.Hardware.RuntimeCpuTuning.ReapplyAfterResume();

    /// <summary>下发 FMax。</summary>
    internal static CpuTuningResult ApplyFMax(decimal mhz) =>
        MROToolkit.Hardware.RuntimeCpuTuning.Instance.ApplyFMax(mhz);

    /// <summary>TDC / EDC 可写范围（A）。</summary>
    internal static decimal CurrentLimitMinimum => MROToolkit.Hardware.RuntimeCpuTuning.CurrentLimitMinimum;
    internal static decimal CurrentLimitMaximum => MROToolkit.Hardware.RuntimeCpuTuning.CurrentLimitMaximum;

    /// <summary>读回已保存的 TDC / EDC。</summary>
    internal static int? LoadSavedTdc() => MROToolkit.Hardware.RuntimeCpuTuning.LoadSavedTdc();
    internal static int? LoadSavedEdc() => MROToolkit.Hardware.RuntimeCpuTuning.LoadSavedEdc();

    /// <summary>保存 TDC / EDC。</summary>
    internal static bool SaveCurrentLimits(int? tdcAmps, int? edcAmps) =>
        MROToolkit.Hardware.RuntimeCpuTuning.SaveCurrentLimits(tdcAmps, edcAmps);

    /// <summary>下发持续电流 / 峰值电流上限（A）。</summary>
    internal static CpuTuningResult ApplyTdcLimit(int amps) =>
        MROToolkit.Hardware.RuntimeCpuTuning.Instance.ApplyTdcLimit(amps);
    internal static CpuTuningResult ApplyEdcLimit(int amps) =>
        MROToolkit.Hardware.RuntimeCpuTuning.Instance.ApplyEdcLimit(amps);
}
