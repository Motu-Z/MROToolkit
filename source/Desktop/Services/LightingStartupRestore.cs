using System;
using System.Threading.Tasks;
using MROToolkit;
using MROToolkit.Contracts;
using MROToolkit.Hardware;
using MROToolkit.Hardware.Architecture;
using MROToolkit.Desktop.Resources;

namespace MROToolkit.Desktop.Services;

/// <summary>
/// 开机灯光重放：把当前设备磁盘上记得的「效果 + 开关 + 亮度」重新下发一次。
/// <para> 固件重启会把自己的默认灯效盖回来（与用户上次的选择无关）⇒ 只能由当前设备记住并重放。</para>
/// <para> 用户从未在当前设备保存过灯光（磁盘无标记/无 .cfg）⇒ 什么都不下发，硬件状态可能来自官方控制台。</para>
/// <para> 跳过规则（当前设备 要求）：能力位自动判定不支持的通道、以及用户在设置里强制隐藏的通道，
/// 既不记忆也不重放 —— 否则会给不存在的灯带/Logo 发帧，或者把用户故意藏起来的通道又点亮。</para>
/// </summary>
internal static class LightingStartupRestore
{
    private const string KeyboardTopic = "Keyboard/Ctrl";
    private const string LightbarTopic = "HidLightbar/Ctrl";
    private const string LogoTopic = "HidLightbar_Logo/Ctrl";
    private const string HingeTopic = "HidLightbar_Hinge/Ctrl";
    private const string SyncTopic = "HidLightbar_Sync/Ctrl";

    /// <summary>设置页里「灯带 / Logo」行的显示方式键（auto/show/hide）。</summary>
    internal const string StripUiKey = "light_strip_ui";
    internal const string LogoUiKey = "light_logo_ui";

    private sealed class RestoreState
    {
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal int Epoch;
        internal long LastTick;
        internal bool FromWindow;
        internal bool Succeeded;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MechrevoHw,
        System.Collections.Concurrent.ConcurrentDictionary<string, RestoreState>> Restores = new();

    internal static async Task<bool> RestoreOnceAsync(MechrevoHw hw, string topic, bool fromWindow, Func<Task<bool>> apply)
    {
        var state = Restores.GetOrCreateValue(hw).GetOrAdd(topic, _ => new RestoreState());
        await state.Gate.WaitAsync();
        try
        {
            if (state.Succeeded && state.Epoch == hw.GcuConnectionEpoch && state.FromWindow != fromWindow
                && Environment.TickCount64 - state.LastTick < 9000) return true;
            if (WpfBackend.IsLightingTemporarilySuspended || IsLightOffOnBatteryNow()) return false;
            state.Succeeded = false;
            state.Epoch = hw.GcuConnectionEpoch;
            state.FromWindow = fromWindow;
            state.Succeeded = await apply();
            state.LastTick = Environment.TickCount64;
            return state.Succeeded;
        }
        finally { state.Gate.Release(); }
    }

