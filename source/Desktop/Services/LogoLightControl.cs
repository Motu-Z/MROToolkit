using System;
using System.Drawing;
using System.Threading.Tasks;
using MROToolkit.Hardware;
using MROToolkit.Hardware.Architecture;

namespace MROToolkit.Desktop.Services;

internal readonly record struct LogoApplyResult(bool Ok, string Detail);

/// <summary>Logo 灯统一控制入口：本地 EC/HID 与 GCU 服务路由只在这里判定。</summary>
internal static class LogoLightControl
{
    internal const string Topic = LightingTopics.Logo;

    internal static bool IsLocalRoute(FeatureDecision route, MechrevoHw? hw) =>
        route.IsSupported && route.Channel switch
        {
            BackendChannel.Ec => true,
            BackendChannel.LocalHid => hw?.IsNucUmiFamily != true
                || IteLightingLocal.LogoChannelOverride == 1
                || IteLightingLocal.HasLogoChannel,
            _ => false,
        };

    internal static bool TryApplyLocal(
        FeatureDecision route,
        string effect,
        bool on,
        int light,
        int speed,
        int colorArgb,
        out string detail)
    {
        string channel = route.Channel switch
        {
            BackendChannel.Ec => "EC",
            BackendChannel.LocalHid => "HID",
            _ => route.Channel.ToString(),
        };
        Logger.WriteLineIfChanged("light-logo-route",
            "[light-local] Logo 通道 = " + channel + "（" + route.State + " · " + route.Reason + "）");

        if (route.IsSupported)
        {
            switch (route.Channel)
            {
                case BackendChannel.Ec:
                    if (IteLightingLocal.LogoChannelOverride != 2 && !EcLogoCapability.Supported)
                    {
                        detail = "EC Logo 能力校验未通过（" + EcLogoCapability.Detail + "）";
                        Logger.WriteLineIfChanged("light-logo-blocked", "[ec-logo] " + detail);
                        return false;
                    }
                    return EcLogoLight.TryApply(effect, on, light, speed, colorArgb, out detail,
                        dryRun: IteLightingLocal.LogoChannelOverride == 3);
                case BackendChannel.LocalHid:
                    return IteLightingLocal.TryApplyLogo(effect, on, light, speed, colorArgb, out detail);
            }
        }

        detail = "无可用的本地 Logo 通道（" + route.Reason + "）";
        return false;
    }

    internal static async Task<LogoApplyResult> ApplyEffectAsync(
        MechrevoHw? hw,
        MechrevoService? service,
        string effect,
        int light,
        int speed,
        int colorArgb)
    {
        if (hw != null)
        {
            FeatureDecision route = FeatureGate.Get(FeatureId.LogoLight, hw);
            if (IsLocalRoute(route, hw))
            {
                bool localOk = TryApplyLocal(route, effect, true, Math.Max(1, light), speed, colorArgb, out string localDetail);
                return new LogoApplyResult(localOk, localDetail);
            }
        }
        if (service == null)
        {
            return new LogoApplyResult(false, "Logo 控制服务未就绪");
        }
        try
        {
            Color? color = KeyboardFirmwareEffects.IsSingleColorEffect(effect)
                ? Color.FromArgb(colorArgb)
                : null;
            bool sent = await service.SetLightEffect(Topic, effect, light, speed, "None", color, true).ConfigureAwait(false);
            return new LogoApplyResult(sent, sent ? "" : "Logo 灯效下发失败");
        }
        catch (Exception ex)
        {
            return new LogoApplyResult(false, ex.GetType().Name + " " + ex.Message);
        }
    }

    internal static async Task<LogoApplyResult> ApplyPowerAsync(
        MechrevoHw? hw,
        MechrevoService? service,
        bool on,
        string effect,
        int light,
        int speed,
        int colorArgb)
    {
        if (hw != null)
        {
            FeatureDecision route = FeatureGate.Get(FeatureId.LogoLight, hw);
            if (IsLocalRoute(route, hw))
            {
                int localLight = on ? Math.Max(1, light) : 0;
                bool localOk = TryApplyLocal(route, on ? effect : "Off", on, localLight, speed, colorArgb, out string localDetail);
                return new LogoApplyResult(localOk, localDetail);
            }
        }
        if (service == null)
        {
            return new LogoApplyResult(false, "Logo 控制服务未就绪");
        }
        try
        {
            bool sent = await service.SetLightPower(Topic, on).ConfigureAwait(false);
            return new LogoApplyResult(sent, sent ? "" : "Logo 电源下发失败");
        }
        catch (Exception ex)
        {
            return new LogoApplyResult(false, ex.GetType().Name + " " + ex.Message);
        }
    }

    internal static async Task<LogoApplyResult> ApplyFullAsync(
        MechrevoHw? hw,
        MechrevoService? service,
        string effect,
        bool on,
        int light,
        int speed,
        int colorArgb)
    {
        if (hw != null)
        {
            FeatureDecision route = FeatureGate.Get(FeatureId.LogoLight, hw);
            if (IsLocalRoute(route, hw))
            {
                int localLight = !on ? 0 : route.Channel == BackendChannel.Ec ? Math.Max(1, light) : light;
                bool localOk = TryApplyLocal(route, on ? effect : "Off", on, localLight, speed, colorArgb, out string localDetail);
                return new LogoApplyResult(localOk, localDetail);
            }
        }
        if (service == null)
        {
            return new LogoApplyResult(false, "Logo 控制服务未就绪");
        }
        try
        {
            bool powerOk = await service.SetLightPower(Topic, on).ConfigureAwait(false);
            if (!powerOk || !on)
            {
                return new LogoApplyResult(powerOk, powerOk ? "" : "Logo 电源下发失败");
            }
            Color? color = KeyboardFirmwareEffects.IsSingleColorEffect(effect)
                ? Color.FromArgb(colorArgb)
                : null;
            bool effectOk = await service.SetLightEffect(Topic, effect, light, speed, "None", color, true).ConfigureAwait(false);
            return new LogoApplyResult(effectOk, effectOk ? "" : "Logo 灯效下发失败");
        }
        catch (Exception ex)
        {
            return new LogoApplyResult(false, ex.GetType().Name + " " + ex.Message);
        }
    }

    internal static Task<LogoApplyResult> ApplySavedAsync(
        MechrevoHw? hw,
        MechrevoService? service,
        LightChannelSettings saved) =>
        ApplyFullAsync(hw, service, saved.Effect, saved.PowerOn, saved.Light, saved.Speed, saved.ColorArgb);

    internal static bool TryHandBackToFirmware(
        MechrevoHw? hw,
        LightChannelSettings saved,
        out string detail)
    {
        detail = "";
        if (!saved.PowerOn)
        {
            return true;
        }
        if (hw == null)
        {
            detail = "后端未就绪";
            return false;
        }
        FeatureDecision route = FeatureGate.Get(FeatureId.LogoLight, hw);
        if (route.Channel == BackendChannel.Ec)
        {
            detail = "EC Logo 已由寄存器持久化";
            return true;
        }
        if (!IsLocalRoute(route, hw) || route.Channel != BackendChannel.LocalHid)
        {
            detail = "Logo 由服务通道持有";
            return true;
        }
        return IteLightingLocal.TryApplyLogo(
            saved.Effect,
            true,
            saved.Light,
            saved.Speed,
            saved.ColorArgb,
            out detail,
            save: 1);
    }
}
