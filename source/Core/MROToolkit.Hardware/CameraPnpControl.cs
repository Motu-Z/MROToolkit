//

//     · 枚举：SetupDiGetClassDevs(Camera 类 {ca3e7ab9-…} → Image 类 {6bdd1fc6-…}) + SetupDiEnumDeviceInfo；
//     · 识别：Camera 类设备默认认；Image 类**必须**名字含 camera/webcam/摄像头关键字

//     · 禁用/启用：SetupDiSetClassInstallParams(DIF_PROPERTYCHANGE, DICS_FLAG_GLOBAL)
//                   + SetupDiChangeState(DICS_DISABLE / DICS_ENABLE)；
//     · 状态回读：CM_Get_DevNode_Status（problem == 22 = CM_PROB_DISABLED）
//                 ＋ SPDRP_CONFIGFLAGS（CONFIGFLAG_DISABLED = 0x1）—— 双判据，任一成立即判已禁用。
//

//      （GCU 机型的 WEBCAM_ON/OFF 那条原路逐位不变；无摄像头设备时才退回旧的隐私键兜底）。

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace MROToolkit.Hardware;

internal static class CameraPnpControl
{
	// ──────────────────────────────────────────────────────────────────────

	// ──────────────────────────────────────────────────────────────────────

	/// <summary>Camera（摄像头）设备安装类 GUID。</summary>
	private static readonly Guid CameraClassGuid = new Guid("ca3e7ab9-b4c3-4ae6-8251-579ef933890f");

	private static readonly Guid ImageClassGuid = new Guid("6bdd1fc6-810f-11d0-bec7-08002be2092f");

	private static readonly Guid[] DeviceClassGuids = new Guid[2] { CameraClassGuid, ImageClassGuid };

	private static readonly string[] DeviceClassNames = new string[2] { "Camera", "Image" };

	private static readonly string[] ScannerPrinterKeywords = new string[10]
	{
		"scanner", "scan ", "扫描", "扫描仪", "printer", "打印机", "fax", "传真", "adf", "imaging"
	};

	private static readonly string[] VirtualCameraKeywords = new string[9]
	{
		"virtual", "虚拟", "obs", "snap camera", "manycam", "nvidia broadcast", "e2esoft", "vcam", "droidcam"
	};

	private static readonly string[] IrHelloKeywords = new string[6]
	{
		"infrared", "红外", "ir camera", "ir webcam", "windows hello", "hello face"
	};

	// ──────────────────────────────────────────────────────────────────────

	// ──────────────────────────────────────────────────────────────────────

	private const int ErrorAccessDenied = 5;

	private const int CrSuccess = 0;

	private const uint DigcfPresent = 0x00000002;

	private const uint SpdrpDeviceDesc = 0x00000000;

	private const uint SpdrpClass = 0x00000007;

	private const uint SpdrpConfigFlags = 0x0000000A;

	private const uint SpdrpFriendlyName = 0x0000000C;

	/// <summary><c>CONFIGFLAG_DISABLED</c>：设备被"禁用"时 ConfigFlags 里置的这一位。</summary>
	private const uint ConfigFlagDisabled = 0x00000001;

	private const uint DifPropertyChange = 0x00000012;

	private const uint DicsEnable = 0x00000001;

	private const uint DicsDisable = 0x00000002;

	private const uint DicsFlagGlobal = 0x00000001;

	private const uint DicsFlagConfigSpecific = 0x00000002;

	/// <summary><c>CM_PROB_DISABLED</c>：设备管理器里"已禁用"的设备 problem code = 22。</summary>
	private const uint CmProbDisabled = 22;

	private static readonly IntPtr InvalidHandleValue = new IntPtr(-1);

	    // 摄像头枚举走 PnP，单次可达数百毫秒；界面每 1.4-2 秒刷新一次状态，缓存太短就等于每次都真枚举。
    // 开关状态另有事件与显式失效（InvalidateCache），不需要靠短 TTL 保鲜。
    private const int CacheTtlMs = 15000;

