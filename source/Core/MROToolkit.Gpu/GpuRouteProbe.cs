using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using MROToolkit.Display;

namespace MROToolkit.Gpu;

public static class GpuRouteProbe
{
	private const int ErrorInsufficientBuffer = 122;

	private const string DisplayClassGuid = "{4d36e968-e325-11ce-bfc1-08002be10318}";

	private const uint CmGetIdListFilterPresent = 256u;

	private const uint CmGetIdListFilterClass = 512u;

	private const int CrSuccess = 0;

	private const int CrBufferSmall = 26;

	private const uint DnStarted = 8u;

	private const uint CmProbDisabled = 22u;
	private const uint CmDrpDevicePowerData = 0x1Fu;
	private const uint PowerDeviceD0 = 1u;

	internal static Func<GpuRouteReadback>? Override { get; set; }

	public static GpuRouteReadback Read()
	{
		return Override?.Invoke() ?? new GpuRouteReadback(ReadInternalPanelAdapter(), ReadDgpuPresence());
	}

	public static DgpuPresence ReadPresence()
	{
		return Override?.Invoke().Dgpu ?? ReadDgpuPresence();
	}

	internal static DgpuPresence ReadNvidiaPowerState(out bool awake)
	{
		awake = false;
		try
		{
			bool present = false;
			bool disabled = false;
			foreach (string id in PresentDisplayDeviceIds())
			{
				if (!id.StartsWith("PCI\\VEN_10DE", StringComparison.OrdinalIgnoreCase))
					continue;
				if (CM_Locate_DevNodeW(out uint node, id, 0) != 0
					|| CM_Get_DevNode_Status(out uint status, out uint problem, node, 0) != 0)
					return DgpuPresence.Unknown;
				if ((status & DnStarted) == 0 && problem == CmProbDisabled)
				{
					disabled = true;
					continue;
				}

				// CM_POWER_DATA begins with its size and most recent DEVICE_POWER_STATE.
				byte[] powerData = new byte[64];
				uint size = (uint)powerData.Length;
				if ((status & DnStarted) == 0
					|| CM_Get_DevNode_Registry_PropertyW(node, CmDrpDevicePowerData, IntPtr.Zero, powerData, ref size, 0) != CrSuccess
					|| size < 8 || BitConverter.ToUInt32(powerData, 4) != PowerDeviceD0)
					return DgpuPresence.Present;
				present = true;
			}
			awake = present;
			return present ? DgpuPresence.Present : disabled ? DgpuPresence.Disabled : DgpuPresence.Absent;
		}
		catch (Exception ex)
		{
			Logger.WriteLineThrottled("gpu-power-state", "GPU 电源状态读取失败：" + ex.Message, 60000);
			return DgpuPresence.Unknown;
		}
	}

