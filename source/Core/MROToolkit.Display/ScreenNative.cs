using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MROToolkit.Display;

internal static class ScreenNative
{
	public const int ENUM_CURRENT_SETTINGS = -1;

	internal enum InternalScreenConfidence
	{
		/// <summary>没识别出内屏，或只能靠不可信的线索（含"退化为 primary"）。</summary>
		None = 0,
		/// <summary>输出技术明确是内屏：INTERNAL / DISPLAYPORT_EMBEDDED（eDP）。最可信。</summary>
		Embedded = 1,
		/// <summary>仅靠"记录的型号名唯一匹配"（老兜底：内屏不以 eDP/INTERNAL 上报的机型）。</summary>
		UniqueName = 2
	}

	private static readonly string[] GenericDisplayNames = new string[4] { "Generic PnP Monitor", "Generic Non-PnP Monitor", "通用即插即用监视器", "通用非即插即用监视器" };

	/// <summary>输出技术是否为"物理内嵌屏"（eDP / INTERNAL）。</summary>
	private static bool IsEmbeddedOutput(DisplayNative.DISPLAYCONFIG_TARGET_DEVICE_NAME device)
	{
		if (device.outputTechnology != DisplayNative.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL)
		{
			return device.outputTechnology == DisplayNative.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED;
		}
		return true;
	}

	/// <summary>记录的"内屏型号名"是否可用于兜底匹配（必须非空、非通用名）。</summary>
	private static bool IsUsableInternalDisplayName(string? name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			return false;
		}
		string text = name.Trim();
		foreach (string item in GenericDisplayNames)
		{
			if (string.Equals(text, item, StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}
		}
		return true;
	}

	private readonly struct DisplayCandidate
	{
		public DisplayCandidate(string? friendlyName, string monitorDevicePath, string technology, string? gdiDeviceName, bool embedded, bool edp)
		{
			FriendlyName = friendlyName;
			MonitorDevicePath = monitorDevicePath;
			Technology = technology;
			GdiDeviceName = gdiDeviceName;
			Embedded = embedded;
			Edp = edp;
		}

		public string? FriendlyName { get; }

		public string MonitorDevicePath { get; }

		public string Technology { get; }

		public string? GdiDeviceName { get; }

		public bool Embedded { get; }

		/// <summary>是否为 DISPLAYPORT_EMBEDDED（eDP）——外接屏物理上不可能是 eDP，识别力最强。</summary>
		public bool Edp { get; }
	}

	public static IEnumerable<DisplayNative.DISPLAYCONFIG_TARGET_DEVICE_NAME> GetAllDevices()
	{
		int displayConfigBufferSizes = DisplayNative.GetDisplayConfigBufferSizes(DisplayNative.QUERY_DEVICE_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS, out var numPathArrayElements, out var modeCount);
		if (displayConfigBufferSizes != 0)
		{
			throw new Win32Exception(displayConfigBufferSizes);
		}
		DisplayNative.DISPLAYCONFIG_PATH_INFO[] pathInfoArray = new DisplayNative.DISPLAYCONFIG_PATH_INFO[numPathArrayElements];
		DisplayNative.DISPLAYCONFIG_MODE_INFO[] modes = new DisplayNative.DISPLAYCONFIG_MODE_INFO[modeCount];
		displayConfigBufferSizes = DisplayNative.QueryDisplayConfig(DisplayNative.QUERY_DEVICE_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS, ref numPathArrayElements, pathInfoArray, ref modeCount, modes, IntPtr.Zero);
		if (displayConfigBufferSizes != 0)
		{
			throw new Win32Exception(displayConfigBufferSizes);
		}
		for (int i = 0; i < modeCount; i++)
		{
			if (modes[i].infoType == DisplayNative.DISPLAYCONFIG_MODE_INFO_TYPE.DISPLAYCONFIG_MODE_INFO_TYPE_TARGET)
			{
				DisplayNative.DISPLAYCONFIG_TARGET_DEVICE_NAME deviceName = default;
				deviceName.header.type = DisplayNative.DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
				deviceName.header.size = (uint)Marshal.SizeOf(deviceName);
				deviceName.header.adapterId = modes[i].adapterId;
				deviceName.header.id = modes[i].id;
				displayConfigBufferSizes = DisplayNative.DisplayConfigGetDeviceInfo(ref deviceName);
				if (displayConfigBufferSizes == 0)
				{
					yield return deviceName;
				}
				else
				{
					Logger.WriteLine("DisplayConfigGetDeviceInfo error: " + new Win32Exception(displayConfigBufferSizes).Message);
				}
			}
		}
	}

