using System;
using System.Management;
using System.Runtime.InteropServices;

namespace MROToolkit.Display;

public static class ScreenBrightness
{
	internal static Func<int?>? ReadOverride { get; set; }

	internal static Action<int>? WriteOverride { get; set; }

	public static bool TryGet(out int brightness)
	{
		Func<int?> readOverride = ReadOverride;
		if (readOverride != null)
		{
			int? num = readOverride();
			brightness = num.GetValueOrDefault();
			return num.HasValue;
		}
		lock (ReadGate)
		{
			brightness = 0;
			if (Environment.TickCount64 < _retryAfter) return false;
			try
			{
				using var monitor = new ManagementClass(@"root\wmi", "WmiMonitorBrightness", null);
				using var instances = monitor.GetInstances(Options());
				int? first = null;
				foreach (ManagementObject item in instances)
				{
					using (item) first ??= (byte)item["CurrentBrightness"];
				}
				if (first.HasValue)
				{
					brightness = first.Value;
					return true;
				}
			}
			catch (Exception ex)
			{
				Logger.WriteLine("Screen brightness read failed: " + ex.Message);
			}
			_retryAfter = Environment.TickCount64 + 30000;
			return false;
		}
	}

	private static readonly object ReadGate = new();
	private static long _retryAfter;
	private static System.Management.EnumerationOptions Options() => new()
	{
		Timeout = TimeSpan.FromSeconds(2), Rewindable = false, BlockSize = 16
	};

	private static readonly Guid CurrentBrightness = new("8ffee2c6-2d01-46be-adb9-398addc5b4ff");

	[DllImport("user32.dll")]
	private static extern IntPtr RegisterPowerSettingNotification(IntPtr window, ref Guid setting, uint flags);

	[DllImport("user32.dll")]
	private static extern bool UnregisterPowerSettingNotification(IntPtr handle);

	public static IntPtr Subscribe(IntPtr window)
	{
		Guid setting = CurrentBrightness;
		return RegisterPowerSettingNotification(window, ref setting, 0);
	}

	public static void Unsubscribe(IntPtr handle)
	{
		if (handle != IntPtr.Zero) UnregisterPowerSettingNotification(handle);
	}

	public static bool TryReadNotification(IntPtr code, IntPtr data, out int value)
	{
		value = 0;
		// POWERBROADCAST_SETTING contains the GUID, the byte count and a DWORD percentage.
		if (code != 0x8013 || data == IntPtr.Zero || Marshal.PtrToStructure<Guid>(data) != CurrentBrightness
			|| Marshal.ReadInt32(data, 16) != sizeof(int)) return false;
		value = Marshal.ReadInt32(data, 20);
		return value is >= 0 and <= 100;
	}

	public static int Get()
	{
		TryGet(out var brightness);
		return brightness;
	}

	public static void Set(int brightness)
	{
		Action<int> writeOverride = WriteOverride;
		if (writeOverride != null)
		{
			writeOverride(brightness);
			return;
		}
		using ManagementClass managementClass = new ManagementClass("WmiMonitorBrightnessMethods")
		{
			Scope = new ManagementScope("\\\\.\\root\\wmi")
		};
		using ManagementObjectCollection managementObjectCollection = managementClass.GetInstances(Options());
		object[] args = new object[2] { 1, brightness };
		foreach (ManagementObject item in managementObjectCollection)
		{
			using (item) item.InvokeMethod("WmiSetBrightness", args);
		}
	}

	public static bool TrySet(int brightness)
	{
		Action<int> writeOverride = WriteOverride;
		if (writeOverride != null)
		{
			try
			{
				writeOverride(brightness);
				return true;
			}
			catch (Exception ex)
			{
				Logger.WriteLine("Screen brightness write failed: " + ex.Message);
				return false;
			}
		}
		try
		{
			using ManagementClass managementClass = new ManagementClass("WmiMonitorBrightnessMethods")
			{
				Scope = new ManagementScope("\\\\.\\root\\wmi")
			};
			using ManagementObjectCollection managementObjectCollection = managementClass.GetInstances(Options());
			object[] args = new object[2] { 1, brightness };
			bool result = false;
			foreach (ManagementObject item in managementObjectCollection)
			{
				using (item) item.InvokeMethod("WmiSetBrightness", args);
				result = true;
			}
			return result;
		}
		catch (Exception ex2)
		{
			Logger.WriteLine("Screen brightness write failed: " + ex2.Message);
			return false;
		}
	}

	public static int Adjust(int delta)
	{
		int num = Get();
		num = Math.Min(100, Math.Max(0, num + delta));
		Set(num);
		return num;
	}
}
