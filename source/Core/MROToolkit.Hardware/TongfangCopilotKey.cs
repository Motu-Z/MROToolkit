using System;
using System.Text.RegularExpressions;
using MROToolkit.Gpu;

namespace MROToolkit.Hardware;

/// <summary>Copilot 键锁的适用机型判定。</summary>
internal static class TongfangCopilotKey
{
    private static readonly Regex LegacyWujieXCpu = new(
        @"\b[78]\d{3}[A-Z]*\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool IsSupported() => IsSupported(BackendRouter.CurrentIdentity);

    internal static bool IsSupported(MachineIdentity identity, string? cpuName = null)
    {
        if (identity.IsIntelNuc || identity.IsUmi)
            return false;
        if (identity.Xingyao14Family || identity.Xingyao15Family
            || identity.BaolongdaWhitelisted || identity.BaolongdaT14Family
            || identity.WujieIp3 || identity.WujieBld
            || identity.WujieLnlFamily || identity.EmdoorEwmiFamily)
            return false;
        if (identity.WujieXSeries)
            return !IsExcludedWujieXCpu(cpuName ?? ReadCpuName());
        if (!identity.TongfangFamily)
            return false;
        return string.Equals(identity.GpuGeneration, nameof(DgpuGenerationKind.Gen50), StringComparison.Ordinal);
    }

    internal static bool IsExcludedWujieXCpu(string? cpuName)
    {
        if (string.IsNullOrWhiteSpace(cpuName))
            return true;
        return LegacyWujieXCpu.IsMatch(cpuName!);
    }

    private static string ReadCpuName()
    {
        try
        {
            return PawnIO.CpuInfo.Name ?? "";
        }
        catch
        {
            return "";
        }
    }
}
