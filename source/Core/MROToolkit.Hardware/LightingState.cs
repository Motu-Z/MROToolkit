using System;

namespace MROToolkit.Hardware;

internal static class LightingState
{
	/// <summary>亮度"没有可用读数"的哨兵（<c>MechrevoHw.KeyboardBrightness</c> 字段缺省 = -1）。</summary>
	internal const int KeyboardBrightnessUnknown = -1;

	/// <summary>"没有历史亮度"的哨兵值。</summary>
	internal const int NoKeyboardBrightnessHistory = -1;

	internal const int DefaultKeyboardBrightness = 50;

	internal static LightingIdleAction ResolveIdleAction(int timeoutSeconds, long idleMilliseconds, bool suspended)
	{
		if (timeoutSeconds <= 0)
		{
			return LightingIdleAction.None;
		}
		long num = ((TimeSpan.FromSeconds(timeoutSeconds).TotalMilliseconds >= 9.223372036854776E+18) ? long.MaxValue : ((long)TimeSpan.FromSeconds(timeoutSeconds).TotalMilliseconds));
		if (!suspended && idleMilliseconds >= num)
		{
			return LightingIdleAction.Suspend;
		}
		if (!suspended || idleMilliseconds >= 2000)
		{
			return LightingIdleAction.None;
		}
		return LightingIdleAction.Restore;
	}

	internal static bool ShouldSuspendForBattery(bool optionEnabled, bool onBattery)
	{
		return optionEnabled & onBattery;
	}

	internal static bool IsTemporarilySuspended(bool offOnBatteryEnabled, bool onBattery, bool idleSuspended)
	{
		return ShouldSuspendForBattery(offOnBatteryEnabled, onBattery) | idleSuspended;
	}

	internal static bool IsLightSwitchOn(bool channelPowerOn, bool temporarilySuspended)
	{
		if (channelPowerOn)
		{
			return !temporarilySuspended;
		}
		return false;
	}

	internal static bool ResolveSwitchWithoutReadback(bool powerExplicit, bool savedPowerOn)
	{
		return !powerExplicit || savedPowerOn;
	}

	internal static bool ResolveEffectiveKbPower(bool cachedPowerOn, bool hardwarePowerOn, bool explicitOff)
	{
		if (explicitOff)
		{
			return false;
		}
		if (hardwarePowerOn)
		{
			return true;
		}
		return cachedPowerOn;
	}

	internal static bool ShouldClearExplicitOffOnHardwareOn(bool hardwareConnected, bool hardwarePowerOn, bool explicitOff)
	{
		return hardwareConnected && hardwarePowerOn && explicitOff;
	}

	internal static KeyboardLightingPlan DecideKeyboardLighting(bool hardwareConnected, bool hardwarePowerOn, bool cachedPowerOn, bool explicitOff, bool forceSwitch)
	{
		bool flag = ShouldClearExplicitOffOnHardwareOn(hardwareConnected, hardwarePowerOn, explicitOff);
		bool num = flag ? false : explicitOff;
		return new KeyboardLightingPlan(ResolveEffectiveKbPower(cachedPowerOn, hardwareConnected && hardwarePowerOn, num) || forceSwitch, flag);
	}

	internal static bool ShouldWriteKeyboardLighting(bool cachedPowerOn, bool hardwarePowerOn, bool explicitOff, bool forceSwitch)
	{
		return ResolveEffectiveKbPower(cachedPowerOn, hardwarePowerOn, explicitOff) || forceSwitch;
	}

	internal static bool ShouldRestoreKeyboardPower(bool userWantsPower, bool temporaryPowerOff, bool cachedPowerOn)
	{
		if (userWantsPower)
		{
			if (!temporaryPowerOff)
			{
				return !cachedPowerOn;
			}
			return true;
		}
		return false;
	}

	internal static int NormalizeKeyboardBrightness(bool effectivePowerOn, int brightness, int lastNonZeroBrightness, bool brightnessZeroIsOff)
	{
		if (!effectivePowerOn || brightnessZeroIsOff)
		{
			return brightness;
		}
		if (brightness < 0 || brightness > 100)
		{
			return brightness;
		}
		if (brightness > 0)
		{
			return brightness;
		}
		return ((lastNonZeroBrightness >= 1 && lastNonZeroBrightness <= 100) ? lastNonZeroBrightness : DefaultKeyboardBrightness);
	}

	internal static bool ShouldLatchLastNonZeroBrightness(int brightness)
	{
		return brightness >= 1 && brightness <= 100;
	}

	internal static bool ShouldUseGcuKeyboardPowerChannel(bool gcuZoneKeyboardPath, bool serviceConnected)
	{
		return gcuZoneKeyboardPath && serviceConnected;
	}

	internal static bool ShouldUseGcuKeyboardOffChannel(bool gcuZoneKeyboardPath, bool serviceConnected, bool hidConnected)
	{
		return ShouldUseGcuKeyboardPowerChannel(gcuZoneKeyboardPath, serviceConnected) || !hidConnected;
	}

	internal static bool ShouldIssueKeyboardPowerOn(bool gcuPowerChannel, bool userWantsPower, bool temporaryPowerOff, bool reportedPowerOn)
	{
		if (!userWantsPower)
		{
			return false;
		}
		if (gcuPowerChannel)
		{
			return ShouldRestoreKeyboardPower(userWantsPower, temporaryPowerOff, reportedPowerOn);
		}
		return !reportedPowerOn;
	}

	internal static bool ShouldMarkKeyboardTemporarilySuspended(bool gcuPowerChannel, bool gcuPowerOffDelivered, bool hidBlackFrameDelivered)
	{
		if (gcuPowerChannel)
		{
			return gcuPowerOffDelivered;
		}
		return hidBlackFrameDelivered;
	}
}
