using System;
using System.Collections.Generic;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using MROToolkit.Battery;
using MROToolkit.Hardware;
using MROToolkit.Helpers;
using Microsoft.Win32;
using PawnIO;

namespace MROToolkit.Diagnostics;

internal static class DiagnosticSystemInfo
{
	internal static string Build(bool includeGcu)
	{
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.AppendLine("MROToolkit 诊断包 · 系统信息");
        // 进程内存判据：工作集/私有字节是"系统看到多少"，GC 堆是"托管占多少"，
        // 两者差距大说明是原生模块（硬件监控驱动等）占的，不是托管泄漏。
        try
        {
            using System.Diagnostics.Process self = System.Diagnostics.Process.GetCurrentProcess();
            GCMemoryInfo gcInfo = GC.GetGCMemoryInfo();
            stringBuilder.AppendLine("进程内存：工作集=" + (self.WorkingSet64 / 1048576)
                + " MB · 私有=" + (self.PrivateMemorySize64 / 1048576)
                + " MB · 托管堆=" + (GC.GetTotalMemory(false) / 1048576)
                + " MB · GC 堆=" + (gcInfo.HeapSizeBytes / 1048576)
                + " MB · 碎片=" + (gcInfo.FragmentedBytes / 1048576)
                + " MB · GC 次数=" + GC.CollectionCount(0) + "/" + GC.CollectionCount(1) + "/" + GC.CollectionCount(2));
        }
        catch
        {
        }
		StringBuilder stringBuilder2 = stringBuilder;
		StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(13, 1, stringBuilder2);
		handler.AppendLiteral("生成时间: ");
		handler.AppendFormatted(DateTime.Now, "yyyy-MM-dd HH:mm:ss");
		handler.AppendLiteral(" (本地时间)");
		stringBuilder2.AppendLine(ref handler);
		stringBuilder.AppendLine();
		AppendApp(stringBuilder);
		AppendWindows(stringBuilder);
		AppendMachine(stringBuilder);

		// [机型码字段（只读）] 一节 —— 把 Win32_BaseBoard.Product/Manufacturer/Version、
		// Win32_ComputerSystem.Model/Manufacturer/SystemFamily/SystemSKUNumber、
		// Win32_BIOS.SMBIOSBIOSVersion/Version、Win32_ComputerSystemProduct.Name/Version
		// 以及**复用的** BIOS 项目码（ModelRegistry.Read → ModelIdentity.BiosProjectId）原始值写进包。

		stringBuilder.Append(MachineCodeProbe.BuildSection(includeGcu));
		stringBuilder.Append(DiagnosticBackendRouteInfo.BuildForPack(includeGcu));
		AppendCpu(stringBuilder);

		//   ① 厂商功能号 22（30 系 = 可读但值 0）；② LHM **全部** CPU 温度传感器（值 + 上次变化时刻）；

		stringBuilder.Append(DiagnosticCpuTempInfo.Build());

		stringBuilder.Append(DiagnosticUsageInfo.Build(includeGcu));
		AppendGpus(stringBuilder);
		stringBuilder.Append(DiagnosticConfigInfo.Build(includeGcu));
		if (includeGcu)
		{
			stringBuilder.Append(DiagnosticGcuEvidenceInfo.Build());
			stringBuilder.Append(DiagnosticGcuInventoryInfo.Build());
		}

		try
		{
			MechrevoHw hw = Program.hw;
			MachineIdentity identity = BackendRouter.LastDecision?.Identity;
			if (hw?.IsIp3Mold == true || (identity ?? MachineIdentity.CollectForDiagnostics(includeGcu)).WujieIp3)
				AppendIp3FanSpeeds(stringBuilder, hw);
			else
				stringBuilder.Append(DiagnosticBaolongdaInfo.Build());
		}
		catch (Exception ex)
		{
			stringBuilder.AppendLine("硬件诊断段追加失败：" + ex.Message);
		}
		stringBuilder.Append(DiagnosticDisplayInfo.Build(includeGcu));
		if (includeGcu)
			AppendLiquidCooling(stringBuilder);
		AppendCapabilities(stringBuilder, Program.hw);
		AppendPowerInput(stringBuilder);

		AppendChargeLimitEc(stringBuilder);

		// 星耀 PMC2 只读探针只在星耀平台执行，其它机型不产生这一节。
		try
		{
			stringBuilder.Append(DiagnosticCrashEvidenceInfo.Build());
		}
		catch (Exception exCrash)
		{
			stringBuilder.AppendLine("⚠️ 崩溃现场诊断段追加失败（已吞掉）：" + exCrash.Message);
		}
		try
		{
			if (XingyaoPmc2.IsXingyaoPlatform())
			{
				stringBuilder.Append(XingyaoPmc2.Describe());
			}
		}
		catch (Exception exXingyao)
		{
			stringBuilder.AppendLine("⚠️ 星耀 PMC2 诊断段追加失败（已吞掉）：" + exXingyao.Message);
		}
		return stringBuilder.ToString();
	}

