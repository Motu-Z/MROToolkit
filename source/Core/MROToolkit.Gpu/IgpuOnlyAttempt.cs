using System;
using MROToolkit.Helpers;

namespace MROToolkit.Gpu;

internal static class IgpuOnlyAttempt
{

	internal const string AnswerKey = "igpu_only_answer";

	/// <summary>试过一次之后的结论：1 = 切过去了（以后一直显示），0 = 没切过去（以后隐藏）。缺省 = 没试过。</summary>
	internal const string VerifiedKey = "igpu_route_verified";

	internal const string AttemptPendingKey = "igpu_attempt_pending";

	internal const string AnswerYes = "yes";

	internal const string AnswerNo = "no";

	internal const string AnswerUnknown = "unknown";

	internal static bool AnswerIsUncertain
	{
		get
		{
			string answer = AppConfig.GetString(AnswerKey) ?? string.Empty;
			if (string.Equals(answer, AnswerYes, StringComparison.OrdinalIgnoreCase) || string.Equals(answer, AnswerNo, StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}
			return true;
		}
	}

	/// <summary>已经试过一次并且回读到了结论（不管是成功还是失败）。</summary>
	internal static bool HasVerdict
	{
		get
		{
			return AppConfig.Get(VerifiedKey, -1) >= 0;
		}
	}

	/// <summary>试过一次并且**真的切过去了**。</summary>
	internal static bool TrySucceeded
	{
		get
		{
			return AppConfig.Get(VerifiedKey, -1) == 1;
		}
	}

	internal static void RememberAnswer(bool show)
	{
		AppConfig.Set(AnswerKey, show ? AnswerYes : AnswerNo);
	}

	/// <summary>引导里选了「不确定」、或直接关掉引导（X / Esc / 未选）。</summary>
	internal static void RememberUnknownAnswer()
	{
		AppConfig.Set(AnswerKey, AnswerUnknown);
	}

	internal static void MarkAttempt()
	{
		AppConfig.Set(AttemptPendingKey, 1);
		AppConfig.Flush();
		Logger.WriteLine("[igpu-d1] iGPU-only attempt marked pending; the real display route will be read back after this reboot");
	}

	internal static void RecordBootVerdict(int targetMode, GpuRestartVerdict verdict)
	{
		if (AppConfig.Get(AttemptPendingKey, 0) != 1)
		{
			return;
		}
		AppConfig.Set(AttemptPendingKey, 0);
		if (targetMode != 0)
		{
			AppConfig.Flush();
			Logger.WriteLine($"[igpu-d1] iGPU-only attempt superseded (pending target={targetMode}); nothing recorded");
			return;
		}
		int verified;
		switch (verdict)
		{
		case GpuRestartVerdict.Applied:
			verified = 1;
			break;
		case GpuRestartVerdict.NotApplied:
			verified = 0;
			break;
		default:

			AppConfig.Flush();
			Logger.WriteLine($"[igpu-d1] iGPU-only attempt verdict={verdict}; no conclusion, nothing recorded");
			return;
		}
		AppConfig.Set(VerifiedKey, verified);
		AppConfig.Flush();
		Logger.WriteLine($"[igpu-d1] iGPU-only attempt verdict={verdict} -> igpu_route_verified={verified} ({(verified == 1 ? "iGPU-only works on this machine; keep the button" : "iGPU-only did not take effect; stop guessing and hide the button")})");
	}
}
