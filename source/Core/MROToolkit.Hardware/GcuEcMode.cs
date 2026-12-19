using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;

namespace MROToolkit.Hardware;

/// <summary>GCU 控制模式 / EC 控制模式切换（设置页使用）。</summary>
public static class GcuEcMode
{
    private const string DirectKey = "gcu_ec_direct";
    private static int _active;

    private static bool ReadDirectConfigured() =>
        MROToolkit.AppConfig.Get(DirectKey, 0) != 0;

    /// <summary>EC 接管配置只对支持控制模式切换的同方机型生效。</summary>
    internal static bool IsTongfangEcModeScope(MachineIdentity identity) =>
        identity.TongfangFamily
        && !identity.WujieLnlFamily
        && !identity.Wujie16ProFamily;

    /// <summary>运行时已进入 EC 后端。</summary>
    public static bool IsRuntimeActive =>
        System.Threading.Volatile.Read(ref _active) != 0;

    /// <summary>用户在配置里明确选择 EC。</summary>
    public static bool IsDirectConfigured =>
        IsTongfangEcModeScope(BackendRouter.CurrentIdentity)
        && ReadDirectConfigured();

    private static bool GcuServiceInstalled => Helpers.OfficialConsoleIsolation.WasGcuServiceInstalledAtStartup("GCUBridge")
        || Helpers.OfficialConsoleIsolation.WasGcuServiceInstalledAtStartup("GCUService");