	private static readonly object Gate = new object();

	private static List<CameraDeviceInfo> _cache;

	private static long _cacheAtMs;

	private static string _cacheDetail = string.Empty;

	internal readonly record struct CameraDeviceInfo(string Name, string ClassName, bool Disabled, uint ProblemCode);

	/// <summary>
	/// <summary>丢掉摄像头枚举缓存（开关切换后调用，避免读回旧状态）。</summary>
	internal static void InvalidateCache()
	{
		try
		{
			_cache = null!;
			_cacheAtMs = 0;
			_cacheDetail = string.Empty;
		}
		catch
		{
		}
	}

	internal static bool HasCamera
	{
		get
		{

			return (Volatile.Read(ref _hasCameraProbed) == 1) ? _hasCameraCached : ProbeHasCamera();
		}
	}

	private static int _hasCameraProbed;

	private static bool _hasCameraCached;
	// **只读缓存**（未探测过 = false， **不做 SetupAPI 枚举**）—— 给"打开设置/构建行/算能力位"用
	internal static bool HasCameraCached
	{
		get
		{
			return Volatile.Read(ref _hasCameraProbed) == 1 && _hasCameraCached;
		}
	}

	internal static bool ProbeHasCamera()
	{
		try
		{
			bool has = TryReadDevices(forceRefresh: true, out IReadOnlyList<CameraDeviceInfo> devices, out string _) && devices.Count > 0;
			_hasCameraCached = has;
			return has;
		}
		catch (Exception)
		{
			_hasCameraCached = false;
			return false;
		}
		finally
		{
			Volatile.Write(ref _hasCameraProbed, 1);
		}
	}

	internal static bool TryGetEnabled(out bool enabled, out string detail)
	{
		enabled = false;
		detail = string.Empty;
		try
		{
			if (!TryReadDevices(forceRefresh: false, out IReadOnlyList<CameraDeviceInfo> devices, out string readDetail))
			{
				detail = readDetail;
				return false;
			}
			if (devices.Count == 0)
			{
				detail = "未找到可控制的摄像头设备";
				return false;
			}
			enabled = AnyEnabled(devices);
			detail = Describe(devices);
			return true;
		}
		catch (Exception ex)
		{
			detail = ex.GetType().Name + " " + ex.Message;
			return false;
		}
	}

	internal static bool TrySetEnabled(bool enable, out bool confirmed, out string detail)
	{
		confirmed = false;
		detail = string.Empty;
		string target = enable ? "启用" : "禁用";
		try
		{
			if (!EnumerateRaw(applyChange: true, enableTarget: enable, out List<CameraDeviceInfo> devices,
				out int changed, out List<string> applyErrors, out bool accessDenied, out string scanDetail))
			{
				detail = "枚举失败：" + scanDetail;
				Logger.WriteLine("[camera] ⚠️ 失败：PnP " + target + " 未执行 · " + detail);
				return false;
			}
			if (devices.Count == 0)
			{
				detail = "未找到可控制的摄像头设备";
				Logger.WriteLine("[camera] ⚠️ 失败：PnP " + target + " 未执行 · " + detail);
				return false;
			}

			IReadOnlyList<CameraDeviceInfo> after = devices;
			string readDetail = Describe(devices);
			bool readbackOk = false;
			for (int attempt = 0; attempt < 3; attempt++)
			{
				readbackOk = TryReadDevices(forceRefresh: true, out after, out readDetail);
				confirmed = readbackOk && MatchesTarget(enable, after);
				if (confirmed)
				{
					break;
				}
				Thread.Sleep(150);
			}
			string failText = (applyErrors.Count > 0) ? " · 写入失败=" + string.Join("；", applyErrors) : string.Empty;
			string adminText = accessDenied ? " · 需要管理员（ERROR_ACCESS_DENIED=5）" : string.Empty;
			string readText = readbackOk ? string.Empty : " · 回读失败：" + readDetail;
			detail = "changed=" + changed + " 台 · 设备=" + Describe(after) + failText + adminText + readText;
			Logger.WriteLine("[camera] PnP " + target + " ⇒ ok=" + confirmed + " · " + detail);
			if (!confirmed)
			{
				Logger.WriteLine("[camera] ⚠️ 失败：PnP " + target + " 写后回读不一致（期望"
					+ (enable ? "至少一台启用" : "全部禁用") + "）⇒ 界面将按真实状态回滚");
			}
			return confirmed;
		}
		catch (Exception ex)
		{
			detail = ex.GetType().Name + " " + ex.Message;
			Logger.WriteLine("[camera] ⚠️ 失败：PnP " + target + " 异常 · " + detail);
			return false;
		}
	}

