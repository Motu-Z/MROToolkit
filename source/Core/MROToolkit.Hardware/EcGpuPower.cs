using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using MROToolkit.Gpu;
using MROToolkit.Mode;

namespace MROToolkit.Hardware;

/// <summary>EC GPU TGP / Dynamic Boost 写入，按固定基频与可调基频两种判据分流。</summary>
internal static class EcGpuPower
{
    private const int AddrDbCtrl = 1859;
    private const int AddrTgpOffset = 1860;
    private const int AddrDbFlag = 1861;
    private const int AddrDbWatts = 1862;
    private static readonly object GpuPowerGate = new();
    private static readonly int[] GpuPowerRegisters = { AddrDbCtrl, AddrTgpOffset, AddrDbFlag, AddrDbWatts };
    private static Capabilities? _smartApcCaps;

    internal static bool UsesSmartApcPower(MechrevoHw? hw) => hw is { IsTongfangFamily: true,
        IsGcuConnected: false, UsesBaolongda: false, IsIp3Mold: false,
        DgpuGeneration: DgpuGenerationKind.Gen30 or DgpuGenerationKind.Gen40 or DgpuGenerationKind.Gen50 }
        && TongfangControlModeService.IsEcMode;

    internal static bool TryParseSmartApcPower(ReadOnlySpan<byte> table, out Capabilities caps)
    {
        caps = default;
        if (table.Length != 12 || table[2] is 0 or 255 || table[7] is 0 or 255
            || table[4] == 255 || table[5] == 255)
            return false;

        caps = new Capabilities
        {
            FloorWatts = table[7],
            BaseMaxWatts = table[7] + table[4],
            DbMaxWatts = table[5],
            FullPower = table[4] == 0
        };
        return true;
    }

    private static bool TryGetSmartApcPower(out Capabilities caps)
    {
        caps = default;
        if (GpuRouteProbe.ReadPresence() != DgpuPresence.Present) return false;

        lock (GpuPowerGate)
        {
            if (_smartApcCaps is { } cached)
            {
                caps = cached;
                return true;
            }
            if (!AcpiDriverEc.TryReadSmartApcTable(out byte[] table) || !TryParseSmartApcPower(table, out caps))
                return false;
            _smartApcCaps = caps;
            return true;
        }
    }

    internal readonly struct Capabilities
    {
        internal int FloorWatts { get; init; }
        internal int BaseMaxWatts { get; init; }
        internal int DbMaxWatts { get; init; }
        internal bool FullPower { get; init; }
        internal bool CtgpAdjustable => BaseMaxWatts > FloorWatts;
    }

    /// <summary>按显卡物理功耗上限计算基频/DB 上限，不使用 EC 运行时 DB setpoint 冒充最大值。</summary>
    internal static bool TryGetCapabilities(out Capabilities caps, out string detail)
        => TryGetCapabilities(null, out caps, out detail);

    internal static bool TryGetCapabilities(MechrevoHw? hw, out Capabilities caps, out string detail)
    {
        if (UsesSmartApcPower(hw) && TryGetSmartApcPower(out caps))
        {
            detail = $"Smart APC：cTGP {caps.FloorWatts}–{caps.BaseMaxWatts} W，DB 上限 {caps.DbMaxWatts} W";
            return true;
        }

        caps = default;
        detail = "";
        int minW = 0;
        int maxW = 0;
        bool hasNvml = global::NvmlHelper.TryGetPowerLimitBounds(out minW, out maxW, out _) && maxW > 0;
        int defW = 0;
        if (hasNvml)
        {
            global::NvmlHelper.TryGetDefaultPowerLimitWatts(out defW);
        }
        if ((!hasNvml || maxW <= 0) && TryQuerySmiLimits(out int smiDefault, out int smiMax))
        {
            hasNvml = true;
            maxW = smiMax;
            defW = smiDefault;
            minW = smiDefault;
        }
        if ((!hasNvml || maxW <= 0) && hw != null)
        {
            maxW = hw.GpuTgpMaximum;
            minW = hw.GpuTgpMinimum;
        }
        if (maxW <= 0)
        {
            detail = "GPU 物理功耗上限不可用";
            return false;
        }
        // 驱动报告的 default_limit 是基础 TGP，max_limit 是含动态加速的上限，
        // 两者之差就是动态加速可用额度。
        if (defW <= 0 || defW > maxW)
        {
            defW = minW > 0 && minW < maxW ? minW : maxW;
        }
        caps = new Capabilities
        {
            FloorWatts = defW,
            BaseMaxWatts = defW,
            DbMaxWatts = maxW - defW,
            FullPower = true
        };
        detail = "default=" + defW + " max=" + maxW
            + " floor=" + caps.FloorWatts + " baseMax=" + caps.BaseMaxWatts
            + " dbMax=" + caps.DbMaxWatts + " full=" + caps.FullPower;
        return true;
    }

