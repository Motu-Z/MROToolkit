using System;

namespace MROToolkit.Gpu;

internal sealed record ElevatedKillTarget(int ProcessId, string ProcessName, DateTime StartedAtUtc);