	// ──────────────────────────────────────────────────────────────────────

	// ──────────────────────────────────────────────────────────────────────

	private static bool TryReadDevices(bool forceRefresh, out IReadOnlyList<CameraDeviceInfo> devices, out string detail)
	{
		lock (Gate)
		{
			long now = Environment.TickCount64;
			if (!forceRefresh && _cache != null && now - _cacheAtMs <= CacheTtlMs)
			{
				devices = _cache;
				detail = _cacheDetail;
				return true;
			}
			bool ok = EnumerateRaw(applyChange: false, enableTarget: false, out List<CameraDeviceInfo> fresh,
				out int _, out List<string> _, out bool _, out string freshDetail);
			devices = fresh;
			detail = freshDetail;
			if (ok)
			{
				_cache = fresh;
				_cacheAtMs = now;
				_cacheDetail = freshDetail;
			}
			else
			{

				_cache = null;
				_cacheDetail = freshDetail;
			}
			return ok;
		}
	}

	private static bool EnumerateRaw(bool applyChange, bool enableTarget, out List<CameraDeviceInfo> devices,
		out int changed, out List<string> applyErrors, out bool accessDenied, out string detail)
	{
		devices = new List<CameraDeviceInfo>();
		changed = 0;
		applyErrors = new List<string>();
		accessDenied = false;
		detail = string.Empty;
		List<string> skipped = new List<string>();
		List<string> setErrors = new List<string>();
		int setsOpened = 0;
		for (int classIndex = 0; classIndex < DeviceClassGuids.Length; classIndex++)
		{
			Guid classGuid = DeviceClassGuids[classIndex];
			string enumClassName = DeviceClassNames[classIndex];
			IntPtr deviceInfoSet = SetupDiGetClassDevs(ref classGuid, null, IntPtr.Zero, DigcfPresent);
			if (deviceInfoSet == IntPtr.Zero || deviceInfoSet == InvalidHandleValue)
			{
				setErrors.Add(enumClassName + " 类枚举失败（err=" + Marshal.GetLastWin32Error() + "）");
				continue;
			}
			setsOpened++;
			try
			{
				for (uint index = 0; ; index++)
				{
					SpDevinfoData deviceInfo = default(SpDevinfoData);
					deviceInfo.cbSize = (uint)Marshal.SizeOf<SpDevinfoData>();

					if (!SetupDiEnumDeviceInfo(deviceInfoSet, index, ref deviceInfo))
					{
						break;
					}
					string friendlyName = ReadStringProperty(deviceInfoSet, ref deviceInfo, SpdrpFriendlyName);
					string deviceDesc = ReadStringProperty(deviceInfoSet, ref deviceInfo, SpdrpDeviceDesc);
					string deviceClass = ReadStringProperty(deviceInfoSet, ref deviceInfo, SpdrpClass);
					string name = (friendlyName.Length > 0) ? friendlyName : deviceDesc;
					if (!IsCameraDevice(enumClassName, deviceClass, name, deviceDesc, skipped))
					{
						continue;
					}
					bool disabled = IsDeviceDisabled(deviceInfoSet, ref deviceInfo, out uint problemCode);
					devices.Add(new CameraDeviceInfo(name, enumClassName, disabled, problemCode));
					if (!applyChange)
					{
						continue;
					}

					bool needChange = disabled != !enableTarget;
					if (!needChange)
					{
						continue;
					}
					if (SetOneDeviceState(deviceInfoSet, ref deviceInfo, enableTarget, out string setError, out bool denied))
					{
						changed++;
					}
					else
					{
						applyErrors.Add(name + "：" + setError);
						accessDenied |= denied;
					}
				}
			}
			catch (Exception ex)
			{
				setErrors.Add(enumClassName + " 类枚举异常（" + ex.GetType().Name + ":" + ex.Message + "）");
			}
			finally
			{
				if (deviceInfoSet != IntPtr.Zero && deviceInfoSet != InvalidHandleValue)
				{
					SetupDiDestroyDeviceInfoList(deviceInfoSet);
				}
			}
		}
		if (setsOpened == 0)
		{
			detail = string.Join("；", setErrors);
			return false;
		}
		string stateText = (devices.Count > 0) ? Describe(devices) : "未找到摄像头设备";
		string skipText = (skipped.Count > 0) ? " · 已跳过：" + string.Join("；", skipped) : string.Empty;
		string errorText = (setErrors.Count > 0) ? " · " + string.Join("；", setErrors) : string.Empty;
		detail = stateText + skipText + errorText;
		return true;
	}

