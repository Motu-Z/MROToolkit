// 用途：老机型 MICommonInterface（见 LegacyMifsWmi）读回的性能档快照 —— 档位 + 单调递增版本号。
//  由 MechrevoHw.RefreshLegacyModeAsync 消费。

namespace MROToolkit.Hardware;

internal readonly record struct LegacyMifsSnapshot(int OperatingMode, long Version);
