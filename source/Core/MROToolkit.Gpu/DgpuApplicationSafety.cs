using System;
using System.Collections.Generic;
using System.Linq;

namespace MROToolkit.Gpu;

internal static class DgpuApplicationSafety
{
	private static readonly HashSet<string> ProtectedProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
	{
		"system", "idle", "dwm", "csrss", "winlogon", "services", "lsass", "smss", "wininit", "svchost",
		"fontdrvhost", "igfxem", "igfxhk", "igfxext", "nvcontainer", "nvdisplay.container", "nvsettings", "nvspcaps64", "nvsphelper64", "nvwmi64",
		"nvcplui", "atieclxx", "atiesrxx", "explorer", "taskhostw", "sihost", "runtimebroker", "shellexperiencehost", "searchhost", "startmenuexperiencehost",
		"textinputhost", "applicationframehost", "systemsettings", "dllhost", "conhost", "audiodg", "ctfloader", "spoolsv", "wlanext", "msdtc",
		"mrotoolkit", "l-mechrevo", "gcuservice", "gcubridge", "aistoneservice",

		// tools\dgpu-silence\Clear-DgpuOccupants.ps1:49-58 的名单补齐上面缺的几项

		// controlcenter 前缀规则一字未改 ⇒ 只会更保守，不会多杀一个进程）。
		"registry", "secure system", "memory compression", "logonui", "lockapp", "ctfmon",
		"wmiprvse", "msmpeng", "nissrv", "securityhealthservice", "securityhealthsystray",
		"nvsmartmaxcontainer"
	};

	internal static IReadOnlyList<DgpuApplication> FilterClosable(IEnumerable<DgpuApplication> applications, int currentProcessId, int currentSessionId)
	{
		return applications.Where((DgpuApplication application) => IsSafeCandidate(application, currentProcessId, currentSessionId)).ToArray();
	}

	internal static bool IsSafeCandidate(DgpuApplication application, int currentProcessId, int currentSessionId)
	{
		if (application.ProcessId > 0 && application.ProcessId != currentProcessId && application.SessionId > 0 && application.SessionId == currentSessionId && application.StartedAtUtc.HasValue && !string.IsNullOrWhiteSpace(application.ProcessName))
		{
			return !IsProtectedProcessName(application.ProcessName);
		}
		return false;
	}

	internal static bool? IsUnderSystemRoot(string imagePath)
	{
		if (string.IsNullOrWhiteSpace(imagePath))
		{
			return null;
		}
		string root = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
		if (string.IsNullOrWhiteSpace(root))
		{
			root = Environment.GetEnvironmentVariable("SystemRoot");
		}
		if (string.IsNullOrWhiteSpace(root))
		{
			return null;
		}
		string normalizedRoot = root.TrimEnd('\\', '/') + "\\";
		return imagePath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsProtectedProcessName(string processName)
	{
		if (!ProtectedProcessNames.Contains(processName))
		{
			return processName.StartsWith("controlcenter", StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}
}
