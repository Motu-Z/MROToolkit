using System;
using System.Runtime.InteropServices;
using MROToolkit.Properties;
using Microsoft.Win32;

namespace MROToolkit.Helpers;

internal static class PowerSleepGuard
{
	private const string SchemeRoot = @"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes";

	private static readonly Guid NoSubgroup = new Guid("fea3413e-7e05-4911-9a71-700331f1c294");

	/// <summary>一条睡眠设置：开关键名、界面名、API 子组 GUID、API 设置 GUID、开值、关值。</summary>
	private readonly record struct Option(string Key, string Name, Guid Subgroup, Guid Setting, int OnValue, int OffValue);

	// 设置 GUID ↔ API 映射（SubGroupOfPowerSettingsGuid + PowerSettingGuid；注释里给出旧注册表路径）：
	//   sleepnetoff    待机断开网络     Networking connectivity in Standby   → NO_SUBGROUP                             / f15576e8-98b7-4186-b944-eafa664402d9

	private static readonly Option[] Options = new Option[]
	{
		new Option("sleepnetoff", Strings.QuickSleepNetOff, NoSubgroup, new Guid("f15576e8-98b7-4186-b944-eafa664402d9"), 0, 2),
		new Option("sleepaway", Strings.QuickSleepAway, new Guid("238c9fa8-0aad-41ed-83f4-97be242c8f20"), new Guid("25dfa149-5dd1-4736-b5ab-e8a37b5b8187"), 0, 1),
		new Option("sleepsysreq", Strings.QuickSleepSysReq, new Guid("238c9fa8-0aad-41ed-83f4-97be242c8f20"), new Guid("a4b195f5-8225-47d8-8012-9d41369786e2"), 0, 1),
		new Option("sleeprtcwake", Strings.QuickSleepRtcWake, new Guid("238c9fa8-0aad-41ed-83f4-97be242c8f20"), new Guid("bd3b718a-0680-4d9d-8ab2-e1d2b4ac806d"), 0, 2),
		new Option("sleepdeep", Strings.QuickSleepDeep, new Guid("2e601130-5351-4d9d-8e04-252966bad054"), new Guid("d502f7ee-1dc7-4efd-a55d-f04b6f5c0545"), 1, 0),
		new Option("sleephibernate", Strings.QuickSleepHibernate, new Guid("238c9fa8-0aad-41ed-83f4-97be242c8f20"), new Guid("9d7815a6-7ee4-497e-8888-515a05f02364"), 1800, 0)
	};

	[DllImport("powrprof.dll")]
	private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

