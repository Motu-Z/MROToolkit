using System;
using MROToolkit.Hardware;

namespace MROToolkit.Contracts;

/// <summary>
/// OpenRevo HID 效果编号（100+）到 LM 内置软件效果的映射。
/// 只做 UI 编号翻译，不改变 KeyboardRgb 的帧协议。
/// </summary>
internal static class HidStreamerEffects
{
    /// <summary>
    /// 界面选项编号转本地模式。
    /// <para> 不再提供 100+ 那套附加选项：它们全部映射到基础列表已有的 0..9，
    /// 属于同一效果的别名，列表里放着只会让人觉得"换了没反应"。编号翻译保留，兼容旧存档。</para>
    /// </summary>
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
            102 => 30,  // Ripple
            103 => 36,  // Quicksand
            104 => 39,  // Current
            105 => 4,   // Wheel
            106 => 29,  // Rainbow
            107 => 8,   // Matrix
            108 => 5,   // Lightning
            109 => 6,   // Flame
            110 => 7,   // Rain
            111 => 2,   // Sparkle
            112 => 42,  // Touch Current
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
    internal const int FirmwareBase = EffectRegistry.FirmwareBase;

    /// <summary>存档/配置只承载可重放的固件灯效；自定义画面（1051）需内存帧，回落默认波浪。</summary>
    internal static int ResolveSavedMode(int mode, bool? perKeyHid = null) =>
        !IsFirmware(mode) || (IsFirmwareAllowed(mode, perKeyHid) && !FirmwareProtocol.IsCustomFrameMode(mode))
            ? mode
            : EffectRegistry.FallbackFirmwareMode;

    /// <summary>存档同用此规则：不写自定义画面（1051），不可用项回落默认波浪。</summary>
    internal static int ResolveArchiveMode(int mode, bool? perKeyHid = null) =>
        IsFirmwareAllowed(mode, perKeyHid) && !FirmwareProtocol.IsCustomFrameMode(mode)
            ? mode
            : EffectRegistry.FallbackFirmwareMode;

    internal static bool IsFirmwareAllowed(int mode, bool? perKeyHid = null)
    {
        if (!IsFirmware(mode)) return false;
        return EffectRegistry.Allows(mode - FirmwareBase, perKeyHid);
    }

    /// <summary>1000+ 均为固件域（含已退役/未知码），不可用项由 IsFirmwareAllowed 拒绝并回落 1003。</summary>
    internal static bool IsFirmware(int mode) => mode >= FirmwareBase;
    internal static bool HasFirmwareDirection(int mode) => EffectRegistry.HasDirection(mode);

    internal static EffectDirectionKind FirmwareDirectionKind(int mode) => EffectRegistry.DirectionOf(mode);

    internal static int DefaultDirection(int mode) => FirmwareDirectionKind(mode) switch
    {
        EffectDirectionKind.Wave4 => 1,
        EffectDirectionKind.Binary => 1,
        _ => 0
    };

    internal static int NormalizeDirection(int mode, int direction) => FirmwareDirectionKind(mode) switch
    {
        EffectDirectionKind.Wave4 => direction is >= 1 and <= 4 ? direction : 1,
        EffectDirectionKind.Binary => direction is 0 or 1 ? direction : 1,
        _ => 0
    };

    internal static int DirectionFromReverse(int mode, bool reverse)
    {
        return FirmwareDirectionKind(mode) switch
        {
            EffectDirectionKind.Wave4 => reverse ? 2 : 1,
            EffectDirectionKind.Binary => reverse ? 0 : 1,
            _ => 0
        };
    }

    /// <summary>速度档 1..10 → 固件 4 档（1..4）；运行实测 sp = 9 - 2×档位。</summary>
    internal static int SpeedLevel(int speed) => Math.Clamp((Math.Clamp(speed, 1, 10) + 2) / 3, 1, 4);

    internal static byte SpeedByte(int speed) => (byte)(9 - 2 * SpeedLevel(speed));

    internal static int SpeedFromByte(int speedByte)
    {
        int level = Math.Clamp((9 - Math.Clamp(speedByte, 1, 10) + 1) / 2, 1, 4);
        return level == 4 ? 10 : level * 3 - 1;
    }

    /// <summary>亮度 0..100 → 固件 0..50（协议记录最大 50）。</summary>
    internal static byte BrightnessByte(int brightness) => (byte)((Math.Clamp(brightness, 0, 100) + 1) / 2);

    internal static int BrightnessFromByte(int brightnessByte) => Math.Clamp(Math.Clamp(brightnessByte, 0, 50) * 2, 0, 100);

    internal static byte[] FirmwareFrame(int mode, int brightness, int speed, int direction,
        bool persist = false)
    {
        if (!IsFirmware(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        int effect = EffectRegistry.SupportsFrame(mode)
            ? mode - FirmwareBase
            : EffectRegistry.FallbackFirmwareMode - FirmwareBase;
        if (effect == FirmwareProtocol.CustomFrameCode)
        {
            // 自定义逐键画面：sp=0、idx=0，亮度 0..50，保存位可选。
            return new byte[] { 0, 8, 2, (byte)effect, 0, BrightnessByte(brightness), 0, 0, (byte)(persist ? 1 : 0) };
        }
        int directionByte = effect switch
        {
            3 or 9 => Math.Clamp(direction, 1, 4),
            4 or 6 or 17 => Math.Clamp(direction, 0, 1),
            _ => 0
        };
        return new byte[] { 0, 8, 2, (byte)effect, SpeedByte(speed),
            BrightnessByte(brightness), 8, (byte)directionByte, (byte)(persist ? 1 : 0) };
    }

    internal static bool HasColor(int localMode) => EffectRegistry.HasColor(localMode);

    /// <summary>多色效果需要七个色槽；单色效果按固件实测填七槽同色。</summary>
    internal static bool IsPalette(int localMode) => EffectRegistry.IsPalette(localMode);

    internal static bool HasSpeed(int localMode) => EffectRegistry.HasSpeed(localMode);
}
