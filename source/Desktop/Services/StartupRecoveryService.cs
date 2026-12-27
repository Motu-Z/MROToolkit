// P0 启动恢复补齐（与旧 Program deferredInitialization 对齐）。
// 只做后端就绪后的启动恢复调度；不创建/不修改任何窗口，不改 MainWindow/OriginalStyleWindow。
using System;
using System.Threading;
using System.Threading.Tasks;
using MROToolkit;
using MROToolkit.Hardware;
using MROToolkit.Desktop.Resources;

namespace MROToolkit.Desktop.Services;

internal static class StartupRecoveryService
{
    private static int _scheduled;

    /// <summary>
    /// 启动后等待后端就绪，再依次执行旧 Program 的启动恢复项。
    ///  全部 try/catch 独立处理：某一项失败不阻塞其它项；每项都有日志。
    /// </summary>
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

	private static async Task ApplyGpuVfCurveAtStartupAsync()
	{
		if (!AppConfig.Is("gpu_vf_curve_auto_apply")) return;
		try
		{
			CpuCoShutdownVerdict verdict = CpuCoAutoApplyGuard.EvaluateForThisBoot();
			if (verdict == CpuCoShutdownVerdict.Abnormal)
			{
				Logger.WriteLine("[gpu-vf] startup auto-apply skipped: previous shutdown was not clean");
				try { ToastService.Show(WpfStrings.L("显卡曲线：上次异常退出，本次未自动下发。请确认曲线稳定后手动读取并应用。", "GPU curve: The previous MRT session ended unexpectedly, so automatic apply was skipped. Check stability before applying the curve manually."), failure: true); }
				catch { }
				return;
			}
			string detail;
			if (MROToolkit.Gpu.GpuTuningConfig.HasOffsetStartupContent)
			{
				int core = MROToolkit.Gpu.GpuTuningConfig.StartupCoreOffsetMhz;
				int memory = MROToolkit.Gpu.GpuTuningConfig.StartupMemoryOffsetMhz;
				bool ok = WpfBackend.EnsurePerfModeService()
					&& MROToolkit.Mode.PerfModeService.Instance is { } perf
					&& await perf.ApplyGpuTuningOffsetsAsync(core != 0 || memory != 0, core, memory)
						.ConfigureAwait(false);
				detail = ok ? "已应用显卡偏移快照" : "显卡偏移快照应用失败";
			}
			else
			{
				MROToolkit.Gpu.NvapiVfCurve.ApplySavedAtStartup(out detail);
			}
			Logger.WriteLine("[gpu-vf] startup auto-apply verdict=" + CpuCoAutoApplyGuard.Name(verdict) + " · " + detail);
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[gpu-vf] startup auto-apply failed: " + ex.GetType().Name + " " + ex.Message);
		}
	}

    private static async Task RunAsync()
    {
        await MROToolkit.Hardware.EcTransactionGate.RunStartupReplayAsync(RunAsyncCore).ConfigureAwait(false);
    }

