using MROToolkit;
using MROToolkit.Diagnostics;
using MROToolkit.Hardware;

namespace MROToolkit.Desktop.Services;

/// <summary>
/// 从后端缓存读取遥测，为界面提供共享的显示快照。
/// </summary>
internal interface ISensorService
{
    /// <summary>读取最新显示快照。后端离线时使用可用的本地数据，读取异常时返回 <see cref="SensorSnapshot.Empty" />。</summary>
    SensorSnapshot Read();
}

/// <inheritdoc />
internal sealed class SensorService : ISensorService
{
    private readonly BackendAccessor _backend;
    private readonly object _snapshotLock = new();
    private HardwareControl.LocalSensorSnapshot? _lastLocal;
    private BackendSensors _lastBackend;
    private SensorSnapshot? _lastSnapshot;

    private readonly record struct BackendSensors(
        bool Connected, bool Usable, bool PreferLocalTemp,
        int CpuTemp, int GpuTemp, int CpuFanRpm, int GpuFanRpm, int CpuFanDuty, int GpuFanDuty,
        int RpmFull, int CpuFrequency, int GpuCoreFrequency, int CpuUsage, int GpuUsage,
        bool HasDgpu, int VramUsedMb, int RamUsage, int RamUsedMb);

    internal SensorService(BackendAccessor backend)
    {
        _backend = backend;
    }

    private static int Prefer(int backend, int local)
    {
        // 30/50 GCU 某些遥测字段为 0/未就绪；旧版直接读 LHM/NVML 本地值，
        // 这里在 backend 值为空时回退到本地采样，避免整页显示 --。
        return backend > 0 ? backend : local;
    }

    /// <summary>转速折算出占空比；转速拿不到时才用后端或本地给的占空比。</summary>
    private static int DutyPercentFromRpm(int rpm, int rpmFull, int hwDuty, int localDuty)
    {
        if (rpm >= 0 && rpmFull > 0)
        {
            return Math.Min(100, (int)Math.Round(rpm * 100.0 / rpmFull));
        }
        return Prefer(hwDuty, localDuty);
    }

    public SensorSnapshot Read()
    {
        SensorPollingCounters.Increment(SensorPollingMetric.DisplaySnapshotReads);
        try
        {
            HardwareControl.LocalSensorSnapshot local = HardwareControl.CurrentLocalSnapshot();
            BackendSensors backend = ReadBackend(_backend.Hw);
            lock (_snapshotLock)
            {
                SensorSnapshot? previous = _lastSnapshot;
                if (previous != null && local == _lastLocal && backend == _lastBackend)
                {
                    return previous;
                }

                SensorSnapshot snapshot = BuildSnapshot(local, backend);
                bool fanLogChanged = previous == null
                    || snapshot.CpuFanRpm != previous.CpuFanRpm
                    || snapshot.GpuFanRpm != previous.GpuFanRpm
                    || snapshot.CpuFanDutyPercent != previous.CpuFanDutyPercent
                    || snapshot.GpuFanDutyPercent != previous.GpuFanDutyPercent
                    || snapshot.CpuFrequencyMhz != previous.CpuFrequencyMhz
                    || backend.Usable != _lastBackend.Usable;
                _lastLocal = local;
                _lastBackend = backend;
                _lastSnapshot = snapshot;

                if (fanLogChanged)
                {
                    Logger.WriteErrorIfChanged("sensor-fan",
                        "[sensor] 风扇 CPU=" + snapshot.CpuFanRpm + "rpm/" + snapshot.CpuFanDutyPercent
                        + "% · GPU=" + snapshot.GpuFanRpm + "rpm/" + snapshot.GpuFanDutyPercent
                        + "% · 频率=" + snapshot.CpuFrequencyMhz + "MHz · 后端可用=" + backend.Usable);
                }
                return snapshot;
            }
        }
        catch
        {
            return SensorSnapshot.Empty;
        }
    }

