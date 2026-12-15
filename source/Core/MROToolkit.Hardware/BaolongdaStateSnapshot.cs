//

//

//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MROToolkit.Hardware;

internal sealed class BaolongdaStateSnapshot
{

	internal DateTime CapturedAt { get; private set; } = DateTime.MinValue;

	internal int? SystemPerMode { get; private set; }

	internal int? GpuMode { get; private set; }

	internal int? KeyboardStatus { get; private set; }

	internal int? FnLock { get; private set; }

	internal int? TouchpadLock { get; private set; }

	/// <summary>功能号 13 的第一个风扇通道转速（RPM；通道 0 = 大扇 / GPU）。</summary>
	internal int? FanFirstRpm { get; private set; }

	/// <summary>功能号 13 的第二个风扇通道转速（RPM；通道 1 = 小扇 / CPU）。</summary>
	internal int? FanSecondRpm { get; private set; }

	internal int? LogoLight { get; private set; }

	internal int? KeyboardMode { get; private set; }

	internal byte[] KeyboardColorRgb { get; private set; }

	internal int? KeyboardBrightness { get; private set; }

	internal int? SystemAcType { get; private set; }

	internal int? FanManualSwitch { get; private set; }

	internal int? FanManualSwitchSecond { get; private set; }

	internal int? CpuTemperature { get; private set; }

	internal int? CpuCustomEnabled { get; private set; }

	internal static BaolongdaStateSnapshot Capture(BaolongdaWmi wmi)
	{
		BaolongdaStateSnapshot snap = new BaolongdaStateSnapshot
		{
			CapturedAt = DateTime.Now
		};
		if (wmi == null)
		{
			return snap;
		}

		snap.SystemPerMode = ReadByteSafe(wmi, BaolongdaWmi.Function.SystemPerMode);
		snap.KeyboardStatus = ReadByteSafe(wmi, BaolongdaWmi.Function.RgbKeyboardStatus);
		snap.FnLock = ReadByteSafe(wmi, BaolongdaWmi.Function.FnLock);
		snap.TouchpadLock = ReadByteSafe(wmi, BaolongdaWmi.Function.TPLock);
		snap.LogoLight = ReadByteSafe(wmi, BaolongdaWmi.Function.AmbientLight);
		snap.KeyboardMode = ReadByteSafe(wmi, BaolongdaWmi.Function.RgbKeyboardMode);
		snap.KeyboardBrightness = ReadByteSafe(wmi, BaolongdaWmi.Function.RgbKeyboardBrightness);
		snap.SystemAcType = ReadByteSafe(wmi, BaolongdaWmi.Function.SystemAcType);

		try
		{
			if (wmi.TryReadFanManualSwitches(out bool ch0Manual, out bool ch1Manual))
			{
				snap.FanManualSwitch = ch0Manual ? 1 : 0;
				snap.FanManualSwitchSecond = ch1Manual ? 1 : 0;
			}
		}
		catch
		{
		}

		snap.CpuTemperature = BaolongdaWmi.VendorTemperatureUnsupported
			? null
			: ReadByteSafe(wmi, BaolongdaWmi.Function.CpuThermometer);
		snap.CpuCustomEnabled = ReadByteSafe(wmi, BaolongdaWmi.Function.CpuPower);

		try
		{
			if (wmi.TryReadGpuMode(out int gpuMode))
			{
				snap.GpuMode = gpuMode;
			}
		}
		catch
		{
		}

		try
		{
			if (wmi.TryReadBytesChecked(BaolongdaWmi.Function.RgbKeyboardColor, 3, out byte[] rgb))
			{
				snap.KeyboardColorRgb = rgb;
			}
		}
		catch
		{
		}

		try
		{
			if (wmi.TryReadFanSpeeds(out BaolongdaWmi.FanSpeeds speeds))
			{
				snap.FanFirstRpm = speeds.First;
				snap.FanSecondRpm = speeds.Second;
			}
		}
		catch
		{
		}
		return snap;
	}

