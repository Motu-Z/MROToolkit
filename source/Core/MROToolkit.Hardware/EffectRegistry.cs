using System;
using System.Collections.Generic;

namespace MROToolkit.Contracts;

internal enum EffectBackend
{
    Local,
    Firmware
}

/// <summary>配色行为：None=不吃色槽，Single=单槽，Palette7=七色槽+索引 8。</summary>
internal enum EffectColorBehavior
{
    None,
    Single,
    Palette7
}

internal enum EffectGroup
{
    Basic,
    Key,
    Waves,
    Flow,
    Dynamic,
    Firmware
}

internal enum EffectStatus
{
    Verified,
    Disabled,
    Pending
}

internal enum EffectDirectionKind
{
    None,
    Binary,
    Wave4,
    ExtendedWave
}

/// <summary>
/// 效果家族/变体注册表：本地模式（0..23）与固件码（1000+码）的唯一数据源。
/// <para>EditableColor 是界面颜色行兼容标记；Color 是下发/存档实际使用的配色行为。</para>
/// </summary>
internal sealed record EffectVariant(
    string Id,
    string FamilyId,
    EffectGroup Group,
    EffectBackend Backend,
    int Mode,
    int FirmwareCode,
    EffectColorBehavior Color,
    bool EditableColor,
    bool Speed,
    EffectDirectionKind Direction,
    EffectStatus Status,
    bool ExtendedWavesOnly = false,
    bool RequiresFirmware20 = false);

internal static class EffectRegistry
{
    internal const int FirmwareBase = 1000;

    private static readonly EffectVariant[] AllVariants = Build();

    private static readonly Dictionary<int, EffectVariant> ByMode = IndexByMode();
    private static readonly Dictionary<int, EffectVariant> ByFirmwareCode = IndexByFirmwareCode();

    internal static IReadOnlyList<EffectVariant> Variants => AllVariants;

    internal static EffectVariant? Find(int mode)
    {
        if (mode == 13) mode = KeyboardRgbAliases.LegacyRippleMode;
        return ByMode.TryGetValue(mode, out EffectVariant? variant) ? variant : null;
    }

    internal static EffectVariant? FindFirmwareCode(int code) =>
        ByFirmwareCode.TryGetValue(code, out EffectVariant? variant) ? variant : null;

    internal static bool IsFirmwareMode(int mode) => Find(mode)?.Backend == EffectBackend.Firmware;

    internal static bool Allows(int code, bool? supportsExtendedWaves = null)
    {
        EffectVariant? variant = FindFirmwareCode(code);
        if (variant == null || variant.Status != EffectStatus.Verified) return false;
        if (variant.ExtendedWavesOnly && !(supportsExtendedWaves ?? KeyboardFirmwareEffects.SupportsExtendedWaves)) return false;
        return true;
    }

    /// <summary>纯帧构造能力（不看 Status）：供 Frame/协议层使用，旧码仍可构造帧做探测或兼容。</summary>
    internal static bool SupportsFrame(int mode, bool? supportsExtendedWaves = null)
    {
        EffectVariant? variant = Find(mode);
        if (variant == null || variant.Backend != EffectBackend.Firmware) return false;
        if (variant.ExtendedWavesOnly && !(supportsExtendedWaves ?? KeyboardFirmwareEffects.SupportsExtendedWaves)) return false;
        return true;
    }

    internal static EffectColorBehavior ColorOf(int mode) => Find(mode)?.Color ?? EffectColorBehavior.None;

    internal static int FirmwareColorSlots(int mode) => ColorOf(mode) switch
    {
        EffectColorBehavior.Single => 1,
        EffectColorBehavior.Palette7 => 7,
        _ => 0
    };

    internal static bool HasColor(int mode) => Find(mode)?.EditableColor ?? false;

    internal static bool IsPalette(int mode) => ColorOf(mode) == EffectColorBehavior.Palette7;

