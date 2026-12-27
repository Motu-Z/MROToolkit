using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace MROToolkit.Gpu;

public sealed record NvapiVfPoint(int VoltageMv, int FrequencyMhz, int DeltaMhz);

public sealed record NvapiVfCurveState(
    bool Available,
    string Error,
    IReadOnlyList<NvapiVfPoint> Points,
    int MinimumVoltageMv,
    int MaximumVoltageMv,
    int MaximumFrequencyMhz);

public static class NvapiVfCurve
{
    private const uint IdMask = 0x507B4B59;
    private const uint IdStatus = 0x21537AD4;
    private const uint IdGetControl = 0x23F1B133;
    private const uint IdSetControl = 0x0733E009;
    private const int MaskSize = 6188;
    private const int StatusSize = 7208;
    private const int ControlSize = 9248;
    private const string StartupPointsKey = "gpu_vf_curve_startup_points";
    private const string StartupFullRangeKey = "gpu_vf_curve_startup_full_range";
    private static object Gate => NvapiPStates.SyncRoot;
    private static IntPtr _gpu;
    private static GetBuffer? _getMask;
    private static GetBuffer? _getStatus;
    private static GetBuffer? _getControl;
    private static SetBuffer? _setControl;
    private static bool _initialized;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetBuffer(IntPtr gpu, IntPtr buffer);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SetBuffer(IntPtr gpu, IntPtr buffer);

    public static bool IsCurveActive => AppConfig.Is("gpu_vf_curve_enabled");

    public static NvapiVfCurveState Probe()
    {
        lock (Gate)
        {
            if (!Open(out string error)) return new(false, error, Array.Empty<NvapiVfPoint>(), 0, 0, 0);
            if (!ReadBuffers(out byte[] status, out byte[] control))
                return new(false, "NVAPI VF 曲线读取失败", Array.Empty<NvapiVfPoint>(), 0, 0, 0);
            List<NvapiVfPoint> points = ParsePoints(status, control);
            if (points.Count < 8) return new(false, "有效 VF 锚点不足", points, 0, 0, 0);
            Logger.WriteLine($"[gpu-vf] 已读取 {points.Count} 个锚点 · {points[0].VoltageMv}–{points[^1].VoltageMv}mV");
            return new(true, "", points, points[0].VoltageMv, points[^1].VoltageMv, points.Max(p => p.FrequencyMhz));
        }
    }

    public static bool Apply(int targetVoltageMv, int targetFrequencyMhz, out string detail)
    {
        lock (Gate)
        {
            detail = "";
            if (GpuTuningConfig.CoreOcActive)
            {
                detail = "显卡核心超频启用中，显卡电压曲线不可用";
                return false;
            }
            if (!Open(out detail)) return false;
            if (!ReadBuffers(out byte[] status, out byte[] control)) { detail = "NVAPI VF 曲线读取失败"; return false; }
            List<NvapiVfPoint> points = ParsePoints(status, control);
            if (points.Count < 8) { detail = "有效 VF 锚点不足"; return false; }
            if (targetVoltageMv < points[0].VoltageMv || targetVoltageMv > points[^1].VoltageMv) { detail = "目标电压超出曲线范围"; return false; }
            if (targetFrequencyMhz <= 0) { detail = "目标频率必须为正数"; return false; }
            byte[] backup = (byte[])control.Clone();
            for (int i = 1; i < points.Count; i++)
            {
                int stock = points[i].FrequencyMhz - points[i].DeltaMhz;
                long delta = (long)targetFrequencyMhz - stock;
                if (points[i].VoltageMv < targetVoltageMv) delta = Math.Min(0, delta);
                long deltaKhz = delta * 1000;
                if (deltaKhz < int.MinValue || deltaKhz > int.MaxValue)
                {
                    detail = "频率偏移超出 NVAPI 整数字段范围";
                    return false;
                }
                WriteInt32(control, 100 + (i - 1) * 36 + 24, (int)deltaKhz);
            }
            if (!Call(_setControl!, control)) { detail = "NVAPI VF 曲线写入失败"; return false; }
            byte[] readback = CreateBuffer(ControlSize, control);
            if (!Call(_getControl!, readback)) { WriteControl(backup); detail = "写入后回读失败，已尝试恢复"; return false; }
            for (int i = 1; i < points.Count; i++)
            {
                int requested = ReadInt32(control, 100 + (i - 1) * 36 + 24);
                int actual = ReadInt32(readback, 100 + (i - 1) * 36 + 24);
                if (requested != actual) { WriteControl(backup); detail = "VF 曲线回读不一致，已恢复原曲线"; return false; }
            }
            AppConfig.Set("gpu_vf_curve_enabled", 1);
            AppConfig.Set("gpu_vf_curve_target_mv", targetVoltageMv);
            AppConfig.Set("gpu_vf_curve_target_mhz", targetFrequencyMhz);
            AppConfig.Flush();
            detail = $"VF 曲线已应用 · {targetVoltageMv}mV / {targetFrequencyMhz}MHz";
            return true;
        }
    }

    public static bool Reset(out string detail)
        => Reset(out detail, clearStartupSettings: true);

