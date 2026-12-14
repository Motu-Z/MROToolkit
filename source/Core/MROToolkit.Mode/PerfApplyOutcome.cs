using System.Collections.Generic;
using System.Linq;

namespace MROToolkit.Mode;

public sealed record PerfApplyOutcome(string ModeId, IReadOnlyList<PerfApplyStepOutcome> Steps)
{

	public bool LazyUpgrade { get; init; }

	public bool LocalApply { get; init; }

	public bool ModeSwitched
	{
		get
		{
			if (Steps.Any((PerfApplyStepOutcome s) => IsSwitch(s.Step)))
			{
				// 声明 noVisualSync=1 的机型：档位回读不可用 ⇒ 切档步只能是"已下发·未确认"（Sent）。
				// 这种机型把 Sent 当成功，否则每次切档都被判"未切换成功"，高亮与档位记忆都不更新。
				bool switchVerifyUnavailable = MROToolkit.Hardware.DeclarationRuntime.Flag("modeSpy", "noVisualSync");
				return Steps.Where((PerfApplyStepOutcome s) => IsSwitch(s.Step)).All((PerfApplyStepOutcome s) =>
					s.Result == PerfApplyResult.Confirmed
					|| (switchVerifyUnavailable && s.Step.Kind != PerfApplyStepKind.SwitchTurboSubMode && s.Result == PerfApplyResult.Sent));
			}

			// 本地化后端没有固件槽：没有失败步骤即视为已生效（含零步骤重放）。
			return LocalApply && !AnyFailed;
		}
	}

	public bool FirmwareParametersIssued => Steps.Where((PerfApplyStepOutcome s) =>
	{
		PerfApplyStepKind kind = s.Step.Kind;
		return kind is PerfApplyStepKind.WriteFirmwareField or PerfApplyStepKind.WriteFanCurve
			or PerfApplyStepKind.ApplyGpuOverclock or PerfApplyStepKind.ApplyLinkedGpuPower;
	}).All((PerfApplyStepOutcome s) => s.Result != PerfApplyResult.Failed);

	public bool AnyFailed => Steps.Any((PerfApplyStepOutcome s) => s.Result == PerfApplyResult.Failed);

	public IReadOnlyList<PerfApplyStepOutcome> Failed => Steps.Where((PerfApplyStepOutcome s) => s.Result == PerfApplyResult.Failed).ToList();

	public IReadOnlyList<PerfApplyStepOutcome> Unverified => Steps.Where((PerfApplyStepOutcome s) => s.Result == PerfApplyResult.Sent).ToList();

	/// <summary>(b)：已下发、期限到仍读到"对不上"的步骤（文案「可能没生效」；不算失败）。</summary>
	public IReadOnlyList<PerfApplyStepOutcome> Stale => Steps.Where((PerfApplyStepOutcome s) => s.Result == PerfApplyResult.Stale).ToList();

	internal static bool IsSwitch(PerfApplyStep step)
	{
		PerfApplyStepKind kind = step.Kind;
		return kind is PerfApplyStepKind.SwitchBuiltIn or PerfApplyStepKind.SwitchFirmwareSlot or PerfApplyStepKind.SwitchTurboSubMode;
	}

	public string Describe()
	{
		if (Steps.Count != 0)
		{
			return string.Join("  ", Steps.Select((PerfApplyStepOutcome s) => s.ToString()));
		}
		return "(no steps)";
	}
}
