using System;
using System.Threading;
using System.Threading.Tasks;

namespace MROToolkit.Hardware;

/// <summary>
/// 充电门控的选择、钉住和原值恢复。
/// <para>默认关闭：沿用"临时开门控 → 让固件把上限抄进存储区 → 还原"的做法，零残留。</para>
/// <para>打开后：写完不还原门控，门控保持到下次关闭该开关为止；用于固件没有在保持窗口内
/// 把上限抄进存储区、表现为"设置后重启就丢"的机型。</para>
/// <para>关闭开关后，下一次写入会把门控还原成当初记录的原始值。</para>
/// </summary>
internal static class ChargeGatePin
{
    internal const string ConfigKey = "charge_gate_pin";

    private const string PinnedMarkerKey = "charge_gate_pinned_by_lm";

    private const string PinnedOriginalKey = "charge_gate_pinned_original";

    private const string PinnedTargetKey = "charge_gate_pinned_target";
    private const string PinnedSlotKey = "charge_gate_pinned_slot";
    private const string SelectedSlotKey = "charge_gate_slot";
    private static int _switching;

    internal static int SelectedSlot => AppConfig.Get(SelectedSlotKey, 1) == 2 ? 2 : 1;
    private static int PinnedSlot => AppConfig.Get(PinnedSlotKey, 1) == 2 ? 2 : 1;
    internal static int PinnedAddress => PinnedSlot == 2 ? EcChargeLimit.RomIdRegister : EcChargeLimit.GateRegister;
    internal static bool OwnsRomId => IsPinnedByUs && PinnedSlot == 2 && PinnedOriginal == byte.MaxValue;
    internal static bool Switching => Volatile.Read(ref _switching) != 0;

    internal static bool SetEnabled(bool enabled)
    {
        lock (EcChargeLimit.Gate)
        {
            if (Switching || (!enabled && !RestorePinned())) return false;
            AppConfig.Set(ConfigKey, enabled ? 1 : 0);
            AppConfig.Flush();
            return Enabled == enabled;
        }
    }

    internal static bool CanSelectSlot()
    {
        lock (EcChargeLimit.Gate)
        {
            return Enabled && Program.hw is { IsTongfangFamily: true, IsNucUmiFamily: false, IsIp3Mold: false }
                && EcChargeLimit.RomIdRegister == 0x770 && EcChargeLimit.GateRegister == 0x7C3
                && EcChargeLimit.GateTouchAllowed() && !EcChargeLimitBitPair.InUse && EcChargeLimit.IsEcDirectWriteAllowed()
                && AcpiDriverEc.TryReadByte(EcChargeLimit.RomIdRegister, out byte value)
                && (value == byte.MaxValue || (OwnsRomId && value == EcChargeLimit.GateOpenValue));
        }
    }

    internal static async Task<bool> SelectSlotAsync(int slot)
    {
        if (slot is not (1 or 2) || Interlocked.Exchange(ref _switching, 1) != 0)
            return false;
        try
        {
            await EcChargeLimit.GateRestoreCompleted.ConfigureAwait(false);
            bool applied = await Task.Run(() => SelectSlot(slot)).ConfigureAwait(false);
            await Task.Delay(EcChargeLimit.GatePersistDelayMs).ConfigureAwait(false);
            return applied;
        }
        finally
        {
            Volatile.Write(ref _switching, 0);
        }
    }

    private static bool SelectSlot(int slot)
    {
        lock (EcChargeLimit.Gate)
        {
            if (!CanSelectSlot()) return false;
            if (slot == SelectedSlot) return true;
            int previous = SelectedSlot;
            int target = PinnedTarget;
            if (!EcChargeLimit.GateRestoreCompleted.IsCompleted || (IsPinnedByUs && !RestorePinned())) return false;
            if (target >= EcChargeLimit.MinimumPercent && target < 100 && !TryPin(target, slot))
            {
                if (!IsPinnedByUs) TryPin(target, previous);
                return false;
            }
            AppConfig.Set(SelectedSlotKey, slot);
            AppConfig.Flush();
            return true;
        }
    }

    internal static bool TryPin(int percent) => TryPin(percent, SelectedSlot);

    private static bool TryPin(int percent, int slot)
    {
        if (IsPinnedByUs)
        {
            if (PinnedSlot != slot || (slot == 2 && !OwnsRomId)) return false;
            if (!AcpiDriverEc.TryReadByte(PinnedAddress, out byte current)) return false;
            return current == EcChargeLimit.GateOpenValue
                || (slot == 2 && OwnsRomId && current == byte.MaxValue
                    && AcpiDriverEc.TryWriteByte(PinnedAddress, (byte)EcChargeLimit.GateOpenValue)
                    && AcpiDriverEc.TryReadByte(PinnedAddress, out current) && current == EcChargeLimit.GateOpenValue);
        }
        if (slot == 2 && !CanSelectSlot()) return false;
        int address = slot == 2 ? EcChargeLimit.RomIdRegister : EcChargeLimit.GateRegister;
        if (!AcpiDriverEc.TryReadByte(address, out byte original)) return false;
        if (slot == 2 && original != byte.MaxValue) return false;
        if (slot == 1 && original is 4 or 5) return true;
        if (!AcpiDriverEc.TryWriteByte(address, (byte)EcChargeLimit.GateOpenValue)) return false;
        MarkPinned(original, percent, slot);
        if (AcpiDriverEc.TryReadByte(address, out byte readback) && readback == EcChargeLimit.GateOpenValue)
            return true;
        TryReleaseNow();
        return false;
    }

    internal static void UpdateTarget(int percent)
    {
        if (PinnedTarget != percent)
            AppConfig.Set(PinnedTargetKey, percent);
        ChargeGateKeepAlive.Start(percent);
    }