    private static async Task RunAsyncCore()
    {
        Try("IsolationGuard", TongfangControlModeService.RefreshIsolationGuard);
        MechrevoHw? hw = await WaitForConnectedHwAsync(TimeSpan.FromSeconds(60)).ConfigureAwait(false);
        if (hw == null)
        {
            Logger.WriteLine("[startup-recovery] 后端 60s 内未连接 ⇒ 跳过启动恢复（不重试）");
            return;
        }
        Logger.WriteLine("[startup-recovery] 后端已连接 ⇒ 开始启动恢复");

        // 隔离对齐放在最前面：EC 模式下如果官方 GCU 还开着，先关掉再继续后面的恢复与就绪。
        // TongfangGCU下已开启隔离则只关界面，不动 GCU 服务。
        Try("OfficialConsoleIsolation.AlignBeforeReady", () =>
        {
            if (MROToolkit.Helpers.OfficialConsoleIsolation.UsesLocalControl)
            {
                (bool ok, string detail) = MROToolkit.Helpers.OfficialConsoleIsolation.EnsureEcModeIsolation();
                Logger.WriteLine("[startup-recovery] TongfangEC 隔离对齐 ⇒ " + (ok ? "完成" : "未完全生效")
                    + " · " + detail);
                Logger.WriteLine("[startup-recovery] 按键上报=" + MROToolkit.Hardware.TongfangEcControl.TryEnableHotkeyNotify());
            }
            else
            {
                (bool ok, string detail) = MROToolkit.Helpers.OfficialConsoleIsolation.EnsureGcuModeUiIsolation();
                Logger.WriteLine("[startup-recovery] TongfangGCU 界面隔离 ⇒ " + (ok ? "完成" : "未完成") + " · " + detail);
            }
        });

        if (MROToolkit.Helpers.OfficialConsoleIsolation.EcReadOnly) return;

        Try("PerfModeService.EnsureCreated", () =>
        {
            // 自定义档服务要在启动阶段就存在：物理键改绑「轮换自定义配置」依赖它。
            if (MROToolkit.Mode.PerfModeService.Instance == null)
            {
                bool created = WpfBackend.EnsurePerfModeService();
                Logger.WriteLine("[startup-recovery] 自定义档服务创建=" + created);
            }
        });

        Try("BatteryLimitRestore.RunOnce", () => BatteryLimitRestore.RunOnce("WPF 启动恢复"));
        Try("ChargeGateKeepAlive.ResumeIfPinned", () =>
        {
            MROToolkit.Hardware.ChargeGatePin.ReleaseIfDisabled();
            MROToolkit.Hardware.ChargeGateKeepAlive.ResumeIfPinned();
        });
        Try("RunDeferredFanStartupCleanup", () => hw.RunDeferredFanStartupCleanup());
        await WujieFanCurveAutoApply.ScheduleAsync().ConfigureAwait(false);
        Try("PowerWallRestore.RunOnce", () => PowerWallRestore.RunOnce());
        Try("Pl4UnitAutoApply.ApplyIfNeeded", () => Pl4UnitAutoApply.ApplyIfNeeded("启动"));

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(2500).ConfigureAwait(false);
                await DisplayToggleRestore.RunOnceAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[startup-recovery] 显示恢复失败：" + ex.Message);
            }
        });
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(3000).ConfigureAwait(false);
                await LightingStartupRestore.RunOnceAsync(hw).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[startup-recovery] 灯光恢复失败：" + ex.Message);
            }
        });
        if (WaterCoolerRestore.HasSaved())
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(4000).ConfigureAwait(false);
                    WaterCoolerRoutingService? routing = WpfBackend.CreateWaterCoolerRouting();
                    if (routing != null)
                    {
                        await routing.InitializeAsync().ConfigureAwait(false);
                        await WaterCoolerRestore.RunOnce(routing).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    Logger.WriteLine("[startup-recovery] 水冷恢复失败：" + ex.Message);
                }
            });
        }

        Logger.WriteLine("[startup-recovery] 启动恢复调度结束");
    }

    internal static Task ApplyGpuVfCurveAtStartupBeforePerfReplayAsync()
    {
        return ApplyGpuVfCurveAtStartupAsync();
    }

    private static async Task RunSequentialAsync(params (string Name, Func<Task> Action)[] steps)
    {
        foreach ((string name, Func<Task> action) in steps)
        {
            try
            {
                await action().ConfigureAwait(false);
                Logger.WriteLine("[startup-recovery] " + name + " ⇒ 已执行（成功/由内部判据跳过）");
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[startup-recovery] " + name + " 失败（已吞掉，不重试）："
                    + ex.GetType().Name + " " + ex.Message);
            }
        }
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
            //  同方 EC 直连（GCU 服务没起来）机型 hw.IsConnected 恒为 false，
            //   但 EC 通道可用 ⇒ 这里判死会把整段启动恢复（屏幕开关 / 键盘灯 / 限充 / 负压 / 风扇）全部跳过。
            //   实测苍龙 EC 直连就是这样：只有一行“后端 60s 内未连接 ⇒ 跳过启动恢复”。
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