	internal static string? ReadIntegratedAdapterCounterPrefix()
	{
		const DisplayNative.QUERY_DEVICE_CONFIG_FLAGS flags = DisplayNative.QUERY_DEVICE_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS;
		if (DisplayNative.GetDisplayConfigBufferSizes(flags, out uint pathCount, out uint modeCount) != 0)
			return null;
		var paths = new DisplayNative.DISPLAYCONFIG_PATH_INFO[pathCount];
		var modes = new DisplayNative.DISPLAYCONFIG_MODE_INFO[modeCount];
		if (DisplayNative.QueryDisplayConfig(flags, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0)
			return null;

		for (int i = 0; i < pathCount; i++)
		{
			DisplayNative.LUID id = paths[i].targetInfo.adapterId;
			var adapter = new DisplayNative.DISPLAYCONFIG_ADAPTER_NAME
			{
				header = new DisplayNative.DISPLAYCONFIG_DEVICE_INFO_HEADER
				{
					type = DisplayNative.DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_ADAPTER_NAME,
					size = (uint)Marshal.SizeOf<DisplayNative.DISPLAYCONFIG_ADAPTER_NAME>(),
					adapterId = id
				}
			};
			if (DisplayNative.DisplayConfigGetDeviceInfo(ref adapter) == 0
				&& GpuRouteInference.ClassifyAdapterPath(adapter.adapterDevicePath) == PanelAdapterKind.Integrated)
			{
				return $"_luid_0x{(uint)id.HighPart:x8}_0x{id.LowPart:x8}_";
			}
		}
		return null;
	}

	private static PanelAdapterKind ReadInternalPanelAdapter()
	{
		try
		{
			for (int i = 0; i < 3; i++)
			{
				if (DisplayNative.GetDisplayConfigBufferSizes(DisplayNative.QUERY_DEVICE_CONFIG_FLAGS.QDC_ALL_PATHS, out var numPathArrayElements, out var numModeInfoArrayElements) != 0)
				{
					return PanelAdapterKind.Unknown;
				}
				DisplayNative.DISPLAYCONFIG_PATH_INFO[] array = new DisplayNative.DISPLAYCONFIG_PATH_INFO[numPathArrayElements];
				DisplayNative.DISPLAYCONFIG_MODE_INFO[] modeInfoArray = new DisplayNative.DISPLAYCONFIG_MODE_INFO[numModeInfoArrayElements];
				switch (DisplayNative.QueryDisplayConfig(DisplayNative.QUERY_DEVICE_CONFIG_FLAGS.QDC_ALL_PATHS, ref numPathArrayElements, array, ref numModeInfoArrayElements, modeInfoArray, IntPtr.Zero))
				{
				default:
					return PanelAdapterKind.Unknown;
				case 0:
				{
					PanelAdapterKind panelAdapterKind = PanelAdapterKind.Unknown;
					HashSet<(uint, int, uint)> hashSet = new HashSet<(uint, int, uint)>();
					for (int j = 0; j < numPathArrayElements; j++)
					{
						DisplayNative.DISPLAYCONFIG_PATH_TARGET_INFO targetInfo = array[j].targetInfo;
						if (!targetInfo.targetAvailable || !GpuRouteInference.IsInternalOutput(targetInfo.outputTechnology) || !hashSet.Add((targetInfo.adapterId.LowPart, targetInfo.adapterId.HighPart, targetInfo.id)))
						{
							continue;
						}
						DisplayNative.DISPLAYCONFIG_ADAPTER_NAME adapterName = new DisplayNative.DISPLAYCONFIG_ADAPTER_NAME
						{
							header = 
							{
								type = DisplayNative.DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_ADAPTER_NAME,
								size = (uint)Marshal.SizeOf<DisplayNative.DISPLAYCONFIG_ADAPTER_NAME>(),
								adapterId = targetInfo.adapterId,
								id = 0u
							}
						};
						if (DisplayNative.DisplayConfigGetDeviceInfo(ref adapterName) != 0)
						{
							continue;
						}
						PanelAdapterKind panelAdapterKind2 = GpuRouteInference.ClassifyAdapterPath(adapterName.adapterDevicePath);
						if (panelAdapterKind2 != PanelAdapterKind.Unknown)
						{
							if (panelAdapterKind == PanelAdapterKind.Unknown)
							{
								panelAdapterKind = panelAdapterKind2;
							}
							else if (panelAdapterKind != panelAdapterKind2)
							{
								return PanelAdapterKind.Unknown;
							}
						}
					}
					return panelAdapterKind;
				}
				case 122:
					break;
				}
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLineThrottled("gpu-route-ccd", "GPU route: internal panel query failed: " + ex.Message, 60000);
		}
		return PanelAdapterKind.Unknown;
	}

	private static DgpuPresence ReadDgpuPresence()
	{
		try
		{
			string[] array = (from id in PresentDisplayDeviceIds()
				where id.StartsWith("PCI\\VEN_10DE", StringComparison.OrdinalIgnoreCase)
				select id).ToArray();
			if (array.Length == 0)
			{
				return DgpuPresence.Absent;
			}
			bool flag = false;
			bool flag2 = false;
			bool flag3 = false;
			string[] array2 = array;
			foreach (string deviceId in array2)
			{
				uint status;
				uint problemNumber;
				if (CM_Locate_DevNodeW(out var devInst, deviceId, 0u) != 0)
				{
					flag3 = true;
				}
				else if (CM_Get_DevNode_Status(out status, out problemNumber, devInst, 0u) != 0)
				{
					flag3 = true;
				}
				else if ((status & 8) != 0)
				{
					flag = true;
				}
				else if (problemNumber == 22)
				{
					flag2 = true;
				}
				else
				{
					flag3 = true;
				}
			}
			if (flag)
			{
				return DgpuPresence.Present;
			}
			if (flag2 && !flag3)
			{
				return DgpuPresence.Disabled;
			}
			return DgpuPresence.Unknown;
		}
		catch (Exception ex)
		{
			Logger.WriteLineThrottled("gpu-route-cfgmgr", "GPU route: device presence query failed: " + ex.Message, 60000);
			return DgpuPresence.Unknown;
		}
	}

	private static string[] PresentDisplayDeviceIds()
	{
		for (int i = 0; i < 3; i++)
		{
			if (CM_Get_Device_ID_List_SizeW(out var length, "{4d36e968-e325-11ce-bfc1-08002be10318}", 768u) != 0)
			{
				throw new Win32Exception("CM_Get_Device_ID_List_Size failed");
			}
			if (length <= 1)
			{
				return Array.Empty<string>();
			}
			char[] array = new char[length];
			int num = CM_Get_Device_ID_ListW("{4d36e968-e325-11ce-bfc1-08002be10318}", array, length, 768u);
			switch (num)
			{
			case 0:
				return new string(array).Split('\0', StringSplitOptions.RemoveEmptyEntries);
			case 26:
				continue;
			}
			throw new Win32Exception($"CM_Get_Device_ID_List failed: 0x{num:X}");
		}
		throw new Win32Exception("CM_Get_Device_ID_List kept growing");
	}

	[DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
	private static extern int CM_Get_Device_ID_List_SizeW(out uint length, string? filter, uint flags);

	[DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
	private static extern int CM_Get_Device_ID_ListW(string? filter, [Out] char[] buffer, uint bufferLength, uint flags);

	[DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
	private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

	[DllImport("cfgmgr32.dll")]
	private static extern int CM_Get_DevNode_Status(out uint status, out uint problemNumber, uint devInst, uint flags);

	[DllImport("cfgmgr32.dll", ExactSpelling = true)]
	private static extern int CM_Get_DevNode_Registry_PropertyW(uint devInst, uint property, IntPtr registryDataType,
		[Out] byte[] buffer, ref uint length, uint flags);
}