	public static string? FindLaptopScreen(bool log = false)
	{
		return FindLaptopScreen(out _, log);
	}

	public static string? FindLaptopScreen(out InternalScreenConfidence confidence, bool log = false)
	{
		return FindLaptopScreen(out confidence, out _, log);
	}

	/// <summary>
	/// 同 <see cref="M:FindLaptopScreen(System.String@,System.Boolean)" />，另外回传被选中屏的输出技术（仅供日志取证）。
	/// </summary>
	public static string? FindLaptopScreen(out InternalScreenConfidence confidence, out string technology, bool log = false)
	{
		confidence = InternalScreenConfidence.None;
		technology = "(none)";
		try
		{
			int displayConfigBufferSizes = DisplayNative.GetDisplayConfigBufferSizes(DisplayNative.QUERY_DEVICE_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS, out var numPathArrayElements, out var numModeInfoArrayElements);
			if (displayConfigBufferSizes != 0)
			{
				throw new Win32Exception(displayConfigBufferSizes);
			}
			DisplayNative.DISPLAYCONFIG_PATH_INFO[] array = new DisplayNative.DISPLAYCONFIG_PATH_INFO[numPathArrayElements];
			DisplayNative.DISPLAYCONFIG_MODE_INFO[] modeInfoArray = new DisplayNative.DISPLAYCONFIG_MODE_INFO[numModeInfoArrayElements];
			displayConfigBufferSizes = DisplayNative.QueryDisplayConfig(DisplayNative.QUERY_DEVICE_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS, ref numPathArrayElements, array, ref numModeInfoArrayElements, modeInfoArray, IntPtr.Zero);
			if (displayConfigBufferSizes != 0)
			{
				throw new Win32Exception(displayConfigBufferSizes);
			}
			List<DisplayCandidate> candidates = new List<DisplayCandidate>();
			DisplayNative.DISPLAYCONFIG_PATH_INFO[] array2 = array;
			for (int i = 0; i < array2.Length; i++)
			{
				DisplayNative.DISPLAYCONFIG_PATH_INFO dISPLAYCONFIG_PATH_INFO = array2[i];
				DisplayNative.DISPLAYCONFIG_TARGET_DEVICE_NAME deviceName = default;
				deviceName.header.type = DisplayNative.DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
				deviceName.header.size = (uint)Marshal.SizeOf(deviceName);
				deviceName.header.adapterId = dISPLAYCONFIG_PATH_INFO.targetInfo.adapterId;
				deviceName.header.id = dISPLAYCONFIG_PATH_INFO.targetInfo.id;
				if (DisplayNative.DisplayConfigGetDeviceInfo(ref deviceName) != 0)
				{
					continue;
				}
				DisplayNative.DISPLAYCONFIG_SOURCE_DEVICE_NAME deviceName2 = default;
				deviceName2.header.type = DisplayNative.DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
				deviceName2.header.size = (uint)Marshal.SizeOf(deviceName2);
				deviceName2.header.adapterId = dISPLAYCONFIG_PATH_INFO.sourceInfo.adapterId;
				deviceName2.header.id = dISPLAYCONFIG_PATH_INFO.sourceInfo.id;
				string? gdi = ((DisplayNative.DisplayConfigGetDeviceInfo(ref deviceName2) == 0) ? ExtractDisplay(deviceName2.viewGdiDeviceName) : null);
				candidates.Add(new DisplayCandidate(deviceName.monitorFriendlyDeviceName, deviceName.monitorDevicePath, deviceName.outputTechnology.ToString(), gdi, IsEmbeddedOutput(deviceName), deviceName.outputTechnology == DisplayNative.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED));
			}
			// ①-a 先认 eDP（DISPLAYPORT_EMBEDDED）：外接屏物理上不可能是 eDP，最可靠；

			foreach (DisplayCandidate item in candidates)
			{
				if (item.Edp)
				{
					(string? gdi2, InternalScreenConfidence level, string tech) = ResolveCandidate(item, InternalScreenConfidence.Embedded, log);
					confidence = level;
					technology = tech;
					return gdi2;
				}
			}
			foreach (DisplayCandidate item in candidates)
			{
				if (item.Embedded)
				{
					(string? gdi4, InternalScreenConfidence level3, string tech2) = ResolveCandidate(item, InternalScreenConfidence.Embedded, log);
					confidence = level3;
					technology = tech2;
					return gdi4;
				}
			}
			string? text = AppConfig.GetString("internal_display");
			if (IsUsableInternalDisplayName(text))
			{
				int num = 0;
				DisplayCandidate displayCandidate = default;
				foreach (DisplayCandidate item2 in candidates)
				{
					if (item2.FriendlyName == text)
					{
						num++;
						displayCandidate = item2;
					}
				}
				if (num == 1)
				{
					(string? gdi3, InternalScreenConfidence level2, string tech3) = ResolveCandidate(displayCandidate, InternalScreenConfidence.UniqueName, log);
					confidence = level2;
					technology = tech3;
					return gdi3;
				}
				if (num > 1)
				{
					Logger.WriteLine($"Internal display name \"{text}\" matches {num} active displays -> ambiguous, not used");
				}
			}
			if (log)
			{
				Logger.WriteLine("Internal screen off");
			}
			return null;
		}
		catch (Exception ex)
		{
			Logger.WriteLine(ex.Message);
			return null;
		}
	}