    internal static bool HasSpeed(int mode) => Find(mode)?.Speed ?? false;

    internal static EffectDirectionKind DirectionOf(int mode) => Find(mode)?.Direction ?? EffectDirectionKind.None;

    internal static bool HasDirection(int mode) => DirectionOf(mode) != EffectDirectionKind.None;

    internal static bool IsVerified(int mode) => Find(mode)?.Status == EffectStatus.Verified;

    internal static int FallbackFirmwareMode => FirmwareBase + 3;

    private static EffectVariant[] Build()
    {
        var list = new List<EffectVariant>
        {
            Local("static", EffectGroup.Basic, 9, EffectColorBehavior.Single, editableColor: true, speed: false),
            Local("breathing", EffectGroup.Basic, 0, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local("random-dot", EffectGroup.Basic, 23, EffectColorBehavior.None, editableColor: false, speed: true),
            Local("reactive", EffectGroup.Key, 3, EffectColorBehavior.Single, editableColor: true, speed: false),
            Local("colorful-ripple", EffectGroup.Key, 10, EffectColorBehavior.None, editableColor: false, speed: false),
            Local("dawn", EffectGroup.Key, 22, EffectColorBehavior.None, editableColor: false, speed: false, status: EffectStatus.Disabled),
            Local("wave", EffectGroup.Waves, 18, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local("flow-rainbow", EffectGroup.Waves, 1, EffectColorBehavior.None, editableColor: false, speed: true),
            Local("smooth-sine", EffectGroup.Waves, 15, EffectColorBehavior.None, editableColor: false, speed: true, status: EffectStatus.Disabled),
            Local("smooth-interlace", EffectGroup.Waves, 16, EffectColorBehavior.None, editableColor: false, speed: true, status: EffectStatus.Disabled),
            Local("smooth-diagonal", EffectGroup.Waves, 17, EffectColorBehavior.None, editableColor: false, speed: true, status: EffectStatus.Disabled),
            Local("mix", EffectGroup.Waves, 12, EffectColorBehavior.None, editableColor: false, speed: true, status: EffectStatus.Disabled),
            Local("thinking", EffectGroup.Waves, 14, EffectColorBehavior.None, editableColor: false, speed: true, status: EffectStatus.Disabled),
            Local("rainbow-wheel", EffectGroup.Waves, 4, EffectColorBehavior.None, editableColor: false, speed: true),
            Local("ripple", EffectGroup.Waves, 19, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local("marquee", EffectGroup.Flow, 20, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local("raindrop", EffectGroup.Flow, 7, EffectColorBehavior.None, editableColor: false, speed: true),
            Local("aurora", EffectGroup.Flow, 21, EffectColorBehavior.None, editableColor: false, speed: true),
            Local("blink", EffectGroup.Dynamic, 2, EffectColorBehavior.None, editableColor: false, speed: true, status: EffectStatus.Disabled),
            Local("lightning", EffectGroup.Dynamic, 5, EffectColorBehavior.None, editableColor: false, speed: true),
            Local("flame", EffectGroup.Dynamic, 6, EffectColorBehavior.None, editableColor: false, speed: true),
            Local("matrix", EffectGroup.Dynamic, 8, EffectColorBehavior.None, editableColor: false, speed: true),
            Local("audio-reactive", EffectGroup.Dynamic, 11, EffectColorBehavior.None, editableColor: false, speed: false),

            Firmware("static", 1, EffectColorBehavior.Single, editableColor: true, speed: false),
            Firmware("breathing", 2, EffectColorBehavior.Single, editableColor: true, speed: true),
            Firmware("wave", 3, EffectColorBehavior.Palette7, editableColor: true, speed: true, direction: EffectDirectionKind.Wave4),
            Firmware("random-dot", 4, EffectColorBehavior.Single, editableColor: true, speed: false, direction: EffectDirectionKind.Binary),
            Firmware("flow-rainbow", 5, EffectColorBehavior.None, editableColor: false, speed: true),
            Firmware("ripple", 6, EffectColorBehavior.Single, editableColor: true, speed: true, direction: EffectDirectionKind.Binary),
            Firmware("dawn", 7, EffectColorBehavior.Single, editableColor: true, speed: true, status: EffectStatus.Disabled),
            Firmware("marquee", 9, EffectColorBehavior.Palette7, editableColor: true, speed: true, direction: EffectDirectionKind.Wave4),
            Firmware("raindrop", 10, EffectColorBehavior.Single, editableColor: true, speed: true),
            Firmware("aurora", 14, EffectColorBehavior.Palette7, editableColor: false, speed: true),
            Firmware("spark", 17, EffectColorBehavior.Single, editableColor: true, speed: true, direction: EffectDirectionKind.Binary),
            Firmware("blink", 18, EffectColorBehavior.Single, editableColor: true, speed: true, status: EffectStatus.Disabled),
            Firmware("mix", 19, EffectColorBehavior.Single, editableColor: true, speed: true, status: EffectStatus.Disabled),
            Firmware("gaming", 21, EffectColorBehavior.Palette7, editableColor: false, speed: false),
            Firmware("ripple-o", 22, EffectColorBehavior.Single, editableColor: true, speed: true, status: EffectStatus.Disabled),
            Firmware("thinking", 33, EffectColorBehavior.Single, editableColor: true, speed: true, status: EffectStatus.Disabled),
            Firmware("colorful-wave", 52, EffectColorBehavior.None, editableColor: false, speed: true, status: EffectStatus.Disabled, requiresFirmware20: true),
            Firmware("smooth-sine", 163, EffectColorBehavior.None, editableColor: false, speed: true, direction: EffectDirectionKind.ExtendedWave, status: EffectStatus.Disabled, extendedWavesOnly: true),
            Firmware("smooth-interlace", 164, EffectColorBehavior.None, editableColor: false, speed: true, direction: EffectDirectionKind.ExtendedWave, status: EffectStatus.Disabled, extendedWavesOnly: true),
            Firmware("smooth-diagonal", 165, EffectColorBehavior.None, editableColor: false, speed: true, direction: EffectDirectionKind.ExtendedWave, status: EffectStatus.Disabled, extendedWavesOnly: true)
        };
        return list.ToArray();
    }

    private static EffectVariant Local(string family, EffectGroup group, int mode, EffectColorBehavior color,
        bool editableColor, bool speed, EffectStatus status = EffectStatus.Verified) =>
        new("local:" + mode, family, group, EffectBackend.Local, mode, 0, color, editableColor, speed, EffectDirectionKind.None, status);

    private static EffectVariant Firmware(string family, int code, EffectColorBehavior color, bool editableColor,
        bool speed, EffectDirectionKind direction = EffectDirectionKind.None, EffectStatus status = EffectStatus.Verified,
        bool extendedWavesOnly = false, bool requiresFirmware20 = false) =>
        new("fw:" + code, family, EffectGroup.Firmware, EffectBackend.Firmware, FirmwareBase + code, code,
            color, editableColor, speed, direction, status, extendedWavesOnly, requiresFirmware20);

    private static Dictionary<int, EffectVariant> IndexByMode()
    {
        var map = new Dictionary<int, EffectVariant>(AllVariants.Length);
        foreach (EffectVariant variant in AllVariants)
        {
            map.Add(variant.Mode, variant);
        }
        return map;
    }

    private static Dictionary<int, EffectVariant> IndexByFirmwareCode()
    {
        var map = new Dictionary<int, EffectVariant>();
        foreach (EffectVariant variant in AllVariants)
        {
            if (variant.Backend == EffectBackend.Firmware)
            {
                map.Add(variant.FirmwareCode, variant);
            }
        }
        return map;
    }
}

internal static class KeyboardRgbAliases
{
    internal const int LegacyRippleMode = 19;
}
