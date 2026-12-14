using MROToolkit.Hardware;

namespace MROToolkit.Desktop.Services;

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
                // 纠偏显式指定单键 RGB 且 HID 控制器在线时，以实际设备为准。
                return perkeyForced && WpfBackend.rgb is { IsConnected: true };
            }
            if (hw == null
                || hw.UsesBaolongda
                || WpfBackend.MachineIsBaolongda
                || hw.WujieSmuApu
                || WpfBackend.MachineIsWujieSmuApu
                || (hw.Capabilities != null && KeyboardFirmwareEffects.IsGcuZoneKeyboardPath(hw.Capabilities.KeyboardType)))
            {
                return false;
            }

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
