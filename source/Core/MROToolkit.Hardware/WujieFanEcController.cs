using System;
using System.Collections.Generic;
using System.Threading;
using MROToolkit.Hardware.FanCurve;

namespace MROToolkit.Hardware;

/// <summary>无界 X 系自定义档的 CPU 16 点风扇表控制。</summary>
internal sealed class WujieFanEcController : IDisposable
{
    private const int MinimumCurvePoints = 4;
    private const int TableVerifyIntervalMs = 10000;

    private enum ControlBackend { Table, Unavailable }

    private readonly object _gate = new();
    private readonly Timer _tableVerifyTimer;
    private ControlBackend _backend = ControlBackend.Unavailable;
    private int _tableLatchBase;
    private int _tableIsolateBase;
    private bool _tableActive;
    private bool _customModeSet;
    private bool _running;
    private int _verifyBusy;
    private byte[] _cpuTemps = Array.Empty<byte>();
    private int[] _cpuDuties = Array.Empty<int>();
    private byte[] _tableCpuUp = Array.Empty<byte>();
    private byte[] _tableCpuDown = Array.Empty<byte>();
    private byte[] _tableCpuDuty = Array.Empty<byte>();

    private static WujieFanEcController? _active;
    private static string? _activeSignature;
    private static readonly object RecoveryGate = new();
    private static PendingStart? _pendingStart;
    private static Timer? _recoveryTimer;
    private static int _recoveryAttempts;
    private const int RecoveryIntervalMs = 60000;
    private const int RecoveryAttemptLimit = 30;

    private sealed class PendingStart
    {
        internal byte[] CpuTemps = Array.Empty<byte>();
        internal int[] CpuDuties = Array.Empty<int>();
    }

    internal string LastDetail { get; private set; } = "";
    internal bool Running => _running;
    internal static bool SoftwareFanActive => _active?.Running == true;

    internal WujieFanEcController()
    {
        _tableVerifyTimer = new Timer(_ => VerifyTable(), null, Timeout.Infinite, Timeout.Infinite);
    }

    internal static byte[] DefaultTemperatures() => (byte[])FanCurveDefaults.WujieCpuTemperatures.Clone();
    internal static byte[] DefaultGpuTemperatures() => (byte[])FanCurveDefaults.WujieGpuTemperatures.Clone();

    internal bool Start(byte[] cpuTemps, int[] cpuDuties, bool independent, byte[] gpuTemps, int[] gpuDuties, out string detail)
    {
        if (!WujieFanEc.IsWujiePlatform())
        {
            detail = "不是无界机型";
            return false;
        }
        if (!PadCurve(cpuTemps, cpuDuties, out byte[] paddedTemps, out int[] paddedDuties))
        {
            detail = "CPU 曲线有效点太少（少于 " + MinimumCurvePoints + " 点）";
            return false;
        }
        string signature = BuildSignature(paddedTemps, paddedDuties);
        if (_active != null && string.Equals(_activeSignature, signature, StringComparison.Ordinal))
        {
            detail = "已接管（复用现有会话）";
            return true;
        }
        if (!AcpiDriverEc.IsAvailable())
        {
            AcpiDriverInstaller.EnsureInstalled(force: false, out _);
        }
        if (!EcIo.TrySelect(out string transportDetail))
        {
            ArmChannelRecovery(paddedTemps, paddedDuties);
            detail = "无可用 EC 通道（" + transportDetail + "）";
            return false;
        }
        if (!SelectBackend(out int latchBase, out int isolateBase, out string backendDetail))
        {
            ArmChannelRecovery(paddedTemps, paddedDuties);
            detail = backendDetail;
            return false;
        }
        StopActive("被新的曲线控制器替换");
        lock (_gate)
        {
            _cpuTemps = paddedTemps;
            _cpuDuties = paddedDuties;
            _backend = ControlBackend.Table;
            _tableLatchBase = latchBase;
            _tableIsolateBase = isolateBase;
            _tableActive = false;
            _running = true;
            _active = this;
            if (!ApplyTable("启动"))
            {
                Stop("16 点风扇表写入失败");
                detail = "16 点 CPU 风扇表写入失败";
                return false;
            }
        }
        ClearChannelRecovery("已接管");
        _activeSignature = signature;
        _tableVerifyTimer.Change(TableVerifyIntervalMs, TableVerifyIntervalMs);
        detail = "已启动（" + EcIo.Detail + " · " + backendDetail + " · CPU 16 点表 · 独立控制已关闭）";
        Logger.WriteLine("[fan] 无界 EC 曲线启动：" + detail);
        return true;
    }

