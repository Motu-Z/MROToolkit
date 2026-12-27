using System;
using System.Collections.Generic;
using System.Text;
using MROToolkit.Hardware;
using MROToolkit.Mode;

namespace MROToolkit.Diagnostics;

/// <summary>
/// 只读采集当前 Windows 方案与处理器电源策略，供 CPU 长时间锁低频问题判断。
/// </summary>
internal static class DiagnosticCpuPolicyInfo
{
	internal static string Build()
	{
		StringBuilder sb = new StringBuilder();
		sb.AppendLine("[CPU 电源策略（只读快照）]");
		try
		{
			string scheme = WinPowerPlan.GetActivePlan();
			sb.AppendLine("  当前电源方案: " + (string.IsNullOrWhiteSpace(scheme) ? "读取失败" : scheme));
			sb.AppendLine("  电源模式覆盖层: " + OverlayText(WinPowerPolicy.GetOverlayIndex()));
			if (string.IsNullOrWhiteSpace(scheme))
			{
				sb.AppendLine();
				return sb.ToString();
			}
			AppendSide(sb, "AC", WinPowerPolicy.Read(scheme, ac: true));
			if (WinPowerPolicy.HasBattery())
			{
				AppendSide(sb, "DC", WinPowerPolicy.Read(scheme, ac: false));
			}
			sb.AppendLine("  当前供电: " + (WinPowerPolicy.IsOnAc() ? "AC" : "DC")
				+ " · 最近一次频率采样: " + HardwareControl.cpuFrequency + " MHz");
		}
		catch (Exception ex)
		{
			sb.AppendLine("  采集异常（已吞掉）: " + ex.GetType().Name + " " + ex.Message);
		}
		sb.AppendLine();
		return sb.ToString();
	}

	private static void AppendSide(StringBuilder sb, string label, WinPowerPolicyValues values)
	{
		sb.AppendLine("  " + label + " 处理器策略:");
		sb.AppendLine("    最大处理器状态=" + Percent(values.MaxProcessorState)
			+ " · 最小处理器状态=" + Percent(values.MinProcessorState)
			+ " · 最大频率=" + Mhz(values.MaxProcessorFreqMhz)
			+ " · 性能提升模式=" + Value(values.BoostMode)
			+ " · EPP=" + Value(values.Epp));
		sb.AppendLine("    散热方式=" + Value(values.CoolingPolicy)
			+ " · 最少可用核心=" + Percent(values.CoreParkingMin)
			+ " · 空闲保持唤醒=" + Value(values.IdleDisable)
			+ " · PCIe ASPM=" + Value(values.Aspm));
	}

	private static string OverlayText(int? index) => index switch
	{
		0 => "0（最佳能效）",
		1 => "1（平衡）",
		2 => "2（最佳性能）",
		_ => "未读到"
	};

	private static string Percent(int? value) => value.HasValue ? value.Value + "%" : "未读到";

	private static string Mhz(int? value) => value.HasValue ? (value.Value == 0 ? "0（不限制）" : value.Value + " MHz") : "未读到";

	private static string Value(int? value) => value.HasValue ? value.Value.ToString() : "未读到";
}
