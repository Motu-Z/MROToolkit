using System;
using System.Threading.Tasks;
using MROToolkit;
using MROToolkit.Hardware;
using MROToolkit.Hardware.Architecture;

namespace MROToolkit.Desktop.Services;

internal static class DisplayToggleRestore
{

    private const int RetryDelayMs = 1000;

    internal static async Task RunOnceAsync()
    {
        try
        {
            // 只对"同方系"重放：星耀走 WMAA、宝龙达走 WMI 邮箱、NUC/UMI 走本地 HID，
            // 那些机型的寄存器位置与同方通道不同，不能套同一组命令。
            var backend = WpfBackend.ActiveBackendKind;
            bool ecLocal = backend == BackendKind.TongfangEc || backend == BackendKind.TongfangGcu;
            if (!ecLocal)
            {
                Logger.WriteLine("[display-restore] 当前后端=" + backend + " ⇒ 屏幕开关由该后端自行恢复，跳过");
                return;
            }

            int ld = AppConfig.Get(MechrevoService.LocalDimmingSavedKey, -1);
            if (ld >= 0)
            {
                bool want = ld != 0;
                bool ok = await SendAsync(want, localDimming: true).ConfigureAwait(false);
                Logger.WriteError("[display-restore] 分区控光按记忆重放=" + (want ? "开" : "关")
                    + " ⇒ " + (ok ? "成功" : "失败（补发一次仍失败）"));
            }
            else
            {
                Logger.WriteLine("[display-restore] 本机没有分区控光记忆 ⇒ 不改固件状态");
            }

            // LCD Overdrive：同一条通道判据与同一个下发入口，避免重放和实际点击走两套。
            int od = AppConfig.Get(MechrevoService.LcdOverdriveSavedKey, -1);
            if (od >= 0)
            {
                bool want = od != 0;
                bool ok = await SendAsync(want, localDimming: false).ConfigureAwait(false);
                Logger.WriteError("[display-restore] LCD Overdrive 按记忆重放=" + (want ? "开" : "关")
                    + " ⇒ " + (ok ? "成功" : "失败（补发一次仍失败）"));
            }
            else
            {
                Logger.WriteLine("[display-restore] 本机没有 OD 记忆 ⇒ 不改固件状态");
            }
        }
        catch (Exception ex)
        {
            Logger.WriteError("[display-restore] 恢复屏幕开关失败：" + ex.GetType().Name + " " + ex.Message);
        }
        finally
        {

            WpfBackend.MarkDisplayToggleReplayDone();
        }
    }

    /// <summary>按记忆下发一次，失败补发一次（开机早期 ACPI 桥可能还没排队好）。</summary>
    private static async Task<bool> SendAsync(bool on, bool localDimming)
    {
        bool ok = localDimming
            ? await WpfBackend.SwitchLocalDimmingAsync(on).ConfigureAwait(false)
            : await WpfBackend.SwitchLcdOverdriveAsync(on).ConfigureAwait(false);
        if (!ok)
        {
            await Task.Delay(RetryDelayMs).ConfigureAwait(false);
            ok = localDimming
                ? await WpfBackend.SwitchLocalDimmingAsync(on).ConfigureAwait(false)
                : await WpfBackend.SwitchLcdOverdriveAsync(on).ConfigureAwait(false);
        }
        return ok;
    }
}