    internal static bool TryApply(MechrevoHw hw, int baseTgp, int dbWatts, bool dbOn, out string detail)
    {
        detail = "";
        if (hw == null)
        {
            detail = "hw 为空";
            return false;
        }
        if (!TryGetCapabilities(hw, out Capabilities caps, out string capDetail))
        {
            detail = capDetail;
            Logger.WriteError("[gpu-power-ec] 跳过：base=" + baseTgp + " db=" + dbWatts
                + " on=" + dbOn + " · " + capDetail);
            return false;
        }
        if (UsesSmartApcPower(hw))
            return TryApplySmartApcPower(caps, baseTgp, dbWatts, dbOn, out detail);

        int targetBase = Math.Clamp(baseTgp, caps.FloorWatts, caps.BaseMaxWatts);
        int offset = caps.FullPower ? 0 : Math.Clamp(targetBase - caps.FloorWatts, 0, 100);
        int targetDb = dbOn ? Math.Clamp(dbWatts, 5, caps.DbMaxWatts) : 0;
        byte ctrl = dbOn && targetDb > 0 ? (byte)0x07 : (byte)0x05;

        if (!AcpiDriverEc.TryWriteByte(AddrDbFlag, 0xFF))
        {
            detail = "0x745 握手写入失败";
            return false;
        }
        bool c = AcpiDriverEc.TryWriteByte(AddrDbCtrl, ctrl);
        bool o = AcpiDriverEc.TryWriteByte(AddrTgpOffset, offset);
        bool w = AcpiDriverEc.TryWriteByte(AddrDbWatts, targetDb);
        bool cRead = AcpiDriverEc.TryReadByte(AddrDbCtrl, out byte ctrlBack);
        bool oRead = AcpiDriverEc.TryReadByte(AddrTgpOffset, out byte offsetBack);
        bool wRead = AcpiDriverEc.TryReadByte(AddrDbWatts, out byte wattsBack);
        bool ok = c && o && w && cRead && oRead && wRead && ctrlBack == ctrl && offsetBack == offset && wattsBack == targetDb;
        detail = "GPU " + (caps.FullPower ? "固定基频" : "可调基频")
            + " 基础=" + targetBase + "W（floor=" + caps.FloorWatts + " offset=" + offset + "）"
            + " DB=" + targetDb + "W（max=" + caps.DbMaxWatts + " on=" + dbOn + "）"
            + " ctrl=0x" + ctrl.ToString("X2") + "/0x" + ctrlBack.ToString("X2")
            + " read=" + offsetBack + "/" + wattsBack
            + " ⇒ " + (ok ? "OK" : "FAIL");
        Logger.WriteError("[gpu-power-ec] " + detail);
        return ok;
    }

