using System;

namespace MROToolkit.Contracts;

/// <summary>
/// OpenRevo HID 效果编号（100+）到 LM 内置软件效果的映射。
/// 只做 UI 编号翻译，不改变 KeyboardRgb 的帧协议。
/// </summary>
internal static class HidStreamerEffects
{

    internal static int ToLocalModeFromSelection(int effect)
        => effect >= 100 ? ToLocalMode(effect) : effect;

    /// <summary>把 OpenRevo/硬件效果编号转成 KeyboardRgb 的 0..9 本地模式。</summary>
    internal static int ToLocalMode(int effect)
    {
        return effect switch
        {
            // OpenRevo BetterRGB streamer 100+
            100 => 0,   // Breath
            101 => 1,   // Wave
            102 => 3,   // Ripple → 按键扩散
            103 => 1,   // Quicksand → 波浪
            104 => 3,   // Current → 扩散
            105 => 4,   // Wheel
            106 => 4,   // Rainbow → Wheel
            107 => 8,   // Matrix
            108 => 5,   // Lightning
            109 => 6,   // Flame
            110 => 7,   // Rain
            111 => 2,   // Sparkle
            112 => 3,   // Touch Current → 扩散
            113 => 9,   // Static

            // OpenRevo 硬件 MCU 1..21
            1 => 9,     // 单色常亮
            2 => 0,     // 呼吸
            3 => 1,     // 波浪
            4 => 3,     // 按键微光
            5 => 4,     // 彩虹相环
            6 => 3,     // 涟漪
            7 => 2,     // 闪烁
            9 => 1,     // 跑马 → 波浪
            10 => 7,    // 雨滴
            12 => 3,    // 闪烁跳变
            13 => 4,    // 混合流光
            14 => 1,    // 极光 → 波浪
            17 => 2,    // 烟花 → 星光
            20 => 4,    // 彩虹呼吸 → 色轮
            21 => 3,    // 电竞高亮 → 按键微光
            _ => effect
        };
    }

    // 分离本地帧模式、旧存档别名和直接播放的固件模式。
    internal const int FirmwareBase = 1000;
    private static readonly (string Id, int Code)[] Firmware =
    {
        ("Single", 1), ("Breathing", 2), ("Wave", 3), ("Reactive", 4), ("Rainbow", 5),
        ("Ripple", 6), ("Raindrop", 10), ("Marquee", 9), ("Spark", 17), ("Aurora", 14),
        ("Gaming", 21), ("Dawn", 7), ("Flash", 18), ("Mix", 19), ("RippleO", 22),
        ("Thinking", 33), ("Sine", 163), ("Interlace", 164), ("Diagonal", 165), ("ColorfulWave", 52)
    };

    /// <summary>灯效下拉里保留的固件效果：只有关掉程序还想让灯自己动时才用，其余走本机渲染。</summary>
    private static readonly int[] FirmwareMenu = { 3, 6, 7, 9, 14 };

    internal static System.Collections.Generic.IEnumerable<(int Mode, string Name)> FirmwareOptions(byte? version)
    {
        foreach (var item in Firmware)
        {
            if (Array.IndexOf(FirmwareMenu, item.Code) < 0) continue;
            if (!KeyboardFirmwareEffects.AllowsEffect(item.Code)) continue;
            yield return (FirmwareBase + item.Code, Array.Find(KeyboardFirmwareEffects.All, e => e.Id == item.Id).Label + "（固件）");
        }
    }

    internal static int ResolveSavedMode(int mode, bool? supportsExtendedWaves = null) =>
        KeyboardFirmwareEffects.AllowsEffect(mode - FirmwareBase, supportsExtendedWaves) ? mode : FirmwareBase + 3;

    internal static bool IsFirmware(int mode) => Array.Exists(Firmware, item => FirmwareBase + item.Code == mode);
    internal static bool HasFirmwareDirection(int mode) => mode - FirmwareBase is 3 or 9 or 163 or 165;

    internal static byte[] FirmwareFrame(int mode, byte? version, int brightness, int speed, bool reverse, bool? supportsExtendedWaves = null)
    {
        if (!IsFirmware(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        int effect = ResolveSavedMode(mode, supportsExtendedWaves) - FirmwareBase;
        int direction = effect switch
        {
            163 => reverse ? 0x11 : 0x10,
            164 => 0x13,
            165 => reverse ? 0x20 : 0x21,
            3 or 9 => reverse ? 2 : 1,
            _ => 0
        };
        int index = IsPalette(mode) ? 8 : HasColor(mode) ? 1 : 0;
        if (effect == 52)
        {
            if (version != 0x20) throw new InvalidOperationException("当前键盘固件不支持多彩波浪");
            effect = 34;
            index = 7;
        }
        if (effect is 163 or 164 or 165) effect = 3;
        return new byte[] { 0, 8, 2, (byte)effect, (byte)(11 - Math.Clamp(speed, 1, 10)),
            (byte)Math.Clamp(brightness, 0, 100), (byte)index, (byte)direction, 0 };
    }

    internal static bool HasColor(int localMode) => IsFirmware(localMode)
        ? localMode - FirmwareBase is not (5 or 14 or 21 or 52 or 163 or 164 or 165) : localMode is 0 or 3 or 9 or 13 or 18 or 19 or 20;

    /// <summary>多色效果需要七个色槽 + 色索引 8；单槽会被固件当成单色而压成同一画面。</summary>
    internal static bool IsPalette(int localMode) => IsFirmware(localMode)
        && localMode - FirmwareBase is 14 or 21;

    internal static bool HasSpeed(int localMode) => IsFirmware(localMode)
        ? localMode - FirmwareBase is not (1 or 4 or 21)
        : localMode is 0 or 1 or 2 or 4 or 5 or 6 or 7 or 8 or 12 or 13 or 14 or 15 or 16 or 17 or 18 or 19 or 20 or 21;
}
