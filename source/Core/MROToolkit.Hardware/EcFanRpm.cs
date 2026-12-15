using System;

namespace MROToolkit.Hardware;

internal static class EcFanRpm
{

	internal static bool InUse => !string.IsNullOrWhiteSpace(DeclarationRuntime.Param("fanRpm", "mainHigh"));

	internal static int MainHigh => DeclarationRuntime.RegisterAddress("fanRpm", "mainHigh", 0x464);

	internal static int MainLow => DeclarationRuntime.RegisterAddress("fanRpm", "mainLow", 0x465);

	internal static int SecondHigh => DeclarationRuntime.RegisterAddress("fanRpm", "secondHigh", 0x46C);

	internal static int SecondLow => DeclarationRuntime.RegisterAddress("fanRpm", "secondLow", 0x46B);

	/// <summary>
	/// 读双扇转速。主扇读不到就返回 false（交给机型分支），副扇读不到时留 -1。
	/// </summary>
	internal static bool TryRead(out int mainRpm, out int secondRpm)
	{
		mainRpm = -1;
		secondRpm = -1;
		if (!InUse)
		{
			return false;
		}
		if (!TryReadWord(MainHigh, MainLow, out int main))
		{
			return false;
		}
		mainRpm = main;
		if (TryReadWord(SecondHigh, SecondLow, out int second))
		{
			secondRpm = second;
		}
		Logger.WriteLineIfChanged("fan-rpm-declared", "[fan] 转速取自声明地址：主 0x" + MainHigh.ToString("X3") + "/0x" + MainLow.ToString("X3")
			+ " · 副 0x" + SecondHigh.ToString("X3") + "/0x" + SecondLow.ToString("X3"));
		return true;
	}

	private static bool TryReadWord(int high, int low, out int rpm)
	{
		rpm = -1;
		if (high <= 0 || low <= 0)
		{
			return false;
		}
		if (!AcpiDriverEc.TryReadByte(high, out byte h) || !AcpiDriverEc.TryReadByte(low, out byte l))
		{
			return false;
		}
		int value = (h << 8) | l;
		// 0xFFFF = 该地址无数据；超过 8000 RPM 属明显不是转速
		if (value == 0xFFFF || value > 8000)
		{
			return false;
		}
		rpm = value;
		return true;
	}
}
