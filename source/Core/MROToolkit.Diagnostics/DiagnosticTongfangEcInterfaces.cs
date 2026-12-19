using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using MROToolkit.Hardware;

namespace MROToolkit.Diagnostics;

/// <summary>同方机型的 WMI 与 ECIO 接口只读探测。</summary>
internal static class DiagnosticTongfangEcInterfaces
{
	private const string WmiQuery = "SELECT * FROM AcpiTest_MULong";
	private const ulong WmiReadFlag = 0x0100UL << 32;
	private const ushort ProjectIdAddress = 0x0740;
	private const string SparkDevicePath = "\\\\.\\SparkIO";
	private const uint GenericRead = 0x80000000;
	private const uint GenericWrite = 0x40000000;
	private const uint FileShareReadWrite = 3;
	private const uint OpenExisting = 3;

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
		uint creation, uint flags, IntPtr template);

	internal static string Build()
	{
		StringBuilder sb = new StringBuilder();
		MachineIdentity? identity = null;
		try
		{
			identity = BackendRouter.LastDecision?.Identity
				?? MachineIdentity.CollectForDiagnostics(includeGcuFacts: false);
		}
		catch (Exception ex)
		{
			sb.AppendLine("[接口可用性探测（只读）]");
			sb.AppendLine("  采集时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
			sb.AppendLine("  机型事实读取失败: " + ex.GetType().Name);
			sb.AppendLine();
			return sb.ToString();
		}

		if (identity.WujieLnlFamily)
		{
			sb.Append(DiagnosticWujieLnlWmi.Build(identity));
			sb.AppendLine();
			return sb.ToString();
		}

		sb.AppendLine("[同方 EC 接口可用性探测（只读）]");
		sb.AppendLine("  采集时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
		try
		{
			sb.AppendLine("  机型事实: Tongfang=" + YesNo(identity.TongfangFamily)
				+ " · WujieLNL=" + YesNo(identity.WujieLnlFamily)
				+ " · Tongfang10/16/20=" + YesNo(identity.Tongfang1020Family)
				+ " · EC ProjectID=" + (identity.TongfangEcProjectId >= 0
					? "0x" + identity.TongfangEcProjectId.ToString("X2") : "读取不到"));
		}
		catch (Exception ex)
		{
			sb.AppendLine("  机型事实读取失败: " + ex.GetType().Name);
		}

		AppendWmiProbe(sb);
		AppendEcioProbe(sb);
		sb.AppendLine();
		return sb.ToString();
	}

	private static void AppendWmiProbe(StringBuilder sb)
	{
		sb.AppendLine("  ── WMI EC mailbox ──");
		try
		{
			List<ManagementObject> instances = new List<ManagementObject>();
			using (ManagementObjectSearcher searcher = new ManagementObjectSearcher("root\\WMI", WmiQuery))
			using (ManagementObjectCollection results = searcher.Get())
			{
				foreach (ManagementObject item in results)
				{
					instances.Add(item);
				}
			}

			sb.AppendLine("    AcpiTest_MULong 实例数=" + instances.Count);
			if (instances.Count == 0)
			{
				sb.AppendLine("    WMI EC 接口不可用：未找到 AcpiTest_MULong。");
				return;
			}

			ManagementObject? selected = instances.FirstOrDefault(instance =>
				string.Equals(ReadInstanceName(instance), @"ACPI\PNP0C14\1_1", StringComparison.OrdinalIgnoreCase))
				?? instances[0];
			string instanceName = ReadInstanceName(selected) ?? "未知实例";
			sb.AppendLine("    选中实例=" + instanceName);
			ulong request = WmiReadFlag | ProjectIdAddress;
			try
			{
				using ManagementBaseObject input = selected.GetMethodParameters("GetSetULong");
				input["Data"] = request;
				InvokeMethodOptions options = new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(2) };
				using ManagementBaseObject? output = selected.InvokeMethod("GetSetULong", input, options);
				object? returned = output?["Return"];
				if (returned == null)
				{
					sb.AppendLine("    GetSetULong(只读 0x0740) 未返回数据。");
				}
				else
				{
					ulong raw = Convert.ToUInt64(returned);
					sb.AppendLine("    GetSetULong(只读 0x0740) 成功 · 请求 Data=0x" + request.ToString("X")
						+ " · Return=0x" + raw.ToString("X")
						+ " · 项目号低字节=0x" + ((byte)raw).ToString("X2"));
				}
			}
			catch (Exception ex)
			{
				sb.AppendLine("    GetSetULong(只读 0x0740) 失败: " + ex.GetType().Name + " · " + ex.Message);
			}
			finally
			{
				foreach (ManagementObject instance in instances)
					instance.Dispose();
			}
		}
		catch (Exception ex)
		{
			sb.AppendLine("    WMI 类查询失败: " + ex.GetType().Name + " · " + ex.Message);
		}
	}

	private static string? ReadInstanceName(ManagementObject instance)
	{
		try
		{
			return instance["InstanceName"]?.ToString();
		}
		catch
		{
			return null;
		}
	}

	private static void AppendEcioProbe(StringBuilder sb)
	{
		sb.AppendLine("  ── ECIO / SparkIO ──");
		try
		{
			List<(string Name, string Directory)> locations = CandidateDirectories();
			bool dllFound = false;
			bool sysFound = false;
			foreach ((string name, string directory) in locations)
			{
				bool dll = File.Exists(Path.Combine(directory, "ECIO.dll"));
				bool sys = File.Exists(Path.Combine(directory, "SparkIO.SYS"));
				if (dll)
				{
					dllFound = true;
					sb.AppendLine("    ECIO.dll: 存在（" + name + "）");
				}
				if (sys)
				{
					sysFound = true;
					sb.AppendLine("    SparkIO.SYS: 存在（" + name + "）");
				}
			}
			if (!dllFound) sb.AppendLine("    ECIO.dll: 未在 MRT 或已登记 GCU 安装目录旁发现");
			if (!sysFound) sb.AppendLine("    SparkIO.SYS: 未在 MRT 或已登记 GCU 安装目录旁发现");

			bool serviceRegistered = false;
			string serviceState = "未登记";
			try
			{
				using RegistryKey? key = Registry.LocalMachine.OpenSubKey(
					@"SYSTEM\CurrentControlSet\Services\SparkIO", writable: false);
				if (key != null)
				{
					serviceRegistered = true;
					serviceState = ServiceState("SparkIO");
				}
			}
			catch (Exception ex)
			{
				serviceState = "查询失败（" + ex.GetType().Name + "）";
			}
			sb.AppendLine("    SparkIO 服务: " + (serviceRegistered ? serviceState : "未登记"));

			using SafeFileHandle device = CreateFileW(SparkDevicePath, GenericRead | GenericWrite,
				FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
			int error = Marshal.GetLastWin32Error();
			sb.AppendLine("    \\\\.\\SparkIO 设备句柄: " + (!device.IsInvalid
				? "可打开（本次未发送 IOCTL）"
				: "不可打开 · Win32=" + error + " · " + new System.ComponentModel.Win32Exception(error).Message));
		}
		catch (Exception ex)
		{
			sb.AppendLine("    ECIO / SparkIO 探测失败: " + ex.GetType().Name + " · " + ex.Message);
		}
	}

	private static List<(string Name, string Directory)> CandidateDirectories()
	{
		List<(string Name, string Directory)> result = new List<(string, string)>();
		AddDirectory(result, "MRT 安装目录", AppContext.BaseDirectory);
		foreach (string serviceName in new[] { "GCUService", "GCUBridge" })
		{
			string? imagePath = ReadServiceImagePath(serviceName);
			string? exePath = ResolveServiceExecutable(imagePath);
			if (exePath == null) continue;
			string? directory = Path.GetDirectoryName(exePath);
			if (directory == null) continue;
			AddDirectory(result, serviceName + " 目录", directory);
			string? parent = Directory.GetParent(directory)?.FullName;
			if (parent != null)
			{
				AddDirectory(result, serviceName + " 上级目录", parent);
				AddDirectory(result, serviceName + " 上级 MyControlCenter", Path.Combine(parent, "MyControlCenter"));
			}
			AddDirectory(result, serviceName + " MyControlCenter", Path.Combine(directory, "MyControlCenter"));
		}
		return result;
	}

	private static void AddDirectory(List<(string Name, string Directory)> list, string name, string directory)
	{
		try
		{
			if (!Directory.Exists(directory) || list.Any(item => string.Equals(item.Directory, directory, StringComparison.OrdinalIgnoreCase)))
				return;
			list.Add((name, directory));
		}
		catch
		{
		}
	}

	private static string? ReadServiceImagePath(string serviceName)
	{
		try
		{
			using RegistryKey? key = Registry.LocalMachine.OpenSubKey(
				@"SYSTEM\CurrentControlSet\Services\" + serviceName, writable: false);
			return key?.GetValue("ImagePath") as string;
		}
		catch
		{
			return null;
		}
	}

	private static string? ResolveServiceExecutable(string? imagePath)
	{
		if (string.IsNullOrWhiteSpace(imagePath)) return null;
		string value = Environment.ExpandEnvironmentVariables(imagePath.Trim());
		if (value.StartsWith('"'))
		{
			int end = value.IndexOf('"', 1);
			if (end > 1) value = value.Substring(1, end - 1);
		}
		else
		{
			int end = value.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
			if (end >= 0) value = value.Substring(0, end + 4);
		}
		if (value.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
			value = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), value.Substring(12));
		else if (value.StartsWith(@"\??\", StringComparison.Ordinal))
			value = value.Substring(4);
		return File.Exists(value) ? value : null;
	}

	private static string ServiceState(string serviceName)
	{
		try
		{
			using ServiceHandle handle = OpenServiceHandle(serviceName);
			if (handle.IsInvalid) return "已登记，无法查询运行状态";
			SERVICE_STATUS_PROCESS status = default;
			if (!QueryServiceStatusEx(handle, 0, ref status, (uint)Marshal.SizeOf<SERVICE_STATUS_PROCESS>(), out _))
				return "已登记，状态查询失败";
			return status.CurrentState switch
			{
				4 => "运行中",
				1 => "已停止",
				_ => "状态码=" + status.CurrentState
			};
		}
		catch
		{
			return "已登记，状态未知";
		}
	}

	[DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern IntPtr OpenSCManagerW(string? machine, string? database, uint access);
	[DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern IntPtr OpenServiceW(IntPtr manager, string serviceName, uint access);
	[DllImport("advapi32.dll", SetLastError = true)]
	private static extern bool QueryServiceStatusEx(ServiceHandle service, int level,
		ref SERVICE_STATUS_PROCESS status, uint bufferSize, out uint bytesNeeded);
	[DllImport("advapi32.dll", SetLastError = true)]
	private static extern bool CloseServiceHandle(IntPtr handle);

	private static ServiceHandle OpenServiceHandle(string serviceName)
	{
		IntPtr manager = OpenSCManagerW(null, null, 1);
		if (manager == IntPtr.Zero) return new ServiceHandle(IntPtr.Zero, true);
		try
		{
			IntPtr service = OpenServiceW(manager, serviceName, 4);
			return service == IntPtr.Zero
				? new ServiceHandle(IntPtr.Zero, true)
				: new ServiceHandle(service, ownsHandle: true);
		}
		finally
		{
			CloseServiceHandle(manager);
		}
	}

	private sealed class ServiceHandle : SafeHandle
	{
		internal ServiceHandle(IntPtr handle, bool ownsHandle) : base(IntPtr.Zero, ownsHandle) { SetHandle(handle); }
		public override bool IsInvalid => handle == IntPtr.Zero || handle == new IntPtr(-1);
		protected override bool ReleaseHandle() => CloseServiceHandle(handle);
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct SERVICE_STATUS_PROCESS
	{
		internal uint ServiceType;
		internal uint CurrentState;
		internal uint ControlsAccepted;
		internal uint Win32ExitCode;
		internal uint ServiceSpecificExitCode;
		internal uint CheckPoint;
		internal uint WaitHint;
		internal uint ProcessId;
		internal uint ServiceFlags;
	}

	private static string YesNo(bool value) => value ? "是" : "否";
}
