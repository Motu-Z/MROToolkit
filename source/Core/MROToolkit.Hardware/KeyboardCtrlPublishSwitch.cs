using System;
using System.Threading;

namespace MROToolkit.Hardware;

internal static class KeyboardCtrlPublishSwitch
{

	internal const string EnvironmentVariable = "LMECHREVO_KB_CTRL";

	/// <summary>等价的 config.json 键名（值为 1 视为打开）。</summary>
	internal const string ConfigKey = "实验_kb_ctrl";

	internal const bool DefaultEnabled = false;

	private static bool? _enabled;

	private static int _startupLogged;

	private static int _autoEnabledLogged;

	internal static bool Enabled
	{
		get
		{
			if (_enabled == true)
			{
				return true;
			}
			bool flag = Read();
			bool auto = false;
			bool enabled = flag || (auto = IsMachineAutoEnabled());
			if (enabled)
			{
				_enabled = true;
				if (auto && !flag && Interlocked.Exchange(ref _autoEnabledLogged, 1) == 0)
				{
					Logger.WriteError("[kbd] 无界键盘：自动启用 Keyboard/Ctrl 全字段链路（默认 OFF 只对非无界机型）");
				}
			}
			return enabled;
		}
	}

	/// <summary>
	/// 启动时打一行状态日志（默认 OFF 也打），只写日志、不改任何状态；本进程只打一次。
	/// 关闭时这行只是"ON/OFF"不同，不含任何下发。
	/// </summary>
	internal static void LogStartupState()
	{
		if (System.Threading.Interlocked.Exchange(ref _startupLogged, 1) != 0)
		{
			return;
		}
		string processValue = ReadRaw(EnvironmentVariable, EnvironmentVariableTarget.Process);
		string userValue = ReadRaw(EnvironmentVariable, EnvironmentVariableTarget.User);
		Logger.WriteLine($"[kbd] Keyboard/Ctrl 下发开关 = {(Enabled ? "ON" : "OFF")}（默认 OFF）| {EnvironmentVariable}: process={(processValue.Length == 0 ? "(unset)" : processValue)} user={(userValue.Length == 0 ? "(unset)" : userValue)} | config {ConfigKey}={AppConfig.Get(ConfigKey, 0)} | {(Enabled ? "键盘灯 SetEffectALL/SetPower/SetLightingLevel 将直接发往 Keyboard/Ctrl" : "不发任何 Keyboard/Ctrl 帧，行为与改前逐字一致")}");
	}

	private static bool IsMachineAutoEnabled()
	{
		try
		{
			return Program.hw != null && Program.hw.WujieSmuApu;
		}
		catch
		{
			return false;
		}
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
			return DefaultEnabled;
		}
		if (text == "1")
		{
			return true;
		}
		return text.Equals("true", StringComparison.OrdinalIgnoreCase) || text.Equals("yes", StringComparison.OrdinalIgnoreCase) || text.Equals("on", StringComparison.OrdinalIgnoreCase);
	}
}
