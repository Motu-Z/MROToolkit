using System;
using MROToolkit.Mode;

namespace MROToolkit.Hardware;

/// <summary>电池只读快照，来源为 Windows 系统电源状态。</summary>
internal sealed record EmdoorEwmiBatteryReading(bool OnAc, bool Charging, int Percent)
{
	internal static EmdoorEwmiBatteryReading? TryRead(out string detail)
	{
		detail = "";
		try
		{
			(bool OnAc, bool Charging, int Percent)? state = PowerNative.GetChargeState();
			if (state == null)
			{
				detail = "系统电源状态不可用";
				return null;
			}
			return new EmdoorEwmiBatteryReading(state.Value.OnAc, state.Value.Charging, state.Value.Percent);
		}
		catch (Exception ex)
		{
			detail = "读取系统电源状态异常：" + ex.GetType().Name + " " + ex.Message;
			return null;
		}
	}
}
