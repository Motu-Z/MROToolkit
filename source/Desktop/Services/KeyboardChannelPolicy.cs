using MROToolkit.Hardware;

namespace MROToolkit.Desktop.Services;

/// <summary>
/// 键盘灯「走 HID 单键帧流」还是「走后端固件/EC 通道」的判据。
/// <para>⚠️ 原先这段判断写在窗口里（<c>OriginalStyleWindow.IsHidKeyboard</c>），属于
/// UI 直连硬件；收口到服务层后窗口只做一次转发，判据只有这一处。</para>
/// <para>⭐ 判据顺序：EC 模式以实际探测为准 → 宝龙达/无界 APU/GCU 分区键盘一律非 HID →
/// HID 不可用或亮度未生效时回落 GCU 固件面板 → 其余按 HID 单键处理。</para>
/// </summary>
internal static class KeyboardChannelPolicy
{
    // 此板的 GCU 键盘电源命令会联动灯带。已选中 HID 通道时，仅由 HID 控制键盘电源。
    internal static bool UsesIndependentHidPower() => UsesIndependentHidPower(BoardWhitelist.ReadBoardProduct());

    internal static bool UsesIndependentHidPower(string? board) =>
        string.Equals(board, "GM6IX8B", StringComparison.OrdinalIgnoreCase);

    internal static bool IsIndependentHidKeyboard(MechrevoHw? hw)
    {
        if (!UsesIndependentHidPower()) return false;
        string kind = (MROToolkit.AppConfig.GetString("kbd_kind_override") ?? "auto").Trim();
        if (!kind.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            return kind.Equals("perkey", StringComparison.OrdinalIgnoreCase);
        }
        // 保存的单键模式、已连接的 HID 或 ITE 状态均可确定通道；不等 GCU 分区能力回报。
        return WpfBackend.rgb is { IsConnected: true }
            || string.Equals(hw?.KeyboardSolution, "ITE", StringComparison.OrdinalIgnoreCase)
            || (LightingSettingsStore.TryLoad(LightingTopics.Keyboard, out var saved)
                && saved.Effect?.StartsWith("hid:", StringComparison.OrdinalIgnoreCase) == true);
    }

    /// <summary>HID 单键和四分区使用 LM 空闲计时，灯效控制仍按各自的通道下发。</summary>
    internal static bool UsesLmIdleTimer(MechrevoHw hw)
    {
        if (hw.UsesIp3Wmi || hw.UsesBaolongda || hw.WujieSmuApu)
        {
            return false;
        }

        string forcedKind = EcKeyboardLight.ForcedKindName;
        if (forcedKind is "white" or "single")
        {
            return false;
        }
        if (forcedKind == "four")
        {
            return hw.SupportsKeyboard;
        }
        if (forcedKind == "auto" && KeyboardFirmwareEffects.IsFourZoneRgb(hw.Capabilities.KeyboardType))
        {
            return true;
        }

        return IsIndependentHidKeyboard(hw)
            || (WpfBackend.rgb is { IsConnected: true } && IsHidKeyboard(hw));
    }

    internal static bool IsHidKeyboard(MechrevoHw? hw)
    {
        try
        {
            if (hw?.IsIp3Mold == true) return false;
            if (IsIndependentHidKeyboard(hw)) return true;

            bool perkeyForced = string.Equals(
                (MROToolkit.AppConfig.GetString("kbd_kind_override") ?? "auto").Trim().ToLowerInvariant(),
                "perkey",
                StringComparison.Ordinal);

            if (GcuEcKeyboard.Active)
            {
                // EC 模式：以实际探测为准，不用注册表 KeyboardType / GCU 回退策略。
                if (GcuEcKeyboard.IsHid)
                {
                    return true;
                }
                // 纠偏显式指定单键 RGB 且 HID 控制器在线时，以实际设备为准；
                // EC 位同样会把单键键盘报成单区，只要枚举到 048D 逐键接口就按 HID 走。
                return (perkeyForced && WpfBackend.rgb is { IsConnected: true })
                    || KeyboardRgb.HasPerKeyHidDevice();
            }
            if (hw == null
                || hw.UsesBaolongda
                || WpfBackend.MachineIsBaolongda
                || hw.WujieSmuApu
                || WpfBackend.MachineIsWujieSmuApu
                || (hw.Capabilities != null && KeyboardFirmwareEffects.IsGcuZoneKeyboardPath(hw.Capabilities.KeyboardType)))
            {
                // 能力位会把单键 HID 报成单区（GM6PX0X、GM6IX8B 一类机型）。只要真的枚举到
                // 逐键 HID 键盘接口，就按 HID 单键处理，不再信能力位。
                return WpfBackend.rgb is { IsConnected: true } || KeyboardRgb.HasPerKeyHidDevice();
            }
            // 用户纠偏优先：显式指定为单键 RGB 且控制器在线时，不再被后面的回落策略拦回。
            // 只认 perkey —— single/four 是固件分区键盘，不走 HID 单键帧流。
            if (perkeyForced && WpfBackend.rgb is { IsConnected: true })
            {
                return true;
            }
            if (WpfBackend.MachineIsNucUmiFamily)
            {
                // 已知的单键类型需要先选中 HID 通道，才能启动控制器连接。
                return KeyboardFirmwareEffects.IsKnownItePerKey(hw.Capabilities?.KeyboardType ?? 0)
                    || WpfBackend.rgb?.IsConnected == true;
            }
            // 与原版 ShouldUseGcuKeyboardFallback 一致：HID 不可用/亮度未生效时回 GCU 固件面板。
            KeyboardRgb? rgb = WpfBackend.rgb;
            if (rgb != null
                && KeyboardLightPathPolicy.ShouldUseGcuKeyboardFallback(
                    rgb.ControllerAvailability,
                    rgb.IsConnected,
                    WpfBackend.Service != null && hw.IsConnected,
                    hidBrightnessTookEffect: true))
            {
                return false;
            }
            return true;
        }
        catch
        {
            // 能力读取异常 ⇒ 按「非 HID」处理，不伪造 HID 能力。
            return false;
        }
    }
}
