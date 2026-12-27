namespace MROToolkit.Contracts;

// TDC（持续电流）/ EDC（峰值电流）能力与只读回读结果。
// 只由 Probe 读取一次；写入走独立的 SMU 命令。
internal sealed record CpuCurrentLimitsProbe(
    bool Supported,
    bool Writable,
    decimal? TdcAmps,
    decimal? EdcAmps,
    decimal Minimum,
    decimal Maximum,
    string Detail);
