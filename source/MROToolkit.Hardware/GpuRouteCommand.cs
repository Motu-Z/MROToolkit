using System.Collections.Generic;

namespace MROToolkit.Hardware;

public sealed record GpuRouteCommand(string Topic, string Action, Dictionary<string, object> Payload, int DelayBeforeMilliseconds);
