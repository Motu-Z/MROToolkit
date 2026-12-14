using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MROToolkit.Properties;

namespace MROToolkit.Display;

/// <summary>
/// 「息屏（不睡眠）」执行体 —— 2026-10-11 重构：删除旧的 SC_MONITORPOWER / WMI 背光 0% 方案，
/// 改为 NullSignal 同款「虚拟显示器」方案（usbmmidd_v2 虚拟显示器驱动，第三方驱动版权归 Amyuni Technologies Inc.）：
///   ① 挂载虚拟显示器（未安装则 deviceinstaller64 install 首次注入；已装则直接 enableidd 1 激活）
///   ② displayswitch.exe /external 强切视频信号到虚拟屏 ⇒ 物理屏熄灭、系统保持运行（不睡眠）
///   ③ 100ms 轮询鼠标移动（&gt;5px）→ displayswitch.exe /internal 切回内屏 → enableidd 0 清理虚拟屏
///   ④ 全程持有 ES_SYSTEM_REQUIRED 防空闲睡眠；30 分钟看门狗兜底强制恢复
/// 为什么换方案：S0 现代待机机器上 SC_MONITORPOWER(2) 会被系统当作「进入新型待机」请求
/// （事件 506 原因=SC_MONITORPOWER，软件层绕不开 BIOS 把息屏与睡眠绑定的限制）；虚拟显示器方案
/// 从信号层面切走视频输出，物理屏熄灭但系统完全保持运行，不受待机绑定影响。
/// 参考：https://github.com/IYATT-yx/NullSignal（息屏原理与流程，MIT）。
/// ⛔ 本类不碰电源计划、不写注册表/EC/NVRAM；不持 ES_DISPLAY_REQUIRED（语义=保持显示器亮，与息屏相冲）。
/// 黑屏序列在后台线程执行；驱动组件（usbmmidd_v2 目录）随安装包分发到程序目录。
/// 2026-10-12（实测现象「我发现虚拟屏幕没有关掉,我开了息屏恢复以后」）：生命周期加固 —— 恢复 / 看门狗 /
/// 退出 / 启动四路都走 <see cref="TeardownVirtualDisplay" />，拆除判据改为设备侧状态，且重启时清一次残留。
/// </summary>
internal static class VirtualDisplayBlank
{
	/// <summary>看门狗上限 —— 鼠标检测异常时兜底强制恢复，避免无限黑屏。</summary>
	internal static readonly TimeSpan MaxBlankDuration = TimeSpan.FromMinutes(30L);

	internal const int PollIntervalMs = 100;

	internal const int MouseMoveThresholdPx = 20;

	/// <summary>切换拓扑后的输入稳定期：忽略显示器切换本身造成的鼠标坐标抖动。</summary>
	internal const int InputGraceMs = 1500;

	internal const int TopologySwitchDelayMs = 300;

	internal const int PostRestoreDelayMs = 500;

	private const uint ES_CONTINUOUS = 2147483648u;

	private const uint ES_SYSTEM_REQUIRED = 1u;

	/// <summary>假期间持有的执行态 = ES_CONTINUOUS | ES_SYSTEM_REQUIRED（不含 ES_DISPLAY_REQUIRED）。</summary>
	private const uint BlankExecutionState = 2147483649u;

	private static readonly object Gate = new object();

	private static bool _active;

	private static bool _restoring;

	private static DateTime _restoreStartedUtc;

	private static DateTime _blankStartedUtc;

	private static bool _virtualDisplayOn;

	private static bool _topologySwitched;

	private static DisplayNative.DISPLAYCONFIG_TOPOLOGY_ID _topologyBeforeBlank;

	internal const int MaxVirtualMonitors = 4;

