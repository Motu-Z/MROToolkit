using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using MROToolkit;
using MROToolkit.Hardware;
using MROToolkit.Desktop.Resources;

namespace MROToolkit.Desktop.Services;

internal interface IQuickSwitchService
{
    /// <summary>「更多开关」分组目录（顺序 = 渲染顺序）。</summary>
    IReadOnlyList<QuickSwitchGroup> Groups { get; }

    /// <summary>全部开关项（扁平，去分组；供磁贴选择器等使用）。</summary>
    IReadOnlyList<QuickSwitchItem> AllItems { get; }

    bool Supports(string key);

    /// <summary>读取开关状态；未连接/读不到 ⇒ false。</summary>
    bool GetState(string key);

    /// <summary>下发开关目标值；返回后端确认结果。</summary>
    Task<ServiceResult> SetAsync(string key, bool on);

    Task<ServiceResult> ToggleAsync(string key);
}

/// <inheritdoc />
internal sealed class QuickSwitchService : IQuickSwitchService
{
    private static readonly QuickSwitchGroup[] GroupCatalog =
    {
        new(WpfStrings.QuickGroupInput, new QuickSwitchItem[]
        {
            new("touchpad", WpfStrings.QuickTouchpad),
            new("wifi", "WiFi"),
            new("bt", WpfStrings.QuickBluetooth),
            new("webcam", WpfStrings.QuickWebcam),
            new("micmute", WpfStrings.QuickMicMute),
            new("numpad", WpfStrings.QuickNumpad),
            new("touchpadtoggle", WpfStrings.QuickTouchpadToggle)
        }),
        new(WpfStrings.QuickGroupKeyboard, new QuickSwitchItem[]
        {
            new("winkey", WpfStrings.QuickWinKey),
            new("fnkey", WpfStrings.QuickFnKey),
            new("capslock", WpfStrings.QuickCapsLock),
            new("osd", WpfStrings.QuickOsd),
            new("gcuosd", WpfStrings.QuickGcuOsd),
            new("copilot", WpfStrings.QuickCopilot)
        }),
        new(WpfStrings.QuickGroupPower, new QuickSwitchItem[]
        {
            new("usb", WpfStrings.QuickUsb),
            new("acrecovery", WpfStrings.QuickAcRecovery),
            new("highperf", WpfStrings.QuickHighPerf),
            new("apuboost", WpfStrings.QuickApuBoost),
            new("fanboost", WpfStrings.QuickFanBoost),
            new("deepsleep", WpfStrings.QuickDeepSleep),
            new("gamewhitelist", WpfStrings.QuickGameWhitelist),
            new("cpuadvperf", WpfStrings.QuickCpuAdvPerf),
            new("transparency", WpfStrings.QuickTransparency),
            new("darktheme", WpfStrings.QuickDarkTheme),
            new("monitoroff", WpfStrings.QuickMonitorOff),
            new("winupdate", WpfStrings.QuickWinUpdate)
        }),
        new(WpfStrings.QuickGroupSleep, new QuickSwitchItem[]
        {
            new("sleepnetoff", WpfStrings.QuickSleepNetOff),
            new("sleepaway", WpfStrings.QuickSleepAway),
            new("sleepsysreq", WpfStrings.QuickSleepSysReq),
            new("sleeprtcwake", WpfStrings.QuickSleepRtcWake),
            new("sleepdeep", WpfStrings.QuickSleepDeep),
            new("sleephibernate", WpfStrings.QuickSleepHibernate)
        })
    };

    private static readonly QuickSwitchItem[] FlatCatalog =
        GroupCatalog.SelectMany(static group => group.Items).ToArray();

    private readonly BackendAccessor _backend;

    internal QuickSwitchService(BackendAccessor backend)
    {
        _backend = backend;
    }

    public IReadOnlyList<QuickSwitchGroup> Groups => GroupCatalog;

    public IReadOnlyList<QuickSwitchItem> AllItems => FlatCatalog;

