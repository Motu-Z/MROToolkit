// 同方 GCU 路由：风扇曲线的保存/应用（后端）。曲线下发、回读确认、档位记录都在这里。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MROToolkit.Mode;

namespace MROToolkit.Hardware
{
	internal static class GcuFanCurveApply
	{
		private static readonly SemaphoreSlim ApplyGate = new SemaphoreSlim(1);
		private const string Writer = "同方 GCU 曲线";

		private readonly record struct Target(string Name, int Mode, int Profile, int Epoch)
		{
			internal static Target Capture(MechrevoHw hw) => new Target(
				hw.TableName.Length > 0 ? hw.TableName : hw.CurveName,
				hw.OperatingMode, hw.CustomProfileIndex, hw.GcuConnectionEpoch);

			internal bool IsCurrent(MechrevoHw hw) => Name.Length > 0 && hw.IsGcuConnected && this == Capture(hw);
		}

		internal static async Task<FanCurveApplyOutcome> SaveAsync(MechrevoHw? hw, string modeId,
			int[] cpu, int[] gpu, bool push, byte[]? cpuTemps = null, byte[]? gpuTemps = null)
		{
			if (hw == null)
			{
				return new FanCurveApplyOutcome(FanCurveApplyStatus.SaveFailed, "硬件不可用");
			}
			if (!push)
			{
				PerfModeService.Instance?.RecordFanCurves(modeId, cpu, gpu);
				PerfModeService.Instance?.RecordFanCurveEnabled(modeId, false);
				PersistCurveSettings(modeId, cpu, gpu, cpuTemps, gpuTemps, enabled: false);
				return new FanCurveApplyOutcome(FanCurveApplyStatus.SavedNotPushed);
			}
			Target target = Target.Capture(hw);
			await ApplyGate.WaitAsync().ConfigureAwait(false);
			try
			{
				int[] cpuApply = MechrevoHw.NormalizeFanCurve(cpu, hw.CpuCurveUpT);
				int[] gpuApply = MechrevoHw.NormalizeFanCurve(gpu, hw.GpuCurveUpT);
				FanCurveOutcome result = await ApplyLockedAsync(hw, target, cpuApply, gpuApply, CancellationToken.None).ConfigureAwait(false);
				if (!result.Applied)
				{
					return new FanCurveApplyOutcome(FanCurveApplyStatus.SaveFailed, result.Detail, PreserveDirty: true);
				}
				if (modeId.StartsWith("fw", StringComparison.Ordinal)
					|| modeId.StartsWith("custom", StringComparison.Ordinal))
				{
					PersistCurveSettings(modeId, cpuApply, gpuApply, hw.CpuCurveUpT.ToArray(), hw.GpuCurveUpT.ToArray(), enabled: true);
				}
				else
				{
					PerfModeService.Instance?.RecordFanCurves(modeId, cpuApply, gpuApply);
					PerfModeService.Instance?.RecordFanCurveEnabled(modeId, true);
					PersistCurveSettings(modeId, cpuApply, gpuApply, hw.CpuCurveUpT.ToArray(), hw.GpuCurveUpT.ToArray(), enabled: true);
				}
				return new FanCurveApplyOutcome(FanCurveApplyStatus.Applied);
			}
			finally
			{
				ApplyGate.Release();
			}
		}

		internal static async Task<FanCurveOutcome> ApplyAsync(MechrevoHw hw, int[]? cpu, int[]? gpu, CancellationToken ct)
		{
			Target target = Target.Capture(hw);
			await ApplyGate.WaitAsync(ct).ConfigureAwait(false);
			try
			{
				return await ApplyLockedAsync(hw, target,
					cpu == null ? null : MechrevoHw.NormalizeFanCurve(cpu, hw.CpuCurveUpT),
					gpu == null ? null : MechrevoHw.NormalizeFanCurve(gpu, hw.GpuCurveUpT), ct).ConfigureAwait(false);
			}
			finally
			{
				ApplyGate.Release();
			}
		}

