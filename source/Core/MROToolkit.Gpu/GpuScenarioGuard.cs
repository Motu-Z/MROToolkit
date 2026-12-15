using System;
using System.Collections.Generic;

namespace MROToolkit.Gpu;

internal enum DisplayRouteKind
{
	/// <summary>读不到显示通路（WMI 不可用 / 没有任何适配器报分辨率）。</summary>
	Unavailable,

	/// <summary>有适配器在驱动桌面，但**没有** NVIDIA 适配器 ⇒ 混合输出、核显在驱动。</summary>
	IgpuOnly,

	DgpuExclusive,

	/// <summary>NVIDIA 与其他适配器**同时**在驱动桌面。</summary>
	Hybrid
}

internal readonly record struct DisplayAdapterSnapshot(string Name, string PnpDeviceId, int CurrentHorizontalResolution)
{
	internal bool HasActiveDisplay => CurrentHorizontalResolution > 0;

	internal bool IsNvidia
	{
		get
		{
			if (Name != null && Name.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				return true;
			}
			return PnpDeviceId != null && PnpDeviceId.IndexOf("VEN_10DE", StringComparison.OrdinalIgnoreCase) >= 0;
		}
	}
}

/// <summary>活动显示通路快照（纯数据，见 <see cref="DisplayAdapterSnapshot" />）。</summary>
internal readonly record struct DisplayRouteSnapshot(IReadOnlyList<DisplayAdapterSnapshot> Adapters)
{
	internal static DisplayRouteSnapshot Unavailable => new DisplayRouteSnapshot(null);
}

internal readonly record struct GpuScenarioVerdict(
	DisplayRouteKind RouteKind,
	bool SnapshotUnavailable,
	bool Occupied,
	bool DgpuOwnsOnlyActiveDisplay,
	bool ForceAllowed,
	bool NeedsForceConfirmation,
	string RefusalReason)
{
	internal bool Refused => RefusalReason.Length > 0;
}

internal static class GpuScenarioGuard
{

	internal const int MinimumActiveWidth = 1;

	internal static GpuScenarioVerdict Evaluate(
		DisplayRouteSnapshot display,
		bool occupancySnapshotAvailable,
		bool occupied,
		bool forceConfirmed,
		bool userOverrideDgpuOwnsDisplay)
	{
		DisplayRouteKind routeKind = ClassifyRoute(display);
		bool snapshotUnavailable = !occupancySnapshotAvailable || routeKind == DisplayRouteKind.Unavailable;
		if (routeKind == DisplayRouteKind.Unavailable)
		{
			// ① 显示通路读不到 ⇒ 不猜。占用快照单独不可用由下面 ③ 处理。
			return new GpuScenarioVerdict(routeKind, SnapshotUnavailable: true, Occupied: occupied, DgpuOwnsOnlyActiveDisplay: false, ForceAllowed: false, NeedsForceConfirmation: false, "display-route-unavailable");
		}
		bool dgpuExclusive = routeKind == DisplayRouteKind.DgpuExclusive;

		if (dgpuExclusive && !userOverrideDgpuOwnsDisplay)
		{
			return new GpuScenarioVerdict(routeKind, snapshotUnavailable, occupied, DgpuOwnsOnlyActiveDisplay: true, ForceAllowed: false, NeedsForceConfirmation: false, "dgpu-owns-only-active-display");
		}
		// ③ 占用快照读不到 ⇒ 不能保证安全（对应 DgpuSnapshotUnavailable 文案）。
		if (!occupancySnapshotAvailable)
		{
			return new GpuScenarioVerdict(routeKind, SnapshotUnavailable: true, occupied, dgpuExclusive, ForceAllowed: false, NeedsForceConfirmation: false, "occupancy-snapshot-unavailable");
		}
		if (!occupied)
		{
			return new GpuScenarioVerdict(routeKind, SnapshotUnavailable: false, Occupied: false, dgpuExclusive, ForceAllowed: false, NeedsForceConfirmation: false, "");
		}

		return new GpuScenarioVerdict(routeKind, SnapshotUnavailable: false, Occupied: true, dgpuExclusive, ForceAllowed: forceConfirmed, NeedsForceConfirmation: !forceConfirmed, "");
	}

