// 同方 GCU 路由：风扇曲线的保存/应用（后端）。曲线下发、回读确认、档位记录都在这里。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MROToolkit.Mode;

namespace MROToolkit.Hardware
{
	internal static class GcuFanCurveApply
	{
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
			byte[] cpuAxis = hw.CpuCurveUpT.ToArray();
			byte[] gpuAxis = hw.GpuCurveUpT.ToArray();
			int[] cpuApply = MechrevoHw.NormalizeFanCurve(cpu, cpuAxis);
			int[] gpuApply = MechrevoHw.NormalizeFanCurve(gpu, gpuAxis);
			await hw.SetFanCurve(0, cpuApply).ConfigureAwait(false);
			await hw.SetFanCurve(1, gpuApply).ConfigureAwait(false);
			await hw.Publish("Fan/Control", new Dictionary<string, object>
			{
				["Action"] = "GET_FAN_SPEED_CURVE_SETTING"
			}).ConfigureAwait(false);
			await Task.Delay(700).ConfigureAwait(false);
			bool cpuOk = VerifyReadback(hw, true, cpuApply, out string cpuDiff);
			bool gpuOk = VerifyReadback(hw, false, gpuApply, out string gpuDiff);
			Logger.WriteLine("[fan] GCU 曲线回读：CPU=" + cpuDiff + " · GPU=" + gpuDiff);
			if (!cpuOk || !gpuOk)
			{
				string diff = cpuOk ? gpuDiff : cpuDiff;
				// 回读对不上时把两侧点位都记下来：只报“未确认”没法定位是哪个点、是判据还是真没写进去。
				Logger.WriteError("[fan] 曲线回读不一致：" + diff
					+ " · 下发 CPU=" + string.Join(",", cpu) + " GPU=" + string.Join(",", gpu)
					+ " · 回读 CPU=" + string.Join(",", hw.CpuCurveDuty) + " GPU=" + string.Join(",", hw.GpuCurveDuty)
					+ " · 回读温度 CPU=" + string.Join(",", hw.CpuCurveUpT) + " GPU=" + string.Join(",", hw.GpuCurveUpT));
				// 下发后回读对不上：不落档，界面保留用户编辑。
				return new FanCurveApplyOutcome(FanCurveApplyStatus.SaveFailed, "曲线回读未确认（" + diff + "）", PreserveDirty: true);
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

		internal static bool VerifyReadback(MechrevoHw hw, bool cpu, int[] expected, out string detail)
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
