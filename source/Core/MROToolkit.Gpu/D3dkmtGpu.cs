using System;
using System.Runtime.InteropServices;

namespace MROToolkit.Gpu;

/// <summary>
/// D3DKMT 适配器性能数据（只读）。和 Windows 任务管理器同源：
/// 温度、风扇转速、功耗占 TDP 百分比、显存频率。
/// </summary>
internal static class D3dkmtGpu
{
	// KMTQUERYADAPTERINFOTYPE 的枚举值（d3dkmthk.h）。
	private const int KmtQueryDeviceIds = 31;

	private const int KmtQueryAdapterPerfData = 62;

	private const int VendorNvidia = 0x10DE;

	internal readonly record struct Reading(
		int VendorId,
		int TemperatureDeciCelsius,
		int FanRpm,
		int PowerTenthsPercent,
		ulong MemoryFrequencyHz,
		ulong MaxMemoryFrequencyHz);

	[StructLayout(LayoutKind.Sequential)]
	private struct Luid
	{
		public uint LowPart;

		public int HighPart;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct D3DKMT_ADAPTERINFO
	{
		public uint hAdapter;

		public Luid AdapterLuid;

		public uint NumOfSources;

		public int bPrecisePresentRegionsPreferred;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct D3DKMT_ENUMADAPTERS2
	{
		public uint NumAdapters;

		public IntPtr pAdapters;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct D3DKMT_QUERYADAPTERINFO
	{
		public uint hAdapter;

		public int Type;

		public IntPtr pPrivateDriverData;

		public uint PrivateDriverDataSize;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct D3DKMT_ADAPTER_PERFDATA
	{
		public uint PhysicalAdapterIndex;

		public ulong MemoryFrequency;

		public ulong MaxMemoryFrequency;

		public ulong MaxMemoryFrequencyOC;

		public ulong MemoryBandwidth;

		public ulong PCIEBandwidth;

		public uint FanRPM;

		public uint Power;

		public uint Temperature;

		public byte PowerStateOverride;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct D3DKMT_DEVICE_IDS
	{
		public uint VendorID;

		public uint DeviceID;

		public uint SubVendorID;

		public uint SubSystemID;

		public uint RevisionID;

		public uint BusType;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct D3DKMT_QUERY_DEVICE_IDS
	{
		public uint PhysicalAdapterIndex;

		public D3DKMT_DEVICE_IDS DeviceIds;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct D3DKMT_CLOSEADAPTER
	{
		public uint hAdapter;
	}

	[DllImport("gdi32.dll")]
	private static extern int D3DKMTEnumAdapters2(ref D3DKMT_ENUMADAPTERS2 pEnumAdapters);

	[DllImport("gdi32.dll")]
	private static extern int D3DKMTQueryAdapterInfo(ref D3DKMT_QUERYADAPTERINFO pData);

	[DllImport("gdi32.dll")]
	private static extern int D3DKMTCloseAdapter(ref D3DKMT_CLOSEADAPTER pData);

	/// <summary>读一块 NVIDIA 适配器的 D3DKMT 性能数据；没有 NVIDIA 适配器或查询失败返回 false。</summary>
	internal static bool TryReadNvidia(out Reading reading)
	{
		reading = default;
		try
		{
			D3DKMT_ENUMADAPTERS2 enumAdapters = default;
			if (D3DKMTEnumAdapters2(ref enumAdapters) != 0 || enumAdapters.NumAdapters == 0)
			{
				return false;
			}
			int count = (int)enumAdapters.NumAdapters;
			int infoSize = Marshal.SizeOf<D3DKMT_ADAPTERINFO>();
			IntPtr list = Marshal.AllocHGlobal(infoSize * count);
			try
			{
				enumAdapters.pAdapters = list;
				if (D3DKMTEnumAdapters2(ref enumAdapters) != 0)
				{
					return false;
				}
				for (int i = 0; i < (int)enumAdapters.NumAdapters; i++)
				{
					D3DKMT_ADAPTERINFO info = Marshal.PtrToStructure<D3DKMT_ADAPTERINFO>(list + i * infoSize);
					D3DKMT_CLOSEADAPTER close = new() { hAdapter = info.hAdapter };
					try
					{
						if (!TryQuery(hAdapter: info.hAdapter, KmtQueryDeviceIds, out D3DKMT_QUERY_DEVICE_IDS ids)
							|| (int)ids.DeviceIds.VendorID != VendorNvidia)
						{
							continue;
						}
						if (TryQuery(info.hAdapter, KmtQueryAdapterPerfData, out D3DKMT_ADAPTER_PERFDATA perf))
						{
							reading = new Reading(
								(int)ids.DeviceIds.VendorID,
								(int)perf.Temperature,
								(int)perf.FanRPM,
								(int)perf.Power,
								perf.MemoryFrequency,
								perf.MaxMemoryFrequency);
							return true;
						}
					}
					finally
					{
						D3DKMTCloseAdapter(ref close);
					}
				}
			}
			finally
			{
				Marshal.FreeHGlobal(list);
			}
		}
		catch
		{
		}
		return false;
	}

	/// <summary>NVIDIA 显存频率（MHz）。读不到返回 0。</summary>
	internal static int TryReadNvidiaMemoryClockMhz()
	{
		if (!TryReadNvidia(out Reading reading))
		{
			return 0;
		}
		return HzToMhz(reading.MemoryFrequencyHz);
	}

	/// <summary>显存频率（MHz）。无效读数为 0。</summary>
	internal static int MemoryClockMhz(in Reading reading)
	{
		return HzToMhz(reading.MemoryFrequencyHz);
	}

	/// <summary>温度（℃）。无效读数为 0。</summary>
	internal static int TemperatureCelsius(in Reading reading)
	{
		return reading.TemperatureDeciCelsius > 0
			? (int)Math.Round(reading.TemperatureDeciCelsius / 10.0) : 0;
	}

	/// <summary>诊断用：把 D3DKMT 读到的值拼成一行。</summary>
	internal static string Describe()
	{
		if (!TryReadNvidia(out Reading reading))
		{
			return "D3DKMT 显卡性能数据（只读）: 读取不到";
		}
		return "D3DKMT 显卡性能数据（只读）: 温度=" + (reading.TemperatureDeciCelsius / 10.0).ToString("F1")
			+ "℃ · 风扇=" + reading.FanRpm + "rpm · 功耗=" + (reading.PowerTenthsPercent / 10.0).ToString("F1")
			+ "% TDP · 显存频率=" + HzToMhz(reading.MemoryFrequencyHz) + "MHz"
			+ " · 最高显存频率=" + HzToMhz(reading.MaxMemoryFrequencyHz) + "MHz";
	}

	private static bool TryQuery<T>(uint hAdapter, int type, out T data) where T : struct
	{
		data = default;
		int size = Marshal.SizeOf<T>();
		IntPtr buffer = Marshal.AllocHGlobal(size);
		try
		{
			Marshal.StructureToPtr(data, buffer, false);
			D3DKMT_QUERYADAPTERINFO query = new()
			{
				hAdapter = hAdapter,
				Type = type,
				pPrivateDriverData = buffer,
				PrivateDriverDataSize = (uint)size
			};
			if (D3DKMTQueryAdapterInfo(ref query) != 0)
			{
				return false;
			}
			data = Marshal.PtrToStructure<T>(buffer);
			return true;
		}
		finally
		{
			Marshal.FreeHGlobal(buffer);
		}
	}

	/// <summary>Hz → MHz；驱动用 0 表示“不支持”，超出合理范围的也当无效。</summary>
	private static int HzToMhz(ulong hz)
	{
		return hz is >= 1_000_000UL and <= 100_000_000_000UL ? (int)Math.Round(hz / 1_000_000.0) : 0;
	}
}
