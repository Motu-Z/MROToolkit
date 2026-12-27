using System;

namespace MROToolkit.Gpu;

/// <summary>极客调教显卡页的核心/显存偏移记录，以及显卡调节整体是否处于启用状态。</summary>
public static class GpuTuningConfig
{
    private const string ActiveKey = "gpu_tuning_active";
    private const string CoreKey = "gpu_tuning_core_mhz";
    private const string MemoryKey = "gpu_tuning_mem_mhz";
    private const string StartupModeKey = "gpu_tuning_startup_mode";
    private const string StartOffsetCoreKey = "gpu_tuning_startup_core_mhz";
    private const string StartOffsetMemoryKey = "gpu_tuning_startup_mem_mhz";

    /// <summary>核心/显存偏移超频已保存并启用。</summary>
    public static bool OffsetActive => AppConfig.Is(ActiveKey);

    public static int CoreOffsetMhz => AppConfig.Get(CoreKey, 0);

    public static int MemoryOffsetMhz => AppConfig.Get(MemoryKey, 0);

    /// <summary>显卡核心超频启用（与显卡电压曲线互斥）。</summary>
    public static bool CoreOcActive => OffsetActive && CoreOffsetMhz != 0;

    /// <summary>极客显卡调节中有任一项处于启用状态。</summary>
    public static bool TuningActive => NvapiVfCurve.IsCurveActive || OffsetActive;

    /// <summary>保存核心/显存偏移配置。</summary>
    public static void SaveOffsets(int coreMhz, int memoryMhz, bool active)
    {
        AppConfig.Set(CoreKey, coreMhz);
        AppConfig.Set(MemoryKey, memoryMhz);
        AppConfig.Set(ActiveKey, active ? 1 : 0);
        if (active)
        {
            AppConfig.Set(StartupModeKey, "offset");
            AppConfig.Set(StartOffsetCoreKey, coreMhz);
            AppConfig.Set(StartOffsetMemoryKey, memoryMhz);
        }
        AppConfig.Flush();
    }

    /// <summary>曲线生效时记录显存偏移，核心偏移由曲线接管。</summary>
    public static void SaveCurveMemory(int memoryMhz)
    {
        AppConfig.Set(CoreKey, 0);
        AppConfig.Set(MemoryKey, memoryMhz);
        AppConfig.Set(ActiveKey, memoryMhz != 0 ? 1 : 0);
        AppConfig.Set(StartupModeKey, "curve");
        AppConfig.Flush();
    }

    private static string StartupMode => AppConfig.GetString(StartupModeKey) ?? "";

    public static int StartupCoreOffsetMhz => AppConfig.Get(StartOffsetCoreKey, 0);

    public static int StartupMemoryOffsetMhz => AppConfig.Get(StartOffsetMemoryKey, 0);

    /// <summary>最近一次成功应用的偏移内容是否仍可用。</summary>
    public static bool HasOffsetStartupContent => StartupMode == "offset"
        && (StartupCoreOffsetMhz != 0 || StartupMemoryOffsetMhz != 0);

    public static void ClearStartupContent()
    {
        AppConfig.Remove(StartupModeKey);
        AppConfig.Remove(StartOffsetCoreKey);
        AppConfig.Remove(StartOffsetMemoryKey);
        AppConfig.Flush();
    }
}