    internal static async Task RunOnceAsync(MechrevoHw? hw)
    {
        try
        {
            if (hw == null)
            {
                Logger.WriteLine("[light-restore] 后端未就绪 ⇒ 跳过灯光重放");
                return;
            }
            if (!LightingSettingsStore.HasPersistedLightingIntent())
            {
                Logger.WriteLine("[light-restore] 磁盘上没有本机灯光设置 ⇒ 不覆盖固件状态");
                return;
            }
            if (WpfBackend.IsLightingTemporarilySuspended)
            {
                Logger.WriteLine("[light-restore] 灯光临时挂起中 ⇒ 本次不重放");
                return;
            }
            if (IsLightOffOnBatteryNow())
            {
                // 实测反馈：离电自动关灯之后再重启，灯应该保持熄灭（插电/唤醒由电源事件恢复）。
                Logger.WriteError("[light-restore] 离电自动关灯生效中 ⇒ 本次不点亮（保持熄灭）");
                return;
            }
            await RestoreKeyboardAsync(hw).ConfigureAwait(false);
            if (WpfBackend.IsLightingTemporarilySuspended || IsLightOffOnBatteryNow()) return;
            if (!await WaitForGcuLightbarReadyAsync(hw).ConfigureAwait(false))
            {
                Logger.WriteError("[light-restore] GCU 灯带尚未初始化（占位状态）⇒ 本次跳过灯带与联动灯效重放");
                return;
            }
            bool sharedLightbar = IsSamePhysicalLightbar(hw);
            await RestoreChannelAsync(hw, LightbarTopic, FeatureId.Lightbar, StripUiKey, WpfStrings.LightChannelLightbar).ConfigureAwait(false);
            if (!sharedLightbar)
                await RestoreChannelAsync(hw, LogoTopic, FeatureId.LogoLight, LogoUiKey, WpfStrings.LightChannelLogo).ConfigureAwait(false);
            await RestoreChannelAsync(hw, HingeTopic, FeatureId.HingeLight, null, WpfStrings.LightChannelHinge).ConfigureAwait(false);
            await RestoreChannelAsync(hw, SyncTopic, FeatureId.SyncLight, null, WpfStrings.LightChannelSync).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.WriteError("[light-restore] 灯光重放异常：" + ex.GetType().Name + " " + ex.Message);
        }
    }

    internal static bool SharesLightbar => IsSamePhysicalLightbar(WpfBackend.HwOrProgram);

    /// <summary>
    /// 等待 GCU 完成灯带初始化。GCU 正在初始化时会先返回 type=Normal 的占位状态；
    /// 此时不继续重放，避免向尚未创建的灯带对象下发效果。
    /// 如果后端完全没有灯带状态上报能力，则保持原有行为直接继续。
    /// </summary>
    private static async Task<bool> WaitForGcuLightbarReadyAsync(MechrevoHw hw)
    {
        if (!hw.IsGcuConnected || FeatureGate.Get(FeatureId.Lightbar, hw).Channel != BackendChannel.Gcu)
        {
            return true;
        }
        int placeholderAttempts = 0;
        for (int attempt = 0; attempt < 40; attempt++)
        {
            if (hw.HasResolvedLightbarType)
            {
                return true;
            }
            if (hw.LightbarStatusPlaceholderSeen && ++placeholderAttempts >= 15)
            {
                return false;
            }
            await Task.Delay(100).ConfigureAwait(false);
        }
        return true;
    }

