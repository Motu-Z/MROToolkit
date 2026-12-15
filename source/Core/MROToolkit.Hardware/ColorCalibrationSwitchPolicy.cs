using System;
using MROToolkit.Gpu;

namespace MROToolkit.Hardware;

internal static class ColorCalibrationSwitchPolicy
{
	/// <summary>GCU 最多上报 4 个校色档（默认 / sRGB / P3 / AdobeRGB）。</summary>
	internal const int MaxLevel = 4;

	internal static int ResolveLevel(int? mqttLevel, int capabilityLevel, bool? srgbDisplay)
	{
		int level = mqttLevel ?? capabilityLevel;
		if (level <= 0)
		{
			level = ((srgbDisplay == true) ? 1 : 2);
		}
		return Math.Clamp(level, 1, MaxLevel);
	}

	internal static bool IsBinaryDevice(int? mqttLevel, int capabilityLevel, bool? srgbDisplay)
	{
		return ResolveLevel(mqttLevel, capabilityLevel, srgbDisplay) <= 1;
	}

	internal static bool SupportsReadback(DgpuGenerationKind generation, bool calibrationModeSeen)
	{
		return calibrationModeSeen & (generation == DgpuGenerationKind.Gen50);
	}

	/// <summary>
	/// 状态是否已达目标。<paramref name="binaryDevice"/> = 二分设备（40 系 + sRGB 屏）时档位没有可比性：
	/// 只有「校准 / 不校准」，开关状态即为全部状态。
	/// </summary>
	internal static bool StateMatches(bool expectedOn, bool actualOn, int actualMode, int targetMode, bool binaryDevice)
	{
		if (!expectedOn)
		{
			return actualOn == expectedOn;
		}
		// 开关优先：预期开启但实际开关未开，必然尚未应用（防止模式残留导致误判 AlreadyApplied）
		if (!actualOn)
		{
			return false;
		}
		if (binaryDevice)
		{
			return true;
		}
		return actualMode == targetMode;
	}

	internal static ColorCalibrationDecision Decide(bool connectedAndSupported, bool expectedOn, bool hdrEnabled, bool currentOn, int currentMode, int targetMode, bool binaryDevice)
	{
		if (!connectedAndSupported)
		{
			return ColorCalibrationDecision.Unavailable;
		}
		if (expectedOn & hdrEnabled)
		{
			return ColorCalibrationDecision.HdrBlocked;
		}
		if (!StateMatches(expectedOn, currentOn, currentMode, targetMode, binaryDevice))
		{
			return ColorCalibrationDecision.Proceed;
		}
		return ColorCalibrationDecision.AlreadyApplied;
	}
}
