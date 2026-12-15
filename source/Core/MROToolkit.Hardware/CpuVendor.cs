using System;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MROToolkit.Hardware;

internal static class CpuVendor
{

	internal static CpuVendorKind Kind => Cached.Value;

	internal static bool IsAmd => Kind == CpuVendorKind.Amd;

	/// <summary>是不是 **确认的** Intel（读不到 ⇒ false）。</summary>
	internal static bool IsIntel => Kind == CpuVendorKind.Intel;

	internal static bool AmdDefaultsTwoGpuModes
	{
		get
		{
			if (!IsAmd)
			{
				return false;
			}
			try
			{
				string name = PawnIO.CpuInfo.Name.ToUpperInvariant();
				if (name.Contains("7940H"))
				{
					return false;
				}
				return Regex.IsMatch(name, @"\b(6\d{3}|7\d[34]\d)(HX|HS|H|U)?\b");
			}
			catch
			{
				return false;
			}
		}
	}

	/// <summary>物理未集成核显的 CPU：写纯核显会黑屏，必须硬拦截。</summary>
	internal static bool LacksIgpuSilicon
	{
		get
		{
			try
			{
				string name = PawnIO.CpuInfo.Name.ToUpperInvariant();
				return name.Contains("7435H") || name.Contains("7235H")
					|| (name.Contains("CORE") && name.EndsWith('F'));
			}
			catch
			{
				return false;
			}
		}
	}

	internal static string RawIdentifier => CachedRaw.Value;

	private const string CpuRegKey = "HARDWARE\\DESCRIPTION\\System\\CentralProcessor\\0";

	private const string VendorValueName = "VendorIdentifier";

	// 读一次即可（CPU 厂商在进程生命周期内不会变）。LazyThreadSafetyMode.ExecutionAndPublication
	// 保证多线程首次并发只跑一次 —— 属性会被 UI 线程与 GCU 回包线程同时读。
	private static readonly Lazy<CpuVendorKind> Cached = new Lazy<CpuVendorKind>(Detect, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

	private static readonly Lazy<string> CachedRaw = new Lazy<string>(DetectRaw, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

	private static CpuVendorKind Detect()
	{
		string raw = RawIdentifier;
		CpuVendorKind kind;
		if (string.Equals(raw, "AuthenticAMD", StringComparison.OrdinalIgnoreCase))
		{
			kind = CpuVendorKind.Amd;
		}
		else if (string.Equals(raw, "GenuineIntel", StringComparison.OrdinalIgnoreCase))
		{
			kind = CpuVendorKind.Intel;
		}
		else
		{

			kind = CpuVendorKind.Unknown;
		}
		// 同一取值只写一次，不刷屏（与 GpuGenerationProvider / gcu 门同一套做法）。
		Logger.WriteLineIfChanged("cpu-vendor", $"cpu-vendor: VendorIdentifier={Describe(raw)} => isAmd={kind == CpuVendorKind.Amd} kind={kind}");
		return kind;
	}

	private static string DetectRaw()
	{
		try
		{
			using RegistryKey registryKey = Registry.LocalMachine.OpenSubKey(CpuRegKey);
			object value = registryKey?.GetValue(VendorValueName);
			if (value == null)
			{
				return "";
			}
			return (value as string)?.Trim() ?? value.ToString()?.Trim() ?? "";
		}
		catch (Exception ex)
		{

			Logger.WriteLineIfChanged("cpu-vendor-error", "cpu-vendor: read failed (" + ex.GetType().Name + ") => unknown");
			return "";
		}
	}

	private static string Describe(string raw)
	{
		return string.IsNullOrEmpty(raw) ? "(none)" : raw;
	}
}
