using System;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MROToolkit.Mode;

namespace MROToolkit.Hardware;

internal enum Ip3FirmwareProtocol
{
    ObserveOnly,
    Arn39P,
    Arn39H108
}
internal sealed partial class Ip3Wmi : IDisposable
{
    private const uint BacklightAddress = 0xE203;
    private const string PowerClass = "PowerSwitchInterface";
    private const string EcClass = "SuRwECRegInterface";
    private static readonly Guid Arn39PowerGuid = new("99D89064-8D50-42BB-BEA9-155B2E5D0FCD");
    private readonly object _gate = new();
    private readonly object _events = new();
    private readonly ManagementObject _power;
    private readonly ManagementObject _ec;
    private readonly Ip3FirmwareProtocol _protocol;
    private ManagementEventWatcher _watcher;
    private LegacyMifsSnapshot? _reportedMode;
    private TaskCompletionSource<LegacyMifsSnapshot> _pendingMode;
    private int _expectedMode;
    private long _version;
    private bool _disposed;
    private bool _fanTelemetry;

    private Ip3Wmi(Ip3FirmwareProtocol protocol, ManagementObject power, ManagementObject ec, int? backlight)
    {
        _protocol = protocol;
        _power = power;
        _ec = ec;
        InitialBacklight = backlight;
    }

    internal int? InitialBacklight { get; }
    internal bool HasBacklight => InitialBacklight.HasValue;
    internal bool CanObserveBacklight => _watcher != null;
    internal bool NeedsPowerReadbackAfterEvent => _protocol == Ip3FirmwareProtocol.Arn39P && _power != null;
    internal bool CanSetMode => _power != null && (_protocol != Ip3FirmwareProtocol.Arn39H108 || _watcher != null);
    internal bool IsAvailable => CanSetMode || HasBacklight || CanControlFans || _hasFnLock || _hasBacklightAlwaysOn || _watcher != null;

    internal static Ip3FirmwareProtocol ResolveProtocol(string board, string bios)
    {
        board = (board ?? "").Trim().ToUpperInvariant();
        bios = (bios ?? "").Trim().ToUpperInvariant();
        if (board.StartsWith("IP3_", StringComparison.Ordinal)) board = board.Substring(4);
        if (bios.StartsWith("ARN39-H108", StringComparison.Ordinal)) return Ip3FirmwareProtocol.Arn39H108;
        if (bios.StartsWith("ARN39-H", StringComparison.Ordinal)) return Ip3FirmwareProtocol.ObserveOnly;
        if (bios.StartsWith("ARN39P", StringComparison.Ordinal)) return Ip3FirmwareProtocol.Arn39P;
        if (board.StartsWith("ARN39-H", StringComparison.Ordinal))
            return bios is "1.08" or "V1.08" ? Ip3FirmwareProtocol.Arn39H108 : Ip3FirmwareProtocol.ObserveOnly;
        if (board.StartsWith("ARN39", StringComparison.Ordinal) && (bios is "2.23" or "V2.23" or "2.31" or "V2.31"))
            return Ip3FirmwareProtocol.Arn39P;
        return board.StartsWith("ARN39P", StringComparison.Ordinal) ? Ip3FirmwareProtocol.Arn39P : Ip3FirmwareProtocol.ObserveOnly;
    }

