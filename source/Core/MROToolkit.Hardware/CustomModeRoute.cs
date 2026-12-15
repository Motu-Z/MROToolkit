using System;

namespace MROToolkit.Hardware;

internal static class CustomModeRoute
{
    internal const string Feature = "customMode";

    /// <summary>声明表里写明的通道名（小写）；未声明返回空串。</summary>
    internal static string Declared
    {
        get
        {
            string channel = DeclarationRuntime.ChannelOf(Feature);
            return (channel ?? string.Empty).Trim().ToLowerInvariant();
        }
    }

    /// <summary>声明表写死没有自定义档 ⇒ 切自定义档如实失败。</summary>
    internal static bool DeclaredNone => string.Equals(Declared, "none", StringComparison.Ordinal);

    /// <summary>声明自定义档的功耗走 SMU（宝龙达 30 系 / T14，无界与星耀 APU）。</summary>
    internal static bool DeclaredSmu => string.Equals(Declared, "smu", StringComparison.Ordinal);

    /// <summary>自定义档由固件档位承担（EC 档位 / GCU 固件槽 / 同方通用路子）⇒ 不短路，交给原路径。</summary>
    internal static bool DeclaredFirmwareSlot
    {
        get
        {
            string channel = Declared;
            return channel == "ec"
                || channel == "tongfang"
                || channel == "default"
                || channel == "firmware-slot"
                || channel == "firmware"
                || channel == "gcu"
                || channel == "mqtt";
        }
    }

    internal static bool DeclaredLocalOnly
    {
        get
        {
            string channel = Declared;
            return channel.Length > 0 && !DeclaredNone && !DeclaredFirmwareSlot;
        }
    }
}