    /// <summary>开关是否打开（默认 0 = 关闭，行为与原实现一致）。</summary>
    internal static bool Enabled
    {
        get
        {
            try
            {
                // 无界这类机型：0x7C3 保持 4 期间 Fn 功能键会错乱，写回 7 立即恢复（实测）；
                // 钉住会让它一直停在 4，所以这些机型默认不钉住；临时开闸那一次就足以把充电限住，不需要长期保持。
                // （wujie_allow_gate_pin=1 可强制打开，仅供调试）。
                				// 老同方机型（只写上限那一类）同样不钉住：长期开闸有损坏电池的风险（CVE-2026-64143）。
				if (MROToolkit.Hardware.EcChargeLimit.UpperOnly)
				{
				    return false;
				}
if (IsWujieLike() && MROToolkit.AppConfig.Get("wujie_allow_gate_pin", 0) == 0)
                {
                    return false;
                }
                return MROToolkit.AppConfig.Get(ConfigKey, 0) != 0;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>门控是否处于"本程序钉住且尚未还原"的状态。</summary>
    internal static bool IsPinnedByUs
    {
        get
        {
            try
            {
                return MROToolkit.AppConfig.Get(PinnedMarkerKey, 0) != 0;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>钉住前记录下来的原始平台值（还原用）。</summary>
    internal static int PinnedOriginal
    {
        get
        {
            try
            {
                return MROToolkit.AppConfig.Get(PinnedOriginalKey, 7);
            }
            catch
            {
                return 7;
            }
        }
    }

    /// <summary>钉住时的目标百分比（心跳核对用），未知为 -1。</summary>
    internal static int PinnedTarget
    {
        get
        {
            try
            {
                return MROToolkit.AppConfig.Get(PinnedTargetKey, -1);
            }
            catch
            {
                return -1;
            }
        }
    }

    /// <summary>钉住门控时调用：记下原始值与目标百分比，供关闭开关后还原、供心跳核对。</summary>
    /// <summary>机型身份里带「无界」/WUJIE。</summary>
    internal static bool IsWujieLike()
    {
        try
        {
            var caps = MROToolkit.Contracts.MechrevoDeviceCapabilities.Current;
            string text = ((caps.Model ?? string.Empty) + "|" + (caps.BaseboardProduct ?? string.Empty)
                + "|" + (caps.SystemFamily ?? string.Empty) + "|" + (caps.SystemSku ?? string.Empty)).ToUpperInvariant();
            return text.Contains("WUJIE") || text.Contains("无界");
        }
        catch
        {
            return false;
        }
    }

    /// <summary>启动时调用：开关已关但上次还留着钉住状态 ⇒ 立刻把门控写回原值。</summary>
    internal static void ReleaseIfDisabled()
    {
        if (Enabled || !IsPinnedByUs)
        {
            return;
        }
        Logger.WriteError("[charge-gate] 钉住开关为关但上次留有钉住状态 ⇒ 启动即还原门控");
        TryReleaseNow();
    }

    internal static void MarkPinned(int originalValue, int targetPercent, int slot = 1)
    {
        try
        {
            MROToolkit.AppConfig.Set(PinnedOriginalKey, originalValue >= 0 ? originalValue : 7);
            MROToolkit.AppConfig.Set(PinnedTargetKey, targetPercent);
            MROToolkit.AppConfig.Set(PinnedSlotKey, slot);
            MROToolkit.AppConfig.Set(PinnedMarkerKey, 1);
            MROToolkit.AppConfig.Flush();
            ChargeGateKeepAlive.Start(targetPercent);
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[charge-gate] 记录钉住状态失败：" + ex.Message);
        }
    }

    /// <summary>门控已还原后调用：清掉钉住标记并停掉心跳。</summary>
    internal static void ClearPinned()
    {
        ChargeGateKeepAlive.Stop();
        try
        {
            MROToolkit.AppConfig.Remove(PinnedMarkerKey);
            MROToolkit.AppConfig.Remove(PinnedOriginalKey);
            MROToolkit.AppConfig.Remove(PinnedTargetKey);
            MROToolkit.AppConfig.Remove(PinnedSlotKey);
            MROToolkit.AppConfig.Flush();
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[charge-gate] 清除钉住状态失败：" + ex.Message);
        }
    }

    /// <summary>立刻把门控还原成当初记录的原值（关掉开关时调用），失败返回 false。</summary>
    internal static bool TryReleaseNow()
    {
        lock (EcChargeLimit.Gate)
            return RestorePinned();
    }

    private static bool RestorePinned()
    {
        try
        {
            if (!IsPinnedByUs)
            {
                ChargeGateKeepAlive.Stop();
                return true;
            }
            int back = PinnedOriginal;
            int address = PinnedAddress;
            ChargeGateKeepAlive.Stop();
            if (!AcpiDriverEc.TryReadByte(address, out byte current)) return false;
            if (PinnedSlot == 2 && (!OwnsRomId || (current != EcChargeLimit.GateOpenValue && current != back))) return false;
            if (current != back && (!AcpiDriverEc.TryWriteByte(address, (byte)back)
                || !AcpiDriverEc.TryReadByte(address, out byte readback) || readback != back))
            {
                Logger.WriteLine($"[charge-gate] 还原门控失败：0x{address:X3} 期望 0x{back:X2}");
                return false;
            }
            ClearPinned();
            Logger.WriteLine($"[charge-gate] 门控 0x{address:X3} 已还原为 0x{back:X2}");
            return true;
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[charge-gate] 还原门控异常：" + ex.Message);
            return false;
        }
    }
}
