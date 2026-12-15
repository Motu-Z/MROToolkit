using System;
using System.Collections.Generic;
using System.Drawing;

namespace MROToolkit.Hardware;

internal enum LightingParamKind
{
    Int,
    Bool,
    Color
}

internal sealed class LightingParam
{
    internal string Key { get; }
    internal LightingParamKind Kind { get; }
    internal int Min { get; }
    internal int Max { get; }
    internal bool Serialize { get; }

    private readonly Func<KeyboardRgb, int> _get;
    private readonly Action<KeyboardRgb, int> _set;

    internal LightingParam(string key, LightingParamKind kind, int min, int max,
        Func<KeyboardRgb, int> get, Action<KeyboardRgb, int> set, bool serialize = true)
    {
        Key = key;
        Kind = kind;
        Min = min;
        Max = max;
        _get = get;
        _set = set;
        Serialize = serialize;
    }

    internal string Write(KeyboardRgb rgb) => _get(rgb).ToString();

    internal bool Apply(KeyboardRgb rgb, string text)
    {
        if (!int.TryParse(text, out int value)) return false;
        value = Kind switch
        {
            LightingParamKind.Bool => value != 0 ? 1 : 0,
            LightingParamKind.Int => Math.Clamp(value, Min, Max),
            _ => value
        };
        _set(rgb, value);
        return true;
    }
}

/// <summary>rgb.cfg 参数字段表：读写共用同一份 key 与范围（mode/brightness/存档等特殊键仍由 KeyboardRgb 处理）。</summary>
internal static class LightingParams
{
    internal static readonly LightingParam[] All = Build();
    private static readonly Dictionary<string, LightingParam> ByKey = Index();

    internal static bool TryGet(string key, out LightingParam? param) => ByKey.TryGetValue(key, out param);

    private static LightingParam Int(string key, int min, int max, Func<KeyboardRgb, int> get, Action<KeyboardRgb, int> set) =>
        new(key, LightingParamKind.Int, min, max, get, set);

    private static LightingParam Bool(string key, Func<KeyboardRgb, bool> get, Action<KeyboardRgb, bool> set) =>
        new(key, LightingParamKind.Bool, 0, 1, rgb => get(rgb) ? 1 : 0, (rgb, value) => set(rgb, value != 0));

    private static LightingParam ColorParam(string key, Func<KeyboardRgb, Color> get, Action<KeyboardRgb, Color> set, bool serialize = true) =>
        new(key, LightingParamKind.Color, 0, 0, rgb => get(rgb).ToArgb(), (rgb, value) => set(rgb, System.Drawing.Color.FromArgb(value)), serialize);

