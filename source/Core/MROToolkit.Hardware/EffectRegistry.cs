using System;
using System.Collections.Generic;
using MROToolkit.Hardware;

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
    Panel,
    Waves,
    Rings,
    Stream,
    Key,
    Particles,
    Audio,
    Firmware
}

internal enum EffectDirectionKind
{
    None,
    Binary,
    Wave4,
    Angle,
    FourWay
}

internal static class EffectFamilies
{
    internal const string Panel = "panel";
    internal const string Waves = "waves";
    internal const string Rings = "rings";
    internal const string Stream = "stream";
    internal const string Key = "key";
    internal const string Particles = "particles";
    internal const string Audio = "audio";
    internal const string Firmware = "firmware";
    internal const string Custom = "custom";
}

/// <summary>
/// 效果注册表：本地模式（0..23）与固件码（1000+码）的唯一数据源。
/// <para>FamilyId/EffectId/StyleId 是界面条目与样式归属；SchemaId 是参数表键；Aspect 用于共用 mode 的样式（矩阵）。</para>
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
    bool RequiresPerKeyHid = false,
    int Aspect = 0);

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

    internal static bool Allows(int code, bool? perKeyHid = null)
    {
        EffectVariant? variant = FindFirmwareCode(code);
        if (variant == null) return false;
        if (variant.RequiresPerKeyHid && !(perKeyHid ?? KeyboardRgb.HasPerKeyHidDevice())) return false;
        return true;
    }

    /// <summary>纯帧构造能力（不看 Status）：供 Frame/协议层使用，退役码回落默认波浪。</summary>
    internal static bool SupportsFrame(int mode)
    {
        EffectVariant? variant = Find(mode);
        return variant != null && variant.Backend == EffectBackend.Firmware;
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

    internal static int FallbackFirmwareMode => FirmwareBase + 3;

    private static EffectVariant[] Build()
    {
        var list = new List<EffectVariant>
        {
            Local(EffectFamilies.Panel, "static", "steady", EffectGroup.Panel, 9, EffectColorBehavior.Single, editableColor: false, speed: false),
            Local(EffectFamilies.Panel, "lively", "lively", EffectGroup.Panel, 25, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Panel, "breathing", "single", EffectGroup.Panel, 0, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Panel, "breathing", "rainbow", EffectGroup.Panel, 29, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Panel, "breathing", "vivid", EffectGroup.Panel, 31, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Panel, "strobe", "color", EffectGroup.Panel, 24, EffectColorBehavior.Single, editableColor: true, speed: true),

            Local(EffectFamilies.Waves, "wave", "single", EffectGroup.Waves, 18, EffectColorBehavior.Single, editableColor: true, speed: true, direction: EffectDirectionKind.Angle),
            Local(EffectFamilies.Waves, "wave", "angle", EffectGroup.Waves, 1, EffectColorBehavior.None, editableColor: false, speed: true, direction: EffectDirectionKind.Angle),
            Local(EffectFamilies.Waves, "wave", "rainbow", EffectGroup.Waves, 47, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Waves, "wave", "spectrum", EffectGroup.Waves, 26, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Waves, "wave", "dual", EffectGroup.Waves, 35, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Waves, "wave", "neon", EffectGroup.Waves, 46, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Waves, "wave", "quicksand", EffectGroup.Waves, 36, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Waves, "wave", "aurora", EffectGroup.Waves, 21, EffectColorBehavior.None, editableColor: false, speed: true),
            Local(EffectFamilies.Waves, "ice", "ice", EffectGroup.Waves, 41, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Waves, "flame", "flame", EffectGroup.Waves, 6, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Waves, "ripple", "ripple", EffectGroup.Waves, 19, EffectColorBehavior.Single, editableColor: true, speed: true),

            Local(EffectFamilies.Rings, "rainbow", "center", EffectGroup.Rings, 4, EffectColorBehavior.None, editableColor: false, speed: true),
            Local(EffectFamilies.Rings, "rainbow", "rotate", EffectGroup.Rings, 50, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Rings, "rainbow", "pulse", EffectGroup.Rings, 49, EffectColorBehavior.Single, editableColor: true, speed: true),

            Local(EffectFamilies.Stream, "marquee", "comet-tail", EffectGroup.Stream, 20, EffectColorBehavior.None, editableColor: false, speed: true),
            Local(EffectFamilies.Stream, "marquee", "comet", EffectGroup.Stream, 27, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Stream, "marquee", "laser", EffectGroup.Stream, 34, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Stream, "marquee", "snake", EffectGroup.Stream, 37, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Stream, "marquee", "current", EffectGroup.Stream, 39, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Stream, "marquee", "aurora", EffectGroup.Stream, 51, EffectColorBehavior.Single, editableColor: true, speed: true),

            Local(EffectFamilies.Key, "reactive", "light-up", EffectGroup.Key, 3, EffectColorBehavior.Single, editableColor: true, speed: false),
            Local(EffectFamilies.Key, "reactive", "warm", EffectGroup.Key, 48, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Key, "ripple", "key", EffectGroup.Key, 10, EffectColorBehavior.None, editableColor: false, speed: false),
            Local(EffectFamilies.Key, "ripple", "touch", EffectGroup.Key, 30, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Key, "ripple", "aurora", EffectGroup.Key, 52, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Key, "current", "current", EffectGroup.Key, 42, EffectColorBehavior.Single, editableColor: true, speed: true),

            Local(EffectFamilies.Particles, "blink", "single", EffectGroup.Particles, 23, EffectColorBehavior.None, editableColor: false, speed: true),
            Local(EffectFamilies.Particles, "blink", "particles", EffectGroup.Particles, 2, EffectColorBehavior.None, editableColor: false, speed: true),
            Local(EffectFamilies.Particles, "blink", "starfield", EffectGroup.Particles, 33, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Particles, "raindrop", "dots", EffectGroup.Particles, 32, EffectColorBehavior.Single, editableColor: true, speed: true, direction: EffectDirectionKind.Angle),
            Local(EffectFamilies.Particles, "raindrop", "light-rain", EffectGroup.Particles, 7, EffectColorBehavior.None, editableColor: false, speed: true, direction: EffectDirectionKind.Angle),
            Local(EffectFamilies.Particles, "blaze", "blaze", EffectGroup.Particles, 40, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Particles, "lightning", "lightning", EffectGroup.Particles, 5, EffectColorBehavior.Single, editableColor: true, speed: true),
            Local(EffectFamilies.Particles, "matrix", "diagonal", EffectGroup.Particles, 8, EffectColorBehavior.None, editableColor: false, speed: true, aspect: 0),
            Local(EffectFamilies.Particles, "matrix", "column", EffectGroup.Particles, 8, EffectColorBehavior.None, editableColor: false, speed: true, aspect: 1),
            Local(EffectFamilies.Particles, "matrix", "laser", EffectGroup.Particles, 8, EffectColorBehavior.None, editableColor: false, speed: true, aspect: 2),
            Local(EffectFamilies.Particles, "matrix", "diffuse", EffectGroup.Particles, 8, EffectColorBehavior.None, editableColor: false, speed: true, aspect: 3),
            Local(EffectFamilies.Particles, "crosshair", "crosshair", EffectGroup.Particles, 44, EffectColorBehavior.Single, editableColor: true, speed: true),

            Local(EffectFamilies.Audio, "audio", "realtime", EffectGroup.Audio, 11, EffectColorBehavior.None, editableColor: false, speed: false),
            Local(EffectFamilies.Audio, "audio", "spectrum", EffectGroup.Audio, 38, EffectColorBehavior.Single, editableColor: true, speed: true),

            Firmware(1, EffectColorBehavior.Single, editableColor: true, speed: false),
            Firmware(2, EffectColorBehavior.Palette7, editableColor: false, speed: true),
            Firmware(3, EffectColorBehavior.Palette7, editableColor: true, speed: true, direction: EffectDirectionKind.Wave4),
            Firmware(4, EffectColorBehavior.Palette7, editableColor: false, speed: false, direction: EffectDirectionKind.Binary),
            Firmware(5, EffectColorBehavior.Palette7, editableColor: false, speed: true),
            Firmware(6, EffectColorBehavior.Palette7, editableColor: false, speed: true, direction: EffectDirectionKind.Binary),
            Firmware(9, EffectColorBehavior.Palette7, editableColor: true, speed: true, direction: EffectDirectionKind.Wave4),
            Firmware(10, EffectColorBehavior.Palette7, editableColor: false, speed: true),
            Firmware(14, EffectColorBehavior.Palette7, editableColor: false, speed: true),
            Firmware(17, EffectColorBehavior.Palette7, editableColor: false, speed: true, direction: EffectDirectionKind.Binary),
            Firmware(21, EffectColorBehavior.Palette7, editableColor: false, speed: false),
            Firmware(FirmwareProtocol.CustomFrameCode, EffectColorBehavior.None, editableColor: false, speed: false,
                requiresPerKeyHid: true)
        };
        return list.ToArray();
    }

    private static EffectVariant Local(string family, string effect, string style, EffectGroup group, int mode,
        EffectColorBehavior color, bool editableColor, bool speed, int aspect = 0,
        EffectDirectionKind direction = EffectDirectionKind.None) =>
        new("local:" + mode + (aspect == 0 ? "" : ":" + aspect), family, effect, style, family + "." + effect, group,
            EffectBackend.Local, mode, 0, color, editableColor, speed, direction, false, aspect);

    private static EffectVariant Firmware(int code, EffectColorBehavior color, bool editableColor,
        bool speed, EffectDirectionKind direction = EffectDirectionKind.None, bool requiresPerKeyHid = false) =>
        new("fw:" + code, EffectFamilies.Firmware, "firmware-default", "code-" + code, "firmware.default",
            EffectGroup.Firmware, EffectBackend.Firmware, FirmwareBase + code, code,
            color, editableColor, speed, direction, requiresPerKeyHid);

    private static Dictionary<int, EffectVariant> IndexByMode()
    {
        var map = new Dictionary<int, EffectVariant>(AllVariants.Length);
        foreach (EffectVariant variant in AllVariants)
        {
            if (!map.ContainsKey(variant.Mode))
            {
                map.Add(variant.Mode, variant);
            }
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
