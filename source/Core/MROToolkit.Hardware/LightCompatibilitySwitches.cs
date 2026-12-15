using System;
using System.Threading;

namespace MROToolkit.Hardware;

internal static class LightCompatibilitySwitches
{

	internal const bool EnableLightbarIdFix = true;

	internal const bool EnableLightbarDedup = true;

	internal const bool EnablePerKeyColorBufferIdFix = true;

	internal const bool EnableKeyboardKindModel = true;

	internal const bool EnableLightbarMixFix = true;

	/// <summary>环境变量名：置 0 关闭「补 ID」（恢复 18.6 的通用 7 段无 ID 帧）。</summary>
	internal const string LightbarIdFixEnvironmentVariable = "LMECHREVO_LIGHTBAR_IDFIX";

	/// <summary>环境变量名：置 0 关闭「灯带去重」（四个通道照常各发一次）。</summary>
	internal const string LightbarDedupEnvironmentVariable = "LMECHREVO_LIGHTBAR_DEDUP";

	/// <summary>环境变量名：置 0 关闭「通用 per-key 分支补 ID」（回到无 ID 的通用帧）。</summary>
	internal const string PerKeyIdFixEnvironmentVariable = "LMECHREVO_PERKEY_IDFIX";

	/// <summary>环境变量名：置 0 关闭「ordinal→kind 键盘判据」（回到 0.291.2 的 1/2 都算单分区）。</summary>
	internal const string KeyboardKindModelEnvironmentVariable = "LMECHREVO_KB_KIND_MODEL";

	internal const string LightbarMixFixEnvironmentVariable = "LMECHREVO_LIGHTBAR_MIXFIX";

	private static (bool Value, string Source)? _lightbarIdFix;

	private static (bool Value, string Source)? _lightbarDedup;

	private static (bool Value, string Source)? _perKeyIdFix;

	private static (bool Value, string Source)? _keyboardKindModel;

	private static (bool Value, string Source)? _lightbarMixFix;

	private static int _startupLogged;

	internal static bool LightbarIdFixEnabled => ResolveCached(ref _lightbarIdFix, LightbarIdFixEnvironmentVariable, EnableLightbarIdFix).Value;

	internal static bool LightbarDedupEnabled => ResolveCached(ref _lightbarDedup, LightbarDedupEnvironmentVariable, EnableLightbarDedup).Value;

	/// <summary>最终生效值：true=通用 per-key 分支的 ColorBuffer 带 ID（默认）；false=不带 ID（0.291.2 旧行为）。</summary>
	internal static bool PerKeyColorBufferIdFixEnabled => ResolveCached(ref _perKeyIdFix, PerKeyIdFixEnvironmentVariable, EnablePerKeyColorBufferIdFix).Value;

	internal static bool KeyboardKindModelEnabled => ResolveCached(ref _keyboardKindModel, KeyboardKindModelEnvironmentVariable, EnableKeyboardKindModel).Value;

	internal static bool LightbarMixFixEnabled => ResolveCached(ref _lightbarMixFix, LightbarMixFixEnvironmentVariable, EnableLightbarMixFix).Value;

	internal static void LogStartupState()
	{
		if (Interlocked.Exchange(ref _startupLogged, 1) != 0)
		{
			return;
		}
		(bool Value, string Source) idFix = ResolveCached(ref _lightbarIdFix, LightbarIdFixEnvironmentVariable, EnableLightbarIdFix);
		(bool Value, string Source) dedup = ResolveCached(ref _lightbarDedup, LightbarDedupEnvironmentVariable, EnableLightbarDedup);
		(bool Value, string Source) perKeyId = ResolveCached(ref _perKeyIdFix, PerKeyIdFixEnvironmentVariable, EnablePerKeyColorBufferIdFix);
		(bool Value, string Source) kbKind = ResolveCached(ref _keyboardKindModel, KeyboardKindModelEnvironmentVariable, EnableKeyboardKindModel);
		(bool Value, string Source) lbMix = ResolveCached(ref _lightbarMixFix, LightbarMixFixEnvironmentVariable, EnableLightbarMixFix);
		Logger.WriteLine("[light] 灯带/键盘修复开关: lightbarIdFix=" + (idFix.Value ? "on" : "off") + " dedup=" + (dedup.Value ? "on" : "off")
			+ " perKeyIdFix=" + (perKeyId.Value ? "on" : "off") + " kbKindModel=" + (kbKind.Value ? "on" : "off")
			+ " lightbarMixFix=" + (lbMix.Value ? "on" : "off")
			+ " (来源: idFix=" + idFix.Source + "; dedup=" + dedup.Source + "; perKeyIdFix=" + perKeyId.Source + "; kbKindModel=" + kbKind.Source
			+ "; lightbarMixFix=" + lbMix.Source + ")"
			+ " | " + LightbarIdFixEnvironmentVariable + " / " + LightbarDedupEnvironmentVariable + " / " + PerKeyIdFixEnvironmentVariable + " / " + KeyboardKindModelEnvironmentVariable
			+ " / " + LightbarMixFixEnvironmentVariable + " 取值 1/true/on/yes=开, 0/false/off/no=关; 改完重启 MRT 生效; 删掉变量即恢复默认(on)");
	}

	private static (bool Value, string Source) ResolveCached(ref (bool Value, string Source)? cache, string variableName, bool defaultValue)
	{
		(bool Value, string Source)? cached = cache;
		if (!cached.HasValue)
		{
			cached = Resolve(variableName, defaultValue);
			cache = cached;
		}
		return cached.Value;
	}

	private static (bool Value, string Source) Resolve(string variableName, bool defaultValue)
	{
		string raw = ReadRaw(variableName);
		if (string.IsNullOrWhiteSpace(raw))
		{
			return (defaultValue, "默认(未设 " + variableName + ")");
		}
		string text = raw.Trim();
		if (IsOn(text))
		{
			return (true, "环境变量 " + variableName + "=" + text);
		}
		if (IsOff(text))
		{
			return (false, "环境变量 " + variableName + "=" + text);
		}
		return (defaultValue, "默认(" + variableName + "=" + text + " 无法识别, 按默认 on)");
	}

	private static bool IsOn(string text)
	{
		return text == "1" || text.Equals("true", StringComparison.OrdinalIgnoreCase) || text.Equals("on", StringComparison.OrdinalIgnoreCase) || text.Equals("yes", StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsOff(string text)
	{
		return text == "0" || text.Equals("false", StringComparison.OrdinalIgnoreCase) || text.Equals("off", StringComparison.OrdinalIgnoreCase) || text.Equals("no", StringComparison.OrdinalIgnoreCase);
	}

	private static string ReadRaw(string variableName)
	{
		try
		{
			string processValue = Environment.GetEnvironmentVariable(variableName, EnvironmentVariableTarget.Process);
			if (!string.IsNullOrWhiteSpace(processValue))
			{
				return processValue;
			}
			return Environment.GetEnvironmentVariable(variableName, EnvironmentVariableTarget.User) ?? string.Empty;
		}
		catch
		{
			return string.Empty;
		}
	}
}