	[DllImport("powrprof.dll")]
	private static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, out uint valueIndex);

	[DllImport("powrprof.dll")]
	private static extern uint PowerReadDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, out uint valueIndex);

	[DllImport("powrprof.dll")]
	private static extern uint PowerWriteACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, uint valueIndex);

	[DllImport("powrprof.dll")]
	private static extern uint PowerWriteDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, uint valueIndex);

	private static string AcDc(bool ac)
	{
		return ac ? Strings.SleepAc : Strings.SleepDc;
	}

	/// <summary>按开关键名取设置定义，未知键返回 null。</summary>
	private static Option? Find(string key)
	{
		foreach (Option o in Options)
		{
			if (o.Key == key)
			{
				return o;
			}
		}
		return null;
	}

	/// <summary>该设置在 User\PowerSchemes 下的注册表路径（只读兜底/日志用；NO_SUBGROUP 时无子组一级）。</summary>
	private static string RegistryPath(Guid scheme, Option o)
	{
		string text = scheme.ToString();
		return o.Subgroup.Equals(NoSubgroup)
			? SchemeRoot + "\\" + text + "\\" + o.Setting
			: SchemeRoot + "\\" + text + "\\" + o.Subgroup + "\\" + o.Setting;
	}

	private static Guid? GetActiveScheme()
	{
		try
		{
			nint ptr = IntPtr.Zero;
			uint num = PowerGetActiveScheme(IntPtr.Zero, out ptr);
			if (num == 0 && ptr != IntPtr.Zero)
			{
				try
				{
					return Marshal.PtrToStructure<Guid>(ptr);
				}
				finally
				{
					Marshal.FreeHGlobal(ptr);
				}
			}
			Logger.WriteLine($"PowerSleepGuard: PowerGetActiveScheme failed status={num}, fallback registry");
		}
		catch (Exception ex)
		{
			Logger.WriteLine("PowerSleepGuard: get active scheme failed: " + ex.Message);
		}
		try
		{
			using RegistryKey? registryKey = Registry.LocalMachine.OpenSubKey(SchemeRoot);
			if (Guid.TryParse(registryKey?.GetValue("ActivePowerScheme") as string, out Guid result))
			{
				return result;
			}
		}
		catch (Exception ex2)
		{
			Logger.WriteLine("PowerSleepGuard: read active scheme failed: " + ex2.Message);
		}
		return null;
	}

	private static int? ReadApiRaw(Guid scheme, Option o, bool ac, out uint status)
	{
		Guid schemeGuid = scheme;
		Guid subgroup = o.Subgroup;
		Guid setting = o.Setting;
		uint valueIndex = 0u;
		status = ac
			? PowerReadACValueIndex(IntPtr.Zero, ref schemeGuid, ref subgroup, ref setting, out valueIndex)
			: PowerReadDCValueIndex(IntPtr.Zero, ref schemeGuid, ref subgroup, ref setting, out valueIndex);
		return (status == 0) ? new int?(unchecked((int)valueIndex)) : null;
	}

	/// <summary>只读兜底：直接读 AC/DCSettingIndex（只读打开，不建键、不写值）。</summary>
	private static int? ReadRegistryRaw(Guid scheme, Option o, bool ac)
	{
		string text = RegistryPath(scheme, o);
		try
		{
			using RegistryKey? registryKey = Registry.LocalMachine.OpenSubKey(text);
			object? value = registryKey?.GetValue(ac ? "ACSettingIndex" : "DCSettingIndex");
			return (value is int) ? new int?((int)value) : null;
		}
		catch (Exception ex)
		{
			Logger.WriteLine($"PowerSleepGuard: read fallback failed key={o.Key} phase={AcDc(ac)} at {text}: {ex.Message}");
			return null;
		}
	}

	public static bool? ReadEnabled(string key, bool ac)
	{
		Option? option = Find(key);
		if (!option.HasValue)
		{
			return null;
		}
		Option value = option.Value;
		Guid? activeScheme = GetActiveScheme();
		if (!activeScheme.HasValue)
		{
			return null;
		}
		try
		{
			uint status;
			int? num = ReadApiRaw(activeScheme.Value, value, ac, out status);
			if (num.HasValue)
			{
				return num.Value == value.OnValue;
			}
			Logger.WriteLine($"PowerSleepGuard: read api failed key={value.Key}({value.Name}) phase={AcDc(ac)} status={status}, fallback registry");
		}
		catch (Exception ex)
		{
			Logger.WriteLine($"PowerSleepGuard: read api error key={value.Key}({value.Name}) phase={AcDc(ac)}: {ex.Message}");
		}
		int? num2 = ReadRegistryRaw(activeScheme.Value, value, ac);
		return num2.HasValue ? new bool?(num2.Value == value.OnValue) : null;
	}

	private static string ProbeRegistryWritable(Guid scheme, Option o)
	{
		try
		{
			using RegistryKey? registryKey = Registry.LocalMachine.OpenSubKey(RegistryPath(scheme, o), writable: true);
			return (registryKey != null) ? "writable" : "absent";
		}
		catch (UnauthorizedAccessException)
		{
			return "denied";
		}
		catch (Exception ex)
		{
			return ex.GetType().Name;
		}
	}

	public static bool TrySetEnabled(string key, bool enabled, bool ac, out string message)
	{
		message = "";
		Option? option = Find(key);
		if (!option.HasValue)
		{
			Logger.WriteLine("PowerSleepGuard: unknown sleep key " + key);
			message = Strings.QuickSwitchFailed;
			return false;
		}
		Option value = option.Value;
		string phase = AcDc(ac);
		int num = (enabled ? value.OnValue : value.OffValue);
		Guid? activeScheme = GetActiveScheme();
		if (!activeScheme.HasValue)
		{
			Logger.WriteLine($"PowerSleepGuard: set key={value.Key}({value.Name}) phase={phase} want={num}: no active scheme, aborted");
			message = string.Format(Strings.QuickSleepProtected, value.Name, phase);
			return false;
		}
		string acl = ProbeRegistryWritable(activeScheme.Value, value);
		uint status = uint.MaxValue;
		string error = "";
		try
		{
			Guid schemeGuid = activeScheme.Value;
			Guid subgroup = value.Subgroup;
			Guid setting = value.Setting;
			uint valueIndex = unchecked((uint)num);
			status = (ac
				? PowerWriteACValueIndex(IntPtr.Zero, ref schemeGuid, ref subgroup, ref setting, valueIndex)
				: PowerWriteDCValueIndex(IntPtr.Zero, ref schemeGuid, ref subgroup, ref setting, valueIndex));
		}
		catch (Exception ex)
		{
			error = ex.GetType().Name + ": " + ex.Message;
		}
		int? readback = null;
		string source = "api";
		try
		{
			readback = ReadApiRaw(activeScheme.Value, value, ac, out uint readStatus);
			if (!readback.HasValue)
			{
				source = "registry";
				Logger.WriteLine($"PowerSleepGuard: readback api failed key={value.Key} phase={phase} status={readStatus}, fallback registry");
			}
		}
		catch (Exception ex2)
		{
			error = (error.Length > 0) ? error : (ex2.GetType().Name + ": " + ex2.Message);
			source = "registry";
		}
		if (!readback.HasValue)
		{
			readback = ReadRegistryRaw(activeScheme.Value, value, ac);
		}
		bool flag = status == 0 && error.Length == 0 && readback.HasValue && readback.Value == num;
		Logger.WriteLine($"PowerSleepGuard: set key={value.Key}({value.Name}) phase={phase} want={num} status={status} readback={(readback.HasValue ? readback.Value.ToString() : "n/a")}({source}) confirmed={flag} scheme={activeScheme.Value} sub={(value.Subgroup.Equals(NoSubgroup) ? "NO_SUBGROUP" : value.Subgroup.ToString())} setting={value.Setting} regAcl={acl} reg={RegistryPath(activeScheme.Value, value)}" + ((error.Length > 0) ? (" ex=" + error) : ""));
		if (flag)
		{
			return true;
		}
		message = ((status == 0) ? string.Format(Strings.QuickSleepVerifyFailed, value.Name, phase) : string.Format(Strings.QuickSleepProtected, value.Name, phase));
		return false;
	}
}
