using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;

namespace MROToolkit.Gpu;

internal static class WmiDisplayRouteProbe
{
	/// <summary>默认超时：WMI 超时就当"读不到"（安全门取保守侧：拒绝强制）。</summary>
	internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromMilliseconds(1500L);

	internal static async System.Threading.Tasks.Task<DisplayRouteSnapshot> ProbeAsync(TimeSpan? timeout = null)
	{
		try
		{
			System.Threading.Tasks.Task<DisplayRouteSnapshot> probe = System.Threading.Tasks.Task.Run(Probe);
			System.Threading.Tasks.Task completed = await System.Threading.Tasks.Task.WhenAny(probe, System.Threading.Tasks.Task.Delay(timeout ?? DefaultTimeout)).ConfigureAwait(continueOnCapturedContext: false);
			if (!ReferenceEquals(completed, probe))
			{
				Logger.WriteLineThrottled("display-route-probe", "Display route probe timed out; treating the route as unavailable.", 60000);
				return DisplayRouteSnapshot.Unavailable;
			}
			return await probe.ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (Exception ex)
		{
			Logger.WriteLine("Display route probe failed: " + ex.Message);
			return DisplayRouteSnapshot.Unavailable;
		}
	}

	private static DisplayRouteSnapshot Probe()
	{
		List<DisplayAdapterSnapshot> adapters = new List<DisplayAdapterSnapshot>();
		try
		{
			using ManagementObjectSearcher searcher = new ManagementObjectSearcher("SELECT Name, CurrentHorizontalResolution, PNPDeviceID FROM Win32_VideoController");
			foreach (ManagementObject row in searcher.Get().Cast<ManagementObject>())
			{
				using (row)
				{
					int width = 0;
					try
					{
						object raw = row["CurrentHorizontalResolution"];
						if (raw != null && raw != DBNull.Value)
						{
							width = Convert.ToInt32(raw);
						}
					}
					catch (Exception ex)
					{
						Logger.WriteLine("Display route probe could not read a resolution: " + ex.Message);
						width = 0;
					}
					adapters.Add(new DisplayAdapterSnapshot(row["Name"]?.ToString() ?? "", row["PNPDeviceID"]?.ToString() ?? "", width));
				}
			}
		}
		catch (Exception ex2)
		{
			Logger.WriteLine("Display route probe could not enumerate adapters: " + ex2.Message);
			return DisplayRouteSnapshot.Unavailable;
		}
		return new DisplayRouteSnapshot(adapters);
	}

	internal static string Describe(DisplayRouteSnapshot snapshot)
	{
		DisplayRouteKind kind = GpuScenarioGuard.ClassifyRoute(snapshot);
		int active = snapshot.Adapters?.Count((DisplayAdapterSnapshot a) => a.HasActiveDisplay) ?? 0;
		return $"{kind}(activeAdapters={active})";
	}
}
