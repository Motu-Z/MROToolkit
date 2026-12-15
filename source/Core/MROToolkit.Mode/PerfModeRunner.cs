using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MROToolkit.Mode;

public static class PerfModeRunner
{

    private const string WriteRejectedDetail = "这次没写进去，可以再点一次『应用』";
    /// <summary>写失败短句的替换源（例如后端组件缺失时给出可执行的提示）；为空则用默认短句。</summary>
    public static Func<string?>? RejectedDetailProvider { get; set; }

    private static string RejectedDetail() => RejectedDetailProvider?.Invoke() ?? WriteRejectedDetail;

	// F3：下发过程抛异常时的状态行短句（异常原文只进日志，见下方 catch）。
	private const string StepErrorDetail = "下发时报错，详见日志";

	public static async Task<PerfApplyOutcome> RunAsync(string modeId, IReadOnlyList<PerfApplyStep> steps, IPerfModeBackend backend, CancellationToken ct = default(CancellationToken))
	{
		ArgumentException.ThrowIfNullOrEmpty(modeId, "modeId");
		ArgumentNullException.ThrowIfNull(steps, "steps");
		ArgumentNullException.ThrowIfNull(backend, "backend");
		List<PerfApplyStepOutcome> outcomes = new List<PerfApplyStepOutcome>(steps.Count);
		bool previousWasFirmwareField = false;
		int stepIndex = 0;
		foreach (PerfApplyStep step in steps)
		{
			ct.ThrowIfCancellationRequested();
			if (step.Kind == PerfApplyStepKind.WriteFirmwareField)
			{

				//    若换成 WriteLineIfChanged / WriteLineThrottled 会被吞掉，这里就失去"最后一行"的定位能力。

				// 字段名与取值直接取自下发的 PerfApplyStep；index 与总步数对齐 PerfModeService 的 "steps=N" 与 PerfModeApplyPlanner 的构造顺序。
				Logger.WriteLine($"PerfModes: issuing WriteFirmwareField: {step.WireKey}={step.Value} (index {stepIndex}/{steps.Count})");
			}
			stepIndex++;
			if (previousWasFirmwareField && step.Kind == PerfApplyStepKind.WriteFirmwareField)
			{
				await backend.DelayAsync(120, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			previousWasFirmwareField = step.Kind == PerfApplyStepKind.WriteFirmwareField;
			bool flag;
			try
			{
				flag = await IssueAsync(step, backend, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception ex2)
			{

				Logger.WriteLine($"PerfModes: step {step.Kind} ({step.WireKey ?? "-"}) threw: {ex2}");
				outcomes.Add(new PerfApplyStepOutcome(step, PerfApplyResult.Failed, StepErrorDetail));
				if (IsSwitch(step))
				{
					break;
				}
				continue;
			}
			if (!flag)
			{

				outcomes.Add(new PerfApplyStepOutcome(step, PerfApplyResult.Failed, RejectedDetail()));
				if (IsSwitch(step))
				{
					break;
				}
				continue;
			}
			bool? flag2 = await backend.VerifyAsync(step, ct).ConfigureAwait(continueOnCapturedContext: false);
			PerfApplyStepOutcome item;
			if (flag2.HasValue)
			{
				item = ((flag2 != true) ? new PerfApplyStepOutcome(step, PerfApplyResult.Failed, "设下去了，但读回来对不上") : new PerfApplyStepOutcome(step, PerfApplyResult.Confirmed));
			}
			else
			{
				// F3：写成功但没法即时确认（如 OverClockingSwitch 走 ServiceEcho、GpuClockOffset 后端缺失）⇒ 未确认（Sent），不是失败。
				item = new PerfApplyStepOutcome(step, PerfApplyResult.Sent, "已下发，暂时确认不了");
			}
			outcomes.Add(item);
			if (IsSwitch(step))
			{
				if (outcomes[outcomes.Count - 1].Result == PerfApplyResult.Failed)
				{
					break;
				}
			}
		}
		return new PerfApplyOutcome(modeId, outcomes);
	}

	private static bool IsSwitch(PerfApplyStep step) => PerfApplyOutcome.IsSwitch(step);

	private static Task<bool> IssueAsync(PerfApplyStep step, IPerfModeBackend backend, CancellationToken ct)
	{
		return step.Kind switch
		{
			PerfApplyStepKind.SwitchBuiltIn => backend.SwitchBuiltInAsync((PerfModeKind)step.Number, ct),
			PerfApplyStepKind.SwitchTurboSubMode => backend.SwitchTurboSubModeAsync(step.Number == 1, ct),
			PerfApplyStepKind.SwitchFirmwareSlot => backend.SwitchFirmwareSlotAsync(step.Number, ct),
			PerfApplyStepKind.WriteFirmwareField => backend.WriteDetailFieldAsync(step.WireKey, step.Value, ct),
			PerfApplyStepKind.WriteFanCurve => backend.WriteFanCurveAsync(step.IsCpuCurve, step.Curve, ct),
			PerfApplyStepKind.ApplyLinkedGpuPower => backend.ApplyLinkedGpuPowerAsync(
				step.LinkedGpuPower.GpuWatts, step.LinkedGpuPower.DbWatts, step.LinkedGpuPower.DbOn, ct),
			PerfApplyStepKind.ApplyGpuPowerLimit => backend.ApplyGpuPowerLimitAsync(step.Number, ct),
			PerfApplyStepKind.ApplyGpuOverclock => backend.ApplyGpuOverclockAsync(step.Number == 1, step.GpuOffsets?.Core ?? 0, step.GpuOffsets?.Memory ?? 0, ct),
			PerfApplyStepKind.ApplyFanBoost => backend.SetFanBoostAsync(step.Number == 1, ct),
			PerfApplyStepKind.ApplyPowerPlan => Task.FromResult(backend.SetPowerPlan(step.Value)),
			PerfApplyStepKind.ApplyCpuBoost => Task.FromResult(backend.SetCpuBoost(step.Number,
				(step.Curve != null && step.Curve.Length > 0) ? step.Curve[0] : step.Number)),
			PerfApplyStepKind.ApplyProcessorMaxFreq => Task.FromResult(backend.SetProcessorMaxFreq(step.Number,
				(step.Curve != null && step.Curve.Length != 0) ? step.Curve[0] : step.Number)),
			PerfApplyStepKind.ApplyPowerOverlay => Task.FromResult(backend.SetPowerOverlay(step.Number)),
			_ => throw new ArgumentOutOfRangeException("step", step.Kind, "unknown apply step"),
		};
	}
}
