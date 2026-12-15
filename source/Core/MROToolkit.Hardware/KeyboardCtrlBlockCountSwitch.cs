using System;

namespace MROToolkit.Hardware;

internal static class KeyboardCtrlBlockCountSwitch
{

	internal const string EnvironmentVariable = "LMECHREVO_KB_BLOCKS";

	/// <summary>默认值字面量（日志与自测用）。</summary>
	internal const string OfficialValue = "official";

	internal const int OfficialBlockCount = KeyboardCtrlPayload.KeyboardColorBlocks;

	private static (int BlockCount, string Source)? _resolved;

	private static int _startupLogged;

	/// <summary>本次实际要用的段数（默认 7）。</summary>
	internal static int BlockCount => Resolve().BlockCount;

	/// <summary>该段数的来源说明（写进日志，便于真机核对到底按几段发的）。</summary>
	internal static string Source => Resolve().Source;

	/// <summary>最终生效值（首次求值后缓存）。</summary>
	internal static (int BlockCount, string Source) Resolve()
	{
		(int BlockCount, string Source)? cached = _resolved;
		if (!cached.HasValue)
		{
			cached = Resolve(ReadRaw(EnvironmentVariable, EnvironmentVariableTarget.Process), ReadRaw(EnvironmentVariable, EnvironmentVariableTarget.User));
			_resolved = cached;
		}
		return cached.Value;
	}

	internal static (int BlockCount, string Source) Resolve(string processValue, string userValue)
	{
		string processText = (processValue == null) ? string.Empty : processValue.Trim();
		string userText = (userValue == null) ? string.Empty : userValue.Trim();
		if (processText.Length == 0 && userText.Length == 0)
		{
			return (OfficialBlockCount, "official（默认：未设 " + EnvironmentVariable + "）");
		}
		string scope = (processText.Length > 0) ? "进程级" : "用户级";
		string text = (processText.Length > 0) ? processText : userText;
		if (text.Equals(OfficialValue, StringComparison.OrdinalIgnoreCase))
		{
			return (OfficialBlockCount, "official（" + EnvironmentVariable + "=" + text + "，" + scope + "）");
		}
		if (text == "1")
		{
			return (KeyboardCtrlPayload.SingleZoneExperimentalColorBlocks, "实验注入 1 段（" + EnvironmentVariable + "=" + text + "，" + scope + "；⚠️ 待真机验证，非结论）");
		}
		if (text == "7")
		{
			return (OfficialBlockCount, "显式 7 段（" + EnvironmentVariable + "=" + text + "，" + scope + "，与 official 同值）");
		}
		return (OfficialBlockCount, "official（默认：" + EnvironmentVariable + "=" + text + " 无法识别，按默认 7 段）");
	}

	/// <summary>启动时打一行状态日志（默认也打）；只写日志、不改任何状态；本进程只打一次。</summary>
	internal static void LogStartupState()
	{
		if (System.Threading.Interlocked.Exchange(ref _startupLogged, 1) != 0)
		{
			return;
		}
		(int BlockCount, string Source) resolved = Resolve();
		Logger.WriteLine($"[kbd] Keyboard/Ctrl 块数注入 = {resolved.BlockCount} 段（来源={resolved.Source}）| 默认 official=7 段（与官方实测帧逐字节一致）；置 {EnvironmentVariable}=1 可试「单分区 1 段」，⚠️ 该取舍待真机验证，不是结论");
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
}
