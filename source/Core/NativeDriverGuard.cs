using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

internal static class NativeDriverGuard
{
	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = false)]
	private static extern nint GetModuleHandleW(string lpModuleName);

	private static readonly object _sync = new object();

	private static readonly Dictionary<string, nint> _baseline = new Dictionary<string, nint>(StringComparer.OrdinalIgnoreCase);

	/// <summary>查询模块当前加载基址；0 = 未加载/已被卸载。只走 kernel32，不进入驱动。</summary>
	internal static nint Query(string moduleName)
	{
		if (string.IsNullOrEmpty(moduleName))
		{
			return 0;
		}
		try
		{
			return GetModuleHandleW(moduleName);
		}
		catch
		{
			return 0;
		}
	}

	internal static void Remember(string moduleName, nint baseAddress)
	{
		if (string.IsNullOrEmpty(moduleName))
		{
			return;
		}
		lock (_sync)
		{
			_baseline[moduleName] = baseAddress;
		}
	}

	internal static void Forget(string moduleName)
	{
		if (string.IsNullOrEmpty(moduleName))
		{
			return;
		}
		lock (_sync)
		{
			_baseline.Remove(moduleName);
		}
	}

	internal static bool TryGetBaseline(string moduleName, out nint baseline)
	{
		baseline = 0;
		if (string.IsNullOrEmpty(moduleName))
		{
			return false;
		}
		lock (_sync)
		{
			return _baseline.TryGetValue(moduleName, out baseline);
		}
	}

	internal static bool IsStale(string moduleName, out nint current)
	{
		current = Query(moduleName);
		if (!TryGetBaseline(moduleName, out nint baseline) || baseline == 0)
		{
			return false;
		}
		return current != baseline;
	}
}