	// ──────────────────────────────────────────────────────────────────────

	// ──────────────────────────────────────────────────────────────────────

	private static bool IsCameraDevice(string enumClassName, string deviceClass, string name, string desc, List<string> skipped)
	{
		string effectiveClass = (deviceClass.Length > 0) ? deviceClass : enumClassName;
		string text = ((name.Length > 0) ? name : desc).Trim();
		if (text.Length == 0)
		{
			return false;
		}
		string lower = text.ToLowerInvariant();
		bool nameHasCameraKeyword = lower.Contains("camera") || lower.Contains("webcam")
			|| text.Contains("摄像头") || text.Contains("摄像");
		bool isCameraClass = string.Equals(effectiveClass, "Camera", StringComparison.OrdinalIgnoreCase);
		if (!isCameraClass && !nameHasCameraKeyword)
		{
			return false;
		}
		string exclusion = ExclusionReason(lower, text);
		if (exclusion != null)
		{
			skipped.Add(text + "（" + exclusion + "）");
			return false;
		}
		return true;
	}

	private static string ExclusionReason(string lower, string original)
	{
		for (int i = 0; i < ScannerPrinterKeywords.Length; i++)
		{
			string keyword = ScannerPrinterKeywords[i];
			if (lower.Contains(keyword) || original.Contains(keyword))
			{
				return "扫描/打印设备";
			}
		}
		for (int i = 0; i < VirtualCameraKeywords.Length; i++)
		{
			if (lower.Contains(VirtualCameraKeywords[i]))
			{
				return "虚拟摄像头";
			}
		}
		for (int i = 0; i < IrHelloKeywords.Length; i++)
		{
			string keyword = IrHelloKeywords[i];
			if (lower.Contains(keyword) || original.Contains(keyword))
			{
				return "Windows Hello/红外相机（不碰，免得影响人脸登录）";
			}
		}
		return null;
	}

	private static bool IsDeviceDisabled(IntPtr deviceInfoSet, ref SpDevinfoData deviceInfo, out uint problemCode)
	{
		problemCode = 0;
		bool disabled = false;
		try
		{
			if (CM_Get_DevNode_Status(out uint _, out uint problem, deviceInfo.DevInst, 0u) == CrSuccess)
			{
				problemCode = problem;
				disabled = problem == CmProbDisabled;
			}
		}
		catch
		{

		}
		if (TryReadUIntProperty(deviceInfoSet, ref deviceInfo, SpdrpConfigFlags, out uint configFlags)
			&& (configFlags & ConfigFlagDisabled) != 0)
		{
			disabled = true;
		}
		return disabled;
	}

