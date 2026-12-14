using System;
using System.Linq;
using MROToolkit;
using MROToolkit.Hardware;
using MROToolkit.Properties;

namespace MROToolkit.Desktop.Services;

/// <summary>灯光效果目录（通道效果表 / 颜色数 / 可见 HID 效果），与旧 UI 同序同文案。</summary>
internal static class LightingCatalog
{
    internal static readonly (string Effect, string Name)[] LightbarEffects =
    {
        ("Single", Strings.EffectSingle),
        ("Breathing", Strings.EffectBreathing),
        ("Wave", Strings.EffectWave),
        ("Impact", Strings.EffectImpact),
        ("Raindrop", Strings.EffectMeteor)
    };

    internal static (string Effect, string Name)[] CurrentLightbarEffects()
    {
        if (WpfBackend.MachineIsIntelNuc)
        {
            return new[] { ("Single", Strings.EffectSingle), ("Rainbow", Strings.EffectRainbow) };
        }
        if (WpfBackend.MachineIsNucUmiFamily || WpfBackend.MachineIsBaolongda || !IteLightingLocal.HasUsbLightbar)
        {
            return LightbarEffects;
        }
        return LightbarEffects.Take(2)
            .Append((LightbarColorPolicy.ColorBreathingEffect, Strings.LcColorfulBreath))
            .Concat(LightbarEffects.Skip(2)).ToArray();
    }

    internal static bool IsLightbarColorBreathing(string topic, string effect) =>
        LightbarColorPolicy.IsColorBreathing(topic, effect);

    internal static readonly (string Effect, string Name)[] LogoEffects =
    {
        ("Single", Strings.EffectSingle),
        ("Breathing", Strings.EffectBreathing),
        ("Mix", Strings.EffectMix)
    };

    internal static readonly (string Effect, string Name)[] LogoEffectsGen40 =
    {
        ("Single", Strings.EffectSingle),
        ("ColorMarquee", Strings.EffectRainbow),
        ("Breathing", Strings.EffectBreathing),
        ("Wave", Strings.EffectWave),
        ("Impact", Strings.EffectImpact),
        ("Raindrop", Strings.EffectMeteor)
    };

    /// <summary>EC 通道的 Logo 效果表：只有固定色 / 7 色呼吸 / 硬件彩虹能被寄存器表达。</summary>
    internal static readonly (string Effect, string Name)[] LogoEffectsEc =
    {
        ("Single", Strings.EffectSingle),
        ("Breathing", Strings.EffectBreathing),
        ("Rainbow", Strings.EffectRainbow)
    };

    internal static readonly (string Effect, string Name)[] HingeEffects =
    {
        ("Single", Strings.EffectSingle),
        ("Breathing", Strings.EffectBreathing),
        ("Wave", Strings.EffectWave),
        ("Impact", Strings.EffectImpact),
        ("Raindrop", Strings.EffectMeteor)
    };

    internal static readonly (string Effect, string Name)[] SyncEffects =
    {
        ("Single", Strings.EffectSingle),
        ("Breathing", Strings.EffectBreathing),
        ("Wave", Strings.EffectWave),
        ("Dawn", Strings.LightEffectDawn)
    };

    // 顺序即下拉顺序：基础 → 按键 → 波浪 → 流动 → 动感 → 氛围。
    internal static readonly (int Mode, string Name)[] HidEffects =
    {
        (9, Strings.EffectStatic),
        (0, Strings.EffectBreathing),
        (3, Strings.EffectReactive),
        (10, Strings.EffectColorfulRipple),
        (18, Strings.EffectWave),
        (1, Strings.EffectFlowRainbow),
        (15, Strings.EffectSmoothSine),
        (16, Strings.EffectSmoothInterlace),
        (17, Strings.EffectSmoothDiagonal),
        (12, Strings.EffectMix),
        (14, Strings.EffectThinking),
        (4, Strings.EffectRainbowWheel),
        (19, Strings.EffectRipple),
        (13, Strings.EffectRippleO),
        (20, Strings.EffectMarquee),
        (7, Strings.EffectRaindrop),
        (21, Strings.EffectAurora),
        (2, Strings.EffectBlink),
        (5, Strings.EffectLightning),
        (6, Strings.EffectFlame),
        (8, Strings.EffectMatrix),
        (11, Strings.EffectAudioReactive)
    };

    internal static readonly (int Mode, string Name)[] HidSingleZoneEffects =
    {
        (9, Strings.EffectStatic),
        (0, Strings.EffectBreathing)
    };

    internal static int LightEffectColorMode(string effect)
    {
        if (effect == "Single" || effect == "Raindrop")
        {
            return 1;
        }
        if (effect == "Mix")
        {
            return 1;
        }
        if (effect == "Rainbow")
        {
            return 7;
        }
        if (effect == "Breathing" || effect == "Impact" || effect == "ColorMarquee")
        {
            return 7;
        }
        return 0;
    }

