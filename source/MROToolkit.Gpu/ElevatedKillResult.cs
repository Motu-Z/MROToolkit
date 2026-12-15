using System.Collections.Generic;

namespace MROToolkit.Gpu;

internal sealed record ElevatedKillResult(bool Success, IReadOnlyList<ElevatedKillTargetResult> Results);