    private static bool IsSamePhysicalLightbar(MechrevoHw? hw)
    {
        try
        {
            if (hw == null || !WpfBackend.LightbarDedupEnabled || hw.LightbarStatusDivergedEver
                || hw.SupportsLogoLight || hw.LightbarMbLogoSupport == true
                || FeatureGate.Get(FeatureId.Lightbar, hw).Channel != BackendChannel.Gcu
                || FeatureGate.Get(FeatureId.LogoLight, hw).Channel is BackendChannel.Ec or BackendChannel.LocalHid)
                return false;

            string? strip = hw.LightbarStatusFingerprint("HidLightbar/Status");
            string? logo = hw.LightbarStatusFingerprint("HidLightbar_Logo/Status");
            return strip != null && string.Equals(strip, logo, StringComparison.Ordinal)
                && !string.Equals(strip, "type=-|powerStatus=-|power=-|light=-|brightNess=-", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>离电自动关灯是否正在生效（设置开 + 当前吃电池）。</summary>
    private static bool IsLightOffOnBatteryNow()
    {
        if (!MROToolkit.AppConfig.Is("lighting_off_on_battery"))
        {
            return false;
        }
        try
        {
            return System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus
                != System.Windows.Forms.PowerLineStatus.Online;
        }
        catch
        {
            return false;
        }
    }

    internal static async Task RestoreKeyboardAsync(MechrevoHw hw)
    {
        if (MROToolkit.Desktop.Services.TopLapRgbHostService.IsKeyboardLightingTopLapRgbSelected)
        {
            // TopLapRGB 接管键盘灯时由它负责恢复灯效，这里不再下发原生键盘电源/帧。
            Logger.WriteLine("[light-restore] 键盘：TopLapRGB 接管中 ⇒ 跳过 MRT 原生键盘恢复");
            return;
        }
        if (KeyboardChannelPolicy.IsHidKeyboard(hw))
        {
            // 设备一就绪就重放，不再固定干等 5 秒：每 200ms 试一次连接，最多 5 秒兜底。
            for (int attempt = 0; attempt < 25; attempt++)
            {
                if (WpfBackend.TryEnsureHidKeyboardReady())
                {
                    break;
                }
                await Task.Delay(200).ConfigureAwait(false);
            }
        }
        else
        {
            // EC 单区只需等灯控初始化。
            await Task.Delay(3000).ConfigureAwait(false);
        }
        if (MROToolkit.Desktop.Services.TopLapRgbHostService.IsKeyboardLightingTopLapRgbSelected)
        {
            Logger.WriteLine("[light-restore] 键盘：等待期间已切换到 TopLapRGB ⇒ 跳过原生键盘恢复");
            return;
        }
        if (!LightingSettingsStore.TryLoad(KeyboardTopic, out LightChannelSettings saved))
        {
            Logger.WriteLine("[light-restore] 键盘：本机没有保存过键盘灯设置 ⇒ 不覆盖固件状态");
            return;
        }
        if (!saved.PowerExplicit)
        {
            Logger.WriteLine("[light-restore] 键盘：没有保存过开关状态 ⇒ 不覆盖固件状态");
            return;
        }
        bool independentHid = KeyboardChannelPolicy.IsIndependentHidKeyboard(hw);
        if (!independentHid && MROToolkit.Hardware.EcKeyboardLight.IsWhiteOnly)
        {
            // 白光键盘只有 1~2 档亮度，不能拿单区/RGB 那套（效果 + 0~4 档 + 颜色）去重放，
            // 否则会把颜色通道和亮度字节一起写坏，白光反而点不亮。
            int whiteLevel = saved.Light <= 0 || saved.Light >= 3 ? 2 : 1;
            bool whiteOk = MROToolkit.Hardware.EcKeyboardLight.TryApply(saved.PowerOn, whiteLevel);
            Logger.WriteError("[light-restore] 白光键盘按保存设置重放" + (whiteOk ? "成功" : "失败（不重试）")
                + "（档位=" + whiteLevel + " 电源=" + (saved.PowerOn ? "开" : "关") + "）");
            return;
        }
        if (KeyboardChannelPolicy.IsHidKeyboard(hw))
        {
            //  只发帧不会把背光点起来：固件键盘电源还关着的时候，灯要等手动拨一次开关才亮。
            //    重放前按保存态先补一次电源，走与手动开关同一条路；NUC/UMI 键盘链路不动。
            if (!independentHid && hw.IsNucUmiFamily != true)
            {
                bool powerOk = false;
                bool powerAttempted = false;
                if (WpfBackend.Service is { } kbdSvc)
                {
                    powerAttempted = true;
                    try
                    {
                        powerOk = await kbdSvc.SetKeyboardPower(saved.PowerOn).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        Logger.WriteError("[light-restore] 键盘电源恢复异常：" + ex.GetType().Name + " " + ex.Message);
                    }
                }
                Logger.WriteError("[light-restore] 键盘电源按保存状态恢复 on=" + saved.PowerOn + " ⇒ "
                    + (!powerAttempted ? "未下发（键盘服务不可用）" : powerOk ? "已下发" : "未确认"));
            }
            bool hidOk = WpfBackend.ReapplySavedKeyboardRgb(saved.PowerOn, saved.Effect, saved.Light, saved.BrightnessPct, independentHid);
            Logger.WriteError("[light-restore] 单键 RGB 按保存设置重放" + (hidOk ? "成功" : "失败（不重试）")
                + "（效果=" + saved.Effect + " 亮度=" + saved.RestoreBrightnessPercent + "%"
                + (saved.BrightnessPct >= 0 ? "·精确值" : "·档位折算")
                + " 电源=" + (saved.PowerOn ? "开" : "关") + "）");
            return;
        }
        //  固件重启后「读回来的开关态」不可信（常常恒 false）⇒ 按保存态无条件重发一次；
        //   不再像旧版那样 hw.KeyboardPower == saved.PowerOn 就跳过（实测反馈的「点了没反应/效果丢失」就出在这）。
        bool ok;
        //  EC 单区键盘：关灯要连同颜色通道一起清，只写亮度字节会留下“灯还亮着”的颜色。
        //   开机时灯控还没初始化完（Active 可能还是 false），这里先按单区判据把通道路径定下来，
        //   保证记住的是“关”时启动也真的把灯关掉。
        bool singleZoneKeyboard = NucKeyboardLighting.IsSingleZone();
        if (singleZoneKeyboard && !TongfangEcKeyboard.Active)
        {
            TongfangEcKeyboard.MarkActive();
        }
        if (TongfangEcKeyboard.Active)
        {
            ok = TongfangEcKeyboard.ApplyFromSettings(saved.Effect, saved.PowerOn, WpfBackend.MapPercentToLevel(saved.RestoreBrightnessPercent));
        }
        else if (EcKeyboardLight.IsChannelAvailable())
        {
            ok = EcKeyboardLight.TrySetPower(saved.PowerOn);
        }
        else
        {
            MechrevoService? service = WpfBackend.Service;
            ok = service != null && await service.SetKeyboardPower(saved.PowerOn).ConfigureAwait(false);
            if (ok && saved.PowerOn && service != null)
            {
                try
                {
                    await service.SetKeyboardEffect(saved.Effect, saved.Light, saved.Speed, "None", (System.Drawing.Color?)null, true).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Logger.WriteLine("[light-restore] 键盘效果下发异常（已吞掉）：" + ex.GetType().Name);
                }
            }
        }
        Logger.WriteError("[light-restore] 键盘灯按保存设置重放" + (ok ? "成功" : "失败（不重试）")
            + "（效果=" + saved.Effect + " 亮度=" + saved.Light + " 电源=" + (saved.PowerOn ? "开" : "关") + "）");
    }

    /// <summary>灯带/Logo/铰链/同步：先过滤（不支持 / 用户隐藏 / 无保存 / 未显式），再按通道下发。</summary>
    private static async Task RestoreChannelAsync(MechrevoHw hw, string topic, FeatureId feature, string? uiModeKey, string label)
    {
        BackendChannel channel = FeatureGate.Get(feature, hw).Channel;
        if (channel == BackendChannel.None && feature == FeatureId.Lightbar
            && (hw.UsesUmiLightbar || IteLightingLocal.EcDirectLightbarSupported))
        {
            channel = BackendChannel.LocalHid;
        }
        if (channel == BackendChannel.None)
        {
            Logger.WriteLine("[light-restore] " + label + "：能力位自动判定不支持（" + feature + " ⇒ channel=None）⇒ 跳过记忆与重放");
            return;
        }
        if (uiModeKey != null)
        {
            string mode = MROToolkit.AppConfig.GetString(uiModeKey) ?? "auto";
            if (string.Equals(mode, "hide", StringComparison.OrdinalIgnoreCase))
            {
                Logger.WriteLine("[light-restore] " + label + "：用户在设置里强制隐藏（" + uiModeKey + "=hide）⇒ 跳过记忆与重放");
                return;
            }
        }
        if (!LightingSettingsStore.TryLoad(topic, out LightChannelSettings saved))
        {
            Logger.WriteLine("[light-restore] " + label + "：本机没有保存过该通道 ⇒ 不动固件状态");
            return;
        }
        if (!saved.PowerExplicit)
        {
            Logger.WriteLine("[light-restore] " + label + "：没有保存过开关状态 ⇒ 不动固件状态");
            return;
        }
        bool ok = await RestoreOnceAsync(hw, topic, false, () => ApplyChannelAsync(hw, topic, channel, saved, label)).ConfigureAwait(false);
        Logger.WriteError("[light-restore] " + label + " 按保存设置重放" + (ok ? "成功" : "失败（不重试）")
            + "（效果=" + saved.Effect + " 亮度=" + saved.Light + " 电源=" + (saved.PowerOn ? "开" : "关") + "）");
    }

    /// <summary>本地 HID 通道失败时把原因写进日志（成功只留主日志，保持精简）。</summary>
    private static void LogLocalDetail(string label, bool ok, string detail)
    {
        if (!ok && !string.IsNullOrEmpty(detail))
        {
            Logger.WriteLine("[light-restore] " + label + " 本地通道失败原因：" + detail);
        }
    }

    private static async Task<bool> ApplyChannelAsync(MechrevoHw hw, string topic, BackendChannel channel, LightChannelSettings saved, string label)
    {
        try
        {
            if (hw.UsesUmiLightbar && string.Equals(topic, LightbarTopic, StringComparison.Ordinal))
            {
                // NUC X15 专用灯带：当前设备 EC/固件写 + 回读，先开关再效果（与 BackendProbe 同一顺序）。
                bool powerOk = UmiLightbar.SetPower(saved.PowerOn);
                bool effectOk = !saved.PowerOn || !powerOk
                    || UmiLightbar.SetEffect(saved.Effect, System.Drawing.Color.FromArgb(saved.ColorArgb), saved.Light);
                return powerOk && effectOk;
            }
            if (string.Equals(topic, LogoTopic, StringComparison.Ordinal))
            {
                LogoApplyResult logoResult = await LogoLightControl.ApplySavedAsync(
                    hw, WpfBackend.Service, saved).ConfigureAwait(false);
                LogLocalDetail(label, logoResult.Ok, logoResult.Detail);
                return logoResult.Ok;
            }
            if (channel == BackendChannel.LocalHid)
            {
                int colorArgb = saved.ColorArgb;
                if (string.Equals(topic, LightbarTopic, StringComparison.Ordinal))
                {
                    bool barOk = IteLightingLocal.TryApplyLightbar(saved.Effect, saved.PowerOn, saved.Light, saved.Speed, colorArgb, out string barDetail);
                    LogLocalDetail(label, barOk, barDetail);
                    return barOk;
                }
                if (string.Equals(topic, HingeTopic, StringComparison.Ordinal))
                {
                    bool hingeOk = IteLightingLocal.TryApplyHinge(saved.Effect, saved.PowerOn, saved.Light, saved.Speed, colorArgb, out string hingeDetail);
                    LogLocalDetail(label, hingeOk, hingeDetail);
                    return hingeOk;
                }
                Logger.WriteLine("[light-restore] " + label + "：本地通道没有同步灯下发入口 ⇒ 跳过");
                return false;
            }
            MechrevoService? service = WpfBackend.Service;
            if (service == null)
            {
                return false;
            }
            bool ok = await service.SetLightPower(topic, saved.PowerOn).ConfigureAwait(false);
            if (!ok || !saved.PowerOn)
            {
                return ok;
            }
            System.Drawing.Color? color = System.Drawing.Color.FromArgb(saved.ColorArgb);
            return await service.SetLightEffect(topic, saved.Effect, saved.Light, saved.Speed, "None", color, true).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[light-restore] " + label + " 下发异常：" + ex.GetType().Name + " " + ex.Message);
            return false;
        }
    }
}
