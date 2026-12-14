using System;
using System.Globalization;
using System.Management;
using System.Threading;
using System.Threading.Tasks;

namespace MROToolkit.Hardware;

internal sealed partial class Ip3Wmi
{
    private static readonly Guid EcRegisterGuid = new("43B5A593-AD62-4257-8546-91B0797BEC1B");

    // WMI 参数低字节是页号，第二字节是页内偏移。
    private const uint FnLockRegister = 0x1A04;
    private const uint OsReadyRegister = 0x0404;
    private const uint BacklightCountdownRegister = 0xE103;
    private const byte DefaultBacklightTimeoutSeconds = 30;
    private const byte DisableBacklightCountdown = 0xFF;

    private bool _hasFnLock;
    private bool _hasBacklightAlwaysOn;
    private volatile bool _fnLocked;
    private volatile PeriodicTimer _backlightTimer;

    internal static bool CanProbeKeyboard(MachineIdentity identity, bool isAmd)
    {
        if (!isAmd || !identity.WujieIp3)
            return false;

        string board = identity.Board.Trim().ToUpperInvariant();
        if (board.StartsWith("IP3_", StringComparison.Ordinal)) board = board[4..];
        return board.StartsWith("ARN39P", StringComparison.Ordinal)
            || board.StartsWith("ARN39_MB", StringComparison.Ordinal)
            || (board is "ARN39" or "WUJIE 14"
                && identity.Model.Trim().Equals("WUJIE 14", StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasKeyboardEcClass(ManagementScope scope)
    {
        using var ecClass = new ManagementClass(scope, new ManagementPath(EcClass), null);
        ecClass.Get();
        return Guid.TryParse(ecClass.Qualifiers["Guid"]?.Value?.ToString(), out Guid guid) && guid == EcRegisterGuid;
    }

    private void ProbeKeyboardSwitches()
    {
        try
        {
            if (GetInputType(_ec, "WriteReadECReg", "GroupOffsetValue") is not (CimType.UInt32 or CimType.SInt32))
            {
                Logger.WriteLine("[ip3] 键盘快捷开关：WMI 写入方法不可用");
                return;
            }

            byte? fnLock = ReadKeyboardRegister(FnLockRegister);
            _fnLocked = fnLock == 1;
            _hasFnLock = fnLock is 0 or 1;
            _hasBacklightAlwaysOn = (HasBacklight || ReadBacklight(_ec).HasValue)
                && IsBacklightCountdown(ReadKeyboardRegister(BacklightCountdownRegister));
            Logger.WriteLine($"[ip3] 键盘快捷开关：Fn 锁={_hasFnLock}，背光常亮={_hasBacklightAlwaysOn}");
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[ip3] 键盘快捷开关探测失败：" + ex.Message);
        }
    }

    internal bool SupportsKeyboardSwitch(string key) => key switch
    {
        "fnkey" => _hasFnLock,
        "backlightalways" => _hasBacklightAlwaysOn,
        _ => false
    };

    internal bool KeyboardSwitchState(string key) => key switch
    {
        "fnkey" => _hasFnLock && _fnLocked,
        "backlightalways" => _backlightTimer != null,
        _ => false
    };

    internal bool SetKeyboardSwitch(string key, bool on)
    {
        lock (_gate)
        {
            if (_disposed || !SupportsKeyboardSwitch(key))
                return false;

            if (key == "fnkey")
            {
                if (on && ReadKeyboardRegister(OsReadyRegister) is not > 0)
                {
                    Logger.WriteLine("[ip3] Fn 锁：EC 未报告系统就绪");
                    return false;
                }

                byte requested = on ? (byte)1 : (byte)0;
                byte? actual = ReadKeyboardRegister(FnLockRegister);
                if (actual is not (0 or 1))
                    return false;

                if (actual != requested)
                    actual = WriteKeyboardRegister(FnLockRegister, requested);
                if (actual is 0 or 1)
                    _fnLocked = actual == 1;
                return actual == requested;
            }

            if (on == (_backlightTimer != null))
                return true;
            if (!on)
            {
                if (!RestoreBacklightTimeout()) return false;
                _backlightTimer.Dispose();
                _backlightTimer = null;
                return true;
            }

            if (!HoldBacklightCountdown()) return false;
            var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            _backlightTimer = timer;
            _ = MaintainBacklightAsync(timer);
            return true;
        }
    }

    private void ObserveFnLockEvent(byte[] data)
    {
        if (_hasFnLock && data is [1, 0x31, 0x11 or 0x22, ..])
            _fnLocked = data[2] == 0x11;
    }

    private async Task MaintainBacklightAsync(PeriodicTimer timer)
    {
        while (await timer.WaitForNextTickAsync().ConfigureAwait(false))
        {
            lock (_gate)
            {
                if (_backlightTimer != timer) return;
                try
                {
                    bool held = HoldBacklightCountdown();
                    Logger.WriteLineIfChanged("ip3-backlight-hold", held
                        ? "[ip3] 背光常亮运行中" : "[ip3] 背光常亮未确认，等待下次刷新");
                }
                catch (Exception ex)
                {
                    Logger.WriteLineIfChanged("ip3-backlight-hold", "[ip3] 背光常亮刷新失败：" + ex.Message);
                }
            }
        }
    }

    private bool HoldBacklightCountdown()
    {
        int? level = ReadBacklight(_ec);
        if (level is null or 0) return level == 0;

        byte? countdown = ReadKeyboardRegister(BacklightCountdownRegister);
        return countdown == DisableBacklightCountdown
            || (IsBacklightCountdown(countdown)
                && WriteKeyboardRegister(BacklightCountdownRegister, DisableBacklightCountdown) == DisableBacklightCountdown);
    }

    private bool RestoreBacklightTimeout()
    {
        byte? countdown = ReadKeyboardRegister(BacklightCountdownRegister);
        if (countdown != DisableBacklightCountdown)
            return IsBacklightCountdown(countdown);

        int? level = ReadBacklight(_ec);
        if (level == 0) return true;
        return level > 0 && WriteKeyboardRegister(BacklightCountdownRegister, DefaultBacklightTimeoutSeconds)
            is > 0 and <= DefaultBacklightTimeoutSeconds;
    }

    private void StopBacklightAlwaysOn()
    {
        if (_backlightTimer == null) return;
        _backlightTimer.Dispose();
        _backlightTimer = null;
        try
        {
            if (!RestoreBacklightTimeout())
                Logger.WriteLine("[ip3] 退出时背光倒计时未恢复确认");
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[ip3] 退出时恢复背光倒计时失败：" + ex.Message);
        }
    }

    private static bool IsBacklightCountdown(byte? value) => value is <= DefaultBacklightTimeoutSeconds or DisableBacklightCountdown;

    private byte? ReadKeyboardRegister(uint register)
    {
        using var result = Call(_ec, "ReadECReg", "GroupOffset", register);
        return DecodeKeyboardRegister(result?["uStringReturn"] as string);
    }

    private byte? WriteKeyboardRegister(uint register, byte value)
    {
        uint input = register | ((uint)value << 16);
        using var result = Call(_ec, "WriteReadECReg", "GroupOffsetValue", input);
        return DecodeKeyboardRegister(result?["uStringReturn"] as string);
    }

    internal static byte? DecodeKeyboardRegister(string result)
    {
        string[] fields = result?.Split(',');
        return fields is { Length: 8 } && ParseHexByte(fields[0]) == 0 ? ParseHexByte(fields[1]) : null;
    }

    private static byte? ParseHexByte(string value)
    {
        ReadOnlySpan<char> digits = value.AsSpan().Trim();
        if (digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) digits = digits[2..];
        return byte.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte result)
            ? result : null;
    }
}
