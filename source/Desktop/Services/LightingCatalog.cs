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

    // 类别 → 变体；Firmware 是该变体对应的固件码（0 = 只有本机实现）。
    // 勾「固件」时下发的就是这套码，关掉程序后键盘仍会自己动。
    private static readonly (string Category, int Mode, int Firmware, string Name)[] HidEffectRows =
    {
        ("Basic", 9, 1, Strings.EffectStatic),
        ("Basic", 0, 2, Strings.EffectBreathing),
        ("Basic", 23, 4, Strings.EffectRandomDot),
        ("Key", 3, 0, Strings.EffectReactive),
        ("Key", 10, 0, Strings.EffectColorfulRipple),
        ("Waves", 18, 3, Strings.EffectWave),
        ("Waves", 1, 5, Strings.EffectFlowRainbow),
        ("Waves", 4, 0, Strings.EffectRainbowWheel),
        ("Waves", 19, 6, Strings.EffectRippleContinuous),
        ("Flow", 20, 9, Strings.EffectMarquee),
        ("Flow", 7, 10, Strings.EffectRaindrop),
        ("Flow", 21, 14, Strings.EffectAurora),
        ("Dynamic", 5, 0, Strings.EffectLightning),
        ("Dynamic", 6, 0, Strings.EffectFlame),
        ("Dynamic", 8, 0, Strings.EffectMatrix),
        ("Dynamic", 11, 0, Strings.EffectAudioReactive)
    };

    /// <summary>固件自定义逐键画面（eff=51）：只在主界面固件组出现，不进固件存档窗口。</summary>
    internal const int CustomFirmwareCode = 51;

    internal static int CustomFirmwareMode => HidStreamerEffects.FirmwareBase + CustomFirmwareCode;

    internal static bool IsCustomFrame(int mode) => mode == CustomFirmwareMode;

    /// <summary>下拉里的「新建…」占位项（不是真实 mode）。</summary>
    internal const int NewUserEffectItem = -2;

    internal static bool IsNewUserEffect(int mode) => mode == NewUserEffectItem;

    /// <summary>自定义效果（本地合成 500–519）的槽位模式号。</summary>
    internal static bool IsUserEffectMode(int mode) => KeyboardRgb.IsCustomMode(mode);

    /// <summary>自定义效果一层的可选元件（取既有本地效果表里已有中文名的 17 项）。</summary>
    internal sealed record LayerComponent(int Mode, string Name, bool HasColor, bool Palette, bool AllowsRandom, bool HasDirection, bool HasAngle);

    internal static LayerComponent[] LayerComponents()
    {
        var list = new System.Collections.Generic.List<LayerComponent>();
        foreach ((string Category, int Mode, int Firmware, string Name) row in HidEffectRows)
        {
            bool palette = row.Mode is 7 or 8 or 9;
            bool hasColor = palette || row.Mode is 0 or 3 or 10 or 18 or 19;
            bool random = row.Mode is 3 or 10;
            bool direction = row.Mode == 4;
            bool angle = row.Mode is 1 or 18;
            list.Add(new LayerComponent(row.Mode, row.Name, hasColor, palette, random, direction, angle));
        }
        return list.ToArray();
    }

    // 固件效果清单：名称沿用固件自己的叫法，不套本机变体名（厂商行为与名字常常不符）。
    private static readonly (int Code, string Zh, string En)[] FirmwareEffectRows =
    {
        (1, "单色", "Solid"),
        (2, "呼吸", "Breathing"),
        (3, "波浪", "Wave"),
        (4, "按键反应", "Reactive"),
        (5, "彩虹", "Rainbow"),
        (6, "涟漪", "Ripple"),
        (9, "跑马", "Marquee"),
        (10, "雨滴", "Raindrop"),
        (14, "极光", "Aurora"),
        (17, "星光", "Spark"),
        (21, "电竞", "Gaming")
    };

    private static string CategoryLabel(string category) => category switch
    {
        "Basic" => MROToolkit.Desktop.Resources.WpfStrings.L("基础", "Basic"),
        "Key" => MROToolkit.Desktop.Resources.WpfStrings.L("按键", "Key"),
        "Waves" => MROToolkit.Desktop.Resources.WpfStrings.L("波浪", "Waves"),
        "Ripple" => MROToolkit.Desktop.Resources.WpfStrings.L("涟漪", "Ripple"),
        "Flow" => MROToolkit.Desktop.Resources.WpfStrings.L("流动", "Flow"),
        "Dynamic" => MROToolkit.Desktop.Resources.WpfStrings.L("动感", "Dynamic"),
        "Firmware" => MROToolkit.Desktop.Resources.WpfStrings.L("固件", "Firmware"),
        "UserCustom" => MROToolkit.Desktop.Resources.WpfStrings.L("用户自定义", "User effects"),
        _ => category
    };

    /// <summary>类别 + 变体（下拉两级结构）；单区/2 区/4 区只给能用的两项。</summary>
    internal static (string Category, (int Mode, string Name)[] Items)[] VisibleHidEffectGroups(MechrevoHw? hw)
    {
        // 能力位可能把独立单键 HID 报成单分区（GM6IX8B、耀世一类机型）：只要能打开逐键 HID
        // 接口就照常给全部分组，否则真单区/2 区/4 区键盘只给固定两项。
        bool perKeyHardware = KeyboardChannelPolicy.IsIndependentHidKeyboard(hw) || KeyboardRgb.HasPerKeyHidDevice();
        bool singleZone = !perKeyHardware
            && KeyboardFirmwareEffects.IsSingleZoneRgb(hw?.Capabilities.KeyboardType ?? 0);
        if (singleZone)
        {
            return new[]
            {
                (CategoryLabel("Basic"), new[] { (9, Strings.EffectStatic), (0, Strings.EffectBreathing) })
            };
        }
        var groups = new System.Collections.Generic.List<(string Category, (int Mode, string Name)[] Items)>();
        foreach (var group in HidEffectRows.GroupBy(row => row.Category))
        {
            groups.Add((CategoryLabel(group.Key), group.Select(row => (row.Mode, row.Name)).ToArray()));
        }
        // 用户自定义效果：已保存的效果 + 「新建…」；仅逐键 HID 设备可见。
        if (KeyboardRgb.HasPerKeyHidDevice())
        {
            var userItems = new System.Collections.Generic.List<(int Mode, string Name)>();
            KeyboardRgb? rgb = WpfBackend.rgb;
            if (rgb != null)
            {
                int slot = 0;
                foreach (UserEffect effect in rgb.UserEffects)
                {
                    if (slot >= KeyboardRgb.CustomModeSlots) break;
                    string name = string.IsNullOrWhiteSpace(effect.Name)
                        ? MROToolkit.Desktop.Resources.WpfStrings.L("未命名", "Untitled")
                        : effect.Name;
                    userItems.Add((KeyboardRgb.CustomModeBase + slot, name));
                    slot++;
                }
            }
            userItems.Add((NewUserEffectItem, MROToolkit.Desktop.Resources.WpfStrings.L("新建…", "New…")));
            groups.Add((CategoryLabel("UserCustom"), userItems.ToArray()));
        }
        // 固件组排在最后：选中的是 1000+码，直接下发固件帧。按固件支持的码过滤。
        var firmware = VisibleFirmwareEffects(includeCustom: true);
        if (firmware.Length > 0)
        {
            groups.Add((CategoryLabel("Firmware"), firmware));
        }
        return groups.ToArray();
    }

    /// <summary>固件效果可见项（1000+ 码）：主界面固件组与存档窗口共用；存档窗口不含「自定义」。</summary>
    internal static (int Mode, string Name)[] VisibleFirmwareEffects(bool includeCustom = false)
    {
        var firmware = new System.Collections.Generic.List<(int Mode, string Name)>();
        foreach ((int Code, string Zh, string En) row in FirmwareEffectRows)
        {
            if (!KeyboardFirmwareEffects.AllowsEffect(row.Code)) continue;
            firmware.Add((HidStreamerEffects.FirmwareBase + row.Code, MROToolkit.Desktop.Resources.WpfStrings.L(row.Zh, row.En)));
        }
        if (includeCustom && KeyboardRgb.HasPerKeyHidDevice())
        {
            firmware.Add((CustomFirmwareMode, MROToolkit.Desktop.Resources.WpfStrings.L("自定义", "Custom")));
        }
        return firmware.ToArray();
    }

    /// <summary>固件码对应的名字。</summary>
    internal static string FirmwareName(int code)
    {
        if (code == 34) return MROToolkit.Desktop.Resources.WpfStrings.L("多彩波浪", "Colorful wave");
        if (code == CustomFirmwareCode) return MROToolkit.Desktop.Resources.WpfStrings.L("自定义", "Custom");
        foreach ((int Code, string Zh, string En) row in FirmwareEffectRows)
        {
            if (row.Code == code) return MROToolkit.Desktop.Resources.WpfStrings.L(row.Zh, row.En);
        }
        return code.ToString();
    }

    /// <summary>该本机变体对应的固件码；0 = 只有本机实现。</summary>
    internal static int FirmwareCodeFor(int localMode)
    {
        foreach ((string Category, int Mode, int Firmware, string Name) row in HidEffectRows)
        {
            if (row.Mode == localMode)
            {
                return row.Firmware;
            }
        }
        return 0;
    }

    /// <summary>固件模式（1000+码）对应的本机变体；找不到返回 -1。</summary>
    internal static int LocalModeForFirmware(int firmwareMode)
    {
        int code = firmwareMode - HidStreamerEffects.FirmwareBase;
        if (code <= 0)
        {
            return -1;
        }
        foreach ((string Category, int Mode, int Firmware, string Name) row in HidEffectRows)
        {
            if (row.Firmware == code)
            {
                return row.Mode;
            }
        }
        return -1;
    }

    /// <summary>扁平化（旧界面按单下拉用）。</summary>
    internal static (int Mode, string Name)[] VisibleHidEffects(MechrevoHw? hw) =>
        VisibleHidEffectGroups(hw).SelectMany(group => group.Items).ToArray();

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

    /// <summary>
    /// 当前机型的 Logo 效果表：按**灯光形态**选，不再按 GPU 代际。
    /// <para>字母形（USB lettering）⇒ 6 项（单色/彩虹/呼吸/波浪/冲击/星雨）；
    /// 图标形 ⇒ 原有的 3 项（单色/呼吸/混合）。</para>
    /// <para>形态判不出来（没有 7001 设备）时回退到旧判据，行为与改前一致。</para>
    /// </summary>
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
        // 旧判据（仅形态未知时使用）：40 系与 30 系同方机型曾按官方控制台给 6 项。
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
