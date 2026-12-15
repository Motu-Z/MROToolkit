using System;
using System.Collections.Generic;
using System.Windows.Forms;
using MROToolkit.Hardware;
using MROToolkit.Helpers;
using MROToolkit.Properties;
using Microsoft.Win32;

namespace MROToolkit.Display;

public static class ScreenControl
{
	public const int MAX_REFRESH = 1000;

	public static long LastApplyTick;

	public static int MIN_RATE = AppConfig.Get("min_rate", 60);

	public static int MAX_RATE = AppConfig.Get("max_rate");

	public static int GetMaxRate(string? laptopScreen)
	{
		if (MAX_RATE > 0)
		{
			return MAX_RATE;
		}
		return ScreenNative.GetMaxRefreshRate(laptopScreen);
	}

	public static bool AutoScreen(bool force = false)
	{
		if (force || AppConfig.Is("screen_auto"))
		{
			if (SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online)
			{
				return SetScreen(1000);
			}
			return SetScreen(MIN_RATE);
		}
		return SetScreen();
	}

	public static void SetAutoRefresh(int auto)
	{
		AppConfig.Set("screen_auto", auto);
		if (auto == 0)
		{
			SetAsusRefreshFlag(0);
		}
	}

	public static void SetAsusRefreshFlag(int value)
	{
		if (!ProcessHelper.IsUserAdministrator())
		{
			return;
		}
		try
		{
			using RegistryKey registryKey = Registry.LocalMachine.OpenSubKey("SOFTWARE\\WOW6432Node\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\{8714A8D1-0F08-4681-9DF6-A8C4607A58B4}", writable: true);
			registryKey.SetValue("RefreshFlag", value, RegistryValueKind.DWord);
		}
		catch (Exception ex)
		{
			Logger.WriteLine("Failed to set RefreshFlag: " + ex.Message);
		}
	}

	public static bool SetScreen(int frequency = -1)
	{
		string laptopScreen = ScreenNative.FindLaptopScreen(log: true);
		int refreshRate = ScreenNative.GetRefreshRate(laptopScreen);
		if (refreshRate < 0)
		{
			return false;
		}
		if (frequency >= 1000)
		{
			frequency = GetMaxRate(laptopScreen);
		}
		bool ok = true;
		if (frequency > 0 && frequency != refreshRate)
		{
			int rc = ScreenNative.SetRefreshRate(laptopScreen, frequency);
			ok = ScreenNative.IsDisplayChangeSuccess(rc);

			LastApplyTick = Environment.TickCount64;
		}
		InitScreen();
		return ok;
	}

	internal static bool ReconcileScreenMetrics(string reason)
	{
		try
		{
			string? laptopScreen = ScreenNative.FindLaptopScreen(out ScreenNative.InternalScreenConfidence confidence, out string technology, log: false);
			int num = AppConfig.Get("screen_max");
			int num2 = AppConfig.Get("max_frequency");
			int num3 = AppConfig.Get("frequency");
			if (laptopScreen == null || confidence != ScreenNative.InternalScreenConfidence.Embedded)
			{
				Logger.WriteLineIfChanged("screen-metrics-unconfirmed:" + reason, $"screen metrics: source={confidence} tech={technology} 无法确认 eDP 内屏 -> 保持 config 原值不纠正（screen_max={num} max_frequency={num2} frequency={num3}）");
				return false;
			}
			int num4 = ScreenNative.MeasureMaxRefreshRate(laptopScreen);
			int refreshRate = ScreenNative.GetRefreshRate(laptopScreen);
			if (num4 <= 0)
			{
				Logger.WriteLineIfChanged("screen-metrics-nomeasure:" + reason, $"screen metrics: source=eDP 实测档位为空 -> 保持 config 原值不纠正（screen_max={num} max_frequency={num2} frequency={num3}）");
				return false;
			}
			List<string> list = new List<string>();
			if (num > num4)
			{
				AppConfig.Set("screen_max", num4);
				list.Add($"screen_max={num}->{num4}");
			}
			if (num2 > num4)
			{
				AppConfig.Set("max_frequency", num4);
				list.Add($"max_frequency={num2}->{num4}");
			}
			if (num3 > num4 && refreshRate > 0)
			{
				AppConfig.Set("frequency", refreshRate);
				list.Add($"frequency={num3}->{refreshRate}");
			}
			if (list.Count > 0)
			{
				Logger.WriteLine($"screen metrics: source=eDP measured_max={num4} real={refreshRate} (旧值 {string.Join(", ", list)} 已纠正, 触发={reason})");
				return true;
			}
			Logger.WriteLineIfChanged("screen-metrics-ok:" + reason, $"screen metrics: source=eDP measured_max={num4} real={refreshRate} 无脏值（screen_max={num} max_frequency={num2} frequency={num3}）");
			return false;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("screen metrics: 核对失败 " + ex.Message);
			return false;
		}
	}

	public static void InitScreen()
	{

		string laptopScreen = ScreenNative.FindLaptopScreen(out ScreenNative.InternalScreenConfidence screenConfidence, out _, log: false);
		bool flag = screenConfidence == ScreenNative.InternalScreenConfidence.Embedded;
		// 先核对已落盘的旧值（纠正"双屏同开一次"留下的脏值），再做下面的写入。
		ReconcileScreenMetrics("InitScreen");
		int frequency = ScreenNative.GetRefreshRate(laptopScreen);
		int maxFrequency = GetMaxRate(laptopScreen);
		if (flag && maxFrequency > 0)
		{
			AppConfig.Set("max_frequency", maxFrequency);
		}
		else
		{
			if (maxFrequency > 0)
			{
				Logger.WriteLineIfChanged("screen-metrics-skip", $"screen metrics: source={screenConfidence} measured={maxFrequency} 未落盘（非 eDP，max_frequency 保持 {AppConfig.Get("max_frequency")}）");
			}
			else
			{
				maxFrequency = AppConfig.Get("max_frequency");
			}
		}
		bool screenEnabled = frequency >= 0;

		if (flag && frequency >= 0)
		{
			AppConfig.Set("frequency", frequency);
		}
		else if (frequency >= 0)
		{
			Logger.WriteLineIfChanged("screen-metrics-skip-frequency", $"screen metrics: source={screenConfidence} measured={frequency} 未落盘（非 eDP，frequency 保持 {AppConfig.Get("frequency")}）");
		}

		Logger.WriteLine($"InitScreen -> screen={laptopScreen ?? "(null)"} confidence={screenConfidence} freq={frequency} maxFreq={maxFrequency} screenEnabled={screenEnabled} MIN_RATE={MIN_RATE} MAX_RATE={MAX_RATE} cfgMaxFreq={AppConfig.Get("max_frequency")}");
	}
}
