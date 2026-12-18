using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MROToolkit.Hardware;

public partial class MechrevoHw
{
    private const int EmdoorStateStaleMs = 10000;
    private const int EmdoorRefreshMinIntervalMs = 900;
    private static readonly string[] EmdoorQuickSwitchKeys = { "fnkey", "winkey", "touchpad" };

    private readonly object _emdoorStateGate = new();
    private readonly object _emdoorRefreshTaskGate = new();
    private readonly Dictionary<string, long> _emdoorQuickConfirmedAt = new(StringComparer.Ordinal);
    private EmdoorEwmiSnapshot? _emdoorSnapshot;
    private volatile bool _emdoorSoftwareCustomActive;
    private int _emdoorRefreshRunning;
    private long _emdoorLastRefreshRequestAt;
    private long _emdoorModeConfirmedAt;
    private Task _emdoorRefreshTask = Task.CompletedTask;

    internal bool IsEmdoorEwmiMachine => BackendRouter.CurrentIdentity is
        { WujieLnlFamily: true, EmdoorEwmiFamily: true };
    internal bool UsesEmdoorEwmi => _activeBackend == MechrevoBackendKind.EmdoorEwmi;
    internal bool EmdoorSoftwareCustomActive => UsesEmdoorEwmi && _emdoorSoftwareCustomActive;
    internal EmdoorEwmiSnapshot? EmdoorSnapshot => Volatile.Read(ref _emdoorSnapshot);

    internal void SetEmdoorSoftwareCustomActive(bool active) => _emdoorSoftwareCustomActive = active;

    private bool InitializeEmdoorBackend()
    {
        if (!EmdoorEwmi.Connect())
        {
            Logger.WriteError("[backend] 无界 LNL EWMI 协议握手失败，通道未就绪：" + EmdoorEwmi.ConnectDetail);
            return false;
        }
        _activeBackend = MechrevoBackendKind.EmdoorEwmi;
        OperatingMode = -1;
        CpuFanRpm = GpuFanRpm = -1;
        CpuFanDuty = GpuFanDuty = -1;
        MachineIdentity identity = BackendRouter.CurrentIdentity;
        Capabilities = new MechrevoDeviceCapabilities
        {
            ProjectId = "EWMI",
            Model = identity.Model,
            BaseboardProduct = identity.Board,
            BiosVersion = identity.Bios,
            TurboMode = true,
            ProfileAvailable = true
        };
        _ = RequestEmdoorRefreshAsync();
        RaiseIsolated(CapabilitiesChanged, "CapabilitiesChanged");
        NotifyConnectionReady();
        return true;
    }

    /// <summary>后台触发一次采样；自身负责节流，不占用本地采样线程或 UI 线程。</summary>
    internal void RequestEmdoorRefresh()
    {
        if (!UsesEmdoorEwmi || _disposed) return;
        long now = Environment.TickCount64;
        long last = Interlocked.Read(ref _emdoorLastRefreshRequestAt);
        if (now - last < EmdoorRefreshMinIntervalMs) return;
        if (Interlocked.CompareExchange(ref _emdoorLastRefreshRequestAt, now, last) != last) return;
        _ = RequestEmdoorRefreshAsync();
    }

    /// <summary>等待一次后台刷新完成；已有刷新在跑时复用它。</summary>
    internal Task RequestEmdoorRefreshAsync(CancellationToken cancellationToken = default)
    {
        if (!UsesEmdoorEwmi || _disposed) return Task.CompletedTask;
        Task task;
        lock (_emdoorRefreshTaskGate)
        {
            if (_emdoorRefreshTask is { IsCompleted: false })
            {
                task = _emdoorRefreshTask;
            }
            else
            {
                _emdoorRefreshTask = Task.Run(RefreshEmdoorSensors, CancellationToken.None);
                task = _emdoorRefreshTask;
            }
        }
        return cancellationToken.CanBeCanceled ? task.WaitAsync(cancellationToken) : task;
    }

