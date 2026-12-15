using MROToolkit;
using MROToolkit.Battery;
using MROToolkit.Hardware;

using MROToolkit.Desktop.Resources;

namespace MROToolkit.Desktop.Services;

internal readonly record struct ChargeSliderOutcome(bool Ok, string Detail, int? RollbackPercent);

internal static class ChargeLimitApplyService
{
    /// <summary>启用阈值：EC 直写优先，其次 WMI 阈值。</summary>
    internal static ServiceResult ApplyThreshold(int lowPercent, int highPercent)
    {
        if (MROToolkit.Hardware.EcChargeLimit.IsEcDirectWriteAllowed())
        {
            bool ecOk = MROToolkit.Hardware.EcChargeLimit.TrySet(highPercent, out int applied);
            string ecDetail = "EC 限充 high=" + highPercent + "%" + (applied > 0 ? " 回读=" + applied + "%" : "");
            return ecOk ? ServiceResult.Success(ecDetail) : ServiceResult.Fail(ecDetail);
        }
        bool ok = BatteryLimitWriter.TryEnable(lowPercent, highPercent, allowInitialDischarge: true, out string detail);
        return ok ? ServiceResult.Success(detail) : ServiceResult.Fail(detail);
    }

    /// <summary>关闭阈值：EC 直写恢复 100%，其次 WMI 阈值。</summary>
    internal static ServiceResult DisableThreshold()
    {
        if (MROToolkit.Hardware.EcChargeLimit.IsEcDirectWriteAllowed())
        {
            bool ecOk = MROToolkit.Hardware.EcChargeLimit.TrySet(100, out int applied);
            string ecDetail = "EC 限充恢复 100%" + (applied > 0 ? " 回读=" + applied + "%" : "");
            return ecOk ? ServiceResult.Success(ecDetail) : ServiceResult.Fail(ecDetail);
        }
        bool ok = BatteryLimitWriter.TryDisable(out string detail);
        return ok ? ServiceResult.Success(detail) : ServiceResult.Fail(detail);
    }

    /// <summary>无极限充滑块落值：NUC 走 EC 0x07B9，其它走 WMI 手势。</summary>
    internal static ChargeSliderOutcome ApplySliderPercent(MechrevoHw? hw, int percent)
    {
        if (hw?.IsNucUmiFamily == true)
        {
            if (!MROToolkit.Hardware.NucBatteryMode.TrySetPercent(percent, out string nucDetail))
            {
                Logger.WriteLine("[nuc-battery] 滑块 EC 0x07B9 失败：" + nucDetail);
                int? readback = MROToolkit.Hardware.NucBatteryMode.TryReadPercent(out int nucNow) ? nucNow : null;
                return new ChargeSliderOutcome(false, WpfStrings.OriginalStyleWindow_xaml_Text_28, readback);
            }
            BatteryControl.SetSelectedModePercent(percent);
            Logger.WriteLine("[nuc-battery] 滑块 EC 0x07B9 = " + percent + "%");
            return new ChargeSliderOutcome(true, WpfStrings.OriginalStyleWindow_xaml_Text_29 + percent + "%", null);
        }
        if (!BatteryControl.CaptureChargeLimitGesture() || !BatteryControl.ApplyChargeLimitFromUserGesture(percent))
        {
            return new ChargeSliderOutcome(false, WpfStrings.OriginalStyleWindow_xaml_Text_28, BatteryControl.ResolveDisplayLimitPercent());
        }
        BatteryControl.SetSelectedModePercent(percent);
        return new ChargeSliderOutcome(true, WpfStrings.OriginalStyleWindow_xaml_Text_29 + percent + "%", null);
    }

    /// <summary>关闭无极限充 / 关闭 EC 直写后回写满充。</summary>
    internal static async Task<ServiceResult> WriteBackFullChargeAsync(MechrevoHw? hw)
    {
        try
        {
            if (hw?.IsNucUmiFamily == true)
            {
                bool nucOk = await Task.Run(() => MROToolkit.Hardware.NucBatteryMode.TrySetPercent(100, out _));
                if (nucOk)
                {
                    MarkFullCharge();
                    return ServiceResult.Success(WpfStrings.OriginalStyleWindow_xaml_Text_30);
                }
                return ServiceResult.Fail(WpfStrings.OriginalStyleWindow_xaml_Text_31);
            }
            bool ecAllowed = MROToolkit.Hardware.EcChargeLimit.IsEcDirectWriteAllowed();
            if (ecAllowed)
            {
                int current = await Task.Run(() => MROToolkit.Hardware.EcChargeLimit.ReadPercent());
                if (current == 100)
                {
                    MarkFullCharge();
                    return ServiceResult.Success("");
                }
                (bool ok, int readback) = await Task.Run(() =>
                {
                    bool written = MROToolkit.Hardware.EcChargeLimit.TrySet(100, out _, out _);
                    return (written, MROToolkit.Hardware.EcChargeLimit.ReadPercent());
                });
                if (readback == 100)
                {
                    MarkFullCharge();
                    return ServiceResult.Success(WpfStrings.OriginalStyleWindow_xaml_Text_10);
                }
                return ServiceResult.Fail(
                    WpfStrings.OriginalStyleWindow_xaml_Text_11 + ok + WpfStrings.StatusReadbackSuffix + readback + "%" + WpfStrings.ClosingParen);
            }
            if (hw is { IsConnected: true })
            {
                if (hw.BatteryProtection == 0)
                {
                    MarkFullCharge();
                    return ServiceResult.Success("");
                }
                bool confirmed = await hw.SetBatteryProtection(0);
                if (confirmed && hw.BatteryProtection == 0)
                {
                    MarkFullCharge();
                    return ServiceResult.Success(WpfStrings.OriginalStyleWindow_xaml_Text_12);
                }
                return ServiceResult.Fail(WpfStrings.OriginalStyleWindow_xaml_Text_13);
            }
            return ServiceResult.Fail(WpfStrings.OriginalStyleWindow_xaml_Text_14);
        }
        catch (Exception ex)
        {
            return ServiceResult.Fail(WpfStrings.OriginalStyleWindow_xaml_Text_15 + ex.Message);
        }
    }

    private static void MarkFullCharge()
    {
        AppConfig.Set("charge_limit", 100);
        AppConfig.Flush();
        BatteryControl.chargeFull = true;
    }
}
