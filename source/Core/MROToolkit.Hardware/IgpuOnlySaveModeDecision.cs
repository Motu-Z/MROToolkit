namespace MROToolkit.Hardware;

internal static class IgpuOnlySaveModeDecision
{
	/// <summary><c>IGPU_ONLY_CONNECT_RB_ON</c> 的回读值。</summary>
	internal const int ModeOn = 0;

	/// <summary><c>IGPU_ONLY_CONNECT_RB_OFF</c> 的回读值（也是 <c>MechrevoHw.IgpuOnlySaveMode</c> 的初值）。</summary>
	internal const int ModeOff = 1;

	/// <summary><c>IGPU_ONLY_CONNECT_RB_AUTO</c> 的回读值。</summary>
	internal const int ModeAuto = 3;

	/// <summary>字段缺失 / 认不出时的哨兵（<c>MechrevoHw.ResolveIgpuOnlySaveMode</c> 返回它表示「别覆盖缓存」）。</summary>
	internal const int ModeUnknown = -1;

	internal static bool TryResolveTargetMode(string mode, out int targetMode)
	{
		switch (mode)
		{
		case "ON":
			targetMode = ModeOn;
			return true;
		case "OFF":
			targetMode = ModeOff;
			return true;
		case "AUTO":
			targetMode = ModeAuto;
			return true;
		default:
			targetMode = ModeUnknown;
			return false;
		}
	}

	internal static string ResolveActionName(string mode)
	{
		if (!TryResolveTargetMode(mode, out int targetMode))
		{
			return null;
		}
		return "IGPU_ONLY_CONNECT_RB_" + ActionSuffix(targetMode);
	}

	internal static string ActionSuffix(int targetMode)
	{
		switch (targetMode)
		{
		case ModeOn:
			return "ON";
		case ModeOff:
			return "OFF";
		case ModeAuto:
			return "AUTO";
		default:
			return null;
		}
	}

	internal static bool IsTargetReached(int actualMode, int targetMode)
	{
		if (actualMode == ModeUnknown || targetMode == ModeUnknown)
		{
			return false;
		}
		return actualMode == targetMode;
	}

	internal static bool ShouldResendOnAttempt(int attempt)
	{
		return attempt == 1 || attempt == 3 || attempt == 5;
	}

	internal static bool ShouldRollback(bool commandSent, bool confirmed, int previousMode)
	{
		return commandSent && !confirmed && previousMode != ModeUnknown;
	}
}