    private static bool TryApplySmartApcPower(Capabilities caps, int baseTgp, int dbWatts, bool dbOn, out string detail)
    {
        lock (GpuPowerGate)
        {
            if (!AcpiDriverEc.TryReadMany(GpuPowerRegisters, out byte[] old))
            {
                detail = "无法读取当前 GPU 功耗配置";
                return false;
            }

            int targetBase = Math.Clamp(baseTgp, caps.FloorWatts, caps.BaseMaxWatts);
            int targetDb = dbOn ? Math.Clamp(dbWatts, 0, caps.DbMaxWatts) : 0;
            byte[] next = (byte[])old.Clone();
            if (!caps.FullPower && targetBase > 0)
            {
                next[0] |= 0x04;
                next[1] = (byte)(targetBase - caps.FloorWatts);
            }
            if (caps.DbMaxWatts > 0)
            {
                next[0] = (byte)((next[0] & ~0x03) | (targetDb > 0 ? 0x03 : 0x01));
                next[2] = targetDb > 0 ? (old[2] == 0 ? byte.MaxValue : old[2]) : (byte)0;
                next[3] = (byte)targetDb;
            }
            detail = $"GPU 功耗 {targetBase} W，动态加速 {targetDb} W";

            // 先写参数，再写使能位。失败时按相同顺序恢复原值。
            int[] order = { 1, 2, 3, 0 };
            int attempted = 0;
            bool sent = true;
            foreach (int index in order)
            {
                if (next[index] == old[index]) continue;
                attempted |= 1 << index;
                sent = AcpiDriverEc.TryWriteByte(GpuPowerRegisters[index], next[index]);
                if (!sent) break;
            }
            if (sent && AcpiDriverEc.TryReadMany(GpuPowerRegisters, out byte[] actual)
                && (actual[0] & 7) == (next[0] & 7) && actual[1] == next[1]
                && (caps.DbMaxWatts == 0 || (targetDb > 0 ? actual[2] != 0 : actual[2] == 0))
                && actual[3] == next[3])
            {
                string shadow = "";
                if (AcpiDriverEc.TryReadByte(AddrCtgpShadow, out byte ctgpShadow)
                    && AcpiDriverEc.TryReadByte(AddrDbTotalShadow, out byte totalShadow)
                    && AcpiDriverEc.TryReadByte(AddrDbMaxShadow, out byte dbShadow))
                {
                    shadow = $" · 镜像 0x{ctgpShadow:X2}/0x{totalShadow:X2}/0x{dbShadow:X2}";
                }
                Logger.WriteLine("[gpu-ctgp] " + detail + " · EC 回读一致 · 0x745=0x" + actual[2].ToString("X2") + shadow);
                return true;
            }

            bool restored = true;
            foreach (int index in order)
            {
                if ((attempted & (1 << index)) != 0)
                    restored &= AcpiDriverEc.TryWriteByte(GpuPowerRegisters[index], old[index]);
            }
            detail += " · EC 回读未确认";
            Logger.WriteError("[gpu-ctgp] " + detail + " · 恢复原值=" + restored);
            return false;
        }
    }

    private const int AddrCtgpShadow = 0x788;
    private const int AddrDbTotalShadow = 0x7D4;
    private const int AddrDbMaxShadow = 0x7D5;

    /// <summary>
    /// 30 系语义的 EC 显卡功耗通道：同方通用 30 与 30 系 NUC/UMI 共用同一套寄存器，
    /// 档位字节与风扇映射仍按各自差异处理。
    /// </summary>
    internal static bool UsesLinkedPower(MechrevoHw? hw) =>
        hw?.IsTongfang30Firmware == true
        && (TongfangControlModeService.IsEcMode || hw.SupportsSharedModeProfiles);