    internal static IReadOnlyList<QuickSwitchItem> CustomButtonQuickItems()
    {
        return FlatCatalog
            .Where(static item => !item.Key.StartsWith("sleep", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(item.Key, "deepsleep", StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    internal static string DisplayLabel(string key)
    {
        foreach (QuickSwitchGroup group in GroupCatalog)
        {
            foreach (QuickSwitchItem item in group.Items)
            {
                if (string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                return NormalizeLabel(item.Key, item.Label);
                }
            }
        }
        return Label(key, key);
    }

    /// <summary>文案与语义对齐：麦克风开关已改为"开=可用"，旧译名不再显示。</summary>
    private static string NormalizeLabel(string key, string label)
    {
        if (string.Equals(key, "micmute", StringComparison.OrdinalIgnoreCase)
            && label.Contains("静音", StringComparison.Ordinal))
        {
            return "麦克风";
        }
        return label;
    }

    internal static string Label(string key, string? fallback = null)
    {

        if (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase))
        {
            return string.IsNullOrWhiteSpace(fallback) ? (key ?? string.Empty) : fallback!;
        }

        string text = (key ?? string.Empty).ToLowerInvariant() switch
        {
            "touchpad" => WpfStrings.QuickTouchpad,
            "wifi" => WpfStrings.QuickWifi,
            "bt" => WpfStrings.QuickBluetooth,
            "webcam" => WpfStrings.QuickWebcam,
            "micmute" => WpfStrings.QuickMicMute,
            "numpad" => WpfStrings.QuickNumpad,
            "touchpadtoggle" => WpfStrings.QuickTouchpadToggle,
            "winkey" => WpfStrings.QuickWinKey,
            "fnkey" => WpfStrings.QuickFnKey,
            "backlightalways" => WpfStrings.QuickBacklightAlways,
            "capslock" => WpfStrings.QuickCapsLock,
            "osd" => WpfStrings.QuickOsd,
            "gcuosd" => WpfStrings.QuickGcuOsd,
            "copilot" => WpfStrings.QuickCopilot,
            "usb" => WpfStrings.QuickUsb,
            "acrecovery" => WpfStrings.QuickAcRecovery,
            "highperf" => WpfStrings.QuickHighPerf,
            "apuboost" => WpfStrings.QuickApuBoost,
            "fanboost" => WpfStrings.QuickFanBoost,
            "deepsleep" => WpfStrings.QuickDeepSleep,
            "gamewhitelist" => WpfStrings.QuickGameWhitelist,
            "cpuadvperf" => WpfStrings.QuickCpuAdvPerf,
            "transparency" => WpfStrings.QuickTransparency,
            "darktheme" => WpfStrings.QuickDarkTheme,
            "monitoroff" => WpfStrings.QuickMonitorOff,
            "winupdate" => WpfStrings.QuickWinUpdate,
            "sleepnetoff" => WpfStrings.QuickSleepNetOff,
            "sleepaway" => WpfStrings.QuickSleepAway,
            "sleepsysreq" => WpfStrings.QuickSleepSysReq,
            "sleeprtcwake" => WpfStrings.QuickSleepRtcWake,
            "sleepdeep" => WpfStrings.QuickSleepDeep,
            "sleephibernate" => WpfStrings.QuickSleepHibernate,
            _ => string.Empty
        };
        if (!string.IsNullOrEmpty(text))
        {
            return text;
        }
        return string.IsNullOrWhiteSpace(fallback) ? (key ?? string.Empty) : fallback!;
    }

    internal static string? Tooltip(string key) => string.Equals(key, "winkey", StringComparison.OrdinalIgnoreCase)
        ? WpfStrings.L("仅内置键盘禁用", "Only the built-in keyboard is disabled")
        : null;

    internal static string GroupTitle(string title) => title switch
    {
        "输入设备" => WpfStrings.QuickGroupInput,
        "键盘与热键" => WpfStrings.QuickGroupKeyboard,
        "电源与系统" => WpfStrings.QuickGroupPower,
        "睡眠省电" => WpfStrings.QuickGroupSleep,
        _ => title
    };

    public bool Supports(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }
        if (string.Equals(key, "osd", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (_backend.Probe is { IsIp3Mold: true } ip3Probe)
        {
            return ip3Probe.SupportsQuick(key);
        }
        // 以下开关是纯 Windows/本地通道，不依赖 GCU/EC。
        if (string.Equals(key, "capslock", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "numpad", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (string.Equals(key, "apuboost", StringComparison.OrdinalIgnoreCase))
        {
            return CpuVendor.IsAmd;
        }
        if (string.Equals(key, "micmute", StringComparison.OrdinalIgnoreCase))
        {
            return MROToolkit.Helpers.MicrophoneService.Available;
        }
        BackendProbe? probe = _backend.Probe;
        if (probe == null)
        {
            return false;
        }
        if (string.Equals(key, "gcuosd", StringComparison.OrdinalIgnoreCase))
        {
            return IsGcuMachine();
        }
        // Copilot 键锁在部分 GCU 固件里不回 Status 字段，但命令仍可下发；
        // 只要 GCU 机型存在就保留入口，星耀本地通道也单独放行。
        if (string.Equals(key, "copilot", StringComparison.OrdinalIgnoreCase))
        {
            return probe.SupportsQuick(key)
                || IsGcuMachine()
                || MROToolkit.Hardware.XingyaoQuickSwitch.IsApplicable(_backend.Hw);
        }
        return probe.SupportsQuick(key) || IsBaolongdaFanBoost(key);
    }

    public bool GetState(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }
        if (string.Equals(key, "osd", StringComparison.OrdinalIgnoreCase))
        {
            return AppConfig.Get("lm_osd_enabled", 1) != 0;
        }
        BackendProbe? probe = _backend.Probe;
        if (probe == null)
        {
            return false;
        }
        if (string.Equals(key, "gcuosd", StringComparison.OrdinalIgnoreCase))
        {
            // GCU-OSD 是 GCU 自己的 OSD，不是 LM OSD。
            return probe.QuickState("gcuosd");
        }

        if (IsBaolongdaFanBoost(key))
        {
            return MechrevoHw.FanBoostActive;
        }
        return probe.QuickState(key);
    }

    /// <summary>GCU-OSD 只属于 GCU 机型；宝龙达/无 GCU 机型不显示。</summary>
    private bool IsGcuMachine()
    {
        try
        {
            if (_backend.Hw?.UsesBaolongda == true)
            {
                return false;
            }
            // 只看实际 GCU 连接；EC 实验/仅登记变体但没有 GCU 服务时不显示 GCU-OSD。
            return _backend.Probe?.IsGcuConnected == true || _backend.Hw?.IsGcuConnected == true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<ServiceResult> SetAsync(string key, bool on)
    {
        if (string.Equals(key, "osd", StringComparison.OrdinalIgnoreCase))
        {
            AppConfig.Set("lm_osd_enabled", on ? 1 : 0);
            AppConfig.Flush();

            Logger.WriteError("[osd] 本地 OSD 总开关=" + (on ? "开" : "关")
                + "（lm_osd_enabled=" + AppConfig.Get("lm_osd_enabled", 1) + "）");
            if (on)
            {
                MROToolkit.Desktop.OsdService.Show("\uE7F4", WpfStrings.QuickOsd, WpfStrings.StateOn);
            }
            return ServiceResult.Success(on ? WpfStrings.QuickResultOn : WpfStrings.QuickResultOff);
        }
        string backendKey = key;
        BackendProbe? probe = _backend.Probe;
        if (probe == null)
        {
            return ServiceResult.Fail(WpfStrings.QuickBackendOffline);
        }
        if (string.Equals(key, "monitoroff", StringComparison.OrdinalIgnoreCase) && on
            && !MROToolkit.Desktop.Services.VirtualDisplayBlankService.IsSingleInternalDisplay(out string monitorReason))
        {
            MROToolkit.Desktop.ToastService.Show(monitorReason, failure: true);
            return ServiceResult.Fail(monitorReason);
        }
        if (!Supports(key))
        {
            return ServiceResult.Fail(WpfStrings.QuickUnsupported + key);
        }
        try
        {
            bool ok;
            if (IsBaolongdaFanBoost(key))
            {
                MechrevoHw? hw = _backend.Hw;
                if (hw == null)
                {
                    return ServiceResult.Fail(WpfStrings.QuickBackendOffline);
                }
                (bool handled, bool confirmed) = await Task.Run(() =>
                {
                    bool h = hw.TrySetFanBoostViaBackend(on, out bool c);
                    return (h, c);
                }).ConfigureAwait(false);
                if (!handled)
                {
                    return ServiceResult.Fail(WpfStrings.QuickFanBoostBackendUnavailable);
                }
                return confirmed
                    ? ServiceResult.Success(on ? WpfStrings.QuickFanBoostOnConfirmed : WpfStrings.QuickFanBoostOffConfirmed)
                    : ServiceResult.Fail(on ? WpfStrings.QuickFanBoostOnUnconfirmed : WpfStrings.QuickFanBoostOffUnconfirmed);
            }
            ok = await probe.SwitchQuickAsync(backendKey, on).ConfigureAwait(false);
            // Wi-Fi / 蓝牙在部分后端没有可靠回读（命令发出但 confirmed=false）；

            bool forceOsd = string.Equals(key, "wifi", StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, "bt", StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, "touchpad", StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, "touchpadtoggle", StringComparison.OrdinalIgnoreCase);
            // 麦克风提示由 Core 的静音状态变更通知触发。
            if ((ok || forceOsd) && !string.Equals(key, "micmute", StringComparison.OrdinalIgnoreCase))
            {
                MROToolkit.Desktop.OsdService.ShowQuickSwitch(key, on);
            }
            return ok
                ? ServiceResult.Success(on ? WpfStrings.QuickResultOn : WpfStrings.QuickResultOff)
                : ServiceResult.Fail(WpfStrings.QuickUnconfirmed + key);
        }
        catch (Exception ex)
        {
            return ServiceResult.Fail(WpfStrings.QuickApplyFailed + ex.GetType().Name);
        }
    }

    public async Task<ServiceResult> ToggleAsync(string key)
    {
        return await SetAsync(key, !GetState(key)).ConfigureAwait(false);
    }

    private bool IsBaolongdaFanBoost(string key)
    {
        return string.Equals(key, "fanboost", StringComparison.OrdinalIgnoreCase) && _backend.IsBaolongda;
    }
}
