// 只做后端就绪后的启动恢复调度；不创建/不修改任何窗口，不改 MainWindow/OriginalStyleWindow。
using System;
using System.Threading;
using System.Threading.Tasks;
using MROToolkit;
using MROToolkit.Hardware;

namespace MROToolkit.Desktop.Services;

internal static class StartupRecoveryService
{
    private static int _scheduled;

    internal static void Schedule()
    {
        if (Interlocked.Exchange(ref _scheduled, 1) != 0)
        {
            return;
        }
	// CPU 调节使用独立通路，启动下发无需等待整机后端。
	_ = Task.Run(ApplyCpuTuningEarly);

        _ = Task.Run(RunAsync);
    }

	/// <summary>按处理器类型恢复已保存的 CPU 调节值，由后端检查开关与可写能力。</summary>
	private static void ApplyCpuTuningEarly()
	{
		try
		{
			RuntimeCpuTuning.ApplySavedOnStartup();
			if (RuntimeCpuTuning.SkippedByGuard)
			{
				try
				{
					ToastService.Show(RuntimeCpuTuning.IsIntel()
						? "Intel 电压：上次非正常关机，已关闭开机自动应用。"
						: "分核负压：上次非正常关机，本次未自动应用（自动应用开关已关闭）", failure: true);
				}
				catch
				{
				}
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[startup-recovery] CPU 调节启动应用失败：" + ex.GetType().Name + " " + ex.Message);
		}
	}

    private static async Task RunAsync()
    {
        Try("IsolationGuard", GcuEcMode.RefreshIsolationGuard);
        MechrevoHw? hw = await WaitForConnectedHwAsync(TimeSpan.FromSeconds(60)).ConfigureAwait(false);
        if (hw == null)
        {
            Logger.WriteLine("[startup-recovery] 后端 60s 内未连接 ⇒ 跳过启动恢复（不重试）");
            return;
        }
        Logger.WriteLine("[startup-recovery] 后端已连接 ⇒ 开始启动恢复");

        // GCU 模式下已开启隔离则只关界面，不动 GCU 服务。
        Try("OfficialConsoleIsolation.AlignBeforeReady", () =>
        {
            if (WpfBackend.EcModeActive)
            {
                (bool ok, string detail) = MROToolkit.Helpers.OfficialConsoleIsolation.EnsureEcModeIsolation();
                Logger.WriteLine("[startup-recovery] EC 模式隔离对齐 ⇒ " + (ok ? "完成" : "未完全生效")
                    + " · " + detail);
                Logger.WriteLine("[startup-recovery] 按键上报=" + MROToolkit.Hardware.GcuEcExperimental.TryEnableHotkeyNotify());
            }
            else
            {
                (bool ok, string detail) = MROToolkit.Helpers.OfficialConsoleIsolation.EnsureGcuModeUiIsolation();
                Logger.WriteLine("[startup-recovery] GCU 模式界面隔离 ⇒ " + (ok ? "完成" : "未完成") + " · " + detail);
            }
        });

        Try("PerfModeService.EnsureCreated", () =>
        {

            if (MROToolkit.Mode.PerfModeService.Instance == null)
            {
                bool created = WpfBackend.EnsurePerfModeService();
                Logger.WriteLine("[startup-recovery] 自定义档服务创建=" + created);
            }
        });

        Try("BatteryLimitRestore.RunOnce", () =>
        {
            // 宝龙达：正常启动时的限充核对（旧 Program.ScheduleIdleBackendWarmup 路径）；

            BatteryLimitRestore.RunOnce("WPF 启动恢复");

        Try("ChargeGateKeepAlive.ResumeIfPinned", () =>
        {
            // 上次退出时门控仍处于钉住状态 ⇒ 接着守（只在开关打开时才会真的启动）。
            MROToolkit.Hardware.ChargeGatePin.ReleaseIfDisabled();
            MROToolkit.Hardware.ChargeGateKeepAlive.ResumeIfPinned();
        });
        });

        Try("RunDeferredFanStartupCleanup", () =>
        {
            // 旧 Program 启动 deferred 段的同一调用：宝龙达首次初始化风扇闸门/交回固件。
            hw.RunDeferredFanStartupCleanup();
        });

        Try("WujieFanCurveAutoApply.Schedule", () =>
        {

            WujieFanCurveAutoApply.Schedule();
        });

        Try("EcFanCurveAutoApply.Schedule", () =>
        {

            EcFanCurveAutoApply.Schedule();
        });

        Try("DisplayToggleRestore.RunOnceAsync", () =>
        {
            // 分区控光 / LCD Overdrive 没有回读通道（苍龙 GCU 连该字段都不回），
            // 按硬件层记住的选择重放一次；等后端/显示器就绪再发，避免开机瞬间下发失败。
            _ = Task.Run(async () =>
            {
                await Task.Delay(2500).ConfigureAwait(false);
                await DisplayToggleRestore.RunOnceAsync().ConfigureAwait(false);
            });
        });

        Try("LightingStartupRestore.RunOnce", () =>
        {

            _ = Task.Run(async () =>
            {
                await Task.Delay(3000).ConfigureAwait(false);
                await LightingStartupRestore.RunOnceAsync(hw).ConfigureAwait(false);
            });
        });

        Try("PowerWallRestore.RunOnce", () =>
        {
            // 自定义档的 PL1/PL2/fPPT 随档位保存，但开机回档不重写功耗墙；这里补一次重放。
            PowerWallRestore.RunOnce();
        });

        Try("WaterCoolerRestore.RunOnce", () =>
        {

            if (!WaterCoolerRestore.HasSaved())
            {
                return;
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(4000).ConfigureAwait(false);
                    WaterCoolerRoutingService? routing = WpfBackend.CreateWaterCoolerRouting();
                    if (routing == null)
                    {
                        return;
                    }
                    await routing.InitializeAsync().ConfigureAwait(false);
                    await WaterCoolerRestore.RunOnce(routing).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Logger.WriteError("[water-cooler] 启动重放异常：" + ex.Message);
                }
            });
        });

