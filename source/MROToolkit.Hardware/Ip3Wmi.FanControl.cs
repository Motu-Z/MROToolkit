using System;
using System.Management;
using System.Threading;
using MROToolkit.Mode;
using Microsoft.Win32;

namespace MROToolkit.Hardware;

internal sealed partial class Ip3Wmi
{
    private const uint MainPwmRegister = 0x1E02;
    private const uint SecondaryPwmRegister = 0x9E02;
    private const uint MainModeRegister = 0x1F02;
    private const uint SecondaryModeRegister = 0x9F02;
    private const uint CpuTemperatureRegister = 0x7004;
    private const byte Automatic = 0;
    private const byte ManualPwm = 0xDC;

    private Timer? _fanTimer;
    private bool _fanSuspended;
    private bool _ownsFans;
    private bool _fanReleasePending;
    private bool _fanFault;
    private bool _fanOverheated;
    private int _fanStallSamples;
    private string? _fanModeId;
    private Ip3FanProfile.Settings? _fanSettings;
    private volatile bool _fanBoost;

    private volatile bool _canControlFans;
    internal bool CanControlFans => _canControlFans;
    internal bool FanBoostEnabled => _fanBoost;
    internal bool SoftwareFanActive => _fanBoost || _fanSettings?.Enabled == true || _fanReleasePending;

    private void ProbeFanControl()
    {
        if (_ec == null)
            return;

        try
        {
            _canControlFans = GetInputType(_ec, "WriteReadECReg", "GroupOffsetValue") is CimType.UInt32 or CimType.SInt32
                && ReadFanRegister(MainModeRegister) == Automatic && ReadFanRegister(SecondaryModeRegister) == Automatic
                && ReadFanRegister(MainPwmRegister).HasValue && ReadFanRegister(SecondaryPwmRegister).HasValue
                && ReadKeyboardRegister(CpuTemperatureRegister) is > 0 and <= 110
                && ReadFanCounter(MainFanCounter) >= 0 && ReadFanCounter(SecondaryFanCounter) >= 0;
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[ip3-fan] 风扇通道探测失败 · " + ex.Message);
        }
        Logger.WriteLine($"[ip3-fan] 双扇控制通道可用={CanControlFans}");
    }

    internal void StartFanControl(MechrevoHw hw)
    {
        lock (_gate)
        {
            if (_disposed || !CanControlFans || _fanTimer != null) return;
            try
            {
                SystemEvents.PowerModeChanged += OnFanPowerModeChanged;
                _fanTimer = new Timer(_ => PollFans(hw), null, Ip3FanProfile.IntervalMs, Ip3FanProfile.IntervalMs);
            }
            catch (Exception ex)
            {
                _canControlFans = false;
                SystemEvents.PowerModeChanged -= OnFanPowerModeChanged;
                Logger.WriteLine("[ip3-fan] 无法启动风扇控制 · " + ex.Message);
            }
        }
    }

    internal (bool Success, string Detail) SaveFanCurve(string modeId, Ip3FanProfile.Settings? settings)
    {
        if (!CanControlFans || string.IsNullOrWhiteSpace(modeId) || settings != null && !Ip3FanProfile.Valid(settings))
            return (false, "无界 14+ 风扇曲线参数或通道不可用");

        lock (_gate)
        {
            if (_disposed || _fanTimer == null)
                return (false, "风扇控制已停止");
            if (modeId == _fanModeId && !_fanBoost && !RestoreAuto())
                return (false, "固件自动控制回读未确认");

            string key = Ip3FanProfile.Key(modeId);
            if (settings == null)
                AppConfig.Remove(key);
            else
                AppConfig.Set(key, System.Text.Json.JsonSerializer.Serialize(settings));
            AppConfig.Flush();

            if (modeId == _fanModeId)
            {
                _fanSettings = settings;
                _fanFault = false;
            }
            _fanTimer.Change(0, Ip3FanProfile.IntervalMs);
            return (true, settings switch
            {
                null => "已恢复此档的默认风扇控制",
                { Enabled: true } => "已保存双扇软件曲线",
                _ => "已停用此档的软件曲线"
            });
        }
    }

    internal bool SetFanBoost(bool enabled)
    {
        lock (_gate)
        {
            if (!CanControlFans || _disposed || _fanTimer == null || _fanSuspended)
                return false;
            if (!enabled)
            {
                if (!_fanBoost && !_fanReleasePending) return true;
                bool restored = RestoreAuto();
                _fanTimer.Change(0, Ip3FanProfile.IntervalMs);
                return restored;
            }
            if (_fanReleasePending && !RestoreAuto())
                return false;
            if (FanFeedbackFailed() || !TrySetFanPwm(Ip3FanProfile.MaxPwm, Ip3FanProfile.MaxPwm))
            {
                StopOnFanFault("强冷写入回读未确认");
                return false;
            }
            _fanStallSamples = 0;
            _fanBoost = true;
            return true;
        }
    }

