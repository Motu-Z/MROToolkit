using System;
using System.Globalization;
using System.Text.RegularExpressions;
using MROToolkit;
using MROToolkit.Gpu;
using MROToolkit.Hardware;
using MROToolkit.Mode;

namespace MROToolkit.Desktop.Services;

/// <summary>自定义/性能模式的可见性判定（与旧 UI 等价）。</summary>
internal static class PerfModeCapabilities
{
    internal static bool IsOffered(PerfModeDefinition mode, MechrevoHw? hw)
    {
        if (MROToolkit.Desktop.Services.WpfBackend.UiAuditMode || hw == null)
        {
            return true;
        }
        if (IsEmdoorTwoMode(hw))
        {
            return mode.Kind is PerfModeKind.Balanced or PerfModeKind.Turbo or PerfModeKind.Custom;
        }
        if (IsGen40Plus(hw) && mode.Kind != PerfModeKind.Custom)
        {
            return false;
        }
        return mode.Kind switch
        {
            PerfModeKind.SilentTurbo => hw.Capabilities.SilentTurboAvailability == FeatureAvailability.Supported,
            PerfModeKind.Turbo => hw.Capabilities.TurboMode
                || (hw.FanStatusSeen && hw.DgpuGeneration != DgpuGenerationKind.Gen30),
            _ => true
        };
    }

    /// <summary>无界 LNL 亿道 EWMI：仅平衡/狂暴两档，静音/静音狂暴不提供。</summary>
    internal static bool IsEmdoorTwoMode(MechrevoHw? hw)
    {
        if (hw?.IsEmdoorEwmiMachine == true || hw?.UsesEmdoorEwmi == true)
        {
            return true;
        }
        MachineIdentity identity = BackendRouter.CurrentIdentity;
        return identity.WujieLnlFamily && identity.EmdoorEwmiFamily;
    }

    /// <summary>两档机型判据（星耀 AMD 两档 + 亿道 EWMI 两档）。</summary>
    internal static bool UsesTwoPerformanceModes(MechrevoHw? hw) =>
        MROToolkit.Mode.PerfModeCapabilities.UsesTwoVisualModes(hw) || IsEmdoorTwoMode(hw);

    internal static bool IsGen40Plus(MechrevoHw? hw)
    {
        try
        {
            string? generation = AppConfig.GetString("dgpu_generation", null);
            if (!string.IsNullOrWhiteSpace(generation))
            {
                Match genMatch = Regex.Match(generation, @"(\d{2})", RegexOptions.IgnoreCase);
                if (genMatch.Success
                    && int.TryParse(genMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int gen)
                    && gen >= 40)
                {
                    return true;
                }
            }
            if (hw != null && (hw.DgpuGeneration == DgpuGenerationKind.Gen40 || hw.DgpuGeneration == DgpuGenerationKind.Gen50))
            {
                return true;
            }
            DgpuGenerationKind detected = GpuGenerationProvider.Current().Generation;
            return detected == DgpuGenerationKind.Gen40 || detected == DgpuGenerationKind.Gen50;
        }
        catch (Exception ex)
        {
            Logger.WriteLine("GPU generation detection failed: " + ex.Message);
        }
        return false;
    }
}