    internal static bool Reset(out string detail, bool clearStartupSettings)
    {
        lock (Gate)
        {
            detail = "";
            if (!Open(out detail)) return false;
            if (!ReadBuffers(out byte[] status, out byte[] control)) { detail = "NVAPI VF 曲线读取失败"; return false; }
            List<NvapiVfPoint> points = ParsePoints(status, control);
            if (points.Count < 8) { detail = "有效 VF 锚点不足"; return false; }
            for (int i = 1; i < points.Count; i++)
            {
                int offset = 100 + (i - 1) * 36 + 24;
                if (offset + 4 > control.Length) break;
                WriteInt32(control, offset, 0);
            }
            bool ok = Call(_setControl!, control);
            if (ok)
            {
                AppConfig.Set("gpu_vf_curve_enabled", 0);
                if (clearStartupSettings)
                {
                    AppConfig.Set("gpu_vf_curve_auto_apply", 0);
                    AppConfig.Remove(StartupPointsKey);
                    AppConfig.Remove(StartupFullRangeKey);
                }
                AppConfig.Flush();
                detail = "VF 曲线已恢复";
            }
            else detail = "VF 曲线恢复失败";
            return ok;
        }
    }

    public static bool ApplyPoints(IReadOnlyList<NvapiVfPoint> requested, out string detail) =>
        ApplyPoints(requested, out _, out detail);

    public static bool ApplyPoints(IReadOnlyList<NvapiVfPoint> requested,
        out IReadOnlyList<NvapiVfPoint> applied, out string detail) =>
        ApplyPoints(requested, false, out applied, out detail);

    public static bool ApplyPoints(IReadOnlyList<NvapiVfPoint> requested, bool fullRange, out string detail) =>
        ApplyPoints(requested, fullRange, out _, out detail);

    public static bool ApplyPoints(IReadOnlyList<NvapiVfPoint> requested, bool fullRange,
        out IReadOnlyList<NvapiVfPoint> applied, out string detail)
    {
        lock (Gate)
        {
            applied = Array.Empty<NvapiVfPoint>();
            detail = "";
            if (GpuTuningConfig.CoreOcActive)
            {
                detail = "显卡核心超频启用中，显卡电压曲线不可用";
                return false;
            }
            if (!Open(out detail)) return false;
            if (!ReadBuffers(out byte[] status, out byte[] control))
            {
                detail = "NVAPI VF 曲线读取失败";
                return false;
            }
            List<NvapiVfPoint> current = ParsePoints(status, control);
            if (current.Count < 8 || requested.Count != current.Count)
            {
                detail = "曲线锚点已变化，请重新读取";
                return false;
            }
            byte[] backup = (byte[])control.Clone();
            NvapiVfPoint[] normalized = requested.ToArray();
            for (int i = 0; i < current.Count; i++)
            {
                NvapiVfPoint point = requested[i];
                if (!fullRange && current[i].VoltageMv is < 700 or > 1250)
                {
                    // 保留低电压段，防止降压超频导致低负载不稳定。
                    normalized[i] = current[i];
                    continue;
                }
                int stock = current[i].FrequencyMhz - current[i].DeltaMhz;
                if (point.VoltageMv != current[i].VoltageMv
                    || (long)point.FrequencyMhz - point.DeltaMhz != stock)
                {
                    detail = "曲线基线已变化，请重新读取";
                    return false;
                }
                if (i == 0 && point != current[i])
                {
                    detail = "首个曲线锚点为只读";
                    return false;
                }
                if (i == 0) continue;
                if (point.FrequencyMhz <= 0)
                {
                    detail = "频率必须为正数";
                    return false;
                }
                int frequency = Math.Max(point.FrequencyMhz, normalized[i - 1].FrequencyMhz);
                long delta = (long)frequency - stock;
                if (delta < int.MinValue / 1000 || delta > int.MaxValue / 1000)
                {
                    detail = "频率偏移超出 NVAPI 整数字段范围";
                    return false;
                }
                point = point with { FrequencyMhz = frequency, DeltaMhz = (int)delta };
                normalized[i] = point;
                if (point == current[i]) continue;
                long deltaKhz = (long)point.DeltaMhz * 1000;
                if (point.FrequencyMhz <= 0 || deltaKhz < int.MinValue || deltaKhz > int.MaxValue)
                {
                    detail = "频率无效或偏移超出 NVAPI 整数字段范围";
                    return false;
                }
                WriteInt32(control, 100 + (i - 1) * 36 + 24, (int)deltaKhz);
            }
            if (!Call(_setControl!, control))
            {
                WriteControl(backup);
                detail = "NVAPI VF 曲线写入失败，已尝试恢复";
                return false;
            }
            byte[] readback = CreateBuffer(ControlSize, control);
            bool confirmed = Call(_getControl!, readback);
            for (int i = 1; confirmed && i < current.Count; i++)
            {
                int offset = 100 + (i - 1) * 36 + 24;
                confirmed = ReadInt32(control, offset) == ReadInt32(readback, offset);
            }
            if (!confirmed)
            {
                WriteControl(backup);
                detail = "VF 曲线回读未确认，已尝试恢复";
                return false;
            }
            AppConfig.Set("gpu_vf_curve_enabled", 1);
            AppConfig.Set(StartupPointsKey, JsonSerializer.Serialize(normalized));
            AppConfig.Set(StartupFullRangeKey, fullRange ? 1 : 0);
            AppConfig.Flush();
            applied = normalized;
            detail = "VF 曲线点位已应用并回读确认";
            return true;
        }
    }

