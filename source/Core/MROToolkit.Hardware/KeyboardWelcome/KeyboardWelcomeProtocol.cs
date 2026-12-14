using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Runtime.InteropServices;
using System.Drawing;
using MROToolkit.Hardware;

namespace MROToolkit.Hardware.KeyboardWelcome;

internal static class KeyboardWelcomeProtocol
{
    internal const ushort Vendor = 0x048D;
    private static readonly Dictionary<byte, string> EffectNames = new()
    {
        [3] = "波浪", [1] = "单色常亮", [2] = "呼吸", [5] = "彩虹", [9] = "跑马", [6] = "涟漪",
        [4] = "按键响应", [10] = "雨滴", [13] = "冲击", [14] = "极光", [17] = "星光", [18] = "闪烁",
        [19] = "混色", [21] = "游戏", [33] = "思考", [0xA3] = "正弦", [0xA4] = "交错", [0xA5] = "斜向"
    };
    internal static readonly byte[] Effects = EffectNames.Keys.ToArray();
    internal static readonly byte[] SelectableEffects = Effects.Where(CanPlayDirectly).ToArray();
    internal static readonly byte[] Speeds = { 10, 7, 5, 3, 1 };

    internal static string? Name(byte effect) => EffectNames.TryGetValue(effect, out var name) ? name : null;
    internal static bool HasDirection(byte effect) => effect is 3 or 9 or 0xA3 or 0xA5;
    internal static bool HasSpeed(byte effect) => effect is not (1 or 4 or 21);
    internal static bool HasPalette(byte effect) => effect is not (5 or 14);
    internal static bool HasColorMode(byte effect) => effect is 2 or 3 or 9 or 13 or 18 or 19 or 33 or 0xA3 or 0xA4 or 0xA5;
    internal static bool CanPlayDirectly(byte effect) => EffectNames.ContainsKey(effect) && effect != 13;

    internal static int ColorCount(byte effect, byte index, bool welcome = false)
    {
        if (welcome && effect is 5 or 14) return 7;
        if (!HasPalette(effect)) return 0;
        return HasColorMode(effect) && index == 8 ? 7 : 1;
    }

    internal static byte WelcomeColorIndex(int count) => count switch
    {
        0 => 0, 1 => 9, 7 => 8, _ => throw new ArgumentOutOfRangeException(nameof(count))
    };

    internal static byte[] LightingFrame(byte effect, byte speed, byte light, byte direction, int colorCount,
        bool save, bool welcome = false)
    {
        if (!CanPlayDirectly(effect)) throw new ArgumentException("此效果需要软件渲染，仅可设置欢迎模式参数。");
        byte index = welcome ? WelcomeColorIndex(colorCount) : colorCount == 7 ? (byte)8 : (byte)colorCount;
        (effect, direction) = ResolveExtendedEffect(effect, direction);
        return new byte[] { 0, 8, 2, effect, speed, light, index, direction, (byte)(save ? 1 : 0) };
    }

    /// <summary>0xA3/0xA4/0xA5 在固件里是波浪 + 方向字节，与 50GCU LM_ITE_RGB 一致。</summary>
    internal static (byte Effect, byte Direction) ResolveExtendedEffect(byte effect, byte direction) => effect switch
    {
        0xA3 => (3, direction == 2 ? (byte)0x11 : (byte)0x10),
        0xA4 => (3, 0x13),
        0xA5 => (3, direction == 2 ? (byte)0x20 : (byte)0x21),
        _ => (effect, direction)
    };

    /// <summary>厂商 ILM_RGBKB_SetEffectALL(Welcome) 的 HID 顺序：清 08H → 色槽 9–15 → 效果（索引 8、保存位 1）→ 计时。</summary>
    internal static byte[][] WelcomeStoreFrames(byte effect, byte speed, byte light, byte direction,
        (byte R, byte G, byte B)[] slots)
    {
        (effect, direction) = ResolveExtendedEffect(effect, direction);
        int count = Math.Min(slots.Length, 7);
        var frames = new byte[count + 3][];
        frames[0] = new byte[] { 0, 8, 5, 0, 0, 0, 0, 0, 0 };
        for (int i = 0; i < count; i++)
            frames[i + 1] = new byte[] { 0, 0x14, 0, (byte)(i + 9), slots[i].R, slots[i].G, slots[i].B, 0, 0 };
        frames[count + 1] = new byte[] { 0, 8, 3, effect, speed, light, 8, direction, 1 };
        frames[count + 2] = new byte[] { 0, 0x1A, 0, 1, 4, 0, 0, 0, 1 };
        return frames;
    }

