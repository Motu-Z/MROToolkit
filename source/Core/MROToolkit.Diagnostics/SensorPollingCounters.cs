using System;
using System.Threading;

namespace MROToolkit.Diagnostics;

internal enum SensorPollingMetric
{
    PumpRounds,
    PumpBusySkips,
    PumpRecentSampleSkips,
    RequestedRounds,
    LhmRounds,
    LhmRateLimitSkips,
    LhmDeviceUpdates,
    NvidiaSmiQueryRounds,
    DisplaySnapshotReads
}

internal static class SensorPollingCounters
{
    private static readonly SensorPollingMetric[] Metrics = Enum.GetValues<SensorPollingMetric>();
    private static readonly long[] Counts = new long[Metrics.Length];

    internal static void Increment(SensorPollingMetric metric) => Interlocked.Increment(ref Counts[(int)metric]);

    internal static long[] Read()
    {
        var snapshot = new long[Counts.Length];
        for (int i = 0; i < Counts.Length; i++)
        {
            snapshot[i] = Interlocked.Read(ref Counts[i]);
        }
        return snapshot;
    }

    internal static string FormatDelta(long[] previous, long[] current)
    {
        var fields = new string[Metrics.Length];
        for (int i = 0; i < Metrics.Length; i++)
        {
            fields[i] = $"{Metrics[i]}={current[i] - previous[i]}";
        }
        return string.Join(" ", fields);
    }
}
