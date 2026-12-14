using System.Collections.Generic;

namespace MROToolkit.Hardware;

public sealed record FanTableGrouping(string Id, IReadOnlyList<string> Keys, IReadOnlyList<string> Models);
