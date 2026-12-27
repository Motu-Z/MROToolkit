using System.Collections.Generic;
using System.Linq;
using MROToolkit.Hardware;
using MROToolkit.Mode;

namespace MROToolkit.Desktop.Services;

/// <summary>极客调教「电源计划调节」用的策略值（AC/DC 各一份，null = 本机不支持或读取失败）。</summary>
internal sealed record PowerPolicyValues(
    int? Epp,
    int? BoostMode,
    int? MaxProcessorState,
    int? MinProcessorState,
    int? CoolingPolicy,
    int? CoreParkingMin,
    int? Aspm,
    int? IdleDisable,
    int? MaxProcessorFreqMhz)
{
    internal static readonly PowerPolicyValues Empty = new(null, null, null, null, null, null, null, null, null);
}

/// <summary>极客调教「电源计划调节」的服务门面：界面只提交方案、参数与模式绑定，Windows 接口留在后端。</summary>
internal static class PowerPlanTuningService
{
    internal static List<(string Guid, string Name)> Schemes() => WpfBackend.WinPowerPlanPlans();

    internal static string ActiveScheme() => WpfBackend.WinPowerPlanActive();

    internal static bool SetActiveScheme(string guid) => WpfBackend.WinPowerPlanSetActive(guid);

    internal static PowerPolicyValues Read(string schemeGuid, bool ac)
    {
        WinPowerPolicyValues values = WinPowerPolicy.Read(schemeGuid, ac);
        return new PowerPolicyValues(
            values.Epp,
            values.BoostMode,
            values.MaxProcessorState,
            values.MinProcessorState,
            values.CoolingPolicy,
            values.CoreParkingMin,
            values.Aspm,
            values.IdleDisable,
            values.MaxProcessorFreqMhz);
    }

    internal static bool Write(string schemeGuid, bool ac, PowerPolicyValues values, out string error)
    {
        WinPowerPolicyValues payload = new(
            values.Epp,
            values.BoostMode,
            values.MaxProcessorState,
            values.MinProcessorState,
            values.CoolingPolicy,
            values.CoreParkingMin,
            values.Aspm,
            values.IdleDisable,
            values.MaxProcessorFreqMhz);
        return WinPowerPolicy.Write(schemeGuid, ac, payload, out error);
    }

    internal static bool HasBattery() => WinPowerPolicy.HasBattery();

    internal static bool IsOnAc() => WinPowerPolicy.IsOnAc();

    internal static int? Overlay() => WinPowerPolicy.GetOverlayIndex();

    internal static bool SetOverlay(int index) => WinPowerPolicy.SetOverlayIndex(index);

    internal static int? ConfiguredOverlay(bool ac) => WinPowerPolicy.GetConfiguredOverlayIndex(ac);

    internal static bool SetConfiguredOverlay(bool ac, int index) =>
        WinPowerPolicy.SetConfiguredOverlayIndex(ac, index);

    internal static IReadOnlyList<(string Name, int Value)> BoostModes() =>
        WinPowerPlan.BoostModes.Select(mode => (mode.Name, mode.Value)).ToArray();

    internal static IReadOnlyList<(string Id, string Name)> Modes()
    {
        MechrevoHw? hw = WpfBackend.HwOrProgram;
        bool twoMode = PerfModeCapabilities.UsesTwoPerformanceModes(hw);
        bool filterBuiltIns = PerfModeCapabilities.IsEmdoorTwoMode(hw) || PerfModeCapabilities.IsNucUmi(hw);
        bool silentTurbo = !twoMode && (hw == null || MechrevoService.CanSwitchTurboSubMode(hw));
        return ModeSettings.Modes
            .Where(mode => mode.IsCustom || (filterBuiltIns
                ? PerfModeCapabilities.IsOffered(mode, hw)
                : mode.Kind switch
                {
                    PerfModeKind.Silent => !twoMode,
                    PerfModeKind.SilentTurbo => silentTurbo,
                    _ => true
                }))
            .Select(mode => (mode.Id, PerfModeText.Name(mode)))
            .ToArray();
    }

    internal static string? BoundPlan(string modeId) => PerfModeStore.GetBoundPowerPlan(modeId);

    internal static bool BindPlan(string modeId, string guid) => PerfModeStore.SetBoundPowerPlan(modeId, guid);

    internal static bool UnbindPlan(string modeId) => PerfModeStore.SetBoundPowerPlan(modeId, null);
}