		private static async Task<FanCurveOutcome> ApplyLockedAsync(MechrevoHw hw, Target target, int[]? cpu, int[]? gpu, CancellationToken ct)
		{
			static FanCurveOutcome TargetChanged() => new FanCurveOutcome(false, Writer, "曲线档位或 GCU 连接已变化，无法确认");
			if (!target.IsCurrent(hw)) return TargetChanged();

			ct.ThrowIfCancellationRequested();
			if (cpu != null) await hw.PublishFanCurveAsync(0, cpu, target.Name).ConfigureAwait(false);
			ct.ThrowIfCancellationRequested();
			if (!target.IsCurrent(hw)) return TargetChanged();
			if (gpu != null) await hw.PublishFanCurveAsync(1, gpu, target.Name).ConfigureAwait(false);
			ct.ThrowIfCancellationRequested();
			if (!target.IsCurrent(hw)) return TargetChanged();
			long before = hw.FanTableVersion;
			await hw.Publish("Fan/Control", new Dictionary<string, object>
			{
				["Action"] = "GET_FAN_SPEED_CURVE_SETTING"
			}).ConfigureAwait(false);

			string detail = "尚未收到目标曲线表的新回报";
			bool verified = false;
			long deadline = Environment.TickCount64 + 3000;
			do
			{
				ct.ThrowIfCancellationRequested();
				if (!target.IsCurrent(hw)) return TargetChanged();
				long version = hw.FanTableVersion;
				if (version > before && hw.CurveName == target.Name)
				{
					string cpuDetail = "跳过";
					string gpuDetail = "跳过";
					bool cpuOk = cpu == null || VerifyReadback(hw, true, cpu, out cpuDetail);
					bool gpuOk = gpu == null || VerifyReadback(hw, false, gpu, out gpuDetail);
					detail = $"CPU {cpuDetail}；GPU {gpuDetail}";
					if (!target.IsCurrent(hw)) return TargetChanged();
					verified = cpuOk && gpuOk && hw.CurveName == target.Name && version == hw.FanTableVersion;
					if (verified) break;
				}
				await Task.Delay(250, ct).ConfigureAwait(false);
			} while (Environment.TickCount64 < deadline);

			Logger.WriteLine($"[fan] GCU 曲线回读 [{target.Name}]：{detail} · 下发 CPU={string.Join(",", cpu ?? [])} GPU={string.Join(",", gpu ?? [])}");
			return new FanCurveOutcome(verified, Writer,
				verified ? $"曲线已下发并回读确认（{detail}）" : $"曲线回读未确认（{detail}）");
		}

		private static void PersistCurveSettings(string modeId, int[] cpu, int[] gpu,
			byte[]? cpuTemps, byte[]? gpuTemps, bool enabled)
		{
			PerfModeSettings current = PerfModeStore.LoadSettings(modeId);
			PerfModeStore.SaveSettings(modeId, current with
			{
				CpuFanDuty = cpu,
				GpuFanDuty = gpu,
				CpuCurveTemps = cpuTemps ?? current.CpuCurveTemps,
				GpuCurveTemps = gpuTemps ?? current.GpuCurveTemps,
				FanCurveOn = enabled
			});
		}

		private static bool VerifyReadback(MechrevoHw hw, bool cpu, int[] expected, out string detail)
		{
			if (GcuFanCurveEcReadback.TryVerify(cpu, expected, out bool matches, out detail))
				return matches;

			string ecDetail = detail;
			byte[] temps = cpu ? hw.CpuCurveUpT : hw.GpuCurveUpT;
			byte[] actual = cpu ? hw.CpuCurveDuty : hw.GpuCurveDuty;
			int slots = cpu ? 16 : FanCurve.FanCurveDefaults.GpuCurveSlotCount;
			int valid = 1;
			while (valid < slots && temps[valid] is > 0 and <= 120)
				valid++;
			if (valid < 2)
			{
				detail = ecDetail + "，MQTT 未返回有效温度轴";
				return false;
			}
			for (int i = 0; i < valid; i++)
			{
				if (actual[i] != expected[i])
				{
					detail = $"{ecDetail}，MQTT 第 {i + 1} 槽期望 {expected[i]}%，回读 {actual[i]}%";
					return false;
				}
			}
			detail = $"{ecDetail}，MQTT {valid} 个有效槽位占空比一致";
			return true;
		}
	}
}