    private static LightingParam[] Build() => new[]
    {
        ColorParam("breathColor", rgb => rgb.BreathColor, (rgb, c) => rgb.BreathColor = c),
        Int("breathSpeed", 1, 100, rgb => rgb.BreathSpeed, (rgb, v) => rgb.BreathSpeed = v),
        Int("breathSmooth", 0, 100, rgb => rgb.BreathSmooth, (rgb, v) => rgb.BreathSmooth = v),
        Int("waveAngle", 0, 360, rgb => rgb.WaveAngle, (rgb, v) => rgb.WaveAngle = v),
        Int("waveSpeed", 1, 20, rgb => rgb.WaveSpeed, (rgb, v) => rgb.WaveSpeed = v),
        Int("mixSpeed", 1, 20, rgb => rgb.MixSpeed, (rgb, v) => rgb.MixSpeed = v),
        Int("rippleOSpeed", 1, 20, rgb => rgb.RippleOSpeed, (rgb, v) => rgb.RippleOSpeed = v),
        Int("thinkSpeed", 1, 20, rgb => rgb.ThinkSpeed, (rgb, v) => rgb.ThinkSpeed = v),
        Int("sparkleSpeed", 1, 20, rgb => rgb.SparkleSpeed, (rgb, v) => rgb.SparkleSpeed = v),
        Int("sparkleDensity", 1, 20, rgb => rgb.SparkleDensity, (rgb, v) => rgb.SparkleDensity = v),
        ColorParam("reactiveColor", rgb => rgb.ReactiveColor, (rgb, c) => rgb.ReactiveColor = c),
        Bool("reactiveRandom", rgb => rgb.ReactiveRandom, (rgb, v) => rgb.ReactiveRandom = v),
        Int("reactiveDuration", 5, 60, rgb => rgb.ReactiveDuration, (rgb, v) => rgb.ReactiveDuration = v),
        Bool("wheelReverse", rgb => rgb.WheelReverse, (rgb, v) => rgb.WheelReverse = v),
        Int("wheelSpeed", 1, 20, rgb => rgb.WheelSpeed, (rgb, v) => rgb.WheelSpeed = v),
        Int("lightningSpeed", 1, 20, rgb => rgb.LightningSpeed, (rgb, v) => rgb.LightningSpeed = v),
        Int("lightningSmooth", 1, 40, rgb => rgb.LightningSmooth, (rgb, v) => rgb.LightningSmooth = v),
        Int("lightningWidth", 1, 4, rgb => rgb.LightningWidth, (rgb, v) => rgb.LightningWidth = v),
        Int("lightningConcurrent", 1, 4, rgb => rgb.LightningConcurrent, (rgb, v) => rgb.LightningConcurrent = v),
        Int("flameSpeed", 1, 20, rgb => rgb.FlameSpeed, (rgb, v) => rgb.FlameSpeed = v),
        Int("flameSmooth", 1, 40, rgb => rgb.FlameSmooth, (rgb, v) => rgb.FlameSmooth = v),
        Int("rainSpeed", 1, 20, rgb => rgb.RainSpeed, (rgb, v) => rgb.RainSpeed = v),
        Int("rainDensity", 1, 5, rgb => rgb.RainDensity, (rgb, v) => rgb.RainDensity = v),
        Int("rainColorCount", 1, 5, rgb => rgb.RainColorCount, (rgb, v) => rgb.RainColorCount = v),
        Int("matrixSpeed", 1, 20, rgb => rgb.MatrixSpeed, (rgb, v) => rgb.MatrixSpeed = v),
        Int("matrixStyle", 0, 3, rgb => rgb.MatrixStyle, (rgb, v) => rgb.MatrixStyle = v),
        Int("matrixDensity", 1, 5, rgb => rgb.MatrixDensity, (rgb, v) => rgb.MatrixDensity = v),
        Int("matrixColorCount", 1, 3, rgb => rgb.MatrixColorCount, (rgb, v) => rgb.MatrixColorCount = v),
        Int("staticLayout", 0, 1, rgb => rgb.StaticLayout, (rgb, v) => rgb.StaticLayout = v),
        Int("staticZones", 1, 10, rgb => rgb.StaticZones, (rgb, v) => rgb.StaticZones = v),
        ColorParam("rippleColor", rgb => rgb.RippleColor, (rgb, c) => rgb.RippleColor = c),
        Bool("rippleRandom", rgb => rgb.RippleRandom, (rgb, v) => rgb.RippleRandom = v),
        Int("rippleSpeed", 1, 10, rgb => rgb.TouchRippleSpeed, (rgb, v) => rgb.TouchRippleSpeed = v),
        Int("rippleWidth", 1, 4, rgb => rgb.TouchRippleWidth, (rgb, v) => rgb.TouchRippleWidth = v),
        Int("rainbowSpeed", 1, 20, rgb => rgb.RainbowSpeed, (rgb, v) => rgb.RainbowSpeed = v),
        Int("quicksandSpeed", 1, 10, rgb => rgb.QuicksandSpeed, (rgb, v) => rgb.QuicksandSpeed = v),
        Int("quicksandScale", 1, 10, rgb => rgb.QuicksandScale, (rgb, v) => rgb.QuicksandScale = v),
        Int("currentSpeed", 1, 10, rgb => rgb.CurrentSpeed, (rgb, v) => rgb.CurrentSpeed = v),
        Int("currentWidth", 2, 8, rgb => rgb.CurrentWidth, (rgb, v) => rgb.CurrentWidth = v),
        Int("touchCurrentSpeed", 1, 10, rgb => rgb.TouchCurrentSpeed, (rgb, v) => rgb.TouchCurrentSpeed = v),
        Int("touchCurrentWidth", 1, 5, rgb => rgb.TouchCurrentWidth, (rgb, v) => rgb.TouchCurrentWidth = v),
        Int("ambientBlur", 1, 8, rgb => rgb.AmbientBlur, (rgb, v) => rgb.AmbientBlur = v),
        Int("ambientResponse", 1, 10, rgb => rgb.AmbientResponse, (rgb, v) => rgb.AmbientResponse = v),
        ColorParam("staticColor", rgb => rgb.StaticColor, (rgb, c) => rgb.StaticColor = c, serialize: false),
        Int("closeTimer", 0, 180, rgb => rgb.CloseTimerMinutes, (rgb, v) => rgb.CloseTimerMinutes = v),
        Int("targetFps", 15, 60, rgb => rgb.TargetFps, (rgb, v) => rgb.TargetFps = v),
        Int("firmwareSpeed", 1, 10, rgb => rgb.FirmwareSpeed, (rgb, v) => rgb.FirmwareSpeed = v),
        Bool("firmwareReverse", rgb => rgb.FirmwareReverse, (rgb, v) => rgb.FirmwareReverse = v),
        ColorParam("effectColor", rgb => rgb.EffectColor, (rgb, c) => rgb.EffectColor = c),
        Bool("effectRandom", rgb => rgb.EffectRandom, (rgb, v) => rgb.EffectRandom = v),
        Int("effectSpeed", 1, 20, rgb => rgb.EffectSpeed, (rgb, v) => rgb.EffectSpeed = v),
        Bool("inputGlobal", rgb => rgb.UseGlobalInput, (rgb, v) => rgb.UseGlobalInput = v)
    };

    private static Dictionary<string, LightingParam> Index()
    {
        var map = new Dictionary<string, LightingParam>(All.Length, StringComparer.Ordinal);
        foreach (LightingParam param in All)
        {
            map.Add(param.Key, param);
        }
        return map;
    }
}
