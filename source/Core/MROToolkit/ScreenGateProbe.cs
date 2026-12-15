using System;
using MROToolkit.Display;

namespace MROToolkit;

internal static class ScreenGateProbe
{

	internal const int CacheTtlMs = 60000;

	internal static void Invalidate()
	{
		lock (Sync)
		{
			_win32MaxValue = -1;
			_win32MaxAt = 0;
			_wmiBrightValue = false;
			_wmiBrightAt = 0;
		}
	}

	private static readonly object Sync = new object();

	private static long _win32MaxAt;

	private static int _win32MaxValue = -1;

	private static long _wmiBrightAt;

	private static bool _wmiBrightValue;

	internal static int Win32MaxRefreshRate()
	{
		long now = Environment.TickCount64;
		lock (Sync)
		{
			if (_win32MaxValue > 0 && now - _win32MaxAt < CacheTtlMs)
			{
				return _win32MaxValue;
			}
		}
		int num;
		try
		{
			num = ScreenNative.MeasureMaxRefreshRate(ScreenNative.FindLaptopScreen(log: false));
		}
		catch (Exception ex)
		{
			Logger.WriteLineIfChanged("screen-gate-win32-fail", "screen-gate: Win32 刷新率实测失败（按读不到处理）：" + ex.Message);
			num = -1;
		}
		lock (Sync)
		{
			// 只在测到正值时记缓存：假阴性不缓存 ⇒ 下次调用重测（详见类注释）。
			if (num > 0)
			{
				_win32MaxValue = num;
				_win32MaxAt = now;
			}
		}
		return num;
	}

	internal static bool WmiBrightnessReadable()
	{
		long now = Environment.TickCount64;
		lock (Sync)
		{
			if (_wmiBrightValue && now - _wmiBrightAt < CacheTtlMs)
			{
				return true;
			}
		}
		bool flag;
		try
		{
			flag = ScreenBrightness.TryGet(out int _);
		}
		catch (Exception ex)
		{
			Logger.WriteLineIfChanged("screen-gate-wmi-fail", "screen-gate: WMI 亮度探测失败（按读不到处理）：" + ex.Message);
			flag = false;
		}
		lock (Sync)
		{
			if (flag)
			{
				_wmiBrightValue = true;
				_wmiBrightAt = now;
			}
		}
		return flag;
	}
}