    internal void Stop(string reason)
    {
        _tableVerifyTimer.Change(Timeout.Infinite, Timeout.Infinite);
        bool release;
        lock (_gate)
        {
            release = _tableActive;
            _running = false;
            _tableActive = false;
        }
        if (_customModeSet)
        {
            EcIo.TryWriteByte(WujieFanEc.RegisterCustomMode, 0x40, out _);
            _customModeSet = false;
        }
        if (release)
        {
            ReleaseTable(reason);
        }
        if (reason.Length > 0) LastDetail = reason;
        if (ReferenceEquals(_active, this))
        {
            _active = null;
            _activeSignature = null;
        }
    }

    public void Dispose()
    {
        Stop("窗口关闭");
        _tableVerifyTimer.Dispose();
    }

    internal static void StopActive(string reason)
    {
        ClearChannelRecovery(reason);
        _active?.Stop(reason);
    }

    private void VerifyTable()
    {
        if (!_running || !_tableActive || Interlocked.Exchange(ref _verifyBusy, 1) != 0) return;
        try
        {
            if (!TableMatches(out string detail))
            {
                Logger.WriteError("[fan] 无界 CPU 风扇表回读不一致：" + detail + " ⇒ 重新写入 16 点表");
                lock (_gate)
                {
                    if (_running) ApplyTable("低频回读修复");
                }
            }
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[fan] 无界 CPU 风扇表回读异常：" + ex.GetType().Name);
        }
        finally
        {
            Volatile.Write(ref _verifyBusy, 0);
        }
    }

    private bool SelectBackend(out int latchBase, out int isolateBase, out string detail)
    {
        latchBase = 0;
        isolateBase = 0;
        if (!EcIo.TryReadByte(WujieFanEc.RegisterFanTableLatch, out int latch, out string latchDetail))
        {
            detail = "CPU 风扇表不可用：读取锁存位失败（" + latchDetail + "）";
            return false;
        }
        if (!EcIo.TryReadByte(WujieFanEc.RegisterFanIsolate, out int isolate, out string isolateDetail))
        {
            detail = "CPU 风扇表不可用：读取隔离位失败（" + isolateDetail + "）";
            return false;
        }
        latchBase = latch & ~WujieFanEc.TableLatchBit;
        isolateBase = isolate & ~0x80;
        detail = "CPU 16 点表（仅 CPU 温度轴/占空比表）";
        return true;
    }

    private bool ApplyTable(string reason)
    {
        if (!_running || _backend != ControlBackend.Table) return false;
        byte[] cpuUp = BuildCpuUpTemps(_cpuTemps);
        byte[] cpuDown = BuildCpuDownTemps(cpuUp);
        byte[] cpuDuty = BuildDuty(_cpuDuties);
        List<EcWriteStep> steps = new(16 * 3 + 6);
        for (int i = 0; i < 16; i++) steps.Add(new EcWriteStep(WujieFanEc.RegisterCpuUpT + i, cpuUp[i]));
        for (int i = 0; i < 16; i++) steps.Add(new EcWriteStep(WujieFanEc.RegisterCpuDownT + i, cpuDown[i]));
        for (int i = 0; i < 16; i++) steps.Add(new EcWriteStep(WujieFanEc.RegisterFanTableFan1 + i, cpuDuty[i]));
        int maxDuty = Math.Max(WujieFanEc.FanTableCtrlFloor, (int)cpuDuty[15]);
        steps.Add(new EcWriteStep(WujieFanEc.RegisterFanTableMax1, maxDuty));
        steps.Add(new EcWriteStep(WujieFanEc.RegisterFanTableMax2, maxDuty));
        steps.Add(new EcWriteStep(WujieFanEc.RegisterFanTableCtrl, maxDuty));
        steps.Add(new EcWriteStep(WujieFanEc.RegisterFanIsolate, _tableIsolateBase));
        steps.Add(new EcWriteStep(WujieFanEc.RegisterFanTableLatch, _tableLatchBase));
        steps.Add(new EcWriteStep(WujieFanEc.RegisterFanTableLatch, _tableLatchBase | WujieFanEc.TableLatchBit, WujieFanEc.TableLatchPulseMs));
        if (!_customModeSet) _customModeSet = EcIo.TryWriteByte(WujieFanEc.RegisterCustomMode, 0x41, out _);
        if (!EcIo.TryWriteSequence(steps, new[]
        {
            new EcVerifyStep(WujieFanEc.RegisterFanIsolate, _tableIsolateBase),
            new EcVerifyStep(WujieFanEc.RegisterFanTableLatch, _tableLatchBase | WujieFanEc.TableLatchBit)
        }, out string detail))
        {
            Logger.WriteError("[fan] 无界 CPU 风扇表写入失败（" + reason + "）：" + detail);
            return false;
        }
        _tableCpuUp = cpuUp;
        _tableCpuDown = cpuDown;
        _tableCpuDuty = cpuDuty;
        _tableActive = true;
        Logger.WriteLineIfChanged("wujie-fan-cpu-table", "[fan] 无界 CPU 16 点风扇表已写入（" + reason + "）");
        return true;
    }