	private static void AppendIp3FanSpeeds(StringBuilder sb, MechrevoHw hw)
	{
		sb.AppendLine("[IP3 风扇转速（PawnIO LPC）]");
		FanChannel.TryReadSpeeds(hw, out int mainRpm, out int secondaryRpm);
		sb.AppendLine("主扇 = " + (mainRpm >= 0 ? $"{mainRpm} RPM" : "读取不到"));
		sb.AppendLine("副扇 = " + (secondaryRpm >= 0 ? $"{secondaryRpm} RPM" : "读取不到"));
		sb.AppendLine();
	}

	private static void AppendApp(StringBuilder sb)
	{
		sb.AppendLine("[应用]");
		StringBuilder stringBuilder = sb;
		StringBuilder stringBuilder2 = stringBuilder;
		StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(14, 1, stringBuilder);
		handler.AppendLiteral("应用版本（更新器检测串）: ");
		handler.AppendFormatted(Program.ReleaseVersion);
		stringBuilder2.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder3 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(6, 1, stringBuilder);
		handler.AppendLiteral("显示标签: ");
		handler.AppendFormatted(Program.ReleaseLabel);
		stringBuilder3.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder4 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(7, 1, stringBuilder);
		handler.AppendLiteral("可执行文件: ");
		handler.AppendFormatted(Environment.ProcessPath ?? AppContext.BaseDirectory);
		stringBuilder4.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder5 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(6, 1, stringBuilder);
		handler.AppendLiteral("进程架构: ");
		handler.AppendFormatted(RuntimeInformation.ProcessArchitecture);
		stringBuilder5.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder6 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(7, 1, stringBuilder);
		handler.AppendLiteral("管理员运行: ");
		handler.AppendFormatted(YesNo(Safe(() => ProcessHelper.IsUserAdministrator())));
		stringBuilder6.AppendLine(ref handler);

		try
		{
			StringBuilder sbFp = new StringBuilder();
			string[] dllNames = new string[2] { "MROToolkit.dll", "MROToolkit.Core.dll" };
			foreach (string dllName in dllNames)
			{
				string dllPath = Path.Combine(AppContext.BaseDirectory, dllName);
				if (!File.Exists(dllPath))
				{
					sbFp.Append(" · " + dllName + "=缺失");
					continue;
				}
				FileInfo dllInfo = new FileInfo(dllPath);
				string fileVer = "";
				try
				{
					fileVer = System.Diagnostics.FileVersionInfo.GetVersionInfo(dllPath).FileVersion ?? "";
				}
				catch
				{
				}
				string sha = "";
				try
				{
					byte[] hash = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(dllPath));
					sha = Convert.ToHexString(hash)[..16];
				}
				catch
				{
				}
				sbFp.Append(" · " + dllName + "=" + (string.IsNullOrEmpty(fileVer) ? "无版本" : fileVer) + " · " + dllInfo.Length + " B · " + dllInfo.LastWriteTime.ToString("yyyy-MM-dd HH:mm") + " · SHA256前16=" + (string.IsNullOrEmpty(sha) ? "读取失败" : sha));
			}
			sb.AppendLine("程序文件指纹:" + sbFp.ToString());
			sb.AppendLine("  说明: 同版本号不同构建也能靠 SHA256 前 16 位区分；文件不在安装目录会写「缺失」。");
		}
		catch (Exception exFingerprint)
		{

			sb.AppendLine("⚠️ 程序文件指纹读取失败（已吞掉）：" + exFingerprint.GetType().Name);
		}
		sb.AppendLine();
	}

	private static void AppendWindows(StringBuilder sb)
	{
		string text = "未知";
		string text2 = "";
		string text3 = Environment.OSVersion.Version.Build.ToString();
		try
		{
			using RegistryKey registryKey = Registry.LocalMachine.OpenSubKey("SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion");
			if (registryKey != null)
			{
				text = (registryKey.GetValue("ProductName") as string)?.Trim() ?? text;
				text2 = (registryKey.GetValue("DisplayVersion") as string)?.Trim() ?? "";
				string text4 = (registryKey.GetValue("CurrentBuildNumber") as string)?.Trim() ?? text3;
				string text5 = registryKey.GetValue("UBR")?.ToString() ?? "";
				text3 = (string.IsNullOrEmpty(text5) ? text4 : (text4 + "." + text5));
			}
		}
		catch
		{
		}
		sb.AppendLine("[Windows]");
		StringBuilder stringBuilder = sb;
		StringBuilder stringBuilder2 = stringBuilder;
		StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(4, 1, stringBuilder);
		handler.AppendLiteral("产品: ");
		handler.AppendFormatted(text);
		stringBuilder2.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder3 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(13, 3, stringBuilder);
		handler.AppendLiteral("版本: ");
		handler.AppendFormatted(Environment.OSVersion.Version);
		handler.AppendLiteral(" (build ");
		handler.AppendFormatted(text3);
		handler.AppendLiteral(")");
		handler.AppendFormatted((text2.Length > 0) ? (" · " + text2) : "");
		stringBuilder3.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder4 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(4, 1, stringBuilder);
		handler.AppendLiteral("架构: ");
		handler.AppendFormatted(RuntimeInformation.OSArchitecture);
		stringBuilder4.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder5 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(4, 1, stringBuilder);
		handler.AppendLiteral("描述: ");
		handler.AppendFormatted(RuntimeInformation.OSDescription);
		stringBuilder5.AppendLine(ref handler);
		sb.AppendLine();
	}

	private static void AppendMachine(StringBuilder sb)
	{
		MechrevoDeviceCapabilities mechrevoDeviceCapabilities = Safe(() => MechrevoDeviceCapabilities.Current) ?? new MechrevoDeviceCapabilities();
		sb.AppendLine("[机型]");
		StringBuilder stringBuilder = sb;
		StringBuilder stringBuilder2 = stringBuilder;
		StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(4, 1, stringBuilder);
		handler.AppendLiteral("厂商: ");
		handler.AppendFormatted(Or(mechrevoDeviceCapabilities.Manufacturer));
		stringBuilder2.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder3 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(4, 1, stringBuilder);
		handler.AppendLiteral("型号: ");
		handler.AppendFormatted(Or(mechrevoDeviceCapabilities.Model));
		stringBuilder3.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder4 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(4, 1, stringBuilder);
		handler.AppendLiteral("系列: ");
		handler.AppendFormatted(Or(mechrevoDeviceCapabilities.SystemFamily));
		stringBuilder4.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder5 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(5, 1, stringBuilder);
		handler.AppendLiteral("SKU: ");
		handler.AppendFormatted(Or(mechrevoDeviceCapabilities.SystemSku));
		stringBuilder5.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder6 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(4, 1, stringBuilder);
		handler.AppendLiteral("主板: ");
		handler.AppendFormatted(Or(mechrevoDeviceCapabilities.BaseboardProduct));
		stringBuilder6.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder7 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(6, 1, stringBuilder);
		handler.AppendLiteral("BIOS: ");
		handler.AppendFormatted(Or(mechrevoDeviceCapabilities.BiosVersion));
		stringBuilder7.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder8 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(7, 1, stringBuilder);
		handler.AppendLiteral("项目 ID: ");
		handler.AppendFormatted(Or(mechrevoDeviceCapabilities.ProjectId));
		stringBuilder8.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder9 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(13, 1, stringBuilder);
		handler.AppendLiteral("奥驰是否识别为机械革命: ");
		handler.AppendFormatted(YesNo(mechrevoDeviceCapabilities.IsMechrevo));
		stringBuilder9.AppendLine(ref handler);
		sb.AppendLine();
	}

	private static void AppendCpu(StringBuilder sb)
	{
		string value = Safe(() => CpuInfo.Name) ?? "";
		string text = Safe(() => CpuInfo.Caption) ?? "";
		sb.AppendLine("[CPU]");
		StringBuilder stringBuilder = sb;
		StringBuilder stringBuilder2 = stringBuilder;
		StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(4, 1, stringBuilder);
		handler.AppendLiteral("名称: ");
		handler.AppendFormatted(Or(value));
		stringBuilder2.AppendLine(ref handler);
		if (text.Length > 0)
		{
			stringBuilder = sb;
			StringBuilder stringBuilder3 = stringBuilder;
			handler = new StringBuilder.AppendInterpolatedStringHandler(4, 1, stringBuilder);
			handler.AppendLiteral("标识: ");
			handler.AppendFormatted(text);
			stringBuilder3.AppendLine(ref handler);
		}
		sb.AppendLine();
	}

	private static void AppendGpus(StringBuilder sb)
	{
		sb.AppendLine("[GPU]");
		List<string>? obj = Safe(QueryGpus) ?? new List<string>();
		if (obj.Count == 0)
		{
			sb.AppendLine("未能枚举显示适配器（WMI 不可用）。");
		}
		foreach (string item in obj)
		{
			sb.AppendLine(item);
		}
		sb.AppendLine();
	}

	private static List<string> QueryGpus()
	{
		List<string> list = new List<string>();
		try
		{
			using ManagementObjectSearcher managementObjectSearcher = new ManagementObjectSearcher("SELECT Name, DriverVersion, DriverDate FROM Win32_VideoController");
			foreach (ManagementBaseObject item in managementObjectSearcher.Get())
			{
				string value = item["Name"]?.ToString()?.Trim() ?? "未知";
				string value2 = item["DriverVersion"]?.ToString()?.Trim() ?? "";
				string text = "";
				if (item["DriverDate"] is DateTime dateTime)
				{
					text = dateTime.ToString("yyyy-MM-dd");
				}
				list.Add($"{value}（驱动 {Or(value2)}{((text.Length > 0) ? (" · " + text) : "")}）");
			}
		}
		catch
		{
		}
		return list;
	}

	private static void AppendLiquidCooling(StringBuilder sb)
	{
		sb.AppendLine("[液冷 / GCU]");
		MechrevoHw hw = Program.hw;
		StringBuilder stringBuilder = sb;
		StringBuilder stringBuilder2 = stringBuilder;
		StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(9, 1, stringBuilder);
		handler.AppendLiteral("GCU 已连接: ");

		// 而不是 IsConnected（= UsesLegacyMifs || IsGcuConnected）。否则老机型接口（MICommonInterface）机型上

		handler.AppendFormatted(YesNo(hw?.IsGcuConnected ?? false));
		stringBuilder2.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder3 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(6, 1, stringBuilder);
		handler.AppendLiteral("GCU 版本: ");
		handler.AppendFormatted(ReadGcuVersion());
		stringBuilder3.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder4 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(6, 1, stringBuilder);
		handler.AppendLiteral("固件版本: ");
		handler.AppendFormatted(Or(hw?.LcFwVersion));
		stringBuilder4.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder5 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(8, 1, stringBuilder);
		handler.AppendLiteral("已发现设备数: ");
		handler.AppendFormatted(hw?.LcDeviceMacs.Count ?? 0);
		stringBuilder5.AppendLine(ref handler);
		sb.AppendLine();
	}

	private static string ReadGcuVersion()
	{
		try
		{
			foreach (string path in EnumerateGcuVersionCandidates())
			{
				if (!File.Exists(path))
				{
					continue;
				}
				System.Diagnostics.FileVersionInfo versionInfo = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
				string text = versionInfo.ProductVersion ?? versionInfo.FileVersion;
				if (!string.IsNullOrWhiteSpace(text))
				{
					return text + " (" + Path.GetFileName(path) + ")";
				}
				return "(无版本信息) " + Path.GetFileName(path);
			}
			return "未知（未找到 GCU 服务文件）";
		}
		catch (Exception ex)
		{
			return "读取失败: " + ex.Message;
		}
	}

	private static List<string> EnumerateGcuVersionCandidates()
	{
		List<string> list = new List<string>();
		AddGcuCandidate(list, Path.Combine(AppContext.BaseDirectory, "GCU", "AiStoneService", "MyControlCenter", "GCUService.exe"));
		AddGcuCandidate(list, Path.Combine(AppContext.BaseDirectory, "GCU", "AiStoneService", "GCUBridge.exe"));
		string[] serviceNames = new string[2] { "GCUService", "GCUBridge" };
		foreach (string serviceName in serviceNames)
		{
			string exe = null;
			try
			{
				string imagePath = GcuCoexistence.ReadServiceImagePath(serviceName);
				if (!string.IsNullOrWhiteSpace(imagePath))
				{
					exe = imagePath.Trim().Trim('"');
					if (exe.StartsWith(@"\??\", StringComparison.Ordinal))
					{
						exe = exe.Substring(4);
					}
					if (!Path.IsPathRooted(exe))
					{
						exe = null;
					}
				}
			}
			catch
			{
				exe = null;
			}
			if (exe == null)
			{
				continue;
			}
			string dir = null;
			try
			{
				dir = Path.GetDirectoryName(exe);
			}
			catch
			{
				dir = null;
			}
			if (!string.IsNullOrWhiteSpace(dir))
			{
				AddGcuCandidate(list, Path.Combine(dir, "MyControlCenter", "GCUService.exe"));
				AddGcuCandidate(list, Path.Combine(dir, "GCUService.exe"));
			}
			AddGcuCandidate(list, exe);
			if (!string.IsNullOrWhiteSpace(dir))
			{
				AddGcuCandidate(list, Path.Combine(dir, "GCUBridge.exe"));
			}
		}
		return list;
	}

	private static void AddGcuCandidate(List<string> list, string path)
	{
		if (string.IsNullOrWhiteSpace(path))
		{
			return;
		}
		foreach (string item in list)
		{
			if (string.Equals(item, path, StringComparison.OrdinalIgnoreCase))
			{
				return;
			}
		}
		list.Add(path);
	}

	private static void AppendCapabilities(StringBuilder sb, MechrevoHw? hw)
	{
		MechrevoDeviceCapabilities mechrevoDeviceCapabilities = Safe(() => MechrevoDeviceCapabilities.Current) ?? new MechrevoDeviceCapabilities();
		bool fanBoost = hw?.SupportsFanBoost ?? mechrevoDeviceCapabilities.FanBoost;
		sb.AppendLine("[能力位]");
		StringBuilder stringBuilder = sb;
		StringBuilder stringBuilder2 = stringBuilder;
		StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(8, 1, stringBuilder);
		handler.AppendLiteral("机型画像可用: ");
		handler.AppendFormatted(YesNo(mechrevoDeviceCapabilities.ProfileAvailable));
		stringBuilder2.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder3 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(6, 1, stringBuilder);
		handler.AppendLiteral("键盘灯效: ");
		handler.AppendFormatted(YesNo(mechrevoDeviceCapabilities.Keyboard));
		stringBuilder3.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder4 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(4, 1, stringBuilder);
		handler.AppendLiteral("灯条: ");
		handler.AppendFormatted(YesNo(mechrevoDeviceCapabilities.Lightbar));
		stringBuilder4.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder5 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(7, 1, stringBuilder);
		handler.AppendLiteral("可寻址灯条: ");
		handler.AppendFormatted(YesNo(mechrevoDeviceCapabilities.RgbLightbar));
		stringBuilder5.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder6 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(8, 1, stringBuilder);
		handler.AppendLiteral("Logo 灯: ");
		handler.AppendFormatted(YesNo(mechrevoDeviceCapabilities.LogoLight));
		stringBuilder6.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder7 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(4, 1, stringBuilder);
		handler.AppendLiteral("液冷: ");
		handler.AppendFormatted(YesNo(mechrevoDeviceCapabilities.LiquidCooling));
		stringBuilder7.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder8 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(8, 1, stringBuilder);
		handler.AppendLiteral("液冷自动模式: ");
		handler.AppendFormatted(YesNo(mechrevoDeviceCapabilities.LiquidCoolingAutoMode));
		stringBuilder8.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder9 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(6, 1, stringBuilder);
		handler.AppendLiteral("显卡直连: ");
		handler.AppendFormatted(YesNo(mechrevoDeviceCapabilities.DgpuDirect));
		stringBuilder9.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder10 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(6, 1, stringBuilder);
		handler.AppendLiteral("核显模式: ");
		handler.AppendFormatted(YesNo(mechrevoDeviceCapabilities.IgpuOnly));
		stringBuilder10.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder11 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(7, 1, stringBuilder);
		handler.AppendLiteral("显卡热切换: ");
		handler.AppendFormatted(YesNo(mechrevoDeviceCapabilities.GpuHotSwap));
		stringBuilder11.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder12 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(11, 1, stringBuilder);
		handler.AppendLiteral("NVIDIA 显卡: ");
		handler.AppendFormatted(YesNo(mechrevoDeviceCapabilities.NvidiaGpu));
		stringBuilder12.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder13 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(8, 1, stringBuilder);
		handler.AppendLiteral("AMD 平台: ");
		handler.AppendFormatted(YesNo(mechrevoDeviceCapabilities.AmdPlatform));
		stringBuilder13.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder14 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(6, 1, stringBuilder);
		handler.AppendLiteral("风扇设置: ");
		handler.AppendFormatted(YesNo(mechrevoDeviceCapabilities.FanSettings));
		stringBuilder14.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder15 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(6, 1, stringBuilder);
		handler.AppendLiteral("风扇增强: ");
		handler.AppendFormatted(YesNo(fanBoost));
		stringBuilder15.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder16 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(7, 1, stringBuilder);
		handler.AppendLiteral("屏幕刷新率: ");
		handler.AppendFormatted(YesNo(mechrevoDeviceCapabilities.DisplayRefresh));
		stringBuilder16.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder17 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(6, 1, stringBuilder);
		handler.AppendLiteral("屏幕校色: ");
		handler.AppendFormatted(YesNo(mechrevoDeviceCapabilities.ColorCalibration));
		stringBuilder17.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder18 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(6, 1, stringBuilder);
		handler.AppendLiteral("响应加速: ");
		handler.AppendFormatted(YesNo(mechrevoDeviceCapabilities.LcdOverdrive));
		stringBuilder18.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder19 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(8, 1, stringBuilder);
		handler.AppendLiteral("CPU 调优: ");
		handler.AppendFormatted(YesNo(mechrevoDeviceCapabilities.CpuPerformanceTuning));
		stringBuilder19.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder20 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(6, 1, stringBuilder);
		handler.AppendLiteral("超频设置: ");
		handler.AppendFormatted(YesNo(mechrevoDeviceCapabilities.OverclockSettings));
		stringBuilder20.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder21 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(10, 1, stringBuilder);
		handler.AppendLiteral("Turbo 模式: ");
		handler.AppendFormatted(YesNo(mechrevoDeviceCapabilities.TurboMode));
		stringBuilder21.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder22 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(11, 1, stringBuilder);
		handler.AppendLiteral("Turbo 子模式: ");
		handler.AppendFormatted(YesNo(mechrevoDeviceCapabilities.TurboSubMode));
		stringBuilder22.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder23 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(6, 1, stringBuilder);
		handler.AppendLiteral("键盘类型: ");
		handler.AppendFormatted(mechrevoDeviceCapabilities.KeyboardType);
		stringBuilder23.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilder24 = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(7, 1, stringBuilder);
		handler.AppendLiteral("刷新率档位: ");
		handler.AppendFormatted(mechrevoDeviceCapabilities.DisplayRefreshLevel);
		stringBuilder24.AppendLine(ref handler);
		stringBuilder = sb;
		StringBuilder stringBuilderCalib = stringBuilder;
		handler = new StringBuilder.AppendInterpolatedStringHandler(7, 1, stringBuilder);
		handler.AppendLiteral("校色档位数: ");
		handler.AppendFormatted(mechrevoDeviceCapabilities.ColorCalibrationLevel);
		stringBuilderCalib.AppendLine(ref handler);
	}

	private static void AppendPowerInput(StringBuilder sb)
	{
		sb.AppendLine("[供电]");
		MROToolkit.HardwareControl.RefreshPowerInput(true);
		PowerInputSample? powerInputSample = MROToolkit.HardwareControl.PowerInput;
		if (powerInputSample == null)
		{
			sb.AppendLine("供电采样未就绪。");
			sb.AppendLine();
			return;
		}
		if (!powerInputSample.DecodeEnabled)
		{
			sb.AppendLine("供电采样未启用（机型不支持 EC 供电解码）。");
			sb.AppendLine();
			return;
		}
		string text = powerInputSample.Kind switch
		{
			PowerInputKind.Battery => "电池供电",
			PowerInputKind.Barrel => "圆口供电",
			PowerInputKind.TypeC => "Type-C 供电",
			PowerInputKind.BarrelAndTypeC => "圆口 + Type-C",
			PowerInputKind.ExternalUnknown => "外部供电（方式未知）",
			_ => "未知"
		};
		sb.AppendLine("供电方式: " + text);
		if (powerInputSample.ComplexStatusRaw >= 0)
		{
			sb.AppendLine("复杂状态 0x7CC: 0x" + powerInputSample.ComplexStatusRaw.ToString("X2"));
		}
		else
		{
			sb.AppendLine("复杂状态 0x7CC: 读取失败");
		}
		if (powerInputSample.BiosInfo3Raw >= 0)
		{
			int? adapterWatts = powerInputSample.AdapterWatts;
			string wattsText = (adapterWatts.HasValue ? (PowerInputDecoder.DisplayAdapterWatts(adapterWatts.Value) + "W") : ("未解码（编码 0x" + (powerInputSample.BiosInfo3Raw & 0x78).ToString("X2") + "）"));
			sb.AppendLine("适配器瓦数 0x49F: 0x" + powerInputSample.BiosInfo3Raw.ToString("X2") + " → " + wattsText);
		}
		else
		{
			sb.AppendLine("适配器瓦数 0x49F: 读取失败");
		}
		sb.AppendLine();
	}

	private static void AppendChargeLimitEc(StringBuilder sb)
	{
		sb.AppendLine("[充电上限 EC 寄存器（只读探测）]");
		ChargeLimitEcProbe probe;
		try
		{
			probe = EcChargeLimit.ProbeRegisters();
		}
		catch (Exception ex)
		{
			sb.AppendLine("探测失败: " + ex.Message);
			sb.AppendLine();
			return;
		}
		sb.AppendLine("通道: " + probe.ChannelNote);
		sb.AppendLine($"0x{EcChargeLimit.UpperRegister:X3} 实时充电上限: {DescribeRaw(probe.Upper)}（⭐ 原始字节＝bit7「限充已启用」标志 | 低 7 位百分数；实测 0xD0=bit7|0x50=80%、0xBC=bit7|0x3C=60%、0x00=不限充）");
		int expectedLower = ((probe.Upper < 0) ? (-1) : EcChargeLimit.LowerValueFor(EcChargeLimit.PercentFor(probe.Upper)));
		string lowerCompare = ((probe.Lower < 0 || expectedLower < 0)
			? "（0x7B9 或 0x7D0 读不到，无法比对）"
			: ((probe.Lower == expectedLower)
				? $"（== 上限 − {EcChargeLimit.RechargeHysteresis} = {expectedLower} ⇒ 与我们写入的值一致）"
				: $"（≠ 期望 {expectedLower}（上限 − {EcChargeLimit.RechargeHysteresis}）⇒ 本机固件可能不推导下限、该值仍是旧值：只影响回充时机，**不影响充电上限**）"));
		sb.AppendLine($"0x{EcChargeLimit.LowerRegister:X3} 复充下限: {DescribeRaw(probe.Lower)}（固件会自行推导；MRT 在上限成功后 best-effort 写一次，不参与成败判定：{lowerCompare}）");
		sb.AppendLine($"0x{EcChargeLimit.GateRegister:X3} 产品线门控: {DescribeRaw(probe.Gate)}（非 4/5 时固件不跑限充控制循环；钉住开关 charge_gate_pin={(ChargeGatePin.Enabled ? "开" : "关")}·本程序钉住中={(ChargeGatePin.IsPinnedByUs ? "是" : "否")}）");
	if (ChargeGatePin.IsPinnedByUs)
		sb.AppendLine($"已钉住的充电门控: 0x{ChargeGatePin.PinnedAddress:X3}，原值 0x{ChargeGatePin.PinnedOriginal:X2}");
		sb.AppendLine($"0x{EcChargeLimit.EffectRegister:X3} 生效位: {DescribeRaw(probe.Effect)} → {probe.DescribeEffect()}");
		sb.AppendLine($"0x{EcChargeLimit.RomIdRegister:X3} ROMID 首字节: {DescribeRaw(probe.RomId)}（上游用它做 4/5 产品线判断）");
		sb.AppendLine($"0x{EcChargeLimit.StoredLimitRegister:X3} 固件存储区: {DescribeRaw(probe.StoredLimit)}（上游指明是 H2RAM 盲区，主机通常读不到）");
		sb.AppendLine("⚠️ 读成 0xFF 时可能是通道对未映射地址的填充值（本机实测 0x770/0x87F 都读成 0xFF），不等于真实值；" + $"0x{EcChargeLimit.GateRegister:X3}=4/5 表示门控开着（MRT 用完会还原成原值，残留即还原失败）。");
		sb.AppendLine("判定判据（上游 Leo-stro/mechrevo-charge-limit）: 写 0x7B9 + 门控 0x7C3=4 保持 2.5s → 还原 0x7C3 并回读确认 → 等 ≥7s 读 0x0742 bit2=1 才算生效；0x0742 读不到 = 无法判定（既非成功也非失败）");
		ChargeLimitEffectRecord latest = ChargeLimitEffectEvidence.Latest;
		if (latest.CheckedAt == DateTime.MinValue)
		{
			sb.AppendLine("最近一次真效果判据: 本次会话尚未执行（还没有写入过限充）");
		}
		else
		{
			bool? bit = latest.Probe.EffectBitSet;
			sb.AppendLine($"最近一次真效果判据: {latest.DescribeVerdict()}（命令上限 {latest.Limit}%，判定时间 {latest.CheckedAt:yyyy-MM-dd HH:mm:ss}，0x{EcChargeLimit.EffectRegister:X3}={ChargeLimitEcProbe.FormatRaw(latest.Probe.Effect)}，bit2={(bit.HasValue ? (bit.Value ? "1" : "0") : "?")}）");
		}
		int ecPercent = ((probe.Upper < 0) ? (-1) : EcChargeLimit.PercentFor(probe.Upper));
		sb.AppendLine($"旧判据（0x{EcChargeLimit.UpperRegister:X3} 回读）换算上限: {((ecPercent < 0) ? "不可读" : (ecPercent + "%"))}（已掩 bit7：先 & 0x{EcChargeLimit.PercentMask:X2} 再 Clamp {EcChargeLimit.MinimumPercent}–{EcChargeLimit.MaximumPercent}）");
		sb.AppendLine($"MRT 配置: charge_limit={AppConfig.Get("charge_limit", 100)}、charge_limit_lock={AppConfig.Get("charge_limit_lock", 0)}、charge_limit_mode={AppConfig.Get("charge_limit_mode", 80)}、判定键 {EcChargeLimit.VerdictKey}={AppConfig.GetString(EcChargeLimit.VerdictKey)}");
		sb.AppendLine();
	}

	private static string DescribeRaw(int raw)
	{
		if (raw < 0)
		{
			return "不可读";
		}
		return "0x" + raw.ToString("X2") + " (" + raw + ")";
	}

	private static string YesNo(bool value)
	{
		if (!value)
		{
			return "否";
		}
		return "是";
	}

	private static string Or(string? value)
	{
		if (!string.IsNullOrWhiteSpace(value))
		{
			return value.Trim();
		}
		return "未知";
	}

	private static T? Safe<T>(Func<T> read)
	{
		try
		{
			return read();
		}
		catch
		{
			return default;
		}
	}
}