        Try("Pl4UnitAutoApply.ApplyIfNeeded", () =>
        {

            Pl4UnitAutoApply.ApplyIfNeeded("启动");
        });

        Try("OfficialConsoleIsolation.SyncServicesForMode", () =>
        {
            // 后面这一步只做"模式↔服务启动类型"的对账（隔离对齐已在最前面做过一次）。
            bool ecMode = MROToolkit.Desktop.Services.WpfBackend.EcModeActive;
            if (ecMode)
            {
                Logger.WriteLine("[startup-recovery] EC 模式 ⇒ " + MROToolkit.Helpers.OfficialConsoleIsolation.PauseGcuServicesForEcMode().Item2);
            }
        });

        Logger.WriteLine("[startup-recovery] 启动恢复调度结束");
    }

    private static async Task<MechrevoHw?> WaitForConnectedHwAsync(TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            MechrevoHw? hw = WpfBackend.Hw;
            if (hw != null && hw.IsConnected)
            {
                return hw;
            }

            //   但 EC 通道可用 ⇒ 这里判死会把整段启动恢复（屏幕开关 / 键盘灯 / 限充 / 负压 / 风扇）全部跳过。

            if (hw != null && WpfBackend.EcModeActive)
            {
                return hw;
            }
            await Task.Delay(250).ConfigureAwait(false);
        }
        return null;
    }

    private static void Try(string name, Action action)
    {
        try
        {
            action();
            Logger.WriteLine("[startup-recovery] " + name + " ⇒ 已执行（成功/由内部判据跳过）");
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[startup-recovery] " + name + " 失败（已吞掉，不重试）："
                + ex.GetType().Name + " " + ex.Message);
        }
    }
}