	private static bool SetOneDeviceState(IntPtr deviceInfoSet, ref SpDevinfoData deviceInfo, bool enable,
		out string error, out bool accessDenied)
	{
		error = string.Empty;
		accessDenied = false;
		uint primaryChange = enable ? DicsEnable : DicsDisable;
		if (!ApplyPropertyChange(deviceInfoSet, ref deviceInfo, primaryChange, DicsFlagGlobal, out int firstError))
		{
			accessDenied = firstError == ErrorAccessDenied;
			error = "SetupAPI 调用失败 err=" + firstError + (accessDenied ? "（需要管理员/提权）" : string.Empty);
			return false;
		}
		if (enable == !IsDeviceDisabled(deviceInfoSet, ref deviceInfo, out uint _))
		{
			return true;
		}

		uint retryScope = enable ? DicsFlagConfigSpecific : DicsFlagGlobal;
		if (!ApplyPropertyChange(deviceInfoSet, ref deviceInfo, primaryChange, retryScope, out int retryError))
		{
			accessDenied = retryError == ErrorAccessDenied;
			error = "SetupAPI 补调失败 err=" + retryError + (accessDenied ? "（需要管理员/提权）" : string.Empty);
			return false;
		}
		if (enable
			&& !ApplyPropertyChange(deviceInfoSet, ref deviceInfo, DicsEnable, DicsFlagGlobal, out int globalError))
		{
			accessDenied = globalError == ErrorAccessDenied;
			error = "SetupAPI 两段式启用失败 err=" + globalError + (accessDenied ? "（需要管理员/提权）" : string.Empty);
			return false;
		}
		return true;
	}

	private static bool ApplyPropertyChange(IntPtr deviceInfoSet, ref SpDevinfoData deviceInfo,
		uint stateChange, uint scope, out int win32Error)
	{
		win32Error = 0;
		SpPropChangeParams parameters = default(SpPropChangeParams);
		parameters.ClassInstallHeader.cbSize = (uint)Marshal.SizeOf<SpClassInstallHeader>();
		parameters.ClassInstallHeader.InstallFunction = DifPropertyChange;
		parameters.StateChange = stateChange;
		parameters.Scope = scope;
		parameters.HwProfile = 0u;
		if (!SetupDiSetClassInstallParams(deviceInfoSet, ref deviceInfo, ref parameters,
			(uint)Marshal.SizeOf<SpPropChangeParams>()))
		{
			win32Error = Marshal.GetLastWin32Error();
			return false;
		}
		if (!SetupDiChangeState(deviceInfoSet, ref deviceInfo))
		{
			win32Error = Marshal.GetLastWin32Error();
			return false;
		}
		return true;
	}

	// ──────────────────────────────────────────────────────────────────────

	// ──────────────────────────────────────────────────────────────────────

	private static string ReadStringProperty(IntPtr deviceInfoSet, ref SpDevinfoData deviceInfo, uint property)
	{
		try
		{
			SetupDiGetDeviceRegistryProperty(deviceInfoSet, ref deviceInfo, property, out uint _,
				null, 0u, out uint requiredSize);
			if (requiredSize == 0u || requiredSize > 65536u)
			{
				return string.Empty;
			}
			byte[] buffer = new byte[requiredSize];
			if (!SetupDiGetDeviceRegistryProperty(deviceInfoSet, ref deviceInfo, property, out uint _,
				buffer, (uint)buffer.Length, out uint size))
			{
				return string.Empty;
			}
			if (size < 2u)
			{
				return string.Empty;
			}
			string value = Encoding.Unicode.GetString(buffer, 0, (int)(size - (size % 2u)));
			int nullIndex = value.IndexOf('\0');
			return (nullIndex >= 0) ? value.Substring(0, nullIndex) : value;
		}
		catch
		{
			return string.Empty;
		}
	}