    internal static (string Effect, string Name)[] CurrentLogoEffects()
    {
        MechrevoHw? hw = WpfBackend.Hw;
        if (WpfBackend.LogoLightOnEcChannel)
        {
            // 走 EC 时不按形态给 6 项：EC 写别的效果名和写固定色是同一组寄存器值，
            // 列表里留着这些项，换效果看上去就是没反应。
            return LogoEffectsEc;
        }
        MROToolkit.Hardware.LogoLightKind kind = MROToolkit.Hardware.LogoLightDetector.Detect(hw);
        if (kind == MROToolkit.Hardware.LogoLightKind.Lettering)
        {
            return LogoEffectsGen40;
        }
        if (kind == MROToolkit.Hardware.LogoLightKind.Icon)
        {
            return LogoEffects;
        }

        bool gen40;
        if (hw != null)
        {
            gen40 = !hw.UsesBaolongda && (hw.DgpuGeneration == MROToolkit.Gpu.DgpuGenerationKind.Gen40
                || hw.DgpuGeneration == MROToolkit.Gpu.DgpuGenerationKind.Gen30);
        }
        else
        {
            gen40 = !BaolongdaBackend.IsBaolongdaModelWhitelisted(out _)
                && string.Equals(AppConfig.GetString("dgpu_generation", null), "Gen40", StringComparison.OrdinalIgnoreCase);
        }
        return gen40 ? LogoEffectsGen40 : LogoEffects;
    }

    internal static (int Mode, string Name)[] VisibleHidEffects(MechrevoHw? hw)
    {
        // 能力位可能把独立单键 HID 报成单分区（GM6IX8B、耀世一类机型）：只要真能打开逐键 HID
        // 接口就照常给全部本机效果，否则真单区/2 区/4 区键盘仍只给能用的两项。
        bool perKeyHardware = KeyboardChannelPolicy.IsIndependentHidKeyboard(hw) || KeyboardRgb.HasPerKeyHidDevice();
        bool singleZone = !perKeyHardware
            && KeyboardFirmwareEffects.IsSingleZoneRgb(hw?.Capabilities.KeyboardType ?? 0);
        var options = new System.Collections.Generic.List<(int Mode, string Name)>();
        // 单区/2 区/4 区键盘吃不了单键 RGB 帧，只能给固定几项软件效果，其余靠固件。
        foreach (var item in singleZone ? HidSingleZoneEffects : HidEffects)
            options.Add((item.Mode, item.Name + " *"));
        // 固件效果排在最后：只在需要「关掉程序还自己动」时才用。
        if (!singleZone && WpfBackend.rgb is { IsConnected: true, LightingFirmware: byte version })
            options.AddRange(HidStreamerEffects.FirmwareOptions(version));
        return options.ToArray();
    }

    internal static readonly (string Label, int Mins, int IdleSeconds)[] LightingCloseTimerOptions =
    {
        (Strings.Off, 0, 0),
        (Strings.IdleOff10Sec, 0, 10),
        (Strings.IdleOff15Sec, 0, 15),
        (Strings.IdleOff20Sec, 0, 20),
        (Strings.IdleOff30Sec, 0, 30),
        (Strings.IdleOff45Sec, 0, 45),
        (Strings.IdleOff1Min, 1, 60),
        (Strings.IdleOff2Min, 2, 120),
        (Strings.IdleOff5Min, 5, 300),
        (Strings.IdleOff10Min, 10, 600),
        (Strings.IdleOff15Min, 15, 900),
        (Strings.IdleOff20Min, 20, 1200),
        (Strings.IdleOff30Min, 30, 1800),
        (Strings.IdleOff45Min, 45, 2700),
        (Strings.IdleOff1Hour, 60, 3600),
        (Strings.IdleOff2Hour, 120, 7200),
        (Strings.IdleOff3Hour, 180, 10800)
    };

    internal static readonly (string Label, int Seconds)[] KeyboardAutoOffOptions =
    {
        (Strings.Off, 0),
        (Strings.IdleOff10Sec, 10),
        (Strings.IdleOff15Sec, 15),
        (Strings.IdleOff20Sec, 20),
        (Strings.IdleOff30Sec, 30),
        (Strings.IdleOff45Sec, 45),
        (Strings.IdleOff1Min, 60),
        (Strings.IdleOff2Min, 120),
        (Strings.IdleOff5Min, 300),
        (Strings.IdleOff10Min, 600),
        (Strings.IdleOff15Min, 900),
        (Strings.IdleOff20Min, 1200),
        (Strings.IdleOff30Min, 1800),
        (Strings.IdleOff45Min, 2700),
        (Strings.IdleOff1Hour, 3600),
        (Strings.IdleOff2Hour, 7200),
        (Strings.IdleOff3Hour, 10800)
    };
}
