using System;

namespace MROToolkit.Hardware;

internal static class Force30Perf
{

	internal const string EnvironmentVariable = "LMECHREVO_FORCE_30PERF";

	/// <summary>等价的 config.json 键名（值为 1 视为打开；0 / 缺失 / 其它值视为关闭）。</summary>
	internal const string ConfigKey = "实验_force_30perf";

	/// <summary>日志/提示里用来区分「真 30 系机型」与「本实验开关」的来源标记。</summary>
	internal const string LogSource = "source=force30perf";

	private static bool? _enabled;

	private static bool _startupLogged;

	internal static bool Enabled
	{
		get
		{
			bool? enabled = _enabled;
			if (!enabled.HasValue)
			{
				enabled = Read();
				_enabled = enabled;
			}
			return enabled.Value;
		}
	}

	internal static string LogSourceSuffix => Enabled ? (" " + LogSource) : string.Empty;

	/// <summary>
	/// 启动时打一行状态日志（默认 OFF 也打），供验收时从日志确认开关当前是否生效、
	/// 以及随后 <c>SupportsModeProfileConfig</c> 会取到什么值。只写日志，不改任何状态。
	/// </summary>
	internal static void LogStartupState()
	{
		if (_startupLogged)
		{
			return;
		}
		_startupLogged = true;
		string processValue = ReadRaw(EnvironmentVariable, EnvironmentVariableTarget.Process);
		string userValue = ReadRaw(EnvironmentVariable, EnvironmentVariableTarget.User);
		Logger.WriteLine($"[exp30perf] force full 30-series perf = {(Enabled ? "ON" : "OFF")} | {EnvironmentVariable}: process={(processValue.Length == 0 ? "(unset)" : processValue)} user={(userValue.Length == 0 ? "(unset)" : userValue)} | config {ConfigKey}={AppConfig.Get(ConfigKey, 0)} | {(Enabled ? "SupportsModeProfileConfig 将被强制判真 ⇒ 切模式真的下发 ProfileIndex（只读注册表，不改 GcuVariant）" : "判据逐字不变：IsGcu30 仍只看注册表 GcuVariant==\"30\"，不下发 ProfileIndex")}");
	}

	private static string ReadRaw(string name, EnvironmentVariableTarget target)
	{
		try
		{
			return Environment.GetEnvironmentVariable(name, target) ?? string.Empty;
		}
		catch
		{
			return string.Empty;
		}
	}

	private static bool Read()
	{
		// ① 进程环境变量：当前进程自己带上的值（一行 .cmd 里 set 过、或由父进程继承来的）。
		if (IsOn(ReadRaw(EnvironmentVariable, EnvironmentVariableTarget.Process)))
		{
			return true;
		}

		if (IsOn(ReadRaw(EnvironmentVariable, EnvironmentVariableTarget.User)))
		{
			return true;
		}

		try
		{
			return AppConfig.Get(ConfigKey, 0) == 1;
		}
		catch
		{
			return false;
		}
	}

	private static bool IsOn(string raw)
	{
		string text = (raw == null) ? string.Empty : raw.Trim();
		if (text.Length == 0)
		{
			return false;
		}
		if (text == "1")
		{
			return true;
		}
		return text.Equals("true", StringComparison.OrdinalIgnoreCase) || text.Equals("yes", StringComparison.OrdinalIgnoreCase) || text.Equals("on", StringComparison.OrdinalIgnoreCase);
	}
}
