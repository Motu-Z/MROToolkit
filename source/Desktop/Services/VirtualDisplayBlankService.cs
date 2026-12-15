using System;
using System.Threading.Tasks;
using MROToolkit;
using MROToolkit.Display;
using Microsoft.Win32;
using System.Windows.Forms;

namespace MROToolkit.Desktop.Services;

internal static class VirtualDisplayBlankService
{
    private static bool _powerEventsAttached;

    private static bool _shutdown;

    internal static bool IsActive => VirtualDisplayBlank.IsActive;

    internal static void InitializeStartupCleanup()
    {
        _ = Task.Run(() =>
        {
            try
            {
                VirtualDisplayBlank.CleanupResidualOnStartup();
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[blank] 启动残留清理失败（不影响启动）：" + ex.GetType().Name + " " + ex.Message);
            }
        });
    }

    internal static void AttachPowerEvents()
    {
        if (_powerEventsAttached)
        {
            return;
        }
        _powerEventsAttached = true;
        try
        {
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            Logger.WriteLine("[blank] 已挂电源事件（Suspend→AbortOnSuspend / Resume→RestoreImmediate）");
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[blank] 挂电源事件失败（不影响启动）：" + ex.GetType().Name + " " + ex.Message);
        }
    }

    private static void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        try
        {
            if (e.Mode == PowerModes.Suspend)
            {
                VirtualDisplayBlank.AbortOnSuspend();
                Logger.WriteLine("[blank] 睡眠前清理息屏状态（等价旧 PBT_APMSUSPEND → AbortOnSuspend）");
            }
            else if (e.Mode == PowerModes.Resume)
            {
                VirtualDisplayBlank.RestoreImmediate();
                Logger.WriteLine("[blank] 唤醒后恢复显示（等价旧 PBT_APMRESUMEAUTOMATIC → RestoreImmediate）");
            }
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[blank] 电源事件处理失败：" + ex.GetType().Name + " " + ex.Message);
        }
    }

    /// <summary>最近一次息屏拒绝/失败原因（供 UI/OSD 使用）。</summary>
    internal static string LastError { get; private set; } = "";

    /// <summary>只有“单个内屏 + 没有外接屏”才允许息屏。</summary>
    internal static bool IsSingleInternalDisplay(out string reason)
    {
        reason = "";
        try
        {
            Screen[] screens = Screen.AllScreens;
            if (screens.Length != 1)
            {
                reason = "外接显示器时“息屏（不睡眠）”不可用（仅内屏可用）";
                return false;
            }
            string? laptop = MROToolkit.Display.ScreenNative.FindLaptopScreen(false);
            if (string.IsNullOrWhiteSpace(laptop))
            {
                reason = "未识别到内屏，已取消息屏";
                return false;
            }
            if (!string.Equals(screens[0].DeviceName, laptop, StringComparison.OrdinalIgnoreCase))
            {
                reason = "当前不是内屏，“息屏（不睡眠）”不可用（仅内屏可用）";
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            reason = "显示拓扑检测失败：" + ex.GetType().Name;
            return false;
        }
    }

    internal static bool TryHandleQuickSwitch(string key, bool on, out bool confirmed)
    {
        confirmed = false;
        if (!string.Equals(key, "monitoroff", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (!on)
        {
            return true;
        }
        if (!IsSingleInternalDisplay(out string reason))
        {
            LastError = reason;
            Logger.WriteError("[blank] " + reason);
            try
            {
                MROToolkit.Desktop.ToastService.Show(reason, failure: true);
            }
            catch
            {
            }
            return true;
        }
        string? error = StartBlank();
        LastError = error ?? "";
        if (error != null)
        {
            try
            {
                MROToolkit.Desktop.OsdService.Show("\uE7F4", "息屏", error);
            }
            catch
            {
            }
        }
        confirmed = error == null;
        return true;
    }

    internal static string? StartBlank()
    {
        try
        {
            string? error = VirtualDisplayBlank.Start();
            if (error != null)
            {
                Logger.WriteLine("SCREEN_BLANK_FAILED: " + error);
            }
            return error;
        }
        catch (Exception ex)
        {
            Logger.WriteLine("Screen blank failed: " + ex.Message);
            return ex.Message;
        }
    }

    /// <summary>立即恢复显示（等价旧 <c>VirtualDisplayBlank.RestoreImmediate()</c>；幂等）。</summary>
    internal static void RestoreImmediate()
    {
        try
        {
            VirtualDisplayBlank.RestoreImmediate();
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[blank] RestoreImmediate 失败：" + ex.GetType().Name + " " + ex.Message);
        }
    }

    internal static void Shutdown()
    {
        if (_shutdown)
        {
            return;
        }
        _shutdown = true;
        RestoreImmediate();
        if (_powerEventsAttached)
        {
            _powerEventsAttached = false;
            try
            {
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[blank] 解挂电源事件失败：" + ex.GetType().Name + " " + ex.Message);
            }
        }
    }
}
