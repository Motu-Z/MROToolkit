using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace MROToolkit.Display;

internal static class GcuIccProfileAssociator
{
	/// <summary>
	/// 紧急关闭键：默认启用，置 0 关闭。缺失 / 非 0 ⇒ 启用（<see cref="AppConfig.Get"/> 缺省值给 1）。
	/// </summary>
	internal const string ConfigKey = "calib_assoc_gcu_icc";

	private const int PollTimeoutMs = 6000;

	private const int PollIntervalMs = 250;

	private static readonly object AssocGate = new object();

	/// <summary>是否已有一次后台关联在执行（同一时刻只允许一次）。</summary>
	private static bool _assocRunning;

	/// <summary>执行中被新请求覆盖的排队项（只保留最新一次快照）。</summary>
	private static PendingAssociation _assocPending;

	/// <summary>排队中的一次关联请求：前置快照 + 来源标签（仅日志用）。</summary>
	private sealed class PendingAssociation
	{
		internal Snapshot Before;

		internal string Tag = "";
	}

	/// <summary>唯一被监视的目录（判据：GCU 生成的 ICC 会落这里）。</summary>
	private const string SpoolColorDir = @"C:\Windows\System32\spool\drivers\color";

	private const string IcmRoot = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ICM";
	private const string DisplayClassGuid = "{4d36e96e-e325-11ce-bfc1-08002be10318}";
	private const string AssociationsDisplay = IcmRoot + @"\ProfileAssociations\Display";
	/// <summary>显示器 Class 关联键（<c>0000..0008</c> 九槽挂在它下面，与 <see cref="IccHelper"/> 完全一致）。</summary>
	private const string AssociationsClassKey = AssociationsDisplay + @"\" + DisplayClassGuid;
	/// <summary>传统 DISPLAY 关联槽（页面/注册项自洽用，与 <see cref="IccHelper"/> 一致）。</summary>
	private const string AssociationsDisplayKey = AssociationsDisplay + @"\DISPLAY";
	private const string RegisteredProfilesKey = IcmRoot + @"\RegisteredProfiles";

	private const int AssociationSlots = 9;

