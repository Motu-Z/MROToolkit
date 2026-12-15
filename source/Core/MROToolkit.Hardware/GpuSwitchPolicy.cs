namespace MROToolkit.Hardware;

internal static class GpuSwitchPolicy
{
	internal static bool ShouldDeferUntilGcuConnection(bool hardwareCreated, bool gcuConnected, bool serviceAvailable)
	{
		if (hardwareCreated)
		{
			if (gcuConnected)
			{
				return !serviceAvailable;
			}
			return true;
		}
		return false;
	}

	internal static GpuSwitchPlan Resolve(int reportedMode, int targetMode, bool currentStateFresh = true)
	{

		// 反推成 0/1，该映射（ResolveCurrentMode）只服务 AUTO，已整段删除；
		// 现在直接采用上报的三档模式（0 核显 / 1 混合 / 2 独显直连）。
		if ((reportedMode == targetMode) & currentStateFresh)
		{
			return new GpuSwitchPlan(GpuSwitchRoute.NoChange, RequiresDgpuProcessPreflight: false);
		}
		if (reportedMode == 2 || targetMode == 2 || (reportedMode == 0 && targetMode != 0))
		{
			return new GpuSwitchPlan(GpuSwitchRoute.Restart, RequiresDgpuProcessPreflight: false);
		}
		if (reportedMode == 1 && targetMode == 0)
		{

			// 判断依据与核显省电行一致，不再重复传参
			return new GpuSwitchPlan(GpuSwitchRoute.Restart, RequiresDgpuProcessPreflight: false);
		}

		return new GpuSwitchPlan(GpuSwitchRoute.Restart, RequiresDgpuProcessPreflight: false);
	}
}