    /// <summary>固件欢迎模式帧序列：色槽 1–7 → 欢迎模式效果 → 计时。与 Linux welcome.go 逐字节一致。</summary>
    internal static byte[][] FirmwareWelcomeFrames(byte effect, byte speed, byte light, byte direction,
        (byte R, byte G, byte B)[] slots)
    {
        (effect, direction) = ResolveExtendedEffect(effect, direction);
        int count = Math.Min(slots.Length, 7);
        var frames = new byte[count + 2][];
        for (int i = 0; i < count; i++)
            frames[i] = new byte[] { 0, 0x14, 0, (byte)(i + 1), slots[i].R, slots[i].G, slots[i].B, 0, 1 };
        frames[count] = new byte[] { 0, 8, 3, effect, speed, light, 1, direction, 1 };
        frames[count + 1] = new byte[] { 0, 0x1A, 0, 1, 4, 0, 0, 0, 1 };
        return frames;
    }

    /// <summary>按序写出，首次失败即停。返回已成功写出的帧数。</summary>
    internal static int WriteFrames(byte[][] frames, Func<byte[], bool> write, Action<string> log)
    {
        for (int i = 0; i < frames.Length; i++)
        {
            if (write(frames[i])) continue;
            log($"第 {i + 1}/{frames.Length} 帧写入失败 {BitConverter.ToString(frames[i])}");
            return i;
        }
        return frames.Length;
    }

    internal static Color DeviceColor(Color color, byte? firmware)
    {
        if (firmware != 0x20) return color;
        return (color.R, color.G, color.B) switch
        {
            (255, 255, 255) => Color.FromArgb(125, 255, 185),
            (255, 165, 0) => Color.FromArgb(255, 125, 0),
            (255, 255, 0) => Color.FromArgb(210, 255, 0),
            (0, 0, 255) => Color.FromArgb(0, 20, 255),
            (139, 0, 255) => Color.FromArgb(110, 0, 255),
            _ => color
        };
    }

    internal static bool IsWaveDirection(byte effect, byte direction) =>
        direction <= 4 || (effect == 3 && direction is 0x10 or 0x11 or 0x13 or 0x20 or 0x21);

    internal static string? Exclusion(ushort vid, ushort pid, ushort page, ushort usage, ushort feature)
    {
        if (vid != Vendor) return "厂商不匹配";
        if (HidKeyboardScoring.IsLightingAuxiliary(pid) || pid is 0x6005 or 0x6008 or 0x6010)
            return "灯带或辅助灯接口";
        if (pid is not (>= 0x6000 and <= 0x6004 or 0x6006 or 0x6007 or 0x600A or 0x600B or 0xCE00))
            return "未验证的键盘 PID";
        if (page != 0xFF03) return "需要单键 RGB 用途页 FF03";
        if (usage != 1) return "需要用途 0001";
        if (feature != 9) return "需要 9 字节 Feature 报告";
        return null;
    }

    internal static HidDeviceWin FindKeyboard(Action<string> log)
    {
        var failures = new List<string>();
        var devices = HidDeviceWin.Enumerate(Vendor, failures.Add);
        log($"HID 枚举 · 048D 可读接口 {devices.Count} 个，枚举异常 {failures.Count} 条");
        foreach (string failure in failures) log(failure);
        if (devices.Count == 0)
        {
            if (failures.Count > 0) throw new IOException("HID 枚举异常，请查看日志中的错误码。");
            throw new InvalidOperationException("系统未枚举到可读取的 ITE 设备（048D）。请检查设备连接状态。");
        }
        return SelectKeyboard(devices, log);
    }

    internal static HidDeviceWin SelectKeyboard(List<HidDeviceWin> devices, Action<string> log)
    {
        HidDeviceWin? selected = null;
        var matches = new List<HidDeviceWin>();
        try
        {
            foreach (var device in devices)
            {
                string? reason = Exclusion(device.VendorID, device.ProductID, device.UsagePage,
                    device.Usage, device.FeatureReportLength);
                log($"HID {device.DeviceInfo} out={device.OutputReportLength} feature={device.FeatureReportLength} · {reason ?? "键盘候选"}");
                if (reason == null) matches.Add(device);
            }
            if (matches.Count > 1) throw new InvalidOperationException("匹配到多个键盘接口，请断开外接键盘并重新检测。");
            if (matches.Count == 0) throw new InvalidOperationException("已找到 ITE 设备，单键 RGB 接口未匹配。请导出日志查看排除原因。");
            selected = matches[0];
            return selected;
        }
        finally
        {
            foreach (var device in devices)
                if (!ReferenceEquals(device, selected)) device.Dispose();
        }
    }

    internal static byte? OpenAndVerify(HidDeviceWin keyboard, Action<string> log)
    {
        if (!keyboard.Open()) throw new IOException($"无法打开键盘 HID 接口，Win32 {keyboard.LastOpenError}。请退出其他灯控程序后重试。");
        return VerifyOpenKeyboard(keyboard, log);
    }