    internal void RefreshEmdoorSensors()
    {
        if (!UsesEmdoorEwmi || _disposed || Interlocked.Exchange(ref _emdoorRefreshRunning, 1) != 0) return;
        try
        {
            EmdoorEwmiSnapshot? snapshot = EmdoorEwmi.ReadSnapshot();
            bool changed = false;
            bool modeChanged = false;
            int operating = -1;
            lock (_emdoorStateGate)
            {
                if (_disposed) return;
                long now = Environment.TickCount64;
                if (snapshot == null)
                {
                    if (OperatingMode >= 0 && now - _emdoorModeConfirmedAt > EmdoorStateStaleMs)
                    {
                        OperatingMode = -1;
                        changed = true;
                    }
                    foreach (string key in EmdoorQuickSwitchKeys)
                    {
                        if (!_emdoorQuickConfirmedAt.TryGetValue(key, out long confirmedAt)
                            || now - confirmedAt > EmdoorStateStaleMs)
                        {
                            if (QuickSwitches.TryRemove(key, out _)) changed = true;
                        }
                    }
                    if (!IsFanInfoFresh(TimeSpan.FromMilliseconds(EmdoorStateStaleMs))
                        && (CpuFanRpm != -1 || GpuFanRpm != -1))
                    {
                        CpuFanRpm = GpuFanRpm = -1;
                        changed = true;
                    }
                    Logger.WriteLineIfChanged("emdoor-snapshot", "[emdoor-ewmi] 状态读取失败 · " + EmdoorEwmi.ConnectDetail);
                }
                else
                {
                    Volatile.Write(ref _emdoorSnapshot, snapshot);
                    long taken = snapshot.TakenAt;
                    int visual = snapshot.HasPerformanceMode ? FirmwareToVisualMode((int)snapshot.PerformanceMode) : -1;
                    if (visual >= 0)
                    {
                        _emdoorModeConfirmedAt = taken;
                        operating = visual == 0 ? 1 : 2;
                        if (OperatingMode >= 0 && OperatingMode != operating)
                        {
                            _emdoorSoftwareCustomActive = false;
                            modeChanged = true;
                        }
                        OperatingMode = operating;
                        FanStatusSeen = true;
                    }
                    else if (OperatingMode >= 0 && now - _emdoorModeConfirmedAt > EmdoorStateStaleMs)
                    {
                        OperatingMode = -1;
                    }
                    bool fanRead = false;
                    if (snapshot.TryGetFan(0, out int main)) { CpuFanRpm = main; fanRead = true; }
                    else CpuFanRpm = -1;
                    if (snapshot.TryGetFan(1, out int secondary)) { GpuFanRpm = secondary; fanRead = true; }
                    else GpuFanRpm = -1;
                    if (fanRead) Interlocked.Exchange(ref _fanInfoReceivedAt, taken);
                    foreach (string key in EmdoorQuickSwitchKeys)
                    {
                        if (!TryEmdoorSwitch(key, out EmdoorEwmiSwitch target)) continue;
                        if (snapshot.TryGetSwitchRaw(target, out byte state) && state <= 1)
                        {
                            QuickSwitches[key] = state == 1;
                            _emdoorQuickConfirmedAt[key] = taken;
                        }
                        else if (!_emdoorQuickConfirmedAt.TryGetValue(key, out long confirmedAt)
                            || now - confirmedAt > EmdoorStateStaleMs)
                        {
                            QuickSwitches.TryRemove(key, out _);
                        }
                    }
                    changed = true;
                }
            }
            if (modeChanged && operating >= 0)
            {
                RaiseIsolated(ModeChanged, "ModeChanged", operating);
            }
            if (changed)
            {
                RaiseIsolated(StateChanged, "StateChanged", "EWMI/Status");
                RaiseIsolated(DataChanged, "DataChanged");
            }
        }
        catch (Exception ex)
        {
            Logger.WriteLineThrottled("emdoor-refresh-error",
                "[emdoor-ewmi] 采样异常：" + ex.GetType().Name + " " + ex.Message, 30000);
        }
        finally
        {
            Volatile.Write(ref _emdoorRefreshRunning, 0);
        }
    }

    internal static int FirmwareToVisualMode(int mode) => mode switch { 1 => 0, 2 => 1, _ => -1 };
    internal static int VisualToEmdoorMode(int mode) => mode switch { 0 => 1, 1 => 2, _ => -1 };

    internal bool SwitchEmdoorMode(int visualMode)
    {
        int firmwareMode = VisualToEmdoorMode(visualMode);
        if (!UsesEmdoorEwmi || firmwareMode < 0 || _disposed) return false;
        lock (_emdoorStateGate)
        {
            if (_disposed) return false;
            bool ok = EmdoorEwmi.TrySetPerformanceMode(firmwareMode, out string detail);
            Logger.WriteLine("[emdoor-mode] target=" + firmwareMode + " confirmed=" + ok + " · " + detail);
            if (!ok) return false;
            _emdoorSoftwareCustomActive = false;
            OperatingMode = visualMode == 0 ? 1 : 2;
            _emdoorModeConfirmedAt = Environment.TickCount64;
            FanStatusSeen = true;
            return true;
        }
    }

    private static bool TryEmdoorSwitch(string key, out EmdoorEwmiSwitch target)
    {
        target = key switch
        {
            "fnkey" => EmdoorEwmiSwitch.FnKey,
            "winkey" => EmdoorEwmiSwitch.WinKey,
            "touchpad" => EmdoorEwmiSwitch.Touchpad,
            _ => (EmdoorEwmiSwitch)(-1)
        };
        return (int)target >= 0;
    }

    internal bool SupportsEmdoorQuickSwitch(string key) => key switch
    {
        "fnkey" or "winkey" or "touchpad" => UsesEmdoorEwmi,
        "capslock" or "numpad" or "osd" or "highperf" => true,
        "micmute" => MROToolkit.Helpers.MicrophoneService.Available,
        _ => false
    };

    internal bool SetEmdoorQuickSwitch(string key, bool on)
    {
        if (!UsesEmdoorEwmi || _disposed || !TryEmdoorSwitch(key, out EmdoorEwmiSwitch target)) return false;
        bool ok;
        lock (_emdoorStateGate)
        {
            if (_disposed) return false;
            ok = EmdoorEwmi.TrySetSwitch(target, on, out string detail);
            if (ok)
            {
                QuickSwitches[key] = on;
                _emdoorQuickConfirmedAt[key] = Environment.TickCount64;
            }
            Logger.WriteLine("[emdoor-quick] key=" + key + " on=" + on + " confirmed=" + ok + " · " + detail);
        }
        if (ok && key == "fnkey")
        {
            try
            {
                AppConfig.Set("fn_lock", on ? 1 : 0);
                AppConfig.Flush();
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[emdoor-quick] Fn 锁记忆写入失败：" + ex.Message);
            }
        }
        return ok;
    }
}
