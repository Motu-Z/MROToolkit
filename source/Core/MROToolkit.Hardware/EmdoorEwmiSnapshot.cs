using System;
using System.Collections.Generic;

namespace MROToolkit.Hardware;

/// <summary>单次快照里的一路风扇转速。</summary>
internal sealed record EmdoorEwmiFanReading(int Index, int Rpm, string Error)
{
	internal bool Ok => Error.Length == 0;
}

/// <summary>
/// 亿道 Intel EWMI 的只读状态快照。每项独立记录成败，读不到的项保留错误文本，不影响其它项。
/// </summary>
internal sealed record EmdoorEwmiSnapshot(
	long TakenAt,
	string ProtocolVersion,
	string InstancePath,
	EmdoorEwmiPerformanceMode PerformanceMode,
	string PerformanceModeError,
	IReadOnlyList<EmdoorEwmiFanReading> Fans,
	IReadOnlyList<EmdoorEwmiSwitchSample> Switches,
	bool? BatteryOnAc,
	bool? BatteryCharging,
	int BatteryPercent,
	string BatteryError)
{
	internal bool HasPerformanceMode => PerformanceModeError.Length == 0;

	internal bool TryGetFan(int index, out int rpm)
	{
		rpm = -1;
		foreach (EmdoorEwmiFanReading fan in Fans)
		{
			if (fan.Index == index && fan.Ok)
			{
				rpm = fan.Rpm;
				return true;
			}
		}
		return false;
	}

	/// <summary>读取一个开关的固件原始值。</summary>
	internal bool TryGetSwitchRaw(EmdoorEwmiSwitch target, out byte raw)
	{
		raw = 0;
		foreach (EmdoorEwmiSwitchSample item in Switches)
		{
			if (item.Switch == target && item.Ok)
			{
				raw = item.Raw;
				return true;
			}
		}
		return false;
	}

	internal string Describe()
	{
		List<string> parts = new();
		parts.Add("协议=" + ProtocolVersion);
		parts.Add("性能档=" + (HasPerformanceMode ? ((byte)PerformanceMode).ToString() : "未知")
			+ (HasPerformanceMode ? "" : "（" + PerformanceModeError + "）"));
		foreach (EmdoorEwmiFanReading fan in Fans)
		{
			parts.Add("风扇" + fan.Index + "=" + (fan.Ok ? fan.Rpm + "RPM" : "未知（" + fan.Error + "）"));
		}
		foreach (EmdoorEwmiSwitchSample item in Switches)
		{
			parts.Add(item.Switch + "=" + (item.Ok ? item.Raw.ToString() : "未知（" + item.Error + "）"));
		}
		parts.Add("电池=" + (BatteryError.Length == 0
			? BatteryPercent + "% · " + (BatteryOnAc == true ? "交流" : "电池") + (BatteryCharging == true ? " · 充电中" : "")
			: "未知（" + BatteryError + "）"));
		return string.Join(" · ", parts);
	}
}