    public static bool ApplySavedAtStartup(out string detail)
    {
        detail = "";
        if (!AppConfig.Is("gpu_vf_curve_auto_apply")) return false;
        string? json = AppConfig.GetString(StartupPointsKey);
        if (string.IsNullOrWhiteSpace(json))
        {
            detail = "开机自动下发已开启，但没有已保存的曲线";
            return false;
        }
        try
        {
            NvapiVfPoint[]? points = JsonSerializer.Deserialize<NvapiVfPoint[]>(json);
            if (points is not { Length: >= 8 })
            {
                detail = "已保存的曲线数据无效";
                return false;
            }
            bool fullRange = AppConfig.Is(StartupFullRangeKey);
            bool ok = ApplyPoints(points, fullRange, out _, out detail);
            Logger.WriteLine("[gpu-vf] startup auto-apply success=" + ok + " · " + detail);
            return ok;
        }
        catch (Exception ex)
        {
            detail = "读取已保存曲线失败：" + ex.Message;
            Logger.WriteLine("[gpu-vf] startup auto-apply failed: " + detail);
            return false;
        }
    }

    private static List<NvapiVfPoint> ParsePoints(byte[] status, byte[] control)
    {
        List<NvapiVfPoint> points = new();
        int lastVoltage = 0;
        for (int i = 0; i < 256; i++)
        {
            int p = 0x40 + i * 28;
            if (p + 16 > status.Length) break;
            if (i > 0 && 100 + (i - 1) * 36 + 28 > control.Length) break;
            int type = ReadInt32(status, p + 4);
            int freq = ReadInt32(status, p + 8);
            int voltage = ReadInt32(status, p + 12);
            if (type != 0 || voltage < 300000 || voltage > 1300000 || voltage <= lastVoltage) break;
            int delta = i == 0 ? 0 : ReadInt32(control, 100 + (i - 1) * 36 + 24) / 1000;
            points.Add(new(voltage / 1000, freq / 1000, delta));
            lastVoltage = voltage;
        }
        return points;
    }

    private static bool Open(out string error)
    {
        error = "";
        try
        {
            if (_initialized) return true;
            if (!NvapiPStates.TryOpenPhysicalGpu(out _gpu, out error)) return false;
            _getMask = NvapiPStates.GetDelegate<GetBuffer>(IdMask);
            _getStatus = NvapiPStates.GetDelegate<GetBuffer>(IdStatus);
            _getControl = NvapiPStates.GetDelegate<GetBuffer>(IdGetControl);
            _setControl = NvapiPStates.GetDelegate<SetBuffer>(IdSetControl);
            if (_getMask == null || _getStatus == null || _getControl == null || _setControl == null) { error = "NVAPI VF 曲线接口不可用"; return false; }
            _initialized = true; return true;
        }
        catch (Exception ex) { error = "NVAPI VF 曲线初始化失败: " + ex.GetType().Name; return false; }
    }

    private static byte[] CreateBuffer(int size, byte[]? mask = null)
    {
        byte[] buffer = new byte[size];
        WriteInt32(buffer, 0, size | (1 << 16));
        if (mask != null) Buffer.BlockCopy(mask, 4, buffer, 4, 32);
        return buffer;
    }

    private static bool ReadBuffers(out byte[] status, out byte[] control)
    {
        byte[] mask = CreateBuffer(MaskSize);
        status = Array.Empty<byte>();
        control = Array.Empty<byte>();
        if (!Call(_getMask!, mask)) return false;
        status = CreateBuffer(StatusSize, mask);
        control = CreateBuffer(ControlSize, mask);
        return Call(_getStatus!, status) && Call(_getControl!, control);
    }

    private static bool Call(GetBuffer function, byte[] data)
    {
        IntPtr buffer = Marshal.AllocHGlobal(data.Length);
        try
        {
            Marshal.Copy(data, 0, buffer, data.Length);
            int result = function(_gpu, buffer);
            if (result != 0)
            {
                Logger.WriteLine("[gpu-vf] NVAPI 读取返回 " + result);
                return false;
            }
            Marshal.Copy(buffer, data, 0, data.Length);
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
    private static bool Call(SetBuffer f, byte[] data) { IntPtr p = Marshal.AllocHGlobal(data.Length); try { Marshal.Copy(data, 0, p, data.Length); return f(_gpu, p) == 0; } finally { Marshal.FreeHGlobal(p); } }
    private static void WriteControl(byte[] data) => Call(_setControl!, data);
    private static int ReadInt32(byte[] data, int offset) => BitConverter.ToInt32(data, offset);
    private static void WriteInt32(byte[] data, int offset, int value) => BitConverter.GetBytes(value).CopyTo(data, offset);
}