    internal static bool GcuServiceKeyExists(string name)
    {
        try
        {
            using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                "SYSTEM\\CurrentControlSet\\Services\\" + name);
            return key != null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>不提供 GCU 模式选择的本地 EC 平台。</summary>
    internal static bool UsesDirectControlByDefault(MachineIdentity identity) =>
        identity.Tongfang1020Family || identity.IsIntelNuc || identity.IsUmi;

    public static bool IsEcMode
    {
        get
        {
            MachineIdentity identity = BackendRouter.CurrentIdentity;
            return UsesDirectControlByDefault(identity)
                || (IsTongfangEcModeScope(identity)
                    && (IsRuntimeActive || ReadDirectConfigured()));
        }
    }

    /// <summary>EC 模式来源，供日志/诊断区分“已接管”和“用户强制”。</summary>
    public static string Reason
    {
        get
        {
            MachineIdentity identity = BackendRouter.CurrentIdentity;
            if (UsesDirectControlByDefault(identity))
            {
                return identity.Tongfang1020Family ? "tongfang-10-20-direct" : "nuc-umi-direct";
            }
            if (!IsTongfangEcModeScope(identity))
            {
                return "none";
            }
            bool configured = ReadDirectConfigured();
            return IsRuntimeActive
                ? (configured ? "runtime+direct" : "runtime")
                : (configured ? "direct" : "none");
        }
    }

    /// <summary>进入 EC 后端时标记，供灯光/校准/风扇等本地通道判断。</summary>
    public static void MarkActive()
    {
        MachineIdentity identity = BackendRouter.CurrentIdentity;
        if (!IsTongfangEcModeScope(identity) && !UsesDirectControlByDefault(identity)) return;
        System.Threading.Volatile.Write(ref _active, 1);
        Helpers.OfficialConsoleIsolation.NotifyEcTakeoverStateChanged();
        // EC 模式下把「GCU 又起来了」的守护一并挂上（开机就是 EC 模式时也走这里）。
        RefreshIsolationGuard();
    }

    public static void ClearActive()
    {
        System.Threading.Volatile.Write(ref _active, 0);
        Helpers.OfficialConsoleIsolation.NotifyEcTakeoverStateChanged();
    }

    internal static bool ShouldOfferGcuImport(MechrevoHw? hw) => hw != null
        && !hw.IsIp3Mold
        && !BackendRouter.CurrentIdentity.WujieLnlFamily
        && !BackendRouter.CurrentIdentity.Wujie16ProFamily
        && !BackendRouter.CurrentIdentity.Xingyao14Family
        && hw.ActiveBackend != MechrevoBackendKind.Baolongda
        && hw.ActiveBackend != MechrevoBackendKind.LegacyMifs
        && !hw.IsTongfang1020EcLocal
        && !IsTongfang1020Machine()
        && !hw.SmuCustomApu
        && !hw.IsNucUmiFamily
        && !MechrevoHw.IsGcuServiceInstalled;

    private static bool IsTongfang1020Machine()
    {
        try
        {
            return BackendRouter.CurrentIdentity.Tongfang1020Family;
        }
        catch
        {
            return false;
        }
    }

    private static int _connectRetrySuppressed;

    /// <summary>本次运行是否已放弃重试连接 GCU（重启程序后自动恢复）。</summary>
    internal static bool ConnectRetrySuppressed => System.Threading.Volatile.Read(ref _connectRetrySuppressed) != 0;

    /// <summary>用户选择保持 GCU 模式但不再重试：本次运行不再发起连接，直到下次启动。</summary>
    internal static void SuppressConnectRetryForRun(string reason)
    {
        if (System.Threading.Interlocked.Exchange(ref _connectRetrySuppressed, 1) == 0)
        {
            Logger.WriteLine("[gcu-svc] 本次运行不再重试连接 GCU（" + reason + "）");
        }
    }

    /// <summary>
    /// GCU 不可用（服务没装 / 连不上 / 端口不通）时落到 EC 模式，并把这次选择<b>记住</b>：
    /// 下次启动 <see cref="IsDirectConfigured" /> 直接成立，开机就是 EC 就绪，不用再等一轮探测。
    /// <para>幂等：已切过就只补运行时状态，不重复写配置、不重复记日志。</para>
    /// </summary>
    /// <returns>本次是否真的改变了状态（用于调用方决定要不要记日志）。</returns>
    public static bool AutoEnterEcModeWhenGcuMissing(string reason)
    {
        if (!IsTongfangEcModeScope(BackendRouter.CurrentIdentity)) return false;
        bool alreadyDirect = ReadDirectConfigured();
        bool alreadyActive = IsRuntimeActive;
        if (alreadyDirect && alreadyActive)
        {
            return false;
        }
        MarkActive();
        if (!alreadyDirect)
        {
            MROToolkit.AppConfig.Remove("gcu_ec_experiment");
            MROToolkit.AppConfig.Set(DirectKey, 1);
            MROToolkit.AppConfig.Flush();
        }
        Logger.WriteError("[gcu-svc] GCU 不可用（" + reason + "）⇒ 已切 EC 模式"
            + (alreadyDirect ? "（配置已是 EC，仅补运行时状态）" : "并记住选择，下次启动直接 EC 就绪"));
        return true;
    }

    public static Task<(bool Ok, string Detail)> SetModeAsync(bool ecMode) =>
        Task.Run(() => SetMode(ecMode));

    private static (bool Ok, string Detail) SetMode(bool ecMode)
    {
        if (!FeatureVisibility.ControlModeCard(MROToolkit.Program.hw))
            return (false, "此机型不支持切换控制模式");
        try
        {
            if (ecMode)
            {
                // 先停 GCU 服务端，避免它继续覆盖 EC；停完必须核实，停不掉要如实说明。
                MarkActive();
                MROToolkit.AppConfig.Remove("gcu_ec_experiment");
                MROToolkit.AppConfig.Set(DirectKey, 1);
                MROToolkit.AppConfig.Flush();
                IteLightingLocal.RefreshFromHid();
                // EC 模式下 GCU 服务停机并把启动类型改为禁用，开机不再自启。
                var takeover = Helpers.OfficialConsoleIsolation.EnsureEcModeIsolation();
                try { bool notify = GcuEcExperimental.TryEnableHotkeyNotify(); Logger.WriteLine("[hotkey] 切 EC 模式 ⇒ AP 位调用结果=" + notify); } catch { }
                return (true, "已切换 EC 控制模式 · " + takeover.Detail);
            }

            ClearActive();
            StopGcuGuard();
            // 刚切回 GCU：服务端才拉起，开预热窗口避免误判「GCU 不可用」。
            GcuWarmup.BeginAfterEcSwitchBack();
            MROToolkit.AppConfig.Remove("gcu_ec_experiment");
            MROToolkit.AppConfig.Set(DirectKey, 0);
            MROToolkit.AppConfig.Flush();
            bool autoStartReady = StartConfiguredServices();
            // 等 GCU 端口就绪再返回：否则紧随其后的自动重启可能过早判定 GCU 不可用，落回 EC-only。
            bool ready = false;
            for (int i = 0; i < 20; i++)
            {
                if (ProbeGcuPort())
                {
                    ready = true;
                    break;
                }
                System.Threading.Thread.Sleep(500);
            }
            Logger.WriteLine("[gcu-svc] GCU 端口 13688 就绪=" + ready);
            IteLightingLocal.Invalidate();
            // 回 GCU 模式：已开启隔离时只关官方界面进程，服务保持运行。
            try { MROToolkit.Helpers.OfficialConsoleIsolation.EnsureGcuModeUiIsolation(); } catch { }
            RefreshIsolationGuard();
            if (!autoStartReady) return (false, "已选择 GCU 模式，但未能将 GCU 服务设为自动启动。");
            if (!ready) return (false, "已选择 GCU 模式，GCU 服务已设为自动启动，但端口尚未就绪。");
            return (true, "GCU 服务已自动启动并就绪");
        }
        catch (Exception ex)
        {
            return (false, ex.GetType().Name + " " + ex.Message);
        }
    }

    /// <summary>
    /// 停 GCU 服务/进程并核实：sc 停服务（服务名可能不存在，返回码记进日志）→ taskkill 补刀 → 复查进程。
    /// <para> 不再像旧实现那样"发完命令就当成功"：GCU 是手动启动的服务，会被别的程序按需拉起。</para>
    /// </summary>
    internal static (bool Ok, string Detail) StopGcuNow()
    {
        List<string> steps = new();
        steps.Add("sc stop GCUBridge=" + RunCapture("sc", "stop GCUBridge").Code);
        steps.Add("sc stop GCUService=" + RunCapture("sc", "stop GCUService").Code);
        System.Threading.Thread.Sleep(600);
        steps.Add("kill GCUService=" + RunCapture("taskkill", "/IM GCUService.exe /F").Code);
        steps.Add("kill GCUBridge=" + RunCapture("taskkill", "/IM GCUBridge.exe /F").Code);
        System.Threading.Thread.Sleep(300);
        bool running = MROToolkit.Helpers.OfficialConsoleIsolation.GcuRuntimeRunning();
        string detail = (running ? "仍在运行" : "已停止") + " · " + string.Join(" ", steps);
        Logger.WriteLine("[gcu-svc] 停 GCU ⇒ " + detail);
        return (!running, detail);
    }

    private static (int Code, string Output) RunCapture(string file, string arguments)
    {
        try
        {
            using Process? p = Process.Start(new ProcessStartInfo(file, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (p == null)
            {
                return (-1, "启动失败");
            }
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            if (!p.WaitForExit(5000))
            {
                try { p.Kill(true); } catch { }
                return (-2, "超时");
            }
            return (p.ExitCode, output.Trim());
        }
        catch (Exception ex)
        {
            return (-1, ex.GetType().Name);
        }
    }

    private static readonly object GuardLock = new();
    private static System.Threading.Timer? _guard;
    private static long _fastUntil;
    private static bool _guardEc;

    public static void RefreshIsolationGuard()
    {
        lock (GuardLock)
        {
            bool ec = Helpers.OfficialConsoleIsolation.UsesLocalControl;
            if (!Helpers.OfficialConsoleIsolation.CanIsolate || Helpers.OfficialConsoleIsolation.EcTakeoverChanging
                || (ec ? !Helpers.OfficialConsoleIsolation.EcTakeoverRequested : !Helpers.OfficialConsoleIsolation.IsIsolated))
            {
                StopGcuGuard();
                return;
            }
            if (_guard != null && _guardEc == ec) return;
            StopGcuGuard();
            _guardEc = ec;
            _fastUntil = ec ? Environment.TickCount64 + 120000 : 0;
            _guard = new System.Threading.Timer(GuardTick, null, System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
            ScheduleGuard();
        }
    }

    public static void EnsureGuardIfEcMode()
    {
        if (Helpers.OfficialConsoleIsolation.UsesLocalControl && _guard == null) RefreshIsolationGuard();
    }

    private static void StopGcuGuard()
    {
        lock (GuardLock)
        {
            _guard?.Dispose();
            _guard = null;
        }
    }

    internal static void StopIsolationGuard()
    {
        StopGcuGuard();
        Helpers.OfficialConsoleIsolation.StopGuard();
    }

    internal static int GuardDelay(bool fast, bool onBattery) => fast ? 8000 : onBattery ? 60000 : 30000;

    private static void ScheduleGuard()
    {
        bool battery = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline;
        _guard?.Change(GuardDelay(_guardEc && Environment.TickCount64 < _fastUntil, battery), System.Threading.Timeout.Infinite);
    }

    private static void GuardTick(object? state)
    {
        lock (GuardLock)
        {
            if (_guard == null) return;
            try
            {
                var found = Helpers.OfficialConsoleIsolation.ProbeConsoleProcesses(_guardEc);
                if (!found.Ui && !found.Gcu && !(_guardEc && Helpers.OfficialConsoleIsolation.EcReadOnly)) return;
                var result = _guardEc ? Helpers.OfficialConsoleIsolation.EnsureEcModeIsolation()
                    : Helpers.OfficialConsoleIsolation.EnsureGcuModeUiIsolation();
                if (result.Detail.Length > 0) Logger.WriteLine("[official-console] " + result.Detail);
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[official-console] 守卫检查失败 " + ex.Message);
            }
            finally { ScheduleGuard(); }
        }
    }

    internal static bool StartConfiguredServices()
    {
        MachineIdentity identity = BackendRouter.CurrentIdentity;
        if (IsEcMode || !identity.TongfangFamily || identity.WujieLnlFamily || identity.Tongfang1020Family || !GcuServiceInstalled) return false;
        var restored = MROToolkit.Helpers.OfficialConsoleIsolation.ResumeGcuServicesForEcMode();
        Logger.WriteLine("[gcu-svc] 服务启动类型恢复：" + restored.Detail);
        bool autoStartReady = restored.Ok;
        bool startNow = !ProbeGcuPort();
        bool explicitGcu = MROToolkit.AppConfig.Exists(DirectKey);

        foreach (string name in new[] { "GCUService", "GCUBridge" })
        {
            if (!Helpers.OfficialConsoleIsolation.WasGcuServiceInstalledAtStartup(name)) continue;
            if (explicitGcu)
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    "SYSTEM\\CurrentControlSet\\Services\\" + name);
                if (key?.GetValue("Start") is not 2)
                {
                    var configure = RunCapture("sc.exe", $"config {name} start= auto");
                    autoStartReady &= configure.Code == 0;
                    Logger.WriteLine($"[gcu-svc] 自动启动 {name}：{configure.Code} {configure.Output}");
                }
            }
            if (!startNow) continue;
            var result = RunCapture("sc.exe", "start " + name);
            Logger.WriteLine($"[gcu-svc] 启动 {name}：{result.Code} {result.Output}");
        }
        return autoStartReady;
    }

    private static bool ProbeGcuPort()
    {
        System.Net.Sockets.TcpClient? client = null;
        try
        {
            client = new System.Net.Sockets.TcpClient();
            Task task = client.ConnectAsync("127.0.0.1", 13688);
            if (task.Wait(300) && client.Connected)
            {
                return true;
            }
            // 超时释放 client 会让在途连接以 SocketError 995 失败，必须接住以免成为未观察异常。
            _ = task.ContinueWith(static t => _ = t.Exception, System.Threading.CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            client?.Dispose();
        }
    }
}