    internal static Ip3Wmi TryCreate(MachineIdentity identity)
    {
        if (identity?.WujieIp3 != true)
            return null;
        var protocol = ResolveProtocol(identity.Board, identity.Bios);
        var scope = new ManagementScope(@"root\WMI");
        bool probeKeyboard = CanProbeKeyboard(identity, CpuVendor.IsAmd);
        bool probeFans = Ip3FanProfile.Matches(identity, CpuVendor.IsAmd);
        bool probeWujie14Plus = protocol == Ip3FirmwareProtocol.ObserveOnly
            && CanProbeWujie14Plus(identity, CpuVendor.IsAmd);
        if (probeWujie14Plus)
        {
            try
            {
                using var powerClass = new ManagementClass(scope, new ManagementPath(PowerClass), null);
                powerClass.Get();
                if (Guid.TryParse(powerClass.Qualifiers["Guid"]?.Value?.ToString(), out Guid guid)
                    && guid == Arn39PowerGuid
                    && HasArn39pMethods(powerClass))
                {
                    protocol = Ip3FirmwareProtocol.Arn39P;
                }
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[ip3] 无界 14+ 性能接口识别失败：" + ex.Message);
            }
        }
        ManagementObject power = null;
        ManagementObject ec = null;
        int? level = null;
        if (protocol != Ip3FirmwareProtocol.ObserveOnly)
        {
            try
            {
                power = FindActive(scope, PowerClass);
                if (power != null && GetInputType(power, "SetPowerMode", "PowerMode")
                    is not (CimType.UInt8 or CimType.UInt16 or CimType.UInt32 or CimType.SInt32))
                {
                    power.Dispose();
                    power = null;
                }
                if (power != null && protocol == Ip3FirmwareProtocol.Arn39P && ReadMode(power, protocol) is null)
                {
                    power.Dispose();
                    power = null;
                }
            }
            catch (Exception ex)
            {
                power?.Dispose();
                power = null;
                Logger.WriteLine("[ip3] 性能档探测失败：" + ex.Message);
            }
        }
        if (probeKeyboard || probeFans)
        {
            try
            {
                if (HasKeyboardEcClass(scope))
                    ec = FindActive(scope, EcClass);
                if (probeKeyboard && ec != null
                    && GetInputType(ec, "WriteECReg", "GroupOffsetValue") is CimType.UInt32 or CimType.SInt32)
                    level = ReadBacklight(ec);
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[ip3] 背光探测失败：" + ex.Message);
            }
        }
        Logger.WriteLine($"[ip3] 档位协议={protocol} · PowerSwitch={power != null} · 背光读写={level.HasValue}");
        var backend = new Ip3Wmi(protocol, power, ec, level);
        backend._fanTelemetry = probeKeyboard;
        if (probeKeyboard && ec != null)
            backend.ProbeKeyboardSwitches();
        if (probeFans)
            backend.ProbeFanControl();
        return backend;
    }

    internal static bool CanProbeWujie14Plus(MachineIdentity identity, bool isAmd) =>
        isAmd && identity.WujieIp3
        && identity.Board.Trim().Equals("WUJIE 14", StringComparison.OrdinalIgnoreCase)
        && identity.Model.Trim().Equals("WUJIE 14", StringComparison.OrdinalIgnoreCase)
        && identity.Bios.Trim().TrimStart('V', 'v') is "2.17" or "2.31";

    private static bool HasArn39pMethods(ManagementClass powerClass)
    {
        using var brightness = powerClass.GetMethodParameters("SetKbdBltBrightness");
        return brightness?.Properties["BrightnessMode"] != null;
    }

    private static ManagementObject FindActive(ManagementScope scope, string className)
    {
        using var search = new ManagementObjectSearcher(scope,
            new ObjectQuery("SELECT * FROM " + className),
            new EnumerationOptions { Timeout = TimeSpan.FromSeconds(2), ReturnImmediately = true });
        using var results = search.Get();
        ManagementPath path = null;
        foreach (ManagementObject instance in results)
        {
            using (instance)
            {
                if (instance["Active"] is false)
                    continue;
                if (path != null)
                    return null;
                path = new ManagementPath(instance.Path.Path);
            }
        }
        return path == null ? null : new ManagementObject(scope, path, null);
    }

    private static CimType? GetInputType(ManagementObject instance, string method, string name)
    {
        using var parameters = instance.GetMethodParameters(method);
        return parameters?.Properties[name]?.Type;
    }

