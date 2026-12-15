using System.Collections.Generic;

namespace MROToolkit.Contracts;

/// <summary>已退役本地 mode 的回落表；只读映射，不回写 rgb.cfg。</summary>
internal static class LegacyModeMap
{
    internal const int DefaultLocalMode = 9;

    private static readonly Dictionary<int, int> Redirects = new()
    {
        [12] = 18,
        [13] = 19,
        [14] = 18,
        [15] = 26,
        [16] = 26,
        [17] = 26,
        [22] = 28
    };

    internal static IReadOnlyDictionary<int, int> Entries => Redirects;

    internal static int Direct(int mode) => Redirects.TryGetValue(mode, out int next) ? next : mode;

    internal static int Resolve(int mode)
    {
        if (!Redirects.TryGetValue(mode, out int target)) return mode;
        for (int i = 0; i < 8 && Redirects.TryGetValue(target, out int next); i++) target = next;
        if (EffectRegistry.IsVerified(target)) return target;
        return EffectRegistry.IsVerified(DefaultLocalMode) ? DefaultLocalMode : target;
    }
}