    private void PollFans(MechrevoHw hw)
    {
        if (!Monitor.TryEnter(_gate)) return;
        try
        {
            if (_disposed || _fanTimer == null || _fanSuspended) return;
            if (_fanReleasePending && !RestoreAuto()) return;

            if (_fanBoost)
            {
                if (FanFeedbackFailed() || !TrySetFanPwm(Ip3FanProfile.MaxPwm, Ip3FanProfile.MaxPwm))
                    StopOnFanFault("强冷双扇回读异常");
                return;
            }

            PerfModeService? perf = PerfModeService.Instance;
            PerfModeDefinition? active = perf?.Active;
            if (perf?.PendingModeId != null || active == null
                || (active.IsCustom ? !hw.Ip3SoftwareCustomActive
                    : hw.OperatingMode != PerfModeMapping.ToFirmwareOperatingMode(active.Kind)))
            {
                RestoreAuto();
                return;
            }
            string mode = active.Id;
            if (mode != _fanModeId)
            {
                if (!RestoreAuto()) return;
                _fanModeId = mode;
                _fanSettings = Ip3FanProfile.Load(mode);
                _fanFault = false;
            }
            if (_fanFault || _fanSettings is not { Enabled: true } curve) return;

            byte? temperature = ReadKeyboardRegister(CpuTemperatureRegister);
            if (temperature is not > 0 or > 110)
            {
                StopOnFanFault("CPU 温度回读无效");
                return;
            }
            _fanOverheated = temperature >= (_fanOverheated ? Ip3FanProfile.ResumeTemp : Ip3FanProfile.CriticalTemp);
            if (_fanOverheated)
            {
                RestoreAuto();
                return;
            }
            if (FanFeedbackFailed() || !TrySetFanPwm(
                Ip3FanProfile.Target(curve.MainTemps, curve.MainPercent, temperature.Value),
                Ip3FanProfile.Target(curve.SecondaryTemps, curve.SecondaryPercent, temperature.Value)))
            {
                StopOnFanFault("软件曲线双扇回读异常");
            }
        }
        catch (Exception ex)
        {
            StopOnFanFault(ex.Message);
        }
        finally
        {
            Monitor.Exit(_gate);
        }
    }

    private bool FanFeedbackFailed()
    {
        int main = ReadFanCounter(MainFanCounter);
        int secondary = ReadFanCounter(SecondaryFanCounter);
        if (main < 0 || secondary < 0) return true;
        _fanStallSamples = _ownsFans && (main < Ip3FanProfile.StallRpm || secondary < Ip3FanProfile.StallRpm)
            ? _fanStallSamples + 1 : 0;
        return _fanStallSamples >= Ip3FanProfile.StallSamples;
    }

    private bool TrySetFanPwm(byte main, byte secondary)
    {
        if (main > Ip3FanProfile.MaxPwm || secondary > Ip3FanProfile.MaxPwm) return false;
        byte? mainMode = ReadFanRegister(MainModeRegister);
        byte? secondaryMode = ReadFanRegister(SecondaryModeRegister);
        if (!CanWriteFanMode(mainMode) || !CanWriteFanMode(secondaryMode)) return false;

        if (!EnsureFanRegister(MainPwmRegister, main) || !EnsureFanRegister(SecondaryPwmRegister, secondary))
            return false;

        // 写入可能已生效但回读失败，两个模式位都必须尝试恢复。
        _ownsFans = true;
        return EnsureFanRegister(MainModeRegister, ManualPwm) && EnsureFanRegister(SecondaryModeRegister, ManualPwm);
    }

    private bool CanWriteFanMode(byte? mode) => mode == Automatic || (_ownsFans && mode == ManualPwm);

    private bool RestoreAuto(int attempts = 1)
    {
        if (!_ownsFans) return true;
        for (int i = 0; i < attempts; i++)
        {
            bool main = EnsureFanRegister(MainModeRegister, Automatic);
            bool secondary = EnsureFanRegister(SecondaryModeRegister, Automatic);
            if (!main || !secondary) continue;
            _ownsFans = false;
            _fanReleasePending = false;
            _fanBoost = false;
            _fanStallSamples = 0;
            return true;
        }
        _fanReleasePending = true;
        Logger.WriteErrorIfChanged("ip3-fan-release", "[ip3-fan] 固件自动控制回读未确认");
        return false;
    }

    private void StopOnFanFault(string detail)
    {
        _fanBoost = false;
        _fanFault = true;
        Logger.WriteErrorIfChanged("ip3-fan-fault", "[ip3-fan] 软件风扇控制停止 · " + detail);
        RestoreAuto(attempts: 3);
    }

    private byte? ReadFanRegister(uint register)
    {
        try { return ReadKeyboardRegister(register); }
        catch (Exception) { return null; }
    }

    private bool EnsureFanRegister(uint register, byte value)
    {
        if (ReadFanRegister(register) == value) return true;
        try { return WriteKeyboardRegister(register, value) == value; }
        catch (Exception) { return false; }
    }

    private void OnFanPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        lock (_gate)
        {
            if (_fanTimer == null) return;
            if (e.Mode == PowerModes.Suspend)
            {
                _fanSuspended = true;
                _fanBoost = false;
                RestoreAuto(attempts: 3);
            }
            else if (e.Mode == PowerModes.Resume)
            {
                _fanSuspended = false;
                _fanTimer.Change(Ip3FanProfile.IntervalMs, Ip3FanProfile.IntervalMs);
            }
        }
    }

    internal void StopFanControl()
    {
        lock (_gate)
        {
            if (_fanTimer != null)
            {
                _fanTimer.Dispose();
                _fanTimer = null;
                SystemEvents.PowerModeChanged -= OnFanPowerModeChanged;
            }
            _fanBoost = false;
            _canControlFans = false;
            RestoreAuto(attempts: 3);
        }
    }
}