    private static ManagementBaseObject Call(ManagementObject instance, string method, string name = null, uint value = 0)
    {
        using var input = name == null ? null : instance.GetMethodParameters(method);
        if (input != null)
        {
            input[name] = input.Properties[name].Type switch
            {
                CimType.UInt8 => (object)checked((byte)value),
                CimType.UInt16 => checked((ushort)value),
                CimType.UInt32 => value,
                CimType.SInt32 => checked((int)value),
                _ => throw new InvalidOperationException("Unsupported IP3 WMI parameter type: " + name)
            };
        }
        return instance.InvokeMethod(method, input, new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(2) });
    }

    internal static uint? EncodeOperatingMode(int operatingMode, Ip3FirmwareProtocol protocol = Ip3FirmwareProtocol.Arn39P) =>
        (protocol, (ConsoleOperatingMode)operatingMode) switch
        {
            (Ip3FirmwareProtocol.Arn39P, ConsoleOperatingMode.Office) => 2u,
            (Ip3FirmwareProtocol.Arn39P, ConsoleOperatingMode.Gaming) => 0u,
            (Ip3FirmwareProtocol.Arn39P, ConsoleOperatingMode.Turbo) => 1u,
            (Ip3FirmwareProtocol.Arn39H108, ConsoleOperatingMode.Office) => 1u,
            (Ip3FirmwareProtocol.Arn39H108, ConsoleOperatingMode.Gaming) => 2u,
            (Ip3FirmwareProtocol.Arn39H108, ConsoleOperatingMode.Turbo) => 3u,
            _ => null
        };

    internal static int? DecodeOperatingMode(int raw, Ip3FirmwareProtocol protocol = Ip3FirmwareProtocol.Arn39P) =>
        (protocol, raw) switch
        {
            (Ip3FirmwareProtocol.Arn39P, 2) or (Ip3FirmwareProtocol.Arn39H108, 1) => (int)ConsoleOperatingMode.Office,
            (Ip3FirmwareProtocol.Arn39P, 0) => (int)ConsoleOperatingMode.Gaming,
            (Ip3FirmwareProtocol.Arn39P, 1) or (Ip3FirmwareProtocol.Arn39H108, 3) => (int)ConsoleOperatingMode.Turbo,
            // ARN39-H108 用同一个 FCMO 表示写入平衡或狂暴，仅凭回读 2 无法区分。
            _ => null
        };

    private static int? ReadMode(ManagementObject power, Ip3FirmwareProtocol protocol)
        => ReadRawMode(power) is int raw ? DecodeOperatingMode(raw, protocol) : null;

    private static int? ReadRawMode(ManagementObject power)
    {
        using var result = Call(power, "GetPowerMode");
        return int.TryParse(Convert.ToString(result?["CurrentPowerMode"], CultureInfo.InvariantCulture), out int raw)
            ? raw : null;
    }

    internal LegacyMifsSnapshot? ReadMode()
    {
        lock (_gate)
        {
            if (_disposed) return null;
            int? raw = null;
            try
            {
                if (_power != null) raw = ReadRawMode(_power);
            }
            catch (ManagementException ex)
            {
                Logger.WriteLineIfChanged("ip3-mode-wmi-error", "[ip3] 性能档 WMI 回读失败：" + ex.Message);
            }
            lock (_events)
            {
                int? mode = ResolveReportedMode(raw, _protocol, _reportedMode?.OperatingMode);
                if (_protocol == Ip3FirmwareProtocol.Arn39H108 && raw != 2 && mode.HasValue)
                    _reportedMode = null;
                Logger.WriteLineIfChanged("ip3-mode-readback",
                    $"[ip3] 性能档回读：协议={_protocol} · WMI={raw?.ToString() ?? "无"} · 档位={mode?.ToString() ?? "未知"}");
                return new LegacyMifsSnapshot(mode ?? -1, Interlocked.Increment(ref _version));
            }
        }
    }

    internal static int? ResolveReportedMode(int? raw, Ip3FirmwareProtocol protocol, int? eventMode)
    {
        if (raw is int value && DecodeOperatingMode(value, protocol) is int decoded)
            return decoded;
        if (raw is null)
            return eventMode;
        if (protocol == Ip3FirmwareProtocol.Arn39H108 && raw == 2
            && eventMode is (int)ConsoleOperatingMode.Gaming or (int)ConsoleOperatingMode.Turbo)
            return eventMode;
        return null;
    }

    internal LegacyMifsSnapshot? ObservePowerEvent(byte[] data)
    {
        if (NeedsPowerReadbackAfterEvent || DecodePowerEvent(data) is not int mode)
            return null;
        lock (_events)
        {
            var snapshot = new LegacyMifsSnapshot(mode, Interlocked.Increment(ref _version));
            _reportedMode = snapshot;
            if (_expectedMode == mode) _pendingMode?.TrySetResult(snapshot);
            return snapshot;
        }
    }

    internal async Task<bool> SetModeAsync(int operatingMode, CancellationToken ct)
    {
        if (!CanSetMode || EncodeOperatingMode(operatingMode, _protocol) is not uint rawMode)
            return false;
        var expected = _protocol == Ip3FirmwareProtocol.Arn39H108
            ? new TaskCompletionSource<LegacyMifsSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously) : null;
        try
        {
            bool accepted = await Task.Run(() =>
            {
                lock (_gate)
                {
                    ct.ThrowIfCancellationRequested();
                    if (_disposed) return false;
                    if (expected != null)
                    {
                        lock (_events)
                        {
                            _expectedMode = operatingMode;
                            _pendingMode = expected;
                        }
                    }
                    using var result = Call(_power, "SetPowerMode", "PowerMode", rawMode);
                    return byte.TryParse(Convert.ToString(result?["ResultStatus"], CultureInfo.InvariantCulture), out byte status) && status == 0;
                }
            }, ct).ConfigureAwait(false);
            if (!accepted) return false;
            if (expected != null)
            {
                await expected.Task.WaitAsync(TimeSpan.FromMilliseconds(1500), ct).ConfigureAwait(false);
                return true;
            }

            // EC 应用档位与 WMI 返回成功之间可能有延迟。
            for (int attempt = 0; attempt < 5; attempt++)
            {
                if (attempt != 0) await Task.Delay(150, ct).ConfigureAwait(false);
                LegacyMifsSnapshot? snapshot = await Task.Run(ReadMode, ct).ConfigureAwait(false);
                if (snapshot?.OperatingMode == operatingMode) return true;
            }
            Logger.WriteLine($"[ip3] 性能档写入已受理，回读未确认：请求={operatingMode}");
            return false;
        }
        catch (TimeoutException)
        {
            return false;
        }
        finally
        {
            lock (_events)
                if (_pendingMode == expected) _pendingMode = null;
        }
    }

    internal static int? DecodeBacklight(string result)
    {
        string[] fields = result?.Split(',');
        if (fields == null || fields.Length < 2)
            return null;
        byte? raw = fields.Length == 8 ? DecodeKeyboardRegister(result) : ParseHexByte(fields[1]);
        return raw switch { 0x00 => 0, 0x5C => 1, 0xB8 => 2, _ => null };
    }

    private static int? ReadBacklight(ManagementObject ec)
    {
        using var result = Call(ec, "ReadECReg", "GroupOffset", BacklightAddress);
        return DecodeBacklight(result?["uStringReturn"] as string);
    }

    internal static int UiBacklightLevel(int ui) => ui <= 0 ? 0 : ui >= 3 ? 2 : 1;

    internal static uint? BacklightInput(int level) => level switch
    {
        0 => BacklightAddress,
        1 => BacklightAddress | (0x5Cu << 16),
        2 => BacklightAddress | (0xB8u << 16),
        _ => null
    };

    internal int? SetBacklight(int level)
    {
        uint? value = BacklightInput(level);
        lock (_gate)
        {
            if (_disposed || !HasBacklight || value is null)
                return null;
            using var result = Call(_ec, "WriteECReg", "GroupOffsetValue", value.Value);
            try
            {
                using var commit = Call(_ec, "WriteReadECReg", "GroupOffsetValue", value.Value);
            }
            catch (ManagementException ex)
            {
                Logger.WriteLineIfChanged("ip3-backlight-commit", "[ip3] 背光提交：" + ex.Message);
            }
            // 唤醒键盘控制器，以便刚写入的亮度立即生效。
            keybd_event(0xE8, 0, 0, UIntPtr.Zero);
            keybd_event(0xE8, 0, 2, UIntPtr.Zero);
            return ReadBacklight(_ec);
        }
    }

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extraInfo);

    internal static bool IsPowerEvent(byte[] data) =>
        data is { Length: >= 2 } && data[0] == 1 && data[1] is >= 0x11 and <= 0x13;

    internal static int? DecodePowerEvent(byte[] data) => IsPowerEvent(data) ? data[1] switch
    {
        0x11 => (int)ConsoleOperatingMode.Office,
        0x12 => (int)ConsoleOperatingMode.Gaming,
        0x13 => (int)ConsoleOperatingMode.Turbo,
        _ => null
    } : null;

    internal static int? BacklightEvent(byte[] data)
    {
        if (data is not { Length: >= 2 } || data[0] != 1) return null;
        return data[1] switch
        {
            0x09 => 0,
            0x08 => 1,
            0x07 => 2,
            0x03 when data.Length >= 3 && data[2] <= 2 => data[2],
            _ => null
        };
    }

    internal void Watch(Action<byte[]> receive)
    {
        ManagementEventWatcher watcher = null;
        try
        {
            watcher = new ManagementEventWatcher(@"root\WMI", "SELECT * FROM IP3_WMIEvent");
            watcher.EventArrived += (_, args) =>
            {
                using var evt = args.NewEvent;
                if (evt["EventDetail"] is byte[] data)
                {
                    ObserveFnLockEvent(data);
                    receive(data);
                }
            };
            watcher.Start();
            _watcher = watcher;
        }
        catch (Exception ex)
        {
            watcher?.Dispose();
            Logger.WriteLine("[ip3] 热键订阅失败：" + ex.Message);
        }
    }

    public void Dispose()
    {
        StopFanControl();
        _watcher?.Dispose();
        lock (_gate)
        {
            StopBacklightAlwaysOn();
            _disposed = true;
            _power?.Dispose();
            _ec?.Dispose();
        }
    }
}
