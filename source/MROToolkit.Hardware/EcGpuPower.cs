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
        IsGcuConnected: false, IsNucUmiFamily: false, UsesBaolongda: false, IsIp3Mold: false,
        DgpuGeneration: DgpuGenerationKind.Gen50 } && GcuEcMode.IsEcMode;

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
    }

    /// <summary>按显卡物理功耗上限计算基频/DB 上限，不使用 EC 运行时 DB setpoint 冒充最大值。</summary>
    internal static bool TryGetCapabilities(out Capabilities caps, out string detail)
        => TryGetCapabilities(null, out caps, out detail);

    internal static bool TryGetCapabilities(MechrevoHw? hw, out Capabilities caps, out string detail)
    {
        if (UsesSmartApcPower(hw))
        {
            bool valid = TryGetSmartApcPower(out caps);
            detail = valid ? $"Smart APC：cTGP {caps.FloorWatts}–{caps.BaseMaxWatts} W，DB 上限 {caps.DbMaxWatts} W"
                : "无法读取 Smart APC 显卡功耗范围";
            return valid;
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
        int hardwareDbCapFallback = maxW <= 115 ? 15 : 25;
        if (defW <= 0)
        {
            defW = Math.Max(5, minW > 0 ? minW : maxW - hardwareDbCapFallback);
        }
        int delta = maxW - defW;
        int hardwareDbCap = hardwareDbCapFallback;
        if (delta > 0 && delta <= 25)
        {
            caps = new Capabilities
            {
                FloorWatts = defW,
                BaseMaxWatts = defW,
                DbMaxWatts = Math.Min(hardwareDbCap, delta),
                FullPower = true
            };
        }
        else if (delta > 25)
        {
            int dbMax = Math.Min(hardwareDbCap, delta);
            int baseMax = Math.Max(defW, maxW - dbMax);
            caps = new Capabilities
            {
                FloorWatts = defW,
                BaseMaxWatts = baseMax,
                DbMaxWatts = dbMax,
                FullPower = false
            };
        }
        else
        {
            int dbMax = hardwareDbCap;
            int baseMax = Math.Max(5, maxW - dbMax);
            caps = new Capabilities
            {
                FloorWatts = baseMax,
                BaseMaxWatts = baseMax,
                DbMaxWatts = dbMax,
                FullPower = true
            };
        }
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
            if (!caps.FullPower && baseTgp > 0)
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
                && actual[2] == next[2] && actual[3] == next[3])
            {
                Logger.WriteLine("[gpu-ctgp] " + detail + " · EC 回读一致");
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

    private const int AddrClamp = 0x751;
    private const int AddrTrigger = 0x767;
    private const int AddrCtgpReadback = 0x788;

    internal static bool UsesLinkedPower(MechrevoHw? hw) =>
        hw?.IsGenericTongfang30 == true
        && hw.DgpuGeneration == MROToolkit.Gpu.DgpuGenerationKind.Gen30
        && (GcuEcMode.IsEcMode || hw.SupportsSharedModeProfiles);

    internal static bool TryGetLinkedPowerRange(MechrevoHw? hw, out GpuPowerBudget budget)
    {
        budget = default;
        if (hw == null || !UsesLinkedPower(hw) || !AcpiDriverEc.IsAvailable()
            || MROToolkit.Gpu.GpuRouteProbe.ReadPresence() != MROToolkit.Gpu.DgpuPresence.Present)
            return false;

        // GCU 报出的基础功耗上下限可能相同，额外额度由 DB 上限提供。
        if (!GcuEcMode.IsEcMode && hw.GpuTgpMinimum > 0 && hw.GpuTgpMinimum == hw.GpuTgpMaximum
            && hw.GpuDbMaximum is >= 1 and <= 25)
        {
            budget = new(hw.GpuTgpMinimum, hw.GpuTgpMinimum + hw.GpuDbMaximum);
            return true;
        }

        if ((!(global::NvmlHelper.TryGetPowerLimitBounds(out _, out int max, out _)
                && global::NvmlHelper.TryGetDefaultPowerLimitWatts(out int baseWatts))
                && !TryQuerySmiLimits(out baseWatts, out max))
            || max - baseWatts is < 1 or > 25)
            return false;

        budget = new(baseWatts, max);
        return true;
    }

    private static bool LatchCustomPower() => AcpiDriverEc.TryReadByte(AddrTrigger, out byte trigger)
        && AcpiDriverEc.TryWriteByte(AddrTrigger, (trigger & 0x10) | 0x20);

    internal static bool TryApplyLinkedPower(MechrevoHw hw, int? gpuWatts, int? dbWatts, bool dbOn, out string detail)
    {
        detail = "无法读取 30 系 GPU 功耗范围";
        if (!TryGetLinkedPowerRange(hw, out GpuPowerBudget budget))
            return false;

        var (targetGpu, targetDb) = budget.Resolve(gpuWatts, dbWatts, dbOn);
        int offset = targetGpu - budget.BaseWatts;

        int[] registers = { AddrDbCtrl, AddrTgpOffset, AddrDbFlag, AddrDbWatts, AddrClamp };
        if (!AcpiDriverEc.TryReadMany(registers, out byte[] old))
        {
            detail = "无法读取当前 GPU 功耗配置";
            return false;
        }

        int control = old[0] & ~7;
        int finalControl = control | (targetDb > 0 ? 7 : 5);
        int flag = targetDb > 0 || offset == 0 ? 0xFF : 0;
        // 先清 DB，再锁存固定额度，最后按剩余额度启用 DB。
        bool ok = (offset == 0 || AcpiDriverEc.TryWriteByte(AddrClamp, old[4] & ~0x10))
            && AcpiDriverEc.TryWriteByte(AddrDbCtrl, control | 5)
            && AcpiDriverEc.TryWriteByte(AddrDbWatts, 0)
            && AcpiDriverEc.TryWriteByte(AddrDbFlag, offset > 0 ? 0 : 0xFF)
            && LatchCustomPower()
            && AcpiDriverEc.TryWriteByte(AddrTgpOffset, offset)
            && LatchCustomPower()
            && (targetDb == 0 || (AcpiDriverEc.TryWriteByte(AddrDbFlag, flag)
                && AcpiDriverEc.TryWriteByte(AddrDbWatts, targetDb)
                && AcpiDriverEc.TryWriteByte(AddrDbCtrl, finalControl)
                && LatchCustomPower()));

        if (ok)
        {
            ok = false;
            int[] readback = { AddrDbCtrl, AddrTgpOffset, AddrDbFlag, AddrDbWatts, AddrCtgpReadback };
            for (int i = 0; i <= 20; i++)
            {
                if (AcpiDriverEc.TryReadMany(readback, out byte[] read)
                    && (read[0] & 7) == (finalControl & 7)
                    && read[1] == offset && read[2] == flag && read[3] == targetDb && read[4] == offset)
                {
                    ok = true;
                    break;
                }
                if (i < 20) System.Threading.Thread.Sleep(50);
            }
        }

        detail = $"GPU 功耗 {targetGpu} W，动态加速 {targetDb} W";
        if (!ok)
        {
            bool restored = AcpiDriverEc.TryWriteByte(AddrClamp, old[4]);
            restored &= AcpiDriverEc.TryWriteByte(AddrTgpOffset, old[1]);
            restored &= AcpiDriverEc.TryWriteByte(AddrDbFlag, old[2]);
            restored &= AcpiDriverEc.TryWriteByte(AddrDbWatts, old[3]);
            restored &= AcpiDriverEc.TryWriteByte(AddrDbCtrl, old[0]);
            restored &= LatchCustomPower();
            detail += " · EC 回读未确认";
            Logger.WriteError("[gpu-ctgp] " + detail + " · 恢复原值=" + restored);
            return false;
        }

        Logger.WriteLine("[gpu-ctgp] " + detail + " · EC 回读一致");
        return true;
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
            ProcessStartInfo psi = new(exe, "--query-gpu=power.default_limit,power.max_limit --format=csv,noheader,nounits")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using Process process = Process.Start(psi) ?? throw new InvalidOperationException("start failed");
            string output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(2500) || process.ExitCode != 0)
            {
                try { process.Kill(); } catch { }
                return false;
            }
            string[] parts = output.Split(',');
            if (parts.Length < 2
                || !double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double defaultValue)
                || !double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double maxValue))
            {
                return false;
            }
            defaultW = (int)Math.Round(defaultValue);
            maxW = (int)Math.Round(maxValue);
            return defaultW > 0 && maxW > 0;
        }
        catch
        {
            return false;
        }
    }
}