	private static readonly string UserColorDir = Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
		@"Microsoft\Windows\Color");

	[DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern IntPtr CreateDC(string driver, string device, string port, IntPtr devMode);

	[DllImport("gdi32.dll", SetLastError = true)]
	private static extern bool DeleteDC(IntPtr hdc);

	[DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern bool GetICMProfile(IntPtr hdc, ref uint size, StringBuilder name);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern bool EnumDisplayDevices(string device, uint devNum, ref DISPLAY_DEVICE info, uint flags);

	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	private struct DISPLAY_DEVICE
	{
		public int cb;

		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
		public string DeviceName;

		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
		public string DeviceString;

		public uint StateFlags;

		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
		public string DeviceID;

		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
		public string DeviceKey;
	}

	/// <summary>单个文件在快照里的样子（只用于"变没变"的比对）。</summary>
	internal sealed class FileStamp
	{
		internal long Length;

		internal long Ticks;
	}

	internal sealed class Snapshot
	{
		/// <summary>spool 目录的文件名 → (大小, mtime)。</summary>
		internal Dictionary<string, FileStamp> Spool = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);

		/// <summary>目标显示器关联槽注册表路径（回退用）。</summary>
		internal string RegistryPath = "";

		/// <summary>写前该槽的 <c>ICMProfile</c> 原值（<b>只读注册表</b>，仅日志/取证）。</summary>
		internal string SlotProfileBefore = null;

		internal bool Ready;

		internal string Reason = "";

		internal string Describe()
		{
			return "ICMProfile=[" + (SlotProfileBefore ?? "(无)") + "] 槽=" + RegistryPath + " 快照 spool="
				+ Spool.Count.ToString(CultureInfo.InvariantCulture);
		}
	}

	internal sealed class AssociationBackup
	{
		internal Dictionary<string, string[]> Slots = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

		internal string DisplayProfile;

		internal bool DisplayProfileExisted;

		internal string RegisteredValue;

		internal bool RegisteredValueExisted;

		internal bool RegisteredSubKeyExisted;

		internal bool UserColorFileExisted;
	}

	/// <summary>本次动作的结果（只用于日志与调用方判断）。</summary>
	internal sealed class Outcome
	{
		internal bool Applied;

		internal bool Skipped;

		internal string Chosen = "(无)";

		internal string Candidates = "(无)";

		internal string Before = "(无)";

		internal string After = "(无)";

		internal string Reason = "";

		internal bool RolledBack;
	}

	/// <summary>功能是否启用（默认启用）。</summary>
	private static bool Enabled()
	{
		return AppConfig.Get(ConfigKey, 1) != 0;
	}

	private static Dictionary<string, FileStamp> SnapSpool()
	{
		Dictionary<string, FileStamp> result = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);
		try
		{
			if (!Directory.Exists(SpoolColorDir))
			{
				return result;
			}
			foreach (string file in Directory.EnumerateFiles(SpoolColorDir))
			{
				string ext = Path.GetExtension(file);
				if (!ext.Equals(".icm", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".icc", StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}
				try
				{
					FileInfo info = new FileInfo(file);
					FileStamp stamp = new FileStamp();
					stamp.Length = info.Length;
					stamp.Ticks = info.LastWriteTimeUtc.Ticks;
					result[Path.GetFileName(file)] = stamp;
				}
				catch
				{
					// 单个文件读不到就跳过，不影响整体比对
				}
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[icc-assoc] spool 快照未完成 dir=" + SpoolColorDir + " : " + ex.Message);
		}
		return result;
	}

	private static bool TryResolveTarget(out string gdiDevice, out string slotRegistryPath, out string monitorDeviceId, out string reason)
	{
		gdiDevice = "";
		slotRegistryPath = "";
		monitorDeviceId = "";
		reason = "";
		string gdi = ScreenNative.FindLaptopScreen(out ScreenNative.InternalScreenConfidence confidence, out string technology);
		if (string.IsNullOrEmpty(gdi))
		{
			reason = "内屏未识别（FindLaptopScreen 返回空）";
			return false;
		}
		DISPLAY_DEVICE monitor = default(DISPLAY_DEVICE);
		monitor.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
		if (!EnumDisplayDevices(gdi, 0u, ref monitor, 0u))
		{
			reason = "EnumDisplayDevices(" + gdi + ",0) 失败 err=" + Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture);
			return false;
		}
		monitorDeviceId = monitor.DeviceID ?? "";
		string key = monitor.DeviceKey ?? "";
		// DeviceKey 形如 \Registry\Machine\System\CurrentControlSet\Control\Class\{…}\0001
		int slash = key.LastIndexOf('\\');
		if (slash < 0 || slash + 1 >= key.Length)
		{
			reason = "监视器 DeviceKey 末段取不到（槽号未知）: " + key;
			return false;
		}
		string slot = key.Substring(slash + 1);
		if (slot.Length == 0)
		{
			reason = "监视器 DeviceKey 末段为空: " + key;
			return false;
		}
		gdiDevice = gdi;
		slotRegistryPath = AssociationsDisplay + "\\" + DisplayClassGuid + "\\" + slot;
		reason = "校色=" + technology + " 可信度=" + confidence + " 监视器=" + monitorDeviceId + " 槽=" + slot;
		return true;
	}

	private static string ReadBackIcmProfile(string gdiDevice)
	{
		IntPtr hdc = CreateDC(null, gdiDevice, null, IntPtr.Zero);
		if (hdc == IntPtr.Zero)
		{
			return "(CreateDC 未成功 err=" + Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture) + ")";
		}
		try
		{
			uint needed = 0u;
			// 先问所需长度（文档：pszFilename 为 NULL 且成功时把所需大小写回）
			GetICMProfile(hdc, ref needed, null);
			if (needed == 0u)
			{
				return "(读回无返回 err=" + Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture) + ")";
			}
			StringBuilder buffer = new StringBuilder((int)needed);
			uint size = needed;
			if (!GetICMProfile(hdc, ref size, buffer))
			{
				return "(读回未被接受 err=" + Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture) + ")";
			}
			return Path.GetFileName(buffer.ToString());
		}
		catch (Exception ex)
		{
			return "(读回异常: " + ex.Message + ")";
		}
		finally
		{
			DeleteDC(hdc);
		}
	}

	private static string FirstOf(object value)
	{
		string[] array = value as string[];
		if (array != null)
		{
			return (array.Length == 0) ? null : array[0];
		}
		return value as string;
	}

	/// <summary>把注册表值（REG_MULTI_SZ / REG_SZ）统一成 <c>string[]</c>；不存在返回 null。</summary>
	private static string[] AsArray(object value)
	{
		string[] array = value as string[];
		if (array != null)
		{
			return array;
		}
		string single = value as string;
		return (single == null) ? null : new string[1] { single };
	}

	private static bool IsValidIccHeader(string path)
	{
		try
		{
			using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
			{
				if (stream.Length < 128L)
				{
					return false;
				}
				byte[] head = new byte[40];
				if (stream.Read(head, 0, 40) < 40)
				{
					return false;
				}
				return head[36] == 97 && head[37] == 99 && head[38] == 115 && head[39] == 112;
			}
		}
		catch
		{
			return false;
		}
	}

	private static AssociationBackup CaptureAssociationBackup(string fileName)
	{
		AssociationBackup backup = new AssociationBackup();
		try
		{
			using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AssociationsClassKey))
			{
				for (int i = 0; i < AssociationSlots; i++)
				{
					string slotName = "000" + i.ToString(CultureInfo.InvariantCulture);
					string[] values = null;
					if (key != null)
					{
						using (RegistryKey slot = key.OpenSubKey(slotName))
						{
							if (slot != null)
							{
								values = AsArray(slot.GetValue("ICMProfile"));
							}
						}
					}
					backup.Slots[slotName] = values;
				}
			}
			using (RegistryKey display = Registry.CurrentUser.OpenSubKey(AssociationsDisplayKey))
			{
				if (display != null)
				{
					object value = display.GetValue("ICMProfile");
					backup.DisplayProfileExisted = value != null;
					backup.DisplayProfile = FirstOf(value);
				}
			}
			using (RegistryKey registered = Registry.CurrentUser.OpenSubKey(RegisteredProfilesKey))
			{
				if (registered != null)
				{
					object value = registered.GetValue(fileName);
					backup.RegisteredValueExisted = value != null;
					backup.RegisteredValue = value as string;
					backup.RegisteredSubKeyExisted = registered.OpenSubKey(fileName) != null;
				}
			}
			backup.UserColorFileExisted = File.Exists(Path.Combine(UserColorDir, fileName));
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[icc-assoc] 写前备份不完整（继续，回退可能不全）: " + ex.Message);
		}
		return backup;
	}

	private static string ReadSlotRegistry(string slotPath)
	{
		try
		{
			using (RegistryKey key = Registry.CurrentUser.OpenSubKey(slotPath))
			{
				if (key != null)
				{

					return FirstOf(key.GetValue("ICMProfile"));
				}
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[icc-assoc] 读关联槽未成功: " + ex.Message);
		}
		return null;
	}

	private static bool ReadbackBlocksFeature(out string reason)
	{
		var hw = Program.hw;
		var generation = MROToolkit.Gpu.DgpuGenerationKind.Unknown;
		bool modeSeen = false;
		if (hw != null)
		{
			generation = hw.DgpuGeneration;
			modeSeen = hw.ColorCalibrationModeSeen;
		}
		if (MROToolkit.Hardware.ColorCalibrationSwitchPolicy.SupportsReadback(generation, modeSeen))
		{
			reason = "有回读（代际=" + generation.ToString() + " 档位已上报=" + modeSeen + " SupportsReadback=true）";
			return true;
		}
		if (generation == MROToolkit.Gpu.DgpuGenerationKind.Gen50)
		{
			reason = "50 系（有回读族；本次 GCU 尚未上报档位字段 代际=Gen50 档位已上报=False SupportsReadback=false，按判据仍整体跳过）";
			return true;
		}
		reason = "无回读（代际=" + generation.ToString() + " 档位已上报=" + modeSeen + " SupportsReadback=false）";
		return false;
	}

	internal static Task<Snapshot> CaptureAsync(string tag = "入口")
	{
		if (!Enabled())
		{
			return Task.FromResult<Snapshot>(null);
		}
		string readbackReason;
		if (ReadbackBlocksFeature(out readbackReason))
		{
			Logger.WriteLine("[icc-assoc] tag=" + tag + " skip=有回读 —— 因该机有回读能力（" + readbackReason
				+ "），本次跳过 ICC 自动关联（本次不拍快照/不枚举 spool/不轮询/不写注册表）");
			return Task.FromResult<Snapshot>(null);
		}
		return Task.Run(delegate
		{
			Snapshot snapshot = new Snapshot();
			string gdi;
			string slotPath;
			string monitorId;
			string targetReason;
			if (!TryResolveTarget(out gdi, out slotPath, out monitorId, out targetReason))
			{
				snapshot.Ready = false;
				snapshot.Reason = targetReason;
				Logger.WriteLine("[icc-assoc] 前置快照未建立 —— " + targetReason);
				return snapshot;
			}
			snapshot.RegistryPath = slotPath;
			snapshot.SlotProfileBefore = ReadSlotRegistry(slotPath);
			snapshot.Spool = SnapSpool();
			snapshot.Ready = true;
			snapshot.Reason = targetReason;
			Logger.WriteLine("[icc-assoc] 前置快照 taken=" + snapshot.Spool.Count.ToString(CultureInfo.InvariantCulture)
				+ " dir=" + SpoolColorDir + " 槽=" + slotPath + " 槽内ICMProfile=" + (snapshot.SlotProfileBefore ?? "(无)"));
			return snapshot;
		});
	}

	internal static void ApplyAfterCalibrationOnDetached(Snapshot before, string tag)
	{
		try
		{
			if (before == null || !Enabled())
			{
				return;
			}

			string readbackReasonSkip;
			if (ReadbackBlocksFeature(out readbackReasonSkip))
			{
				Logger.WriteLine("[icc-assoc] tag=" + tag + " skip=有回读（调度前兜底） —— 因该机有回读能力（"
					+ readbackReasonSkip + "），本次跳过 ICC 自动关联");
				return;
			}
			lock (AssocGate)
			{
				PendingAssociation request = new PendingAssociation();
				request.Before = before;
				request.Tag = tag;
				_assocPending = request;
				if (_assocRunning)
				{
					Logger.WriteLine("[icc-assoc] 已有一次关联在执行 ⇒ 本次(" + tag + ")排队（只留最新一次：不并发、不重复触发）");
					return;
				}
				_assocRunning = true;
			}
			Logger.WriteLine("[icc-assoc] 关联转入后台（即发即忘，调用方不等待）tag=" + tag);
			Task.Run((Func<Task>)DrainAssociations);
		}
		catch (Exception ex)
		{

			lock (AssocGate)
			{
				_assocRunning = false;
				_assocPending = null;
			}
			Logger.WriteLine("[icc-assoc] 后台关联未能启动(" + tag + "): " + ex.Message);
		}
	}

	private static async Task DrainAssociations()
	{
		while (true)
		{
			PendingAssociation current;
			lock (AssocGate)
			{
				current = _assocPending;
				_assocPending = null;
				if (current == null)
				{
					_assocRunning = false;
					return;
				}
			}
			try
			{
				Outcome outcome = await ApplyAfterCalibrationOnAsync(current.Before).ConfigureAwait(continueOnCapturedContext: false);
				Logger.WriteLine("[icc-assoc] 关联结果(" + current.Tag + ") applied=" + outcome.Applied + " 跳过=" + outcome.Skipped
					+ " 挑中=" + outcome.Chosen + " 回退=" + outcome.RolledBack + " 原因=" + outcome.Reason);
			}
			catch (Exception ex)
			{

				Logger.WriteLine("[icc-assoc] 关联异常(" + current.Tag + ") " + ex.GetType().Name + ": " + ex.Message + " | " + ex.StackTrace);
			}
		}
	}

	/// <summary>
	/// 校色「开」成功之后调用：轮询比对 spool 前后快照，认出 GCU 刚生成的 ICC，关联到内屏并读回验证。
	/// </summary>
	internal static async Task<Outcome> ApplyAfterCalibrationOnAsync(Snapshot before)
	{
		Outcome outcome = new Outcome();
		if (!Enabled())
		{
			return outcome;
		}
		if (before == null || !before.Ready || string.IsNullOrEmpty(before.RegistryPath))
		{
			outcome.Reason = "前置快照不可用（无法回退，放弃）";
			Logger.WriteLine("[icc-assoc] 放弃 —— " + outcome.Reason);
			return outcome;
		}
		outcome.Before = before.Describe();
		List<string> newFiles = new List<string>();
		Dictionary<string, FileStamp> changed = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);
		// 新档要"连续两次轮询体积一致"才算写完，故记上一轮看到的体积
		Dictionary<string, long> lastSize = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
		int polls = 0;
		long deadline = Environment.TickCount64 + PollTimeoutMs;
		while (Environment.TickCount64 < deadline)
		{
			polls++;
			newFiles.Clear();
			changed.Clear();
			Dictionary<string, FileStamp> now = SnapSpool();
			foreach (KeyValuePair<string, FileStamp> pair in now)
			{
				if (pair.Value.Length <= 0L)
				{
					continue;
				}
				FileStamp old;
				if (!before.Spool.TryGetValue(pair.Key, out old))
				{
					long seen;
					if (lastSize.TryGetValue(pair.Key, out seen) && seen == pair.Value.Length)
					{
						newFiles.Add(pair.Key);
					}
					else
					{
						lastSize[pair.Key] = pair.Value.Length;
					}
					continue;
				}
				if (old.Ticks != pair.Value.Ticks)
				{
					// 兜底分支的素材：同名档被改写（mtime 变了）
					changed[pair.Key] = pair.Value;
				}
			}
			if (newFiles.Count > 0)
			{
				break;
			}
			await Task.Delay(PollIntervalMs).ConfigureAwait(continueOnCapturedContext: false);
		}

		bool usedFallback = false;
		List<string> candidates;
		if (newFiles.Count > 0)
		{
			candidates = new List<string>(newFiles);
		}
		else if (changed.Count > 0)
		{
			candidates = new List<string>(changed.Keys);
			usedFallback = true;
		}
		else
		{
			candidates = new List<string>();
		}
		StringBuilder audit = new StringBuilder();
		foreach (string name in candidates)
		{
			audit.Append("[" + name + " " + DescribeFile(name) + "] ");
		}
		outcome.Candidates = (audit.Length == 0) ? "(无)" : audit.ToString().Trim();
		if (candidates.Count == 0)
		{
			outcome.Reason = "轮询 " + polls.ToString(CultureInfo.InvariantCulture) + " 次（上限 "
				+ PollTimeoutMs.ToString(CultureInfo.InvariantCulture) + "ms）内 spool 既无新增文件名、也无已有档 mtime 变化 ⇒ 本次不关联";
			Logger.WriteLine("[icc-assoc] 轮询结束 polls=" + polls.ToString(CultureInfo.InvariantCulture)
				+ " new=[] changed=[] picked=(无) reason=" + outcome.Reason);
			Logger.WriteLine("[icc-assoc] 放弃 —— " + outcome.Reason);
			return outcome;
		}
		Logger.WriteLine("[icc-assoc] 轮询结束 polls=" + polls.ToString(CultureInfo.InvariantCulture)
			+ " new=[" + string.Join(",", newFiles.ToArray()) + "] changed=[" + string.Join(",", new List<string>(changed.Keys).ToArray())
			+ "] picked=" + candidates.Count.ToString(CultureInfo.InvariantCulture) + " 个候选 branch="
			+ (usedFallback ? "兜底:已有档 mtime 变化" : "主:新文件名") + " 候选=" + outcome.Candidates);
		if (usedFallback)
		{
			Logger.WriteLine("[icc-assoc] 走兜底分支：本次没有新增文件名，改用已有档 mtime 变化者（防 GCU 改写同名档）");
		}
		// 多个候选 ⇒ 取 mtime 最新者
		string chosen = null;
		DateTime chosenTime = DateTime.MinValue;
		foreach (string name in candidates)
		{
			try
			{
				DateTime mtime = new FileInfo(Path.Combine(SpoolColorDir, name)).LastWriteTime;
				if (chosen == null || mtime > chosenTime)
				{
					chosen = name;
					chosenTime = mtime;
				}
			}
			catch
			{
			}
		}
		if (chosen == null)
		{
			outcome.Reason = "候选取最新者未成立";
			Logger.WriteLine("[icc-assoc] 放弃 —— " + outcome.Reason);
			return outcome;
		}
		outcome.Chosen = chosen;
		string spoolPath = Path.Combine(SpoolColorDir, chosen);

		string gdiNow;
		string slotNow;
		string monNow;
		string reasonNow;
		if (!TryResolveTarget(out gdiNow, out slotNow, out monNow, out reasonNow))
		{
			outcome.Reason = "后置解析目标未成立: " + reasonNow;
			Logger.WriteLine("[icc-assoc] 放弃 —— " + outcome.Reason);
			return outcome;
		}
		AssociationBackup backup = CaptureAssociationBackup(chosen);
		string writeError;
		bool rc = WriteAssociation(chosen, out writeError);
		if (!rc)
		{
			Logger.WriteLine("[icc-assoc] ApplyIcc 未成功: " + writeError);
		}
		string slotAfter = rc ? ReadSlotRegistry(slotNow) : null;

		string readback = rc ? ReadBackIcmProfile(gdiNow) : "(未写入，未读)";
		bool slotOk = string.Equals(slotAfter, chosen, StringComparison.OrdinalIgnoreCase);
		bool readbackOk = string.Equals(readback, chosen, StringComparison.OrdinalIgnoreCase);
		bool ok = rc && slotOk;
		outcome.After = "槽ICMProfile=[" + (slotAfter ?? "(无)") + "] GetICMProfile=" + readback;
		Logger.WriteLine("[icc-assoc] ApplyIcc path=" + spoolPath + " rc=" + rc + " 槽读回=" + (slotAfter ?? "(无)")
			+ " GetICMProfile=" + readback + " slotOk=" + slotOk + " readbackOk=" + readbackOk + " ok=" + ok);
		if (!ok)
		{
			outcome.Reason = "写入未生效（rc=" + rc + " 槽读回=" + (slotAfter ?? "(无)") + "）";
			string rollbackNote;
			RestoreAssociation(backup, chosen, out rollbackNote);
			outcome.RolledBack = true;
			outcome.After = "槽ICMProfile=[" + (ReadSlotRegistry(slotNow) ?? "(无)") + "]";
			Logger.WriteLine("[icc-assoc] 已回退（" + rollbackNote + "）reason=" + outcome.Reason);
			return outcome;
		}
		if (!readbackOk)
		{

			Logger.WriteLine("[icc-assoc] GetICMProfile 未指向新档（本进程 GDI/mscms 进程级缓存：进程内首次读之后固定；"
				+ "注册表槽已确认写入 ⇒ 保留关联，新开进程/颜色管理页会显示新档）");
		}
		outcome.Applied = true;
		outcome.Reason = readbackOk ? "已关联，槽读回与 GetICMProfile 都指向新档" : "已关联，槽读回指向新档（GetICMProfile 为本进程缓存值）";
		Logger.WriteLine("[icc-assoc] 成功 file=" + chosen + " " + outcome.After + " 全部候选=" + outcome.Candidates);
		return outcome;
	}

	private static string DescribeFile(string name)
	{
		try
		{
			FileInfo info = new FileInfo(Path.Combine(SpoolColorDir, name));
			return info.Length.ToString(CultureInfo.InvariantCulture) + "B "
				+ info.LastWriteTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
				+ " ICC结构=" + (IsValidIccHeader(info.FullName) ? "yes" : "no");
		}
		catch (Exception ex)
		{
			return "读属性未成功: " + ex.Message;
		}
	}

	private static bool WriteAssociation(string fileName, out string error)
	{
		error = "";
		string path = Path.Combine(SpoolColorDir, fileName);
		if (!File.Exists(path))
		{
			error = "spool 里没有该档: " + path;
			return false;
		}
		if (!IccHelper.ApplyIcc(path))
		{
			error = "IccHelper.ApplyIcc 返回 false（详见其自身日志）";
			return false;
		}
		return true;
	}

	/// <summary>按备份还原 <see cref="IccHelper.ApplyIcc"/> 碰过的全部位置（只碰这些）。</summary>
	private static bool RestoreAssociation(AssociationBackup backup, string fileName, out string note)
	{
		note = "";
		if (backup == null)
		{
			note = "无备份，未回退";
			return false;
		}
		try
		{
			using (RegistryKey key = Registry.CurrentUser.CreateSubKey(AssociationsClassKey))
			{
				for (int i = 0; i < AssociationSlots; i++)
				{
					string slotName = "000" + i.ToString(CultureInfo.InvariantCulture);
					string[] values = backup.Slots.ContainsKey(slotName) ? backup.Slots[slotName] : null;
					using (RegistryKey slot = key?.CreateSubKey(slotName))
					{
						if (slot == null)
						{
							continue;
						}
						if (values == null || values.Length == 0)
						{
							slot.DeleteValue("ICMProfile", throwOnMissingValue: false);
						}
						else
						{
							slot.SetValue("ICMProfile", values, RegistryValueKind.MultiString);
						}
					}
				}
			}
			using (RegistryKey display = Registry.CurrentUser.CreateSubKey(AssociationsDisplayKey))
			{
				if (display != null)
				{
					if (!backup.DisplayProfileExisted || string.IsNullOrEmpty(backup.DisplayProfile))
					{
						display.DeleteValue("ICMProfile", throwOnMissingValue: false);
					}
					else
					{
						display.SetValue("ICMProfile", backup.DisplayProfile, RegistryValueKind.String);
					}
				}
			}
			using (RegistryKey registered = Registry.CurrentUser.OpenSubKey(RegisteredProfilesKey, writable: true))
			{
				if (registered != null)
				{
					if (!backup.RegisteredValueExisted)
					{
						registered.DeleteValue(fileName, throwOnMissingValue: false);
					}
					else
					{
						registered.SetValue(fileName, backup.RegisteredValue ?? "", RegistryValueKind.String);
					}
				}
			}
			if (!backup.RegisteredSubKeyExisted)
			{
				Registry.CurrentUser.DeleteSubKey(RegisteredProfilesKey + "\\" + fileName, throwOnMissingSubKey: false);
			}
			if (!backup.UserColorFileExisted)
			{
				try
				{
					string userPath = Path.Combine(UserColorDir, fileName);
					if (File.Exists(userPath))
					{
						File.Delete(userPath);
					}
				}
				catch
				{

				}
			}
			note = "九槽 + DISPLAY + RegisteredProfiles + 用户颜色目录副本";
			return true;
		}
		catch (Exception ex)
		{
			note = "回退异常: " + ex.Message;
			return false;
		}
	}

	internal static string DescribeIdentification()
	{
		List<string> lines = new List<string>();
		string gdi;
		string slotPath;
		string monitorId;
		string targetReason;
		if (!TryResolveTarget(out gdi, out slotPath, out monitorId, out targetReason))
		{
			lines.Add("目标解析未成立: " + targetReason);
		}
		else
		{
			lines.Add("设备=" + gdi + " 监视器=" + monitorId + " 槽=" + slotPath);
			lines.Add("槽内ICMProfile=" + (ReadSlotRegistry(slotPath) ?? "(无)"));
		}
		lines.Add("启用=" + (Enabled() ? "是" : "否(" + ConfigKey + "=0)"));
		lines.Add("监视目录=" + SpoolColorDir + " 存在=" + Directory.Exists(SpoolColorDir) + " 文件数="
			+ SnapSpool().Count.ToString(CultureInfo.InvariantCulture));
		StringBuilder sb = new StringBuilder();
		foreach (string line in lines)
		{
			sb.AppendLine(line);
		}
		return sb.ToString();
	}
}
