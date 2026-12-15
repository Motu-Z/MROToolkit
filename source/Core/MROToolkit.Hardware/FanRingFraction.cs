using System;

namespace MROToolkit.Hardware;

internal static class FanRingFraction
{
	/// <summary>占空比换填充比例；未知返回 null。</summary>
	internal static double? FromDuty(int dutyPercent)
	{
		if (dutyPercent <= 0)
		{
			return null;
		}
		return dutyPercent >= 100 ? 1.0 : dutyPercent / 100.0;
	}
}