    internal static bool TryGetLinkedPowerRange(MechrevoHw? hw, out GpuPowerBudget budget)
    {
        budget = default;
        if (hw == null || !UsesLinkedPower(hw) || !AcpiDriverEc.IsAvailable()
            || MROToolkit.Gpu.GpuRouteProbe.ReadPresence() != MROToolkit.Gpu.DgpuPresence.Present)
            return false;

        // GCU 报出的基础功耗上下限可能相同，额外额度由 DB 上限提供。
        if (!TongfangControlModeService.IsEcMode && hw.GpuTgpMinimum > 0 && hw.GpuTgpMinimum == hw.GpuTgpMaximum
            && hw.GpuDbMaximum > 0)
        {
            budget = new(hw.GpuTgpMinimum, hw.GpuTgpMinimum + hw.GpuDbMaximum);
            return true;
        }

        if (TryGetSmartApcPower(out Capabilities apc))
        {
            budget = new(apc.FloorWatts, apc.BaseMaxWatts + apc.DbMaxWatts);
            Logger.WriteLineIfChanged("gpu-linked-range",
                "[gpu-ctgp] 联动功耗范围：Smart APC default=" + apc.FloorWatts
                + " cTGP+=" + (apc.BaseMaxWatts - apc.FloorWatts)
                + " DB=" + apc.DbMaxWatts
                + " ⇒ " + budget.BaseWatts + "–" + budget.MaxWatts + " W");
            return true;
        }

        bool haveBounds = global::NvmlHelper.TryGetPowerLimitBounds(out int minW, out int maxW, out int currentW)
            && maxW > 0;
        int baseWatts = 0;
        if (haveBounds && global::NvmlHelper.TryGetDefaultPowerLimitWatts(out baseWatts)
            && baseWatts > 0)
        {
            budget = new(Math.Min(baseWatts, maxW), maxW);
            Logger.WriteLineIfChanged("gpu-linked-range",
                "[gpu-ctgp] 联动功耗范围：NVML default=" + baseWatts + " max=" + maxW
                + " min=" + minW + " current=" + currentW
                + " ⇒ " + budget.BaseWatts + "–" + budget.MaxWatts + " W（DB " + budget.MaxDbWatts + " W）");
            return true;
        }
        if (!haveBounds && TryQuerySmiLimits(out baseWatts, out maxW)
            && baseWatts > 0)
        {
            budget = new(Math.Min(baseWatts, maxW), maxW);
            return true;
        }
        // default_limit 缺失时退回按显卡物理功耗上限推导预算，保证联动布局与极致狂暴仍能工作。
        if (!TryGetCapabilities(hw, out Capabilities caps, out string capDetail))
        {
            Logger.WriteErrorIfChanged("gpu-linked-range",
                "[gpu-ctgp] 无法确定 GPU 功耗范围（NVML max=" + maxW + " min=" + minW
                + " current=" + currentW + "）：" + capDetail);
            return false;
        }
        budget = new(caps.FloorWatts, caps.BaseMaxWatts + caps.DbMaxWatts);
        Logger.WriteLineIfChanged("gpu-linked-range",
            "[gpu-ctgp] 联动功耗范围：NVML max=" + maxW + " min=" + minW + " current=" + currentW
            + " ⇒ " + budget.BaseWatts + "–" + budget.MaxWatts + " W（DB " + budget.MaxDbWatts + " W）");
        return true;
    }

    // 读不到功耗范围时，极致狂暴回退到这个 cTGP 偏移。
    private const int MaxCtgpFallbackOffset = 45;