	private static int? ReadByteSafe(BaolongdaWmi wmi, BaolongdaWmi.Function function)
	{
		try
		{

			if (wmi.TryReadByteChecked(function, out byte value))
			{
				return value;
			}
		}
		catch
		{
		}
		return null;
	}

	internal string Describe()
	{
		StringBuilder sb = new StringBuilder();
		sb.Append("宝龙达状态：");
		sb.Append("性能档=").Append(Show(SystemPerMode)).Append(' ');
		sb.Append("显卡=").Append(DescribeGpuMode(GpuMode)).Append(' ');
		sb.Append("键盘灯=").Append(Show(KeyboardStatus)).Append(' ');
		sb.Append("Fn锁=").Append(Show(FnLock)).Append(' ');
		sb.Append("触摸板=").Append(Show(TouchpadLock)).Append(' ');
		sb.Append("LOGO=").Append(Show(LogoLight)).Append(' ');
		sb.Append("键盘模式=").Append(Show(KeyboardMode)).Append(' ');
		sb.Append("键盘色=").Append(DescribeColor()).Append(' ');
		sb.Append("键盘亮度=").Append(Show(KeyboardBrightness)).Append(' ');
		sb.Append("交流=").Append(Show(SystemAcType)).Append(' ');
		sb.Append("风扇手动=").Append(DescribeFanManualSwitches()).Append(' ');
		sb.Append("CPU=").Append(Show(CpuTemperature)).Append(' ');
		sb.Append("功耗墙自定义=").Append(Show(CpuCustomEnabled)).Append(' ');
		sb.Append("风扇RPM=").Append(Show(FanFirstRpm)).Append('/').Append(Show(FanSecondRpm));
		return sb.ToString();
	}

	internal List<string> DescribeSupportList()
	{
		List<string> list = new List<string>();
		Add(list, 8, "系统性能模式", SystemPerMode);
		Add(list, 9, "显卡模式", GpuMode);
		Add(list, 10, "键盘灯状态", KeyboardStatus);
		Add(list, 11, "Fn 锁", FnLock);
		Add(list, 12, "触摸板锁", TouchpadLock);
		Add(list, 13, "风扇转速（第一通道）", FanFirstRpm);
		Add(list, 13, "风扇转速（第二通道）", FanSecondRpm);
		Add(list, 15, "LOGO 灯", LogoLight);
		Add(list, 16, "键盘灯模式", KeyboardMode);
		Add(list, 17, "键盘灯颜色", KeyboardColorRgb == null ? ((int?)null) : 1);
		Add(list, 18, "键盘灯亮度", KeyboardBrightness);
		Add(list, 19, "交流类型", SystemAcType);
		Add(list, 20, "风扇手动开关（通道0）", FanManualSwitch);
		Add(list, 20, "风扇手动开关（通道1）", FanManualSwitchSecond);
		Add(list, 22, "CPU 温度", CpuTemperature);
		Add(list, 23, "功耗墙自定义开关", CpuCustomEnabled);
		return list;
	}

	private static void Add(List<string> list, int function, string name, int? value)
	{
		list.Add(string.Format(CultureInfo.InvariantCulture, "功能号 {0,2} · {1,-20} · {2}",
			function, name, (value.HasValue ? ("✅ 可读（值 " + value.Value + "）") : "⚠️ 读不到")));
	}

	private static string Show(int? value)
	{
		return value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : "—";
	}

	private static string DescribeGpuMode(int? value)
	{
		if (!value.HasValue)
		{
			return "—";
		}
		if (value.Value == BaolongdaWmi.GpuModeHybrid)
		{
			return "混合(0)";
		}
		if (value.Value == BaolongdaWmi.GpuModeDiscrete)
		{
			return "独显直连(1)";
		}
		return value.Value.ToString(CultureInfo.InvariantCulture);
	}

	private static string DescribeColor()
	{
		return "见诊断明细";
	}

	private string DescribeFanManualSwitches()
	{
		if (!FanManualSwitch.HasValue && !FanManualSwitchSecond.HasValue)
		{
			return "—";
		}
		return Show(FanManualSwitch) + "/" + Show(FanManualSwitchSecond);
	}
}
