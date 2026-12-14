using System;

namespace MROToolkit.Mode;

public static class PowerModeMapping
{

	public static bool UsesOfficePresetMapping => MROToolkit.Hardware.DeclarationRuntime.Flag("officePreset", "enabled");

	/// <summary>
	/// 该档位对应的工作模式预设：静音(2)=eco、平衡(0)=std，其余档位无预设。
	/// <para>只在声明了本映射时返回；否则恒 null（调用方不会记录/不会下发）。</para>
	/// </summary>
	public static string? PresetForVisualMode(int visualMode)
	{
		if (!UsesOfficePresetMapping)
		{
			return null;
		}
		switch (visualMode)
		{
		case 2:
			return PerfModeStore.OfficePresetEco;
		case 0:
			return PerfModeStore.OfficePresetStd;
		default:
			return null;
		}
	}

	public static ConsoleOperatingMode FromVisualModeWithPreset(int visualMode)
	{
		if (!UsesOfficePresetMapping)
		{
			return FromVisualMode(visualMode);
		}
		return visualMode switch
		{
			0 => ConsoleOperatingMode.Office,
			1 => ConsoleOperatingMode.Gaming,
			2 => ConsoleOperatingMode.Office,
			3 => ConsoleOperatingMode.Customize,
			_ => throw new ArgumentOutOfRangeException("visualMode", visualMode, "unknown visual mode"),
		};
	}

	public static ConsoleOperatingMode FromVisualMode(int visualMode)
	{
		return visualMode switch
		{
			0 => ConsoleOperatingMode.Gaming,
			1 => ConsoleOperatingMode.Turbo,
			2 => ConsoleOperatingMode.Office,
			3 => ConsoleOperatingMode.Customize,
			_ => throw new ArgumentOutOfRangeException("visualMode", visualMode, "unknown visual mode"),
		};
	}

	public static int ToVisualMode(ConsoleOperatingMode mode)
	{
		return mode switch
		{
			ConsoleOperatingMode.Office => 2,
			ConsoleOperatingMode.Gaming => 0,
			ConsoleOperatingMode.Turbo => 1,
			ConsoleOperatingMode.Customize => 3,
			_ => throw new ArgumentOutOfRangeException("mode", mode, "unknown console mode"),
		};
	}

	public static bool TryToVendor(ConsoleOperatingMode mode, out VendorSysPowerMode vendor)
	{
		switch (mode)
		{
		case ConsoleOperatingMode.Office:
			vendor = VendorSysPowerMode.Balanced;
			return true;
		case ConsoleOperatingMode.Gaming:
			vendor = VendorSysPowerMode.Performance;
			return true;
		case ConsoleOperatingMode.Turbo:
			vendor = VendorSysPowerMode.Benchmark;
			return true;
		default:
			vendor = (VendorSysPowerMode)0;
			return false;
		}
	}
}