	private static bool TryReadUIntProperty(IntPtr deviceInfoSet, ref SpDevinfoData deviceInfo, uint property, out uint value)
	{
		value = 0u;
		try
		{
			byte[] buffer = new byte[8];
			if (!SetupDiGetDeviceRegistryProperty(deviceInfoSet, ref deviceInfo, property, out uint _,
				buffer, (uint)buffer.Length, out uint size)
				|| size < 4u)
			{
				return false;
			}
			value = BitConverter.ToUInt32(buffer, 0);
			return true;
		}
		catch
		{
			return false;
		}
	}

	// ──────────────────────────────────────────────────────────────────────

	// ──────────────────────────────────────────────────────────────────────

	private static bool AnyEnabled(IReadOnlyList<CameraDeviceInfo> devices)
	{
		for (int i = 0; i < devices.Count; i++)
		{
			if (!devices[i].Disabled)
			{
				return true;
			}
		}
		return false;
	}

	private static bool MatchesTarget(bool enable, IReadOnlyList<CameraDeviceInfo> devices)
	{
		if (devices.Count == 0)
		{
			return false;
		}
		return enable ? AnyEnabled(devices) : !AnyEnabled(devices);
	}

	private static string Describe(IReadOnlyList<CameraDeviceInfo> devices)
	{
		if (devices.Count == 0)
		{
			return "（无摄像头设备）";
		}
		string[] parts = new string[devices.Count];
		for (int i = 0; i < devices.Count; i++)
		{
			CameraDeviceInfo device = devices[i];
			string problem = (device.ProblemCode != 0u) ? (" · problem=" + device.ProblemCode) : string.Empty;
			parts[i] = device.Name + "（status=" + (device.Disabled ? "Disabled" : "Enabled") + problem + "）";
		}
		return string.Join(" / ", parts);
	}

	// ──────────────────────────────────────────────────────────────────────

	// ──────────────────────────────────────────────────────────────────────

	[StructLayout(LayoutKind.Sequential)]
	private struct SpDevinfoData
	{
		public uint cbSize;
		public Guid ClassGuid;
		public uint DevInst;
		public IntPtr Reserved;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct SpClassInstallHeader
	{
		public uint cbSize;
		public uint InstallFunction;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct SpPropChangeParams
	{
		public SpClassInstallHeader ClassInstallHeader;
		public uint StateChange;
		public uint Scope;
		public uint HwProfile;
	}

	[DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetClassDevsW")]
	private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, string enumerator, IntPtr hwndParent, uint flags);

	[DllImport("setupapi.dll", SetLastError = true, EntryPoint = "SetupDiEnumDeviceInfo")]
	private static extern bool SetupDiEnumDeviceInfo(IntPtr deviceInfoSet, uint memberIndex, ref SpDevinfoData deviceInfoData);

	[DllImport("setupapi.dll", SetLastError = true, EntryPoint = "SetupDiGetDeviceRegistryPropertyW")]
	private static extern bool SetupDiGetDeviceRegistryProperty(IntPtr deviceInfoSet, ref SpDevinfoData deviceInfoData,
		uint property, out uint propertyRegDataType, byte[] propertyBuffer, uint propertyBufferSize, out uint requiredSize);

	[DllImport("setupapi.dll", SetLastError = true, EntryPoint = "SetupDiSetClassInstallParamsW")]
	private static extern bool SetupDiSetClassInstallParams(IntPtr deviceInfoSet, ref SpDevinfoData deviceInfoData,
		ref SpPropChangeParams classInstallParams, uint classInstallParamsSize);

	[DllImport("setupapi.dll", SetLastError = true, EntryPoint = "SetupDiChangeState")]
	private static extern bool SetupDiChangeState(IntPtr deviceInfoSet, ref SpDevinfoData deviceInfoData);

	[DllImport("setupapi.dll", SetLastError = true, EntryPoint = "SetupDiDestroyDeviceInfoList")]
	private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

	[DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_Status")]
	private static extern int CM_Get_DevNode_Status(out uint status, out uint problemNumber, uint devInst, uint flags);
}