	private static (string? GdiDeviceName, InternalScreenConfidence Confidence, string Technology) ResolveCandidate(DisplayCandidate candidate, InternalScreenConfidence confidence, bool log)
	{
		string? text = candidate.GdiDeviceName;
		if (text == null)
		{
			text = Screen.PrimaryScreen?.DeviceName;
			confidence = InternalScreenConfidence.None;
			Logger.WriteLine("Internal screen source name unavailable -> primary fallback (confidence=None)");
		}
		if (log)
		{
			Logger.WriteLine(candidate.MonitorDevicePath + " " + candidate.Technology);
		}
		if (!string.IsNullOrEmpty(candidate.FriendlyName))
		{
			AppConfig.Set("internal_display", candidate.FriendlyName);
		}
		return (text, confidence, candidate.Technology);
	}

	internal static InternalScreenConfidence ResolveConfidenceFor(string? laptopScreen)
	{
		if (laptopScreen == null)
		{
			return InternalScreenConfidence.None;
		}
		try
		{
			string? text = FindLaptopScreen(out InternalScreenConfidence confidence, out _, log: false);
			if (string.Equals(text, laptopScreen, StringComparison.OrdinalIgnoreCase))
			{
				return confidence;
			}
		}
		catch
		{
		}
		return InternalScreenConfidence.None;
	}

	public static int MeasureMaxRefreshRate(string? laptopScreen)
	{
		// 认不出内屏（含内屏关闭 + 只枚举活动路径时找不到）→ 退化为"当前显示设备"，只读不写。
		if (laptopScreen == null)
		{
			Logger.WriteLineIfChanged("screen-fallback-measure", "screen metrics: 未识别到内屏 -> 退化为当前显示设备测上限（只读，不落盘）");
		}
		DisplayNative.DEVMODE lpDevMode = CreateDevmode();
		int num = -1;
		for (int i = 0; DisplayNative.EnumDisplaySettingsEx(laptopScreen, i, ref lpDevMode) != 0; i++)
		{
			if (lpDevMode.dmDisplayFrequency > num)
			{
				num = lpDevMode.dmDisplayFrequency;
			}
		}
		return num;
	}

	public static int GetMaxRefreshRate(string? laptopScreen, InternalScreenConfidence confidence)
	{
		if (laptopScreen == null)
		{
			return -1;
		}
		int num = MeasureMaxRefreshRate(laptopScreen);
		int num2 = AppConfig.Get("screen_max");
		if (num > 0 && confidence == InternalScreenConfidence.Embedded)
		{

			AppConfig.Set("screen_max", num);
			if (num2 > num)
			{
				Logger.WriteLine($"screen metrics: source=eDP measured_max={num} (旧值 screen_max={num2} 已纠正)");
			}
			else
			{
				Logger.WriteLineIfChanged("screen-max-write", $"screen metrics: source=eDP measured_max={num} -> screen_max 已落盘（旧值 {num2}）");
			}
			return num;
		}
		if (num > 0)
		{

			Logger.WriteLineIfChanged("screen-max-skip", $"screen metrics: source={confidence} measured_max={num} 未落盘（非 eDP，screen_max 保持 {num2}）");
			return (num2 > 0) ? num2 : num;
		}
		return num2;
	}