    internal static byte? VerifyOpenKeyboard(HidDeviceWin keyboard, Action<string> log)
    {
        string? reason = Exclusion(keyboard.VendorID, keyboard.ProductID, keyboard.UsagePage,
            keyboard.Usage, keyboard.FeatureReportLength);
        if (reason != null)
            throw new InvalidOperationException($"键盘接口验证失败。{reason}。");
        byte? version = ReadFirmware(keyboard, log);
        bool alternate = keyboard.InterfaceNumber != 1 || keyboard.OutputReportLength != 65 || keyboard.ProductID == 0xCE00;
        if (alternate && version is not (0x12 or 0x13 or 0x14 or 0x16 or 0x20 or 0x22))
            throw new InvalidOperationException("发现其他布局的候选接口，固件版本未通过验证。请导出日志。");
        if (alternate) log("HID 兼容布局 · 固件响应已验证");
        return version;
    }

    internal static List<byte[]> BuildPreview(byte effect, byte speed, byte light, byte direction,
        byte colorIndex, Color[] colors)
    {
        if (!Effects.Contains(effect) || !Speeds.Contains(speed) || light is < 1 or > 100
            || direction > 4 || colorIndex is not (1 or 8) || colors.Length != 7)
            throw new ArgumentException("灯效参数超出可选范围。");

        var reports = new List<byte[]>();
        if (!HasDirection(effect)) direction = 0;
        if (!HasSpeed(effect)) speed = 5;
        int count = ColorCount(effect, colorIndex);
        for (int i = 0; i < count; i++)
        {
            Color c = colors[i];
            reports.Add(new byte[] { 0, 0x14, 0, (byte)(i + 1), c.R, c.G, c.B, 0, 0 });
        }
        reports.Add(LightingFrame(effect, speed, light, direction, count, false));
        return reports;
    }

    internal static HidDeviceWin OpenKeyboard(string expectedPath, byte? expectedFirmware, Action<string> log)
    {
        var keyboard = FindKeyboard(log);
        try
        {
            if (!String.Equals(expectedPath, keyboard.Path, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("键盘已更换，请重新检测。");
            if (OpenAndVerify(keyboard, log) != expectedFirmware)
                throw new IOException("键盘固件版本与检测时不符，请重新检测。");
            return keyboard;
        }
        catch
        {
            keyboard.Dispose();
            throw;
        }
    }

    internal static void SendReport(HidDeviceWin keyboard, byte[] report, string step, Action<string> log)
    {
        bool sent = keyboard.SetFeature(report);
        string result = sent ? "OK" : $"失败 Win32 {Marshal.GetLastWin32Error()}";
        log($"HID {step}  {BitConverter.ToString(report)}  {result}");
        if (!sent) throw new IOException($"{step}发送{result}。");
        Thread.Sleep(20);
    }

    internal static byte? ReadFirmware(HidDeviceWin keyboard, Action<string> log)
    {
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            var version = new byte[9];
            if (!keyboard.SetFeature(new byte[] { 0, 0x80, 0, 0, 0, 0, 0, 0, 0 }))
            {
                log($"HID 固件查询失败 Win32 {Marshal.GetLastWin32Error()}");
                break;
            }
            Thread.Sleep(1);
            if (!keyboard.GetFeature(version))
            {
                log($"HID 固件回读失败 Win32 {Marshal.GetLastWin32Error()}");
                break;
            }
            if (version[0] == 0 && version[1] == 0x80 && version[2] is not (0 or 255))
            {
                log($"ITE 键盘固件 {version[2]:X2}.{version[3]:X2}.{version[4]:X2}.{version[5]:X2}");
                return version[2];
            }
            log($"HID 固件响应未匹配 · 第 {attempt} 次 · {BitConverter.ToString(version)}");
            Thread.Sleep(20);
        }
        return null;
    }

    internal static byte[]? ReadLighting(HidDeviceWin keyboard, Action<string> log, string stage = "日常灯效")
    {
        var response = new byte[9];
        if (!keyboard.SetFeature(new byte[] { 0, 0x88, 0, 0, 0, 0, 0, 0, 0 }))
        {
            log($"HID {stage}查询失败 Win32 {Marshal.GetLastWin32Error()}");
            return null;
        }
        Thread.Sleep(1);
        if (!keyboard.GetFeature(response))
        {
            log($"HID {stage}回读失败 Win32 {Marshal.GetLastWin32Error()}");
            return null;
        }
        log($"HID {stage}回读 {BitConverter.ToString(response)}");
        if (response[0] != 0 || response[1] != 0x88) return null;
        if (response[2] == 1 && response[3] == 0)
            return new byte[] { 0, 8, 1, 0, 0, 0, 0, 0, 0 };
        if (response[2] != 2 || response[3] is 0 or 255 || response[4] > 10 || response[5] > 100
            || response[6] > 9 || !IsWaveDirection(response[3], response[7])) return null;
        return new byte[] { 0, 8, 2, response[3], response[4], response[5], response[6], response[7], 0 };
    }
}