	internal static DisplayRouteKind ClassifyRoute(DisplayRouteSnapshot display)
	{
		IReadOnlyList<DisplayAdapterSnapshot> adapters = display.Adapters;
		if (adapters == null)
		{
			return DisplayRouteKind.Unavailable;
		}
		bool nvidia = false;
		bool other = false;
		for (int i = 0; i < adapters.Count; i++)
		{
			DisplayAdapterSnapshot adapter = adapters[i];
			if (!adapter.HasActiveDisplay || adapter.CurrentHorizontalResolution < MinimumActiveWidth)
			{
				continue;
			}
			if (adapter.IsNvidia)
			{
				nvidia = true;
			}
			else
			{
				other = true;
			}
		}
		if (nvidia && other)
		{
			return DisplayRouteKind.Hybrid;
		}
		if (nvidia)
		{
			return DisplayRouteKind.DgpuExclusive;
		}
		if (other)
		{
			return DisplayRouteKind.IgpuOnly;
		}
		return DisplayRouteKind.Unavailable;
	}
}

internal readonly record struct GpuForceKillPlan(
	IReadOnlyList<DgpuApplication> SafeToKill,
	IReadOnlyList<DgpuApplication> Skipped,
	string RefusedReason,
	bool Confirmed)
{
	internal bool Refused => RefusedReason is not null;
}

internal static class DgpuForceKillPlanBuilder
{
	internal const string ReasonProtectedProcess = "protected-process";
	internal const string ReasonNotCurrentSession = "not-current-session";
	internal const string ReasonAlreadyExited = "process-already-exited";
	internal const string ReasonIsLocalProcess = "local-process";
	internal const string ReasonImagePathUnavailable = "image-path-unavailable";
	internal const string ReasonUnderSystemRoot = "under-system-root";
	internal const string ReasonNotConfirmed = "force-not-confirmed";

	internal static GpuForceKillPlan TryPlan(
		IReadOnlyList<DgpuApplication> applications,
		int currentProcessId,
		int currentSessionId,
		bool forceConfirmed,
		Func<DgpuApplication, string> readImagePath)
	{
		List<DgpuApplication> safe = new List<DgpuApplication>();
		List<DgpuApplication> skipped = new List<DgpuApplication>();
		if (!forceConfirmed)
		{
			return new GpuForceKillPlan(safe, skipped, ReasonNotConfirmed, Confirmed: false);
		}
		if (applications is null || applications.Count == 0)
		{
			return new GpuForceKillPlan(safe, skipped, null, Confirmed: true);
		}
		for (int i = 0; i < applications.Count; i++)
		{
			DgpuApplication application = applications[i];
			if (application.ProcessId == currentProcessId)
			{
				skipped.Add(application);
				continue;
			}
			if (!DgpuApplicationSafety.IsSafeCandidate(application, currentProcessId, currentSessionId))
			{
				skipped.Add(application);
				continue;
			}

			// 这样既没有"可能为 null 的局部变量"，也不会有"读失败被当成可结束"的口子。
			string imagePath;
			try
			{
				imagePath = readImagePath?.Invoke(application);
			}
			catch
			{
				imagePath = null;
			}
			if (DgpuApplicationSafety.IsUnderSystemRoot(imagePath) != false)
			{
				// true = 在 %SystemRoot% 下；null = 路径读不到 ⇒ 同样不结束。
				skipped.Add(application);
				continue;
			}
			safe.Add(application);
		}
		return new GpuForceKillPlan(safe, skipped, null, Confirmed: true);
	}

	internal static string DescribeSkipReason(DgpuApplication application, int currentProcessId, int currentSessionId, string imagePath)
	{
		if (application.ProcessId == currentProcessId)
		{
			return ReasonIsLocalProcess;
		}
		if (!DgpuApplicationSafety.IsSafeCandidate(application, currentProcessId, currentSessionId))
		{
			if (application.ProcessId <= 0 || application.SessionId <= 0 || !application.StartedAtUtc.HasValue || string.IsNullOrWhiteSpace(application.ProcessName))
			{
				return ReasonAlreadyExited;
			}
			if (application.SessionId != currentSessionId)
			{
				return ReasonNotCurrentSession;
			}
			return ReasonProtectedProcess;
		}
		bool? underSystemRoot = DgpuApplicationSafety.IsUnderSystemRoot(imagePath);
		if (underSystemRoot == true)
		{
			return ReasonUnderSystemRoot;
		}
		return ReasonImagePathUnavailable;
	}
}
