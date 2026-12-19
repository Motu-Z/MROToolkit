using System;
using System.Collections.Generic;
using System.Management;
using System.Text;
using Microsoft.Win32;
using MROToolkit.Hardware;

namespace MROToolkit.Diagnostics;

/// <summary>无界 LNL（亿道 EWMI）WMI 可接入性只读探测。</summary>
internal static class DiagnosticWujieLnlWmi
{
	internal static string Build(MachineIdentity identity)
	{
		StringBuilder sb = new StringBuilder();
		sb.AppendLine("[无界 LNL 亿道 WMI 可接入性探测（只读）]");
		sb.AppendLine("  采集时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
		sb.AppendLine("  范围: WujieLNL=" + YesNo(identity.WujieLnlFamily)
			+ " · Emdoor平台=" + YesNo(identity.EmdoorEwmiFamily)
			+ " · EWMI类/实例=" + YesNo(identity.EmdoorEwmiAvailable)
			+ " · 来源=" + (identity.EmdoorEwmiSource.Length == 0 ? "无" : identity.EmdoorEwmiSource));

		EmdoorEwmiProbeResult probe = EmdoorEwmi.ProbeDetailed();
		sb.AppendLine("  协议连接: " + (EmdoorEwmi.IsConnected ? "已连接" : "未连接"));
		sb.AppendLine("  协议版本: " + (EmdoorEwmi.ProtocolVersion.Length > 0 ? EmdoorEwmi.ProtocolVersion : "未知"));
		sb.AppendLine("  最近握手: " + (string.IsNullOrEmpty(EmdoorEwmi.ConnectDetail)
			? "尚未尝试" : EmdoorEwmi.ConnectDetail));
		EmdoorEwmiSnapshot? snapshot = Program.hw?.EmdoorSnapshot;
		sb.AppendLine("  运行期快照: " + (snapshot == null ? "尚无有效数据"
			: "年龄=" + Math.Max(0, Environment.TickCount64 - snapshot.TakenAt) + "ms · " + snapshot.Describe()));
		sb.AppendLine("  风扇控制: RPM 只读，固件未提供已验证的转速或曲线写入接口");
		sb.AppendLine("  电池: 使用 Windows 电池信息，只读");
		sb.AppendLine("  ── EWMI 主接口（root\\WMI）──");
		AppendClassProbe(sb, EmdoorEwmi.MethodClassName, probe.Method);
		AppendClassProbe(sb, EmdoorEwmi.EventClassName, probe.Event);

		sb.AppendLine("  ── EmdAcpi_* 类（root\\WMI，只读）──");
		int present = 0;
		foreach (KeyValuePair<string, EmdoorWmiClassProbe> pair in probe.EmdAcpiClasses)
		{
			if (pair.Value.ClassFound)
			{
				present++;
			}
			AppendClassProbe(sb, pair.Key, pair.Value);
		}
		sb.AppendLine("    EmdAcpi_* 类存在=" + present + "/" + probe.EmdAcpiClasses.Count);

		sb.AppendLine("  ── ACPI 设备与驱动对照 ──");
		AppendPnpDevices(sb, "ACPI\\\\PNP0C14%", "PNP0C14");
		AppendPnpDevices(sb, "ACPI\\\\INOU0000%", "INOU0000");
		sb.AppendLine("    UWACPIDriver 服务: " + ServiceStatus("UWACPIDriver"));
		sb.AppendLine("    说明: 亿道 EWMI 平台不依赖同方 UWACPIDriver / ACPI\\INOU0000。");
		return sb.ToString();
	}

	private static void AppendClassProbe(StringBuilder sb, string className, EmdoorWmiClassProbe probe)
	{
		string indent = "    ";
		if (!probe.ClassFound)
		{
			sb.AppendLine(indent + className + ": 不存在或查询失败"
				+ (string.IsNullOrEmpty(probe.Error) ? "" : " · " + probe.Error));
			return;
		}

		sb.AppendLine(indent + className + ": 实例数=" + probe.Instances.Count);
		for (int i = 0; i < probe.Instances.Count && i < 8; i++)
		{
			sb.AppendLine(indent + "  实例[" + i + "]=" + probe.Instances[i]);
		}
		if (probe.Instances.Count > 8)
		{
			sb.AppendLine(indent + "  ... 其余 " + (probe.Instances.Count - 8) + " 个实例省略");
		}
	}

	private static void AppendPnpDevices(StringBuilder sb, string deviceLike, string label)
	{
		try
		{
			int count = 0;
			using ManagementObjectSearcher searcher = new ManagementObjectSearcher(
				"root\\CIMV2",
				"SELECT DeviceID,Status FROM Win32_PnPEntity WHERE DeviceID LIKE '" + deviceLike + "'");
			using ManagementObjectCollection rows = searcher.Get();
			foreach (ManagementBaseObject row in rows)
			{
				sb.AppendLine("    " + label + "[" + count + "] = " + row["DeviceID"] + " · 状态=" + row["Status"]);
				count++;
				row.Dispose();
			}
			sb.AppendLine("    " + label + " 设备个数=" + count);
		}
		catch (Exception ex)
		{
			sb.AppendLine("    " + label + " 设备查询失败: " + ex.GetType().Name + " · " + ex.Message);
		}
	}

	private static string ServiceStatus(string serviceName)
	{
		try
		{
			using RegistryKey? key = Registry.LocalMachine.OpenSubKey(
				@"SYSTEM\CurrentControlSet\Services\" + serviceName, writable: false);
			return key == null ? "未登记" : "已登记";
		}
		catch (Exception ex)
		{
			return "查询失败（" + ex.GetType().Name + "）";
		}
	}

	private static string YesNo(bool value) => value ? "是" : "否";
}
