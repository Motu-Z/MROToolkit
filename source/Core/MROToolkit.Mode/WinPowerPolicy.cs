using System;
using System.Runtime.InteropServices;
using MROToolkit.Hardware;

namespace MROToolkit.Mode;

/// <summary>某个电源方案在插电或电池一侧的处理器 / PCIe 策略值；null 表示该项没有读到或不支持。</summary>
public sealed record WinPowerPolicyValues(
	int? Epp,
	int? BoostMode,
	int? MaxProcessorState,
	int? MinProcessorState,
	int? CoolingPolicy,
	int? CoreParkingMin,
	int? Aspm,
	int? IdleDisable,
	int? MaxProcessorFreqMhz)
{
	public static readonly WinPowerPolicyValues Empty = new(null, null, null, null, null, null, null, null, null);
}

/// <summary>读写当前 Windows 电源方案里的处理器与 PCIe 策略（每项分 AC / DC 两侧）。</summary>
public static class WinPowerPolicy
{
	private static readonly Guid SubProcessor = new("54533251-82be-4824-96c1-47b60b740d00");
	private static readonly Guid SubPciExpress = new("501a4d13-42af-4429-9fd1-a8218c268e20");
	private static readonly Guid SettingEpp = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");
	private static readonly Guid SettingBoostMode = new("be337238-0d82-4146-a960-4f3749d470c7");
	private static readonly Guid SettingMaxProcessorState = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
	private static readonly Guid SettingMinProcessorState = new("893dee8e-2bef-41e0-89c6-b55d0929964c");
	private static readonly Guid SettingCoolingPolicy = new("94d3a615-a899-4ac5-ae2b-e4d8f634367f");
	private static readonly Guid SettingCoreParkingMin = new("0cc5b647-c1df-4637-891a-dec35c318583");
	private static readonly Guid SettingIdleDisable = new("5d76a2ca-e8c0-402f-a133-2158492d58ad");
	private static readonly Guid SettingAspm = new("ee12f906-d277-404b-b6da-e5fa1a576df5");
	private static readonly Guid SettingMaxProcessorFreq = new("75b0ae3f-bce0-45a7-8c89-c9611c25e100");

	private static readonly Guid OverlayEfficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
	private static readonly Guid OverlayBalanced = new("00000000-0000-0000-0000-000000000000");
	private static readonly Guid OverlayPerformance = new("ded574b5-45a0-4f42-8737-46345c09c238");

	[DllImport("powrprof.dll")]
	private static extern uint PowerReadACValueIndex(
		IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subgroupGuid, ref Guid settingGuid, out uint valueIndex);

	[DllImport("powrprof.dll")]
	private static extern uint PowerReadDCValueIndex(
		IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subgroupGuid, ref Guid settingGuid, out uint valueIndex);

	[DllImport("powrprof.dll")]
	private static extern uint PowerWriteACValueIndex(
		IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subgroupGuid, ref Guid settingGuid, uint valueIndex);

	[DllImport("powrprof.dll")]
	private static extern uint PowerWriteDCValueIndex(
		IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subgroupGuid, ref Guid settingGuid, uint valueIndex);

	[DllImport("powrprof.dll")]
	private static extern uint PowerSetActiveScheme(IntPtr rootPowerKey, ref Guid schemeGuid);

	public static bool HasBattery() => PowerNative.GetChargeState() != null;

	public static bool IsOnAc() => PowerNative.GetChargeState()?.OnAc ?? true;

	/// <summary>当前生效的 Windows 电源模式覆盖层：0 = 能效优先，1 = 平衡，2 = 高性能；读不到返回 null。</summary>
	public static int? GetOverlayIndex() => PowerNative.GetOverlayIndex();

	/// <summary>读取指定供电侧保存的 Windows 电源模式；旧系统只有当前供电侧可读。</summary>
	public static int? GetConfiguredOverlayIndex(bool ac) =>
		PowerNative.TryGetConfiguredOverlayIndex(ac, out int? index) ? index : null;

	/// <summary>写入指定供电侧保存的 Windows 电源模式，当前供电侧会立即生效。</summary>
	public static bool SetConfiguredOverlayIndex(bool ac, int index) =>
		PowerNative.TrySetConfiguredOverlayIndex(ac, index);

	/// <summary>设置 Windows 电源模式覆盖层（不切换当前电源方案）。</summary>
	public static bool SetOverlayIndex(int index)
	{
		if (index is < 0 or > 2)
		{
			return false;
		}
		Guid overlay = index switch
		{
			0 => OverlayEfficiency,
			1 => OverlayBalanced,
			2 => OverlayPerformance,
			_ => Guid.Empty
		};
		try
		{
			uint status = PowerNative.PowerSetActiveOverlayScheme(overlay);
			if (status != 0)
			{
				Logger.WriteLine($"[power] PowerSetActiveOverlayScheme({overlay}) failed: 0x{status:X8}");
				return false;
			}
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[power] PowerSetActiveOverlayScheme unavailable: " + ex.Message);
			return false;
		}
	}

