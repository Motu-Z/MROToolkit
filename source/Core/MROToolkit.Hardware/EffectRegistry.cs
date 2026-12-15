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

internal static class EffectFamilies
{
    internal const string Basic = "basic";
    internal const string Flow = "flow";
    internal const string Key = "key";
    internal const string Dynamic = "dynamic";
    internal const string Ambient = "ambient";
    internal const string Firmware = "firmware";
    internal const string Custom = "custom";
}

/// <summary>
/// 效果注册表：本地模式（0..23）与固件码（1000+码）的唯一数据源。
/// <para>FamilyId/EffectId/StyleId 是界面条目与样式归属；SchemaId 是参数表键。</para>
/// </summary>
internal sealed record EffectVariant(
    string Id,
    string FamilyId,
    string EffectId,
    string StyleId,
    string SchemaId,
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
        if (mode == 13) mode = LegacyModeMap.Direct(mode);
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
            Local(EffectFamilies.Basic, "static", "solid", EffectGroup.Basic, 9, EffectColorBehavior.Single, editableColor: true, speed: false),
            Local(EffectFamilies.Basic, "breathing", "single", EffectGroup.Basic, 0, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Dynamic, "blink", "random-dot", EffectGroup.Basic, 23, EffectColorBehavior.None, editableColor: false, speed: true),
            Local(EffectFamilies.Key, "reactive", "light-up", EffectGroup.Key, 3, EffectColorBehavior.Single, editableColor: true, speed: false),
            Local(EffectFamilies.Key, "ripple", "key-ring", EffectGroup.Key, 10, EffectColorBehavior.None, editableColor: false, speed: false),
            Local(EffectFamilies.Flow, "wave", "single", EffectGroup.Waves, 18, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Flow, "wave", "angle-rainbow", EffectGroup.Waves, 1, EffectColorBehavior.None, editableColor: false, speed: true),
            Local(EffectFamilies.Flow, "rainbow", "center-k", EffectGroup.Waves, 4, EffectColorBehavior.None, editableColor: false, speed: true),
            Local(EffectFamilies.Key, "ripple", "continuous", EffectGroup.Waves, 19, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Flow, "marquee", "comet-tail", EffectGroup.Flow, 20, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Dynamic, "raindrop", "basic", EffectGroup.Flow, 7, EffectColorBehavior.None, editableColor: false, speed: true),
            Local(EffectFamilies.Flow, "wave", "aurora", EffectGroup.Flow, 21, EffectColorBehavior.None, editableColor: false, speed: true),
            Local(EffectFamilies.Dynamic, "blink", "particles", EffectGroup.Dynamic, 2, EffectColorBehavior.None, editableColor: false, speed: true),
            Local(EffectFamilies.Dynamic, "lightning", "basic", EffectGroup.Dynamic, 5, EffectColorBehavior.None, editableColor: false, speed: true),
            Local(EffectFamilies.Dynamic, "flame", "basic", EffectGroup.Dynamic, 6, EffectColorBehavior.None, editableColor: false, speed: true),
            Local(EffectFamilies.Dynamic, "matrix", "auto", EffectGroup.Dynamic, 8, EffectColorBehavior.None, editableColor: false, speed: true),
            Local(EffectFamilies.Ambient, "audio", "realtime", EffectGroup.Dynamic, 11, EffectColorBehavior.None, editableColor: false, speed: false),
            Local(EffectFamilies.Flow, "rainbow", "uniform", EffectGroup.Waves, 29, EffectColorBehavior.None, editableColor: false, speed: true),
            Local(EffectFamilies.Key, "ripple", "touch", EffectGroup.Key, 30, EffectColorBehavior.None, editableColor: true, speed: true),
            Local(EffectFamilies.Flow, "quicksand", "basic", EffectGroup.Flow, 36, EffectColorBehavior.None, editableColor: true, speed: true),
            Local(EffectFamilies.Flow, "current", "basic", EffectGroup.Flow, 39, EffectColorBehavior.None, editableColor: true, speed: true),
            Local(EffectFamilies.Key, "touch-current", "basic", EffectGroup.Key, 42, EffectColorBehavior.None, editableColor: true, speed: true),
            Local(EffectFamilies.Ambient, "screen", "ambient", EffectGroup.Dynamic, 43, EffectColorBehavior.None, editableColor: false, speed: false),

            Local(EffectFamilies.Basic, "strobe", "sync", EffectGroup.Basic, 24, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Basic, "strobe", "neon", EffectGroup.Basic, 46, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Basic, "static", "lively", EffectGroup.Basic, 25, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Basic, "breathing", "rainbow", EffectGroup.Basic, 31, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Flow, "wave", "rainbow", EffectGroup.Waves, 26, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Flow, "wave", "spectrum", EffectGroup.Waves, 47, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Flow, "wave", "dual", EffectGroup.Waves, 35, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Flow, "rotate", "all-keys", EffectGroup.Waves, 50, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Flow, "marquee", "comet", EffectGroup.Flow, 27, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Flow, "marquee", "laser", EffectGroup.Flow, 34, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Flow, "marquee", "snake", EffectGroup.Flow, 37, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Key, "reactive", "spread", EffectGroup.Key, 28, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Key, "reactive", "typewarm", EffectGroup.Key, 48, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Key, "ripple", "pulse", EffectGroup.Key, 49, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Dynamic, "raindrop", "dots", EffectGroup.Flow, 32, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Dynamic, "raindrop", "ice", EffectGroup.Flow, 41, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Dynamic, "blink", "starfield", EffectGroup.Dynamic, 33, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Dynamic, "flame", "blaze", EffectGroup.Dynamic, 40, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Ambient, "audio", "spectrum", EffectGroup.Dynamic, 38, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Ambient, "screen", "crosshair", EffectGroup.Dynamic, 44, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Ambient, "screen", "screen", EffectGroup.Dynamic, 45, EffectColorBehavior.Single, editableColor: true, speed: true),

            Firmware(1, EffectColorBehavior.Single, editableColor: true, speed: false),
            Firmware(2, EffectColorBehavior.Single, editableColor: true, speed: true),
            Firmware(3, EffectColorBehavior.Palette7, editableColor: true, speed: true, direction: EffectDirectionKind.Wave4),
            Firmware(4, EffectColorBehavior.Single, editableColor: true, speed: false, direction: EffectDirectionKind.Binary),
            Firmware(5, EffectColorBehavior.None, editableColor: false, speed: true),
            Firmware(6, EffectColorBehavior.Single, editableColor: true, speed: true, direction: EffectDirectionKind.Binary),
            Firmware(7, EffectColorBehavior.Single, editableColor: true, speed: true, status: EffectStatus.Disabled),
            Firmware(9, EffectColorBehavior.Palette7, editableColor: true, speed: true, direction: EffectDirectionKind.Wave4),
            Firmware(10, EffectColorBehavior.Single, editableColor: true, speed: true),
            Firmware(14, EffectColorBehavior.Palette7, editableColor: false, speed: true),
            Firmware(17, EffectColorBehavior.Single, editableColor: true, speed: true, direction: EffectDirectionKind.Binary),
            Firmware(18, EffectColorBehavior.Single, editableColor: true, speed: true, status: EffectStatus.Disabled),
            Firmware(19, EffectColorBehavior.Single, editableColor: true, speed: true, status: EffectStatus.Disabled),
            Firmware(21, EffectColorBehavior.Palette7, editableColor: false, speed: false),
            Firmware(22, EffectColorBehavior.Single, editableColor: true, speed: true, status: EffectStatus.Disabled),
            Firmware(33, EffectColorBehavior.Single, editableColor: true, speed: true, status: EffectStatus.Disabled),
            Firmware(52, EffectColorBehavior.None, editableColor: false, speed: true, status: EffectStatus.Disabled, requiresFirmware20: true),
            Firmware(163, EffectColorBehavior.None, editableColor: false, speed: true, direction: EffectDirectionKind.ExtendedWave, status: EffectStatus.Disabled, extendedWavesOnly: true),
            Firmware(164, EffectColorBehavior.None, editableColor: false, speed: true, direction: EffectDirectionKind.ExtendedWave, status: EffectStatus.Disabled, extendedWavesOnly: true),
            Firmware(165, EffectColorBehavior.None, editableColor: false, speed: true, direction: EffectDirectionKind.ExtendedWave, status: EffectStatus.Disabled, extendedWavesOnly: true)
        };
        return list.ToArray();
    }

    private static EffectVariant Local(string family, string effect, string style, EffectGroup group, int mode,
        EffectColorBehavior color, bool editableColor, bool speed, EffectStatus status = EffectStatus.Verified) =>
        new("local:" + mode, family, effect, style, family + "." + effect, group, EffectBackend.Local, mode, 0,
            color, editableColor, speed, EffectDirectionKind.None, status);

    private static EffectVariant Firmware(int code, EffectColorBehavior color, bool editableColor,
        bool speed, EffectDirectionKind direction = EffectDirectionKind.None, EffectStatus status = EffectStatus.Verified,
        bool extendedWavesOnly = false, bool requiresFirmware20 = false) =>
        new("fw:" + code, EffectFamilies.Firmware, "firmware-default", "code-" + code, "firmware.default",
            EffectGroup.Firmware, EffectBackend.Firmware, FirmwareBase + code, code,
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