    /// <summary>
    /// 极致狂暴：把可配置 TGP 拉到本机上限，动态加速额度归零，让 GPU 常驻最高功耗。
    /// 读不到功耗范围时按固定偏移回退。本机没有 30 系功耗通道时视为不适用，不影响档位切换本身。
    /// </summary>
    internal static bool TryApplyMaxCtgp(MechrevoHw? hw, out string detail)
    {
        detail = "";
        if (UsesSmartApcPower(hw))
        {
            if (!TryGetSmartApcPower(out Capabilities caps))
            {
                detail = "无法读取 Smart APC 显卡功耗范围";
                return false;
            }
            if (!caps.CtgpAdjustable)
            {
                detail = "本机不支持 cTGP 调节";
                return true;
            }
            bool ok = TryApplySmartApcPower(caps, caps.BaseMaxWatts, 0, dbOn: false, out string powerDetail);
            detail = "CTGP=" + caps.BaseMaxWatts + "W（上限）· " + powerDetail;
            return ok;
        }
        if (!UsesLinkedPower(hw))
        {
            detail = "本机没有 GPU 功耗通道";
            return true;
        }
        if (TryGetLinkedPowerRange(hw!, out GpuPowerBudget budget))
        {
            bool ok = ApplyLinkedPower(hw!, budget, budget.MaxWatts, 0, dbOn: false, out string powerDetail);
            detail = "CTGP=" + budget.MaxWatts + "W（上限）· " + powerDetail;
            return ok;
        }
        GpuPowerBudget fallback = new(0, MaxCtgpFallbackOffset);
        bool fallbackOk = ApplyLinkedPower(hw!, fallback, fallback.MaxWatts, 0, dbOn: false, out string fallbackDetail);
        detail = "读不到 GPU 功耗范围 · 回退 CTGP 偏移 " + MaxCtgpFallbackOffset + "W · " + fallbackDetail;
        return fallbackOk;
    }

    internal static bool TryApplyLinkedPower(MechrevoHw hw, int? gpuWatts, int? dbWatts, bool dbOn, out string detail)
    {
        if (!TryGetLinkedPowerRange(hw, out GpuPowerBudget budget))
        {
            detail = "无法读取 30 系 GPU 功耗范围";
            return false;
        }
        return ApplyLinkedPower(hw, budget, gpuWatts, dbWatts, dbOn, out detail);
    }

    private static bool ApplyLinkedPower(MechrevoHw hw, GpuPowerBudget budget, int? gpuWatts, int? dbWatts, bool dbOn, out string detail)
    {
        var (targetGpu, targetDb) = budget.Resolve(gpuWatts, dbWatts, dbOn);
        Capabilities caps;
        if (!TryGetSmartApcPower(out caps))
        {
            caps = new Capabilities
            {
                FloorWatts = budget.BaseWatts,
                BaseMaxWatts = budget.MaxWatts,
                DbMaxWatts = budget.MaxDbWatts,
                FullPower = false
            };
        }

        int totalTarget = targetGpu + targetDb;
        int baseTarget = Math.Clamp(targetGpu, caps.FloorWatts, caps.BaseMaxWatts);
        int dbTarget = dbOn
            ? Math.Clamp(totalTarget - baseTarget, 0, caps.DbMaxWatts)
            : 0;
        return TryApplySmartApcPower(caps, baseTarget, dbTarget, dbOn: dbTarget > 0, out detail);
    }

    private static bool TryQuerySmiLimits(out int defaultW, out int maxW)
    {
        defaultW = 0;
        maxW = 0;
        try
        {
            string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe");
            if (!File.Exists(exe))
            {
                exe = "nvidia-smi.exe";
            }
            string[] queries =
            {
                "power.default_limit,power.max_limit",
                "power.min_limit,power.max_limit"
            };
            foreach (string query in queries)
            {
                ProcessStartInfo psi = new(exe, "--query-gpu=" + query + " --format=csv,noheader,nounits")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using Process? process = Process.Start(psi);
                if (process == null)
                {
                    continue;
                }
                string output = process.StandardOutput.ReadToEnd();
                if (!process.WaitForExit(2500) || process.ExitCode != 0)
                {
                    try { process.Kill(); } catch { }
                    continue;
                }
                string[] parts = output.Trim().Split(',');
                if (parts.Length < 2
                    || !double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double defaultValue)
                    || !double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double maxValue))
                {
                    continue;
                }
                int parsedDefault = (int)Math.Round(defaultValue);
                int parsedMax = (int)Math.Round(maxValue);
                if (parsedDefault > 0 && parsedMax > 0)
                {
                    defaultW = parsedDefault;
                    maxW = parsedMax;
                    return true;
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
    }
}
