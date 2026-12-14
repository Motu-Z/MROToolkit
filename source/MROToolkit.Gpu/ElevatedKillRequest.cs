using System.Collections.Generic;

namespace MROToolkit.Gpu;

internal sealed record ElevatedKillRequest(string Token, IReadOnlyList<ElevatedKillTarget> Targets);