    private bool TableMatches(out string detail)
    {
        for (int i = 0; i < 16; i++)
        {
            if (!TryRead(WujieFanEc.RegisterCpuUpT + i, out int up) || up != _tableCpuUp[i]) { detail = "CPU 升档温度[" + i + "]"; return false; }
            if (!TryRead(WujieFanEc.RegisterCpuDownT + i, out int down) || down != _tableCpuDown[i]) { detail = "CPU 降档温度[" + i + "]"; return false; }
            if (!TryRead(WujieFanEc.RegisterFanTableFan1 + i, out int duty) || duty != _tableCpuDuty[i]) { detail = "CPU 占空比[" + i + "]"; return false; }
        }
        detail = "";
        return true;
    }

    private static bool TryRead(int address, out int value) => EcIo.TryReadByte(address, out value, out _);

    private void ReleaseTable(string reason)
    {
        List<EcWriteStep> steps = new()
        {
            new(WujieFanEc.RegisterFanTableLatch, _tableLatchBase),
            new(WujieFanEc.RegisterFanIsolate, _tableIsolateBase)
        };
        EcIo.TryWriteSequence(steps, Array.Empty<EcVerifyStep>(), out _);
        Logger.WriteLine("[fan] 无界 CPU 风扇表已交还 EC（" + reason + "）");
    }

    private static byte[] BuildCpuUpTemps(byte[] temps)
    {
        byte[] result = new byte[16];
        for (int i = 0; i < result.Length; i++) result[i] = i < temps.Length ? temps[i] : temps[^1];
        return result;
    }

    private static byte[] BuildCpuDownTemps(byte[] up)
    {
        byte[] result = new byte[16];
        for (int i = 0; i < result.Length; i++)
        {
            int current = up[i] == byte.MaxValue ? 0 : up[i];
            int previous = i == 0 || up[i - 1] == byte.MaxValue ? current : up[i - 1];
            result[i] = (byte)Math.Max(0, Math.Min(current, previous));
        }
        return result;
    }

    private static byte[] BuildDuty(int[] duties)
    {
        byte[] result = new byte[16];
        int running = 0;
        for (int i = 0; i < result.Length; i++)
        {
            int percent = i < duties.Length ? duties[i] : duties[^1];
            running = Math.Max(running, Math.Clamp(percent, 0, 100) * 2);
            result[i] = (byte)running;
        }
        return result;
    }

    private static bool PadCurve(byte[] temps, int[] duties, out byte[] paddedTemps, out int[] paddedDuties)
    {
        paddedTemps = Array.Empty<byte>();
        paddedDuties = Array.Empty<int>();
        if (temps == null || duties == null) return false;
        int valid = 0;
        for (int i = 0; i < Math.Min(temps.Length, duties.Length) && temps[i] != byte.MaxValue; i++) valid++;
        if (valid < MinimumCurvePoints) return false;
        paddedTemps = new byte[16];
        paddedDuties = new int[16];
        for (int i = 0; i < 16; i++)
        {
            int source = Math.Min(i, valid - 1);
            paddedTemps[i] = temps[source];
            paddedDuties[i] = duties[Math.Min(source, duties.Length - 1)];
        }
        return true;
    }

    private static string BuildSignature(byte[] temps, int[] duties) => string.Join(',', temps) + "|" + string.Join(',', duties);

    private static void ArmChannelRecovery(byte[] temps, int[] duties)
    {
        lock (RecoveryGate)
        {
            _pendingStart = new PendingStart { CpuTemps = (byte[])temps.Clone(), CpuDuties = (int[])duties.Clone() };
            _recoveryAttempts = 0;
            _recoveryTimer ??= new Timer(_ => RetryChannelRecovery(), null, RecoveryIntervalMs, RecoveryIntervalMs);
        }
    }

    private static void ClearChannelRecovery(string reason)
    {
        lock (RecoveryGate)
        {
            _pendingStart = null;
            _recoveryTimer?.Dispose();
            _recoveryTimer = null;
        }
    }

    private static void RetryChannelRecovery()
    {
        PendingStart? pending;
        lock (RecoveryGate)
        {
            pending = _pendingStart;
            if (pending == null || ++_recoveryAttempts > RecoveryAttemptLimit)
            {
                _pendingStart = null;
                _recoveryTimer?.Dispose();
                _recoveryTimer = null;
                return;
            }
            if (!AcpiDriverEc.IsAvailable())
            {
                AcpiDriverInstaller.EnsureInstalled(force: false, out _);
                if (!AcpiDriverEc.IsAvailable()) return;
            }
            _pendingStart = null;
            _recoveryTimer?.Dispose();
            _recoveryTimer = null;
        }
        WujieFanEcController controller = new();
        controller.Start(pending.CpuTemps, pending.CpuDuties, false, Array.Empty<byte>(), Array.Empty<int>(), out _);
    }
}
