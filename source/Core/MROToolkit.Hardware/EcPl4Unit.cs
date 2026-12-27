using System;
using System.IO;
using MROToolkit.Gpu;
using MROToolkit.Hardware.Architecture;

namespace MROToolkit.Hardware;

/// <summary>
/// 同方模具 Intel 机型的 PL4 单位判据（EC 0x0727 bit7）。
/// <para>bit7=1 ⇒ PL4 按 2W/LSB；bit7=0 ⇒ 1W/LSB。</para>
/// <para> 实验性：只改这一个位，保留其它位；写完立即回读。</para>
/// <para> PL1/PL2 不受该位影响，恒为 1W/LSB。</para>
/// </summary>
internal static class EcPl4Unit
{
    internal const int Register = 0x0727;
    internal const int Pl4Register = 0x0785;
    internal const byte Bit7 = 0x80;
    private static readonly object Gate = new();

    internal static bool EcEditorSupported => CpuVendor.IsIntel
        && BackendRouter.CurrentIdentity.TongfangFamily
        && (BackendRouter.CurrentIdentity.Tongfang1020Family
            || BackendRouter.CurrentIdentity.GpuGeneration is nameof(DgpuGenerationKind.Gen30)
                or nameof(DgpuGenerationKind.Gen40) or nameof(DgpuGenerationKind.Gen50));

    private static string MachineKey
    {
        get
        {
            string board = BackendRouter.CurrentIdentity.Board;
            foreach (char ch in Path.GetInvalidFileNameChars()) board = board.Replace(ch, '_');
            return string.IsNullOrWhiteSpace(board) ? "unknown" : board.Trim();
        }
    }

    private static string DefaultKey => "pl4_unit_default_" + MachineKey;
    private static string DesiredKey => "pl4_unit_desired_" + MachineKey;

    private static bool CustomPlatformSupported
    {
        get
        {
            var identity = BackendRouter.CurrentIdentity;
            if (!EcEditorSupported || identity.GpuGeneration is not (nameof(DgpuGenerationKind.Gen40) or nameof(DgpuGenerationKind.Gen50))) return false;
            bool declared = DeclarationRuntime.Flag("pl4Unit", "customSupported");
            var manifest = DeclarationRuntime.Manifest;
            bool generic = manifest == null || manifest.Id == "tongfang-generic";
            return declared || (!identity.IsIntelNuc && generic);
        }
    }

    internal static bool IsSupported
    {
        get
        {
            try
            {
                return !Program.UiAuditMode && CustomPlatformSupported && TryRead(out _, out _)
                    && AppConfig.Exists(DefaultKey) && !AppConfig.Is(DefaultKey);
            }
            catch
            {
                return false;
            }
        }
    }

    internal static bool TryRead(out bool doubleUnit, out byte raw)
    {
        doubleUnit = false;
        raw = 0;
        if (Program.UiAuditMode || !CpuVendor.IsIntel || !BackendRouter.CurrentIdentity.TongfangFamily
            || !AcpiDriverEc.TryReadByte(Register, out raw))
        {
            return false;
        }
        doubleUnit = (raw & Bit7) != 0;
        RecordInitial(doubleUnit);
        return true;
    }

    internal static void RecordInitial(bool doubleUnit)
    {
        lock (Gate)
        {
            if (!AppConfig.Exists(DefaultKey))
            {
                AppConfig.Set(DefaultKey, doubleUnit ? 1 : 0);
                AppConfig.Flush();
            }
        }
    }

    internal static bool TryGetDesired(out bool desired)
    {
        desired = AppConfig.Is(DesiredKey);
        return AppConfig.Exists(DesiredKey);
    }

    internal static void RecordChoice(bool desired)
    {
        if (!EcEditorSupported) return;
        Program.hw?.SetPl4UnitDouble(desired);
        if (!IsSupported) return;
        AppConfig.Set(DesiredKey, desired ? 1 : 0);
        AppConfig.Flush();
    }

    internal static bool ApplyRemembered(string trigger)
    {
        if (!IsSupported || !TryGetDesired(out bool desired) || !TryRead(out bool actual, out _) || actual == desired) return false;
        bool ok = TrySetDouble(desired, out string detail);
        Logger.WriteLine("[pl4-unit] " + trigger + " " + detail);
        if (ok) Program.hw?.SetPl4UnitDouble(desired);
        return ok;
    }

    internal static bool TryReadPl4(out int watts, out byte raw, out bool doubleUnit)
    {
        watts = 0;
        raw = 0;
        doubleUnit = false;
        if (!TryRead(out doubleUnit, out _))
        {
            return false;
        }
        if (!AcpiDriverEc.TryReadByte(Pl4Register, out raw))
        {
            return false;
        }
        watts = raw * (doubleUnit ? 2 : 1);
        return true;
    }

    internal static bool TrySetDouble(bool doubleUnit, out string detail)
    {
        lock (Gate)
        {
            if (Program.UiAuditMode || MROToolkit.Helpers.OfficialConsoleIsolation.EcReadOnly || !IsSupported)
            {
                detail = "PL4 control unavailable";
                return false;
            }
            detail = "";
            if (!AcpiDriverEc.TryReadByte(Register, out byte before))
            {
                detail = "0x0727 读取失败";
                return false;
            }
            bool wasDouble = (before & Bit7) != 0;
            if (wasDouble == doubleUnit)
            {
                detail = "已是" + (doubleUnit ? "2W/LSB" : "1W/LSB") + "，未写入";
                return true;
            }
            byte target = (byte)(doubleUnit ? (before | Bit7) : (before & ~Bit7));
            if (!AcpiDriverEc.TryWriteByte(Register, target))
            {
                detail = "0x0727 写入失败";
                return false;
            }
            if (!AcpiDriverEc.TryReadByte(Register, out byte after))
            {
                detail = "0x0727 写后读取失败";
                return false;
            }
            bool ok = ((after & Bit7) != 0) == doubleUnit;
            detail = "0x0727 " + before.ToString("X2") + "→" + after.ToString("X2")
                + " · PL4单位=" + (ok ? (doubleUnit ? "2W/LSB" : "1W/LSB") : "回读不一致");
            Logger.WriteError("[pl4-unit] " + detail);
            return ok;
        }
    }
}