    private static BackendSensors ReadBackend(MechrevoHw? hw)
    {
        bool connected = hw?.IsConnected == true;
        int cpuFanRpm = hw?.CpuFanRpm ?? -1;
        int gpuFanRpm = hw?.GpuFanRpm ?? -1;
        int cpuFanDuty = hw?.CpuFanDuty ?? -1;
        int gpuFanDuty = hw?.GpuFanDuty ?? -1;
        // EC-only 机型离线时，后端仍可持有采样泵回写的风扇数据。
        bool usable = connected || cpuFanRpm > 0 || gpuFanRpm > 0 || cpuFanDuty > 0 || gpuFanDuty > 0;
        bool preferLocalTemp = hw?.SmuCustomApu == true || hw?.WujieSmuApu == true
            || hw?.IsNucUmiFamily == true || hw?.IsYaoshiMachine == true;

        return new BackendSensors(connected, usable, preferLocalTemp,
            connected ? hw!.CpuTemp : -1, connected ? hw!.GpuTemp : -1,
            usable ? cpuFanRpm : -1, usable ? gpuFanRpm : -1,
            usable ? cpuFanDuty : -1, usable ? gpuFanDuty : -1,
            usable ? hw!.FanRpmPercentDisplayMax : 0,
            usable ? hw!.CpuFrequency : -1, usable ? hw!.GpuCoreFreq : -1,
            connected ? hw!.CpuUsage : -1, connected ? hw!.GpuUsage : -1,
            hw != null && hw.DgpuGeneration != MROToolkit.Gpu.DgpuGenerationKind.NoDgpu,
            hw?.VramUsedMb ?? -1, hw?.RamUsage ?? -1,
            hw?.RamUsedGb > 0 ? (int)Math.Round(hw.RamUsedGb * 1024) : -1);
    }

    private static SensorSnapshot BuildSnapshot(HardwareControl.LocalSensorSnapshot local, BackendSensors backend)
    {
        int cpuTemp = local.CpuTemp > 0 && (backend.PreferLocalTemp || HardwareControl.CpuTempIsFresh(HardwareControl.CpuTempFreshAge))
            ? local.CpuTemp : Prefer(backend.CpuTemp, local.CpuTemp);
        int gpuTemp = local.PreferIntegratedGpu || (backend.PreferLocalTemp && local.GpuTemp > 0)
            ? local.GpuTemp : Prefer(backend.GpuTemp, local.GpuTemp);
        int cpuFanRpm = Prefer(backend.CpuFanRpm, local.CpuFanRpm);
        int gpuFanRpm = Prefer(backend.GpuFanRpm, local.GpuFanRpm);
        // 只有声明了转速上限的机型才按转速折算占空比。
        int cpuDuty = DutyPercentFromRpm(cpuFanRpm, backend.RpmFull, backend.CpuFanDuty, local.CpuFanDuty ?? 0);
        int gpuDuty = DutyPercentFromRpm(gpuFanRpm, backend.RpmFull, backend.GpuFanDuty, local.GpuFanDuty ?? 0);

        int ramUsage = backend.RamUsage > 0 ? backend.RamUsage : local.RamUsage;
        int ramUsedMb = backend.RamUsedMb > 0 ? backend.RamUsedMb : local.RamUsedMb;
        int vramUsedMb = local.VramUsedMb
            ?? (!local.PreferIntegratedGpu && backend.HasDgpu && backend.VramUsedMb > 0 ? backend.VramUsedMb : -1);

        return new SensorSnapshot(
            HardwareAvailable: true,
            CpuTempC: cpuTemp,
            GpuTempC: gpuTemp,
            CpuFanRpm: cpuFanRpm,
            GpuFanRpm: gpuFanRpm,
            CpuUsagePercent: Prefer(backend.CpuUsage, local.CpuUsage ?? 0),
            GpuUsagePercent: local.PreferIntegratedGpu ? local.GpuUsage ?? -1 : Prefer(backend.GpuUsage, local.GpuUsage ?? 0),
            CpuFanDutyPercent: cpuDuty,
            GpuFanDutyPercent: gpuDuty,
            CpuFrequencyMhz: Prefer(CpuFrequencySampler.ValidatedMhz(local.CpuFrequency), CpuFrequencySampler.ValidatedMhz(backend.CpuFrequency)),
            GpuCoreFrequencyMhz: local.PreferIntegratedGpu ? local.GpuCoreFreq : Prefer(local.GpuCoreFreq, backend.GpuCoreFrequency),
            FanRpmMaxForPercent: backend.Connected ? backend.RpmFull : 6000,
            CpuPowerWatts: local.CpuPower,
            GpuPowerWatts: local.GpuPower,
            GpuMemoryClockMhz: local.GpuMemoryClockMhz > 0 ? local.GpuMemoryClockMhz : null,
            GpuVramUsagePercent: local.VramUsage ?? -1,
            GpuVramUsedMb: vramUsedMb,
            RamUsagePercent: ramUsage,
            RamUsedMb: ramUsedMb)
        {
            PreferIntegratedGpu = local.PreferIntegratedGpu
        };
    }
}