	/// <summary>拆除串行化闸门：恢复线程 / 黑屏线程 / 启动清理可能同时要拆，这里只让一个真正动手。</summary>
	private static readonly object TeardownGate = new object();

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern uint SetThreadExecutionState(uint esFlags);

	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	private struct DISPLAY_DEVICE
	{
		public int cb;

		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
		public string DeviceName;

		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
		public string DeviceString;

		public int StateFlags;

		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
		public string DeviceID;

		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
		public string DeviceKey;
	}

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern bool EnumDisplayDevices(string lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

	[StructLayout(LayoutKind.Sequential)]
	private struct POINT
	{
		public int X;

		public int Y;
	}

	[DllImport("user32.dll")]
	private static extern bool GetCursorPos(out POINT lpPoint);

	internal static bool IsActive
	{
		get
		{
			lock (Gate)
			{
				return _active;
			}
		}
	}

	internal static string Start()
	{
		bool staleReset = false;
		lock (Gate)
		{
			if (_active || _restoring)
			{
				// active > 120s 或 restoring > 30s ⇒ 视为残留（线程异常/睡眠打断）⇒ 强制复位后继续本次息屏
				DateTime now = DateTime.UtcNow;
				double activeAge = _active ? (now - _blankStartedUtc).TotalSeconds : 0.0;
				double restoreAge = _restoring ? (now - _restoreStartedUtc).TotalSeconds : 0.0;
				double age = Math.Max(activeAge, restoreAge);
				bool stale = (_active && activeAge > 120.0) || (_restoring && restoreAge > 30.0);
				if (!stale)
				{
					return Strings.ScreenBlankBusyRestoring;
				}
				Logger.WriteError("[blank] 检测到残留息屏会话（active=" + _active + " restoring=" + _restoring
					+ " age=" + age.ToString("F0") + "s）⇒ 强制复位");
				bool needTeardown = _virtualDisplayOn || _topologySwitched || _active;
				_active = false;
				_restoring = false;
				_restoreStartedUtc = default(DateTime);
				_virtualDisplayOn = false;
				_topologySwitched = false;
				if (needTeardown)
				{
					try
					{
						TeardownVirtualDisplay("stale-reset", restoreTopology: true);
					}
					catch (Exception ex)
					{
						Logger.WriteError("[blank] 残留复位失败 ⇒ " + ex.Message);
						return Strings.ScreenBlankStaleFailed;
					}
				}
				Logger.WriteError("[blank] 残留复位完成 ⇒ 重试 Start()");
				staleReset = true;
			}
			string driverDir = GetDriverDir();
			if (!VerifyDriverFiles(driverDir, out string missing))
			{
				return Strings.ScreenBlankDriverMissing + missing;
			}
			_active = true;
			_blankStartedUtc = DateTime.UtcNow;
			_restoreStartedUtc = default(DateTime);

			_topologyBeforeBlank = ReadCurrentTopology();
		}
		if (staleReset)
		{
			Logger.WriteLine("[blank] 残留复位后重新开始息屏序列（本次点击不再要求用户重试）");
		}		Task.Run(delegate
		{
			try
			{
				RunBlackoutSequence();
			}
			catch (Exception ex)
			{
				Logger.WriteLine("VirtualDisplayBlank sequence failed: " + ex.Message);
				RestoreCore("sequence-failure");
			}
		});
		return null;
	}

	/// <summary>退出/会话结束/失败时的立即恢复：切回内屏 + 清理虚拟屏 + 清执行态（幂等）。</summary>
	internal static void RestoreImmediate()
	{
		RestoreCore("immediate");
	}

	/// <summary>系统即将进入睡眠（SettingsForm 收到 PBT_APMSUSPEND 时调用）：清理本次息屏状态。</summary>
	internal static void AbortOnSuspend()
	{
		RestoreCore("suspend");
	}

	private static void RestoreCore(string reason)
	{
		bool needTeardown;
		lock (Gate)
		{
			if (_restoring)
			{
				return;
			}
			_restoring = true;
			_restoreStartedUtc = DateTime.UtcNow;
			// 置 _active=false：让黑屏线程的等待循环（WaitForExitCondition）立即退出，随后走它自己的恢复路径
			//（/internal + enableidd 0，与这里幂等重复无害）。
			needTeardown = _active || _virtualDisplayOn || _topologySwitched;
			_active = false;
		}
		try
		{
			if (needTeardown)
			{
				TeardownVirtualDisplay("restore/" + reason, restoreTopology: true);
			}
			Logger.WriteLine("VirtualDisplayBlank: restored (" + reason + ").");
		}
		catch (Exception ex)
		{
			Logger.WriteLine("VirtualDisplayBlank restore failed (" + reason + "): " + ex.Message);
		}
		finally
		{
			lock (Gate)
			{
				_restoring = false;
				_restoreStartedUtc = default(DateTime);
			}
			ApplyExecutionState(ES_CONTINUOUS);
		}
	}

	private static void RunBlackoutSequence()
	{
		ApplyExecutionState(BlankExecutionState);
		try
		{
			string driverDir = GetDriverDir();
			EnsureDriverInstalled(driverDir);
			if (!IsActive)
			{

				return;
			}
			lock (Gate)
			{
				_virtualDisplayOn = true;
			}
			EnableVirtualDisplay(driverDir);
			if (!IsActive)
			{
				// 与 RestoreCore 赛跑：恢复的拆除早于这里的 enableidd 1 ⇒ 由本线程补拆（幂等）。
				Logger.WriteLine("Screen blank: restored before topology switch; tearing the virtual display down.");
				TeardownVirtualDisplay("race-after-enable", restoreTopology: false);
				return;
			}
			lock (Gate)
			{
				_topologySwitched = true;
			}
			// 给刚激活的虚拟屏一点出现时间，否则 displayswitch /external 可能还没有可切的目标。
			Thread.Sleep(TopologySwitchDelayMs);
			SwitchTopology(external: true);
			Logger.WriteLine("Screen blank: virtual-display blackout active (mouse move to exit).");
			WaitForExitCondition();
			TeardownVirtualDisplay("input-or-watchdog", restoreTopology: true);
			Logger.WriteLine("Screen blank: restored via virtual-display switch.");
		}
		finally
		{
			lock (Gate)
			{
				_active = false;
			}
			ApplyExecutionState(ES_CONTINUOUS);
		}
	}

	internal static void CleanupResidualOnStartup()
	{
		try
		{
			string driverDir = GetDriverDir();
			if (!Directory.Exists(driverDir))
			{
				return;
			}
			int before = CountVirtualDisplays();
			if (before == 0)
			{
				return;
			}
			Logger.WriteLine("VirtualDisplayBlank: residual virtual display(s) found at startup (count=" + before + "); cleaning up.");
			TeardownVirtualDisplay("startup-residue", restoreTopology: false);
		}
		catch (Exception ex)
		{
			Logger.WriteLine("VirtualDisplayBlank: startup residual cleanup failed: " + ex.Message);
		}
	}

	private static void TeardownVirtualDisplay(string reason, bool restoreTopology)
	{
		lock (TeardownGate)
		{
			try
			{
				if (restoreTopology && _topologySwitched)
				{
					// 先清位再动作：即使 displayswitch 失败也不重复切，且不会再挡住后续的虚拟屏拆除。
					lock (Gate)
					{
						_topologySwitched = false;
					}

					RestoreTopology();
					Thread.Sleep(PostRestoreDelayMs);
				}
				string driverDir = GetDriverDir();
				if (!Directory.Exists(driverDir))
				{
					Logger.WriteLine("VirtualDisplayBlank: teardown (" + reason + ") skipped: driver component missing (" + driverDir + ").");
					return;
				}
				int before = CountVirtualDisplays();
				// 探测失败（-1）时按驱动上限 4 次兜底；一次 enableidd 只关 1 个，所以要按数量逐个关。
				int attempts = (before < 0) ? MaxVirtualMonitors : Math.Min(Math.Max(before, 1), MaxVirtualMonitors);
				string tool = Path.Combine(driverDir, "deviceinstaller64.exe");
				int lastExit = 0;
				for (int i = 0; i < attempts; i++)
				{
					lastExit = RunHidden(tool, "enableidd 0", driverDir);
				}
				int after = CountVirtualDisplays();
				if (after != 0)
				{

					// usbmmidd 自带的 `enableidd 0` **退出码 0 但什么都不做** —— 连call 4 次后设备仍是
					// Started、4 个虚拟屏适配器一个没少（这就是为什么旧代码"恢复成功"的日志照写、屏照留）。
					// deviceinstaller64.exe 本体就是 devcon（`help` 列的是 devcon 的命令表：
					// disable/enable/status/find/remove/...），所以这里退回 `disable usbmmidd`：

					// 而**驱动保留**（设备节点还在，只是 Disabled）⇒ 下次息屏只多一条 `enable usbmmidd`，仍然快。

					int disableExit = RunHidden(tool, "disable usbmmidd", driverDir);
					Logger.WriteLine("VirtualDisplayBlank: 'enableidd 0' left " + after + " virtual display(s); fell back to 'disable usbmmidd' exit=" + disableExit + ".");
					lastExit = disableExit;
					after = CountVirtualDisplays();
				}
				lock (Gate)
				{
					// after == -1（枚举失败）⇒ 保留"可能还有"的标记，下次恢复/启动继续拆。
					_virtualDisplayOn = after != 0;
				}
				if (after > 0)
				{
					Logger.WriteLine("VirtualDisplayBlank: WARN teardown (" + reason + ") left " + after + " virtual display(s) (lastExit=" + lastExit + "); will retry on the next restore/startup.");
				}
				else
				{
					Logger.WriteLine("VirtualDisplayBlank: teardown (" + reason + ") done: before=" + before + " attempts=" + attempts + " after=" + after + " lastExit=" + lastExit + ".");
				}
			}
			catch (Exception ex)
			{
				Logger.WriteLine("VirtualDisplayBlank: teardown (" + reason + ") failed: " + ex.Message);
			}
		}
	}

	private static int CountVirtualDisplays()
	{
		try
		{
			int count = 0;
			DISPLAY_DEVICE device = default(DISPLAY_DEVICE);
			int size = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
			device.cb = size;
			for (uint i = 0u; EnumDisplayDevices(null, i, ref device, 0u); i++)
			{
				if (device.DeviceID.IndexOf("usbmmidd", StringComparison.OrdinalIgnoreCase) >= 0
					|| device.DeviceString.IndexOf("USB Mobile Monitor", StringComparison.OrdinalIgnoreCase) >= 0)
				{
					count++;
				}
				device.cb = size;
			}
			return count;
		}
		catch (Exception ex)
		{
			Logger.WriteLineThrottled("vblank", "virtual-display enumeration failed: " + ex.Message, 60000);
			return -1;
		}
	}

	private static void WaitForExitCondition()
	{
		// displayswitch 切换拓扑时鼠标坐标会跳变；先等输入稳定，再取基准点。
		Thread.Sleep(InputGraceMs);
		POINT initial;
		GetCursorPos(out initial);
		int stableSamples = 0;
		while (true)
		{
			Thread.Sleep(PollIntervalMs);
			POINT current;
			GetCursorPos(out current);
			bool moved = Math.Abs(current.X - initial.X) > MouseMoveThresholdPx
				|| Math.Abs(current.Y - initial.Y) > MouseMoveThresholdPx;
			if (moved)
			{
				stableSamples++;
				if (stableSamples >= 2)
				{
					Logger.WriteLine("Screen blank: mouse movement detected, restoring display.");
					return;
				}
			}
			else
			{
				stableSamples = 0;
			}
			initial = current;
			if ((DateTime.UtcNow - _blankStartedUtc) > MaxBlankDuration)
			{
				Logger.WriteLine("Screen blank: watchdog reached (" + MaxBlankDuration.TotalMinutes + "min), forcing restore.");
				return;
			}
			lock (Gate)
			{
				if (!_active)
				{
					return;
				}
			}
		}
	}

	/// <summary>驱动目录 = 程序目录下的 usbmmidd_v2（随安装包分发）。</summary>
	private static string GetDriverDir()
	{
		return Path.Combine(AppContext.BaseDirectory, "usbmmidd_v2");
	}

	/// <summary>校验驱动关键文件存在。返回 false 时 out 给出缺失清单。</summary>
	private static bool VerifyDriverFiles(string driverDir, out string missing)
	{
		missing = "";
		if (!Directory.Exists(driverDir))
		{
			missing = driverDir;
			return false;
		}
		string[] required = new string[2] { "deviceinstaller64.exe", "usbmmidd.inf" };
		foreach (string fileName in required)
		{
			if (!File.Exists(Path.Combine(driverDir, fileName)))
			{
				missing += (missing.Length > 0 ? "; " : "") + fileName;
			}
		}
		return missing.Length == 0;
	}

	/// <summary>检查系统中是否已存在 usbmmidd 设备节点（pnputil）。</summary>
	private static bool IsDriverInstalled()
	{
		try
		{
			string output = RunHiddenCapture("pnputil", "/enum-devices /deviceid usbmmidd", null);
			return output.IndexOf("usb mobile monitor", StringComparison.OrdinalIgnoreCase) >= 0;
		}
		catch (Exception ex)
		{
			Logger.WriteLineThrottled("vblank", "usbmmidd driver check failed: " + ex.Message, 60000);
			return false;
		}
	}

	/// <summary>首次运行向系统注入虚拟显示驱动（毫秒级；已安装则跳过）。</summary>
	private static void EnsureDriverInstalled(string driverDir)
	{
		if (IsDriverInstalled())
		{
			return;
		}
		Logger.WriteLine("VirtualDisplayBlank: injecting usbmmidd virtual-display driver (first run).");
		RunHidden(Path.Combine(driverDir, "deviceinstaller64.exe"), "install usbmmidd.inf usbmmidd", driverDir);
	}

	/// <summary>激活虚拟显示屏（enableidd 1）。</summary>
	private static void EnableVirtualDisplay(string driverDir)
	{
		string tool = Path.Combine(driverDir, "deviceinstaller64.exe");

		// 所以激活前必须先确保设备是启用状态；已启用时这条命令幂等（devcon 会报 1 device(s) are enabled）。
		int enableExit = RunHidden(tool, "enable usbmmidd", driverDir);
		if (enableExit != 0)
		{
			Logger.WriteLine("VirtualDisplayBlank: 'enable usbmmidd' exit=" + enableExit + " (continuing).");
		}
		RunHidden(tool, "enableidd 1", driverDir);
	}

	/// <summary>读当前显示拓扑（QDC_ONLY_ACTIVE_PATHS）。失败/异常 ⇒ INTERNAL（最保守）。</summary>
	private static DisplayNative.DISPLAYCONFIG_TOPOLOGY_ID ReadCurrentTopology()
	{
		try
		{
			if (DisplayNative.GetDisplayConfigBufferSizes(DisplayNative.QUERY_DEVICE_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS, out uint pathCount, out uint modeCount) != 0)
			{
				return DisplayNative.DISPLAYCONFIG_TOPOLOGY_ID.DISPLAYCONFIG_TOPOLOGY_INTERNAL;
			}
			uint pc = Math.Max(1u, pathCount);
			uint mc = Math.Max(1u, modeCount);
			DisplayNative.DISPLAYCONFIG_PATH_INFO[] paths = new DisplayNative.DISPLAYCONFIG_PATH_INFO[pc];
			DisplayNative.DISPLAYCONFIG_MODE_INFO[] modes = new DisplayNative.DISPLAYCONFIG_MODE_INFO[mc];
			if (DisplayNative.QueryDisplayConfig(DisplayNative.QUERY_DEVICE_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS, ref pc, paths, ref mc, modes, out DisplayNative.DISPLAYCONFIG_TOPOLOGY_ID topology) != 0)
			{
				return DisplayNative.DISPLAYCONFIG_TOPOLOGY_ID.DISPLAYCONFIG_TOPOLOGY_INTERNAL;
			}
			return topology;
		}
		catch
		{
			return DisplayNative.DISPLAYCONFIG_TOPOLOGY_ID.DISPLAYCONFIG_TOPOLOGY_INTERNAL;
		}
	}

	private static void RestoreTopology()
	{
		string arg = _topologyBeforeBlank switch
		{
			DisplayNative.DISPLAYCONFIG_TOPOLOGY_ID.DISPLAYCONFIG_TOPOLOGY_CLONE => "/clone",
			DisplayNative.DISPLAYCONFIG_TOPOLOGY_ID.DISPLAYCONFIG_TOPOLOGY_EXTEND => "/extend",
			DisplayNative.DISPLAYCONFIG_TOPOLOGY_ID.DISPLAYCONFIG_TOPOLOGY_EXTERNAL => "/external",
			_ => "/internal",
		};
		Logger.WriteLine("VirtualDisplayBlank: restore topology by pre-blank kind=" + _topologyBeforeBlank + " => displayswitch " + arg + ".");
		string displayswitch = Path.Combine(Environment.SystemDirectory, "displayswitch.exe");
		int exitCode = RunHidden(displayswitch, arg, null);
		if (exitCode != 0)
		{
			Logger.WriteLine("VirtualDisplayBlank: displayswitch " + arg + " exit=" + exitCode + ".");
		}
	}

	/// <summary>切换显示拓扑：external=true ⇒ 只显示外接/虚拟屏（物理屏灭）。</summary>
	private static void SwitchTopology(bool external)
	{
		string displayswitch = Path.Combine(Environment.SystemDirectory, "displayswitch.exe");
		int exitCode = RunHidden(displayswitch, external ? "/external" : "/internal", null);
		if (exitCode != 0)
		{

			Logger.WriteLine("VirtualDisplayBlank: displayswitch " + (external ? "/external" : "/internal") + " exit=" + exitCode + ".");
		}
	}

	private static int RunHidden(string fileName, string args, string workingDir)
	{
		try
		{
			ProcessStartInfo psi = new ProcessStartInfo(fileName, args)
			{
				UseShellExecute = false,
				CreateNoWindow = true,
				WindowStyle = ProcessWindowStyle.Hidden
			};
			if (!string.IsNullOrEmpty(workingDir))
			{
				psi.WorkingDirectory = workingDir;
			}
			using (Process? p = Process.Start(psi))
			{
				if (p == null)
				{
					return -1;
				}
				if (!p.WaitForExit(15000))
				{
					try
					{
						p.Kill();
					}
					catch
					{
					}
					return -1;
				}
				return p.ExitCode;
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLineThrottled("vblank", "external command failed (" + Path.GetFileName(fileName) + " " + args + "): " + ex.Message, 60000);
			return -1;
		}
	}

	private static string RunHiddenCapture(string fileName, string args, string workingDir)
	{
		ProcessStartInfo psi = new ProcessStartInfo(fileName, args)
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			WindowStyle = ProcessWindowStyle.Hidden,
			RedirectStandardOutput = true,
			StandardOutputEncoding = System.Text.Encoding.UTF8
		};
		if (!string.IsNullOrEmpty(workingDir))
		{
			psi.WorkingDirectory = workingDir;
		}
		using (Process? p = Process.Start(psi))
		{
			if (p == null)
			{
				return "";
			}
			string output = p.StandardOutput.ReadToEnd();
			if (!p.WaitForExit(15000))
			{
				try
				{
					p.Kill();
				}
				catch
				{
				}
			}
			return output;
		}
	}

	private static void ApplyExecutionState(uint flags)
	{
		SetThreadExecutionState(flags);
	}
}