	public static WinPowerPolicyValues Read(string schemeText, bool ac)
	{
		if (!Guid.TryParse(schemeText, out Guid scheme))
		{
			return WinPowerPolicyValues.Empty;
		}
		int? epp = ReadIndex(scheme, SubProcessor, SettingEpp, ac);
		int? boost = ReadIndex(scheme, SubProcessor, SettingBoostMode, ac);
		int? maxState = ReadIndex(scheme, SubProcessor, SettingMaxProcessorState, ac);
		int? minState = ReadIndex(scheme, SubProcessor, SettingMinProcessorState, ac);
		int? cooling = ReadIndex(scheme, SubProcessor, SettingCoolingPolicy, ac);
		int? parking = ReadIndex(scheme, SubProcessor, SettingCoreParkingMin, ac);
		int? aspm = ReadIndex(scheme, SubPciExpress, SettingAspm, ac);
		int? idleRaw = ReadIndex(scheme, SubProcessor, SettingIdleDisable, ac);
		int? idle = idleRaw.HasValue ? (idleRaw.Value != 0 ? 1 : 0) : null;
		int? maxFreq = ReadIndex(scheme, SubProcessor, SettingMaxProcessorFreq, ac);
		return new WinPowerPolicyValues(epp, boost, maxState, minState, cooling, parking, aspm, idle, maxFreq);
	}

	/// <summary>写入给定一侧的策略值，写入后重新激活该方案并回读核对。null 字段不动。</summary>
	public static bool Write(string schemeText, bool ac, WinPowerPolicyValues values, out string error)
	{
		error = "";
		if (!Guid.TryParse(schemeText, out Guid scheme))
		{
			error = "无效的电源方案";
			return false;
		}
		System.Collections.Generic.List<string> failures = new();
		void WriteOne(Guid subgroup, Guid setting, int? value, string name)
		{
			if (!value.HasValue)
			{
				return;
			}
			uint status = ac
				? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, (uint)value.Value)
				: PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, (uint)value.Value);
			if (status != 0)
			{
				failures.Add($"{name} 写入失败 (0x{status:X8})");
			}
		}
		WriteOne(SubProcessor, SettingEpp, values.Epp, "处理器能效偏好");
		WriteOne(SubProcessor, SettingBoostMode, values.BoostMode, "性能提升模式");
		WriteOne(SubProcessor, SettingMaxProcessorState, values.MaxProcessorState, "最大处理器状态");
		WriteOne(SubProcessor, SettingMinProcessorState, values.MinProcessorState, "最小处理器状态");
		WriteOne(SubProcessor, SettingCoolingPolicy, values.CoolingPolicy, "系统散热方式");
		WriteOne(SubProcessor, SettingCoreParkingMin, values.CoreParkingMin, "最少可用核心");
		WriteOne(SubPciExpress, SettingAspm, values.Aspm, "PCIe 电源管理");
		WriteOne(SubProcessor, SettingIdleDisable, values.IdleDisable, "空闲保持唤醒");
		WriteOne(SubProcessor, SettingMaxProcessorFreq, values.MaxProcessorFreqMhz, "处理器最大频率");
		if (failures.Count > 0)
		{
			error = string.Join("；", failures);
			return false;
		}
		uint activeStatus = PowerSetActiveScheme(IntPtr.Zero, ref scheme);
		if (activeStatus != 0)
		{
			error = $"重新激活电源方案失败 (0x{activeStatus:X8})";
			return false;
		}
		WinPowerPolicyValues after = Read(schemeText, ac);
		void Check(string name, int? requested, int? actual)
		{
			if (!requested.HasValue)
			{
				return;
			}
			if (!actual.HasValue || actual.Value != requested.Value)
			{
				failures.Add($"{name} 回读不一致（请求 {requested.Value}，实际 {(actual.HasValue ? actual.Value.ToString() : "未读到")}）");
			}
		}
		Check("处理器能效偏好", values.Epp, after.Epp);
		Check("性能提升模式", values.BoostMode, after.BoostMode);
		Check("最大处理器状态", values.MaxProcessorState, after.MaxProcessorState);
		Check("最小处理器状态", values.MinProcessorState, after.MinProcessorState);
		Check("系统散热方式", values.CoolingPolicy, after.CoolingPolicy);
		Check("最少可用核心", values.CoreParkingMin, after.CoreParkingMin);
		Check("PCIe 电源管理", values.Aspm, after.Aspm);
		Check("空闲保持唤醒", values.IdleDisable, after.IdleDisable);
		Check("处理器最大频率", values.MaxProcessorFreqMhz, after.MaxProcessorFreqMhz);
		if (failures.Count > 0)
		{
			error = string.Join("；", failures);
			return false;
		}
		Logger.WriteLine($"[power-policy] wrote {schemeText} ({(ac ? "AC" : "DC")}): {values}");
		return true;
	}

	private static int? ReadIndex(Guid scheme, Guid subgroup, Guid setting, bool ac)
	{
		Guid schemeGuid = scheme;
		Guid subgroupGuid = subgroup;
		Guid settingGuid = setting;
		uint status = ac
			? PowerReadACValueIndex(IntPtr.Zero, ref schemeGuid, ref subgroupGuid, ref settingGuid, out uint value)
			: PowerReadDCValueIndex(IntPtr.Zero, ref schemeGuid, ref subgroupGuid, ref settingGuid, out value);
		return status == 0 ? unchecked((int)value) : null;
	}
}
