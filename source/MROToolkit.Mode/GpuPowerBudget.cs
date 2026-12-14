using System;

namespace MROToolkit.Mode;

internal readonly record struct GpuPowerBudget(int BaseWatts, int MaxWatts)
{
    internal int MaxDbWatts => MaxWatts - BaseWatts;

    internal int ClampGpu(int watts) => Math.Clamp(watts, BaseWatts, MaxWatts);

    internal int DbForGpu(int watts) => MaxWatts - ClampGpu(watts);

    internal int GpuForDb(int watts) => MaxWatts - Math.Clamp(watts, 0, MaxDbWatts);

    internal (int GpuWatts, int DbWatts) Resolve(int? gpuWatts, int? dbWatts, bool dbOn)
    {
        int gpu = ClampGpu(gpuWatts ?? GpuForDb(dbWatts ?? MaxDbWatts));
        int remaining = DbForGpu(gpu);
        return (gpu, dbOn ? Math.Clamp(dbWatts ?? remaining, 0, remaining) : 0);
    }
}
