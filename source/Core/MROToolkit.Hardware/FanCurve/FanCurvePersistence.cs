using System;
using MROToolkit.Mode;

namespace MROToolkit.Hardware
{
	internal static class FanCurvePersistence
	{

		internal static bool IsLocalCurveMode(string modeId)
			=> modeId.StartsWith("custom", StringComparison.Ordinal)
			|| modeId.StartsWith("fw", StringComparison.Ordinal);

		internal static void PersistIfMissing(string modeId, int[]? cpuSaved, int[]? gpuSaved, int[] cpu, int[] gpu)
		{
			if (!IsLocalCurveMode(modeId) || (cpuSaved != null && gpuSaved != null))
			{
				return;
			}
			try
			{
				ModeSettings.Save(modeId, ModeSettings.Load(modeId) with
				{
					CpuFanDuty = cpuSaved ?? cpu,
					GpuFanDuty = gpuSaved ?? gpu
				});
			}
			catch (Exception ex)
			{
				Logger.WriteLine("[fan] 补写曲线存档失败（已吞掉）：" + ex.Message);
			}
		}

		/// <summary>清掉该档保存的点位（恢复默认后调用）。</summary>
		internal static void ClearDuties(string modeId)
		{
			try
			{
				ModeSettings.Save(modeId, ModeSettings.Load(modeId) with
				{
					CpuFanDuty = null,
					GpuFanDuty = null
				});
			}
			catch (Exception ex)
			{
				Logger.WriteLine("[fan] 清空曲线存档失败（已吞掉）：" + ex.Message);
			}
		}
	}
}