	public static int GetMaxRefreshRate(string? laptopScreen)
	{
		return GetMaxRefreshRate(laptopScreen, ResolveConfidenceFor(laptopScreen));
	}

	public static IReadOnlyList<int> GetAvailableRefreshRates(string? laptopScreen)
	{
		return GetAvailableRefreshRates(laptopScreen, allowCurrentDeviceFallback: false);
	}

	public static IReadOnlyList<int> GetAvailableRefreshRates(string? laptopScreen, bool allowCurrentDeviceFallback)
	{
		List<int> list = new List<int>();
		if (laptopScreen == null)
		{
			if (!allowCurrentDeviceFallback)
			{
				return list;
			}

			Logger.WriteLineIfChanged("hz-rates-current-device-fallback",
				"hz source: 未识别到内屏 -> 档位枚举退化为「当前显示设备」（只用于界面显示与即时切换，⛔ 不落盘）");
		}
		DisplayNative.DEVMODE current = CreateDevmode();
		if (DisplayNative.EnumDisplaySettingsEx(laptopScreen, ENUM_CURRENT_SETTINGS, ref current) == 0)
		{
			return list;
		}
		DisplayNative.DEVMODE mode = CreateDevmode();
		for (int i = 0; i < 4096; i++)
		{
			if (DisplayNative.EnumDisplaySettingsEx(laptopScreen, i, ref mode) == 0)
			{
				break;
			}
			if (mode.dmPelsWidth != current.dmPelsWidth || mode.dmPelsHeight != current.dmPelsHeight)
			{
				continue;
			}
			if (current.dmBitsPerPel != 0 && mode.dmBitsPerPel != 0 && mode.dmBitsPerPel != current.dmBitsPerPel)
			{
				continue;
			}
			if (mode.dmDisplayFrequency > 0 && !list.Contains(mode.dmDisplayFrequency))
			{
				list.Add(mode.dmDisplayFrequency);
			}
		}
		return list;
	}

	public static int GetRefreshRate(string? laptopScreen)
	{
		if (laptopScreen == null)
		{
			Logger.WriteLineIfChanged("screen-fallback-current", "screen metrics: 未识别到内屏 -> 退化为当前显示设备读当前刷新率（只读，不落盘）");
		}
		DisplayNative.DEVMODE lpDevMode = CreateDevmode();
		if (DisplayNative.EnumDisplaySettingsEx(laptopScreen, -1, ref lpDevMode) == 0)
		{
			return -1;
		}
		return lpDevMode.dmDisplayFrequency;
	}

	public static int SetRefreshRate(string? laptopScreen, int frequency = 120)
	{
		// 认不出内屏 → 作用在"当前显示设备"上（只读当前模式 + 立即切换，不写 config）。
		if (laptopScreen == null)
		{
			Logger.WriteLineIfChanged("screen-fallback-set", "screen metrics: 未识别到内屏 -> 退化为当前显示设备切换刷新率（不落盘）");
		}
		DisplayNative.DEVMODE lpDevMode = CreateDevmode();
		if (DisplayNative.EnumDisplaySettingsEx(laptopScreen, -1, ref lpDevMode) == 0)
		{
			return -1;
		}
		lpDevMode.dmDisplayFrequency = frequency;
		int num = DisplayNative.ChangeDisplaySettingsEx(laptopScreen, ref lpDevMode, IntPtr.Zero, DisplayNative.DisplaySettingsFlags.CDS_UPDATEREGISTRY, IntPtr.Zero);
		Logger.WriteLine("Screen = " + frequency + "Hz : " + ((num == 0) ? "OK" : ((object)num)));
		return num;
	}

	public static bool IsDisplayChangeSuccess(int rc)
	{
		return rc == 0 || rc == 1;
	}

	public static DisplayNative.DEVMODE CreateDevmode()
	{
		DisplayNative.DEVMODE dEVMODE = new DisplayNative.DEVMODE
		{
			dmDeviceName = new string(new char[32]),
			dmFormName = new string(new char[32])
		};
		dEVMODE.dmSize = (short)Marshal.SizeOf(dEVMODE);
		return dEVMODE;
	}

	private static string ExtractDisplay(string input)
	{
		int num = input.IndexOf('\\', 4);
		if (num == -1)
		{
			return input;
		}
		return input.Substring(0, num);
	}
}
