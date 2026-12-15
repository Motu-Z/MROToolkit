// 目标机型：**机械革命 蛟龙16Pro（2022 / 2023 / 2024 年款）** 以及其它宝龙达（Baolongda）模具机型。
//

//   ③ KanzakiK/DOUZHANZHE-Control。
//   三份在**核心协议上完全一致**：
//     · 命名空间/类   : root\WMI : MICommonInterface

//     · 方法          : MiInterface（入参 InData byte[32] ⇒ 出参 OutData byte[]）
//     · InData[1]     : 250 = Get · 251 = Set
//     · InData[3]     : 功能号（见下 Function 枚举）
//     · InData[4..]   : 参数
//     · OutData[4..]  : 返回值

//

//               部分机型 = **3 个**（[4..5]=主扇1 · [6..7]=主扇2 · [10..11]=第 3 扇）

//

//
// 许可/署名：本文件为**独立实现**（协议号与字段布局来自公开开源实现的事实性记录），

using System;
using System.IO;
using System.Management;
using System.Threading;
using System.Threading.Tasks;

namespace MROToolkit.Hardware;

internal sealed class BaolongdaWmi : IDisposable
{

	private const string WmiNamespace = "root\\WMI";
	private const string WmiClass = "MICommonInterface";
	private const string WmiMethodName = "MiInterface";

	internal static readonly string[] PreferredInstanceNames = new string[2]
	{
		@"ACPI\PNP0C14\MIFS_0", // 部分机型用这个名字
		@"ACPI\PNP0C14\MIFS",
	};

	internal const string PreferredInstanceName = @"ACPI\PNP0C14\MIFS_0";

	internal const int BufferLength = 32;

	private const byte MethodGet = 250;
	private const byte MethodSet = 251;

	internal enum Function : byte
	{

		SystemPerMode = 8,

		/// <summary>显卡模式（0=混合 · 1=独显）。</summary>
		GpuMode = 9,

		/// <summary>键盘灯状态（只读）。</summary>
		RgbKeyboardStatus = 10,

		/// <summary>Fn 锁（0/1）。</summary>
		FnLock = 11,

		/// <summary>触摸板锁（0/1）。</summary>
		TPLock = 12,

		CpuGpuFanSpeed = 13,

		GpuFanSpeedNotUse = 14,

		AmbientLight = 15,

		/// <summary>键盘灯模式（0=关 · 2=RGB 固定色）。</summary>
		RgbKeyboardMode = 16,

		RgbKeyboardColor = 17,

		/// <summary>键盘灯亮度（0~3 级）。</summary>
		RgbKeyboardBrightness = 18,

		/// <summary>交流/电池类型（只读）。</summary>
		SystemAcType = 19,

		MaxFanSpeedSwitch = 20,

		MaxFanSpeed = 21,

		CpuThermometer = 22,

		CpuPower = 23,
	}

	internal enum CpuPowerSub : byte
	{
		/// <summary>关闭自定义（写单字节）。</summary>
		CloseState = 0,

		/// <summary>开启自定义（写单字节）。</summary>
		OpenState = 1,

		LongPower = 2,

		ShortPower = 3,

		CpuTempWallState = 4,
	}

	private readonly object _gate = new object();
	private readonly string _instancePath;
	private bool _disposed;

	private bool _modeMapBalanceIsOne;

	internal string InstancePath => _instancePath;

	internal string ClassGuid { get; private set; }

	internal int FanCount { get; private set; }

	internal int ModeCount { get; private set; }

	internal bool CpuTempAvailable { get; private set; }

	internal int CpuTempCelsius { get; private set; }

	internal string LivenessEvidence { get; private set; } = string.Empty;

	private BaolongdaWmi(string instancePath)
	{
		_instancePath = instancePath;
		ClassGuid = string.Empty;
	}

	// ══════════════════════════════════════════════════════════════════════

	// ══════════════════════════════════════════════════════════════════════

	internal static BaolongdaWmi TryCreate()
	{
		BaolongdaWmi created = null;
		try
		{
			string path = FindInstancePath();
			if (string.IsNullOrEmpty(path))
			{
				return null;
			}
			created = new BaolongdaWmi(path);

			try
			{
				created._modeMapBalanceIsOne = T14Mold.IsMold(out string modeNote);
				if (created._modeMapBalanceIsOne)
				{
					Logger.WriteLine("宝龙达 WMI：档位原始值按「静音 2 / 平衡 1 / 性能 0」解释（" + modeNote + "）");
				}
			}
			catch (Exception ex)
			{
				Logger.WriteLine("宝龙达 WMI：档位表判定失败，按默认顺序处理：" + ex.Message);
			}

			created.ProbeClassGuid();

			//

			//     旧判据把「**功能号 22（CPU 温度）能读**」当作**唯一**活体证明。

			//     **40 系**才到 23（含 `CPUThermometer=22`）⇒ 30 系固件很可能真的没有这一项。

			//      ⇒ 所有宝龙达能力全部失效（性能模式提示失败 / FN 锁不显示 / 灯光不显示 /
			//        色彩增强未隐藏 / Win 键锁 / 小键盘锁 / 触摸板 / 校色空壳 全部跟着坏 ❌）
			//

			//     **探测**（要不要接管这个后端）与**能力位**（这个后端的每项功能能不能用）是**两层** ——

			//     探测只判「**这个接口是不是活的**」；每项能力由
			//     `ProbeCapabilities()`（诊断用）与 `BaolongdaBackend.BuildCapabilities()`

			//

			//     ② 板号**未**命中白名单 ⇒ 保持较严的活体证明：**多判据任一成功**即接管

			bool boardWhitelisted = IsBaolongdaBoardCandidate();
			string liveness = created.ProbeLiveness();
			created.LivenessEvidence = liveness ?? string.Empty;
			if (!boardWhitelisted && liveness == null)
			{

				Logger.WriteLine("宝龙达 WMI 探测：类存在但**所有**活体判据都不成立 ⇒ 判为不可用（⛔ 不接管）");
				created.Dispose();
				return null;
			}
			if (boardWhitelisted)
			{

				Logger.WriteError($"宝龙达 WMI 探测：⭐ 主板型号命中宝龙达白名单 ⇒ ⭐ **接管**（静态证据优先 ✅）"
					+ $" · ⭐ 活体证据={liveness ?? "⚠️ 无（所有只读功能号都没读通，仍按白名单接管 ⚠️）"}"
					+ $" · 类GUID={created.ClassGuid} · 实例=\"{path}\"");
				if (!created.CpuTempAvailable)
				{

					Logger.WriteError("宝龙达 WMI：⭐ 功能号 22（CPU 温度）**读不到** ⇒ ⭐ CPU 温度能力=**不可用**"
						+ "（⭐ 由 MRT 自带 LHM 兜底显示，⛔ **不会显示成 0℃** ✅）"
						+ " ⚠️ 这是 **30 系宝龙达** 的已确认现象（官方 30 系控制台也不使用功能号 22）"
						+ " ⭐ **不影响其余宝龙达能力**（⭐ 探测已与能力位解耦 ✅）");
				}
			}
			else
			{
				Logger.WriteLine($"宝龙达 WMI 探测：板号未命中白名单，但活体证据成立 ⇒ 接管（证据={liveness}）");
			}

			created.ProbeCapabilities();
			Logger.WriteLine($"宝龙达 WMI 探测成功：⭐ 实例=\"{created._instancePath}\" · ⭐ 类GUID={created.ClassGuid} · "
				+ $"⭐ 风扇={created.FanCount} 个 · ⭐ 模式={created.ModeCount} 档 · "
				+ $"⭐ CPU温度={(created.CpuTempAvailable ? created.CpuTempCelsius + "℃" : "⚠️功能号22不可用")}"
				+ $" · ⭐ 活体证据={created.LivenessEvidence}");
			return created;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达 WMI 探测失败（已忽略）：" + ex.Message);
			created?.Dispose();
			return null;
		}
	}

	private string ProbeLiveness()
	{

		if (TryReadCpuTemperature(out int celsius))
		{
			CpuTempAvailable = true;
			CpuTempCelsius = celsius;
			return $"功能号22(CPU温度)={celsius}℃";
		}

		if (TryReadByte(Function.SystemPerMode, out byte rawMode) && rawMode <= 3)
		{
			return $"功能号8(性能模式)=raw{rawMode}";
		}

		if (TryReadByteChecked(Function.FnLock, out byte fnLock))
		{
			return $"功能号11(Fn锁)={fnLock}（回显校验通过）";
		}
		if (TryReadByteChecked(Function.TPLock, out byte tpLock))
		{
			return $"功能号12(触摸板锁)={tpLock}（回显校验通过）";
		}

		if (TryReadFanSpeeds(out FanSpeeds speeds))
		{

			if (speeds.First is >= 0 and < 20000 && speeds.Second is >= 0 and < 20000)
			{
				return $"功能号13(风扇)={speeds.First}/{speeds.Second} RPM";
			}
		}
		return null;
	}

	private static string FindInstancePath()
	{

		try
		{
			using ManagementClass probe = new ManagementClass(WmiNamespace + ":" + WmiClass);
			probe.Get();
		}
		catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.NotFound || ex.ErrorCode == ManagementStatus.InvalidClass)
		{

			if (IsBaolongdaBoardCandidate())
			{
				Logger.WriteError("宝龙达 WMI 探测失败：⭐ 主板型号是宝龙达候选（`MRID6` / `MRID6-*`）但 "
					+ "`root\\WMI:MICommonInterface` **这个类不存在** ⇒ ⭐ 本机认不出宝龙达 ❌。"
					+ "⚠️ 已知成因：⭐ **卸载官方控制台（JiaoLong Control）后可能出现此现象** ⚠️；"
					+ "⭐ 请随诊断包一起反馈（⭐ 宝龙达诊断段会打印该类与 `PNP0C14` 设备的存在性 ✅）");
			}
			return null;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达 WMI：确认类是否存在时失败（按「没有」处理）：" + ex.Message);
			return null;
		}

		foreach (string candidate in PreferredInstanceNames)
		{
			try
			{
				using ManagementObject obj = new ManagementObject(WmiNamespace, WmiClass + ".InstanceName='" + candidate + "'", null);
				obj.Get();
				return obj.Path.RelativePath;
			}
			catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.AccessDenied)
			{

				Logger.WriteLine($"宝龙达 WMI：⭐ 访问被拒（AccessDenied）—— 实例 \"{candidate}\" **存在但我们权限不够**"
					+ " ⇒ ⚠️ 本进程可能没有以管理员运行；⭐ 这也说明这台机器**很可能就是宝龙达机型** ✅");
				return null;
			}
			catch (Exception ex)
			{
				// 类在、但这个实例名不在 ⇒ 试下一个候选
				Logger.WriteLine($"宝龙达 WMI：实例名候选 \"{candidate}\" 未命中（试下一个）：{ex.Message}");
			}
		}

		try
		{
			using ManagementClass mc = new ManagementClass(WmiNamespace + ":" + WmiClass);
			mc.Get();
			using ManagementObjectCollection instances = mc.GetInstances();
			foreach (ManagementBaseObject inst in instances)
			{

				string relative = (inst as ManagementObject)?.Path?.RelativePath;
				if (!string.IsNullOrEmpty(relative))
				{
					Logger.WriteLine($"宝龙达 WMI：枚举到实例 \"{relative}\"（⭐ 请把这一行发回，⭐ 我们要确认实例名规律）");
					return relative;
				}
			}
		}
		catch (Exception ex2)
		{
			Logger.WriteLine("宝龙达 WMI：枚举实例失败：" + ex2.Message);
		}
		return null;
	}

	private static bool IsBaolongdaBoardCandidate()
	{
		try
		{
			return BaolongdaBackend.IsBaolongdaModelWhitelisted(out _);
		}
		catch
		{

			return false;
		}
	}

	private void ProbeClassGuid()
	{
		try
		{
			using ManagementClass mc = new ManagementClass(WmiNamespace + ":" + WmiClass);
			mc.Get();
			object guid = mc.Qualifiers["Guid"]?.Value;
			ClassGuid = guid?.ToString()?.Trim('{', '}') ?? string.Empty;
			if (ClassGuid.Length == 0)
			{
				Logger.WriteLine("宝龙达 WMI：⚠️ 该类**没有** GUID 限定符（⭐ 这正是 LegacyMifsWmi 可能探不到的原因之一）");
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达 WMI：读类 GUID 失败（不影响使用）：" + ex.Message);
		}
	}

	private void ProbeCapabilities()
	{
		// ── 风扇个数 ──
		try
		{
			byte[] outData = Invoke(MethodGet, Function.CpuGpuFanSpeed);
			if (outData != null)
			{

				bool hasThird = outData.Length >= 12 && (outData[10] != 0 || outData[11] != 0);
				FanCount = hasThird ? 3 : 2;
				Logger.WriteLine($"宝龙达 WMI：风扇探测 ⇒ OutData 长度={outData.Length} · [10..11]={(outData.Length >= 12 ? $"0x{outData[10]:X2}{outData[11]:X2}" : "n/a")} ⇒ 判为 {FanCount} 个");
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达 WMI：风扇个数探测失败（保持 0）：" + ex.Message);
		}

		// ── 模式档数 ──
		try
		{
			byte[] outData = Invoke(MethodGet, Function.SystemPerMode);
			if (outData != null && outData.Length > 4)
			{
				byte raw = outData[4];

				ModeCount = (raw == 3) ? 4 : 3;
				Logger.WriteLine($"宝龙达 WMI：模式探测 ⇒ 当前 raw={raw} ⇒ 判为最多 {ModeCount} 档（⭐ raw==3 才算 4 档）");
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达 WMI：模式档数探测失败（保持 0）：" + ex.Message);
		}
	}

	// ══════════════════════════════════════════════════════════════════════
	//  底层收发
	// ══════════════════════════════════════════════════════════════════════

	private byte[] Invoke(byte methodType, Function function, byte[] payload = null)
	{
		lock (_gate)
		{
			ObjectDisposedException.ThrowIf(_disposed, this);
			byte[] inData = new byte[BufferLength];
			inData[1] = methodType;
			inData[3] = (byte)function;
			if (payload != null && payload.Length > 0)
			{
				int count = Math.Min(payload.Length, BufferLength - 4);
				Array.Copy(payload, 0, inData, 4, count);
			}
			using ManagementObject obj = new ManagementObject(WmiNamespace, _instancePath, null);
			ManagementBaseObject inParams = obj.GetMethodParameters(WmiMethodName);
			inParams["InData"] = inData;
			using ManagementBaseObject outParams = obj.InvokeMethod(WmiMethodName, inParams, null);
			return outParams?["OutData"] as byte[];
		}
	}
	// （30 系只读诊断）：读一次功能号的**完整 OutData**（原始字节；失败返回 <c>false</c>）。
	internal bool TryReadRawOutData(Function function, out byte[] outData)
	{
		outData = null;
		try
		{
			outData = Invoke(MethodGet, function);
			return outData != null && outData.Length > 0;
		}
		catch (Exception ex)
		{
			Logger.WriteLine($"宝龙达 WMI：raw 读功能号 {(byte)function} 失败：{ex.Message}");
			return false;
		}
	}

	/// <summary>读一个功能号的单字节值（<c>OutData[4]</c>）。</summary>
	internal bool TryReadByte(Function function, out byte value)
	{
		value = 0;
		try
		{
			byte[] outData = Invoke(MethodGet, function);
			if (outData == null || outData.Length <= 4)
			{
				return false;
			}
			value = outData[4];
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteLine($"宝龙达 WMI：读功能号 {(byte)function} 失败：{ex.Message}");
			return false;
		}
	}

	internal bool TryReadByteChecked(Function function, out byte value)
	{
		value = 0;
		try
		{
			byte[] outData = Invoke(MethodGet, function);
			if (outData == null || outData.Length <= 4)
			{
				return false;
			}

			if (outData[3] != (byte)function)
			{
				Logger.WriteLine($"宝龙达 WMI：⚠️ 回显不符 —— 读功能号 {(byte)function}，"
					+ $"但回应里是 {(int)outData[3]}（⭐ OutData[3]）⇒ ⭐ **本次读数作废**（⛔ 不当有效值 ✅）");
				return false;
			}
			value = outData[4];
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteLineIfChanged("baolongda-readchecked", $"宝龙达 WMI：回读功能号 {(byte)function} 失败：{ex.Message}");
			return false;
		}
	}

	internal bool TryReadBytesChecked(Function function, int count, out byte[] values)
	{
		values = null;
		if (count <= 0 || count > 8)
		{
			return false;
		}
		try
		{
			byte[] outData = Invoke(MethodGet, function);
			if (outData == null || outData.Length < 4 + count)
			{
				return false;
			}
			if (outData[3] != (byte)function)
			{
				Logger.WriteLine($"宝龙达 WMI：⚠️ 回显不符 —— 读功能号 {(byte)function}，"
					+ $"但回应里是 {(int)outData[3]}（⭐ OutData[3]）⇒ ⭐ **本次读数作废**（⛔ 不当有效值 ✅）");
				return false;
			}
			byte[] array = new byte[count];
			Array.Copy(outData, 4, array, 0, count);
			values = array;
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteLineIfChanged("baolongda-readbyteschecked", $"宝龙达 WMI：回读功能号 {(byte)function}（{count} 字节）失败：{ex.Message}");
			return false;
		}
	}
	/// <summary>写一个功能号的单字节值（<c>InData[4]</c>）。</summary>
	internal bool TryWriteByte(Function function, byte value)
	{		try
		{
			Invoke(MethodSet, function, new byte[1] { value });
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteLine($"宝龙达 WMI：写功能号 {(byte)function} = {value} 失败：{ex.Message}");
			return false;
		}
	}
	// <summary> （探针用）： 写功能号 17 的 3 字节 RGB </summary>
	internal bool TryWriteColor(byte red, byte green, byte blue)
	{
		try
		{
			byte[] outData = Invoke(MethodSet, Function.RgbKeyboardColor, new byte[3] { red, green, blue });

			return outData != null && outData.Length > 4;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达 WMI：写颜色失败：" + ex.Message);
			return false;
		}
	}

	internal bool TryWriteTwo(Function function, byte first, byte second)
	{
		try
		{
			Invoke(MethodSet, function, new byte[2] { first, second });
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteLine($"宝龙达 WMI：写功能号 {(byte)function} = ({first}, {second}) 失败：{ex.Message}");
			return false;
		}
	}

	// ══════════════════════════════════════════════════════════════════════

	// ══════════════════════════════════════════════════════════════════════

	internal bool Available { get; private set; }

	private long _version;

	internal LegacyMifsSnapshot ReadMode()
	{
		lock (_gate)
		{
			ObjectDisposedException.ThrowIf(_disposed, this);
			try
			{

				if (!TryReadOperatingMode(out int operatingMode))
				{
					throw new IOException("宝龙达 MIFS 读档位失败（详见上一行日志）。");
				}
				Available = true;
				return new LegacyMifsSnapshot(operatingMode, ++_version);
			}
			catch
			{
				Available = false;
				throw;
			}
		}
	}

	internal async Task<bool> SwitchModeAsync(int operatingMode, CancellationToken ct)
	{
		await Task.Run(delegate
		{
			ct.ThrowIfCancellationRequested();
			if (!TrySetOperatingMode(operatingMode))
			{
				throw new IOException("宝龙达 MIFS 写档位失败（详见上一行日志）。");
			}
		}, ct).ConfigureAwait(continueOnCapturedContext: false);
		int lastSeen = -1;
		for (int attempt = 0; attempt < 5; attempt++)
		{
			ct.ThrowIfCancellationRequested();
			lastSeen = (await Task.Run((Func<LegacyMifsSnapshot>)ReadMode, ct).ConfigureAwait(continueOnCapturedContext: false)).OperatingMode;
			if (lastSeen == operatingMode)
			{
				return true;
			}
			await Task.Delay(150, ct).ConfigureAwait(continueOnCapturedContext: false);
		}

		Logger.WriteError($"宝龙达 WMI：写档位内部值 {operatingMode} ⇒ 5 次回读仍是 {lastSeen}（每次间隔 150ms）"
			+ " ⇒ ⭐ 如实判为【未确认】（⚠️ 不是「写失败」：⛔ 本判据只证明回读不一致 ⚠️）");
		return false;
	}

	internal bool TryReadOperatingMode(out int operatingMode)
	{
		operatingMode = -1;
		try
		{
			byte[] outData = Invoke(MethodGet, Function.SystemPerMode);
			if (outData == null || outData.Length <= 4)
			{
				return false;
			}
			byte raw = outData[4];
			// 静音两边都是 2，先判掉，剩下的 0/1 按机型表分。
			if (raw == 2)
			{
				operatingMode = 0;
				return true;
			}
			if (_modeMapBalanceIsOne)
			{
				if (raw == 1)
				{
					operatingMode = 1;
					return true;
				}
				if (raw == 0 || raw == 3)
				{
					operatingMode = 2;
					return true;
				}
			}
			else
			{
				if (raw == 0)
				{
					operatingMode = 1;
					return true;
				}
				if (raw == 1 || raw == 3)
				{
					operatingMode = 2;
					return true;
				}
			}
			// 未知原始值必须**默认级别可见**（WriteLine 的级别由内容判定，不保证在「仅错误」下落盘）
			Logger.WriteError($"宝龙达 WMI：**未知的性能模式原始值 {raw}**"
				+ $"（响应长度={outData.Length} · 取值下标=4 ⇒ 已知表只覆盖 0/1/2/3"
				+ " ⇒ 本机可能是第三种排布）请把这一行发回");
			return false;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达 WMI：读性能模式失败：" + ex.Message);
			return false;
		}
	}

	internal bool TrySetOperatingMode(int operatingMode)
	{
		byte raw;
		switch (operatingMode)
		{
		case 0:
			raw = 2; // 静音 → 2（两组一致）
			break;
		case 1:
			raw = _modeMapBalanceIsOne ? (byte)1 : (byte)0; // 平衡
			break;
		case 2:
			raw = _modeMapBalanceIsOne ? (byte)0 : (byte)1; // 性能/狂暴
			break;
		default:
			Logger.WriteLine($"宝龙达 WMI：拒绝写不支持的判据值 {operatingMode}（⭐ 只接受 0/1/2）");
			return false;
		}
		return TryWriteByte(Function.SystemPerMode, raw);
	}

	// ══════════════════════════════════════════════════════════════════════
	//  ② 风扇
	// ══════════════════════════════════════════════════════════════════════

	internal readonly struct FanSpeeds
	{
		internal FanSpeeds(int first, int second, int third)
		{
			First = first;
			Second = second;
			Third = third;
		}

		internal int First { get; }

		internal int Second { get; }

		internal int Third { get; }
	}

	internal bool TryReadFanSpeeds(out FanSpeeds speeds)
	{
		speeds = new FanSpeeds(-1, -1, -1);
		try
		{
			byte[] outData = Invoke(MethodGet, Function.CpuGpuFanSpeed);
			if (outData == null || outData.Length < 8)
			{
				return false;
			}
			int first = (outData[5] << 8) + outData[4];
			int second = (outData[7] << 8) + outData[6];
			int third = (outData.Length >= 12) ? ((outData[11] << 8) + outData[10]) : -1;
			speeds = new FanSpeeds(first, second, third);
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达 WMI：读风扇转速失败：" + ex.Message);
			return false;
		}
	}

	internal bool TrySetFanManualSwitch(byte fanType, bool on)
	{
		if (fanType > 1)
		{
			return false;
		}
		return TryWriteTwo(Function.MaxFanSpeedSwitch, fanType, on ? (byte)1 : (byte)0);
	}

	internal bool TryReadFanManualSwitch(byte fanType, out bool on)
	{
		on = false;
		if (fanType > 1)
		{
			return false;
		}
		try
		{
			byte[] outData = Invoke(MethodGet, Function.MaxFanSpeedSwitch, new byte[1] { fanType });
			if (outData == null || outData.Length <= 4)
			{
				return false;
			}
			if (outData[3] != (byte)Function.MaxFanSpeedSwitch)
			{
				Logger.WriteLineIfChanged("baolongda-fanswitch-echo",
					$"宝龙达 WMI：⚠️ 读功能号 20 回显不符（OutData[3]={outData[3]}）⇒ 本次读数作废（⛔ 不当有效值）");
				return false;
			}
			byte raw = (outData.Length > 5) ? outData[5] : outData[4];
			if (raw != 0 && raw != 1)
			{
				string extra = (outData.Length > 5) ? outData[5].ToString() : "无";
				Logger.WriteLineIfChanged("baolongda-fanswitch-unknown",
					$"宝龙达 WMI：⚠️ 功能号 20 读到未知取值 {raw}（OutData[4]={outData[4]} · OutData[5]={extra}）⇒ 当作读不到 ✅");
				return false;
			}
			on = raw == 1;
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteLineIfChanged("baolongda-fanswitch-read", "宝龙达 WMI：读功能号 20 失败：" + ex.Message);
			return false;
		}
	}

	internal bool TryReadFanManualSwitches(out bool firstChannelOn, out bool secondChannelOn)
	{
		firstChannelOn = false;
		secondChannelOn = false;
		bool readFirst = TryReadFanManualSwitch(0, out firstChannelOn);
		bool readSecond = TryReadFanManualSwitch(1, out secondChannelOn);
		return readFirst && readSecond;
	}

	internal bool TrySetMaxFanSpeed(byte fanType, byte speedUnits100Rpm)
	{
		if (fanType > 1)
		{
			return false;
		}
		return TryWriteTwo(Function.MaxFanSpeed, fanType, speedUnits100Rpm);
	}

	internal bool TryReadMaxFanSpeed(byte fanType, out byte speedUnits100Rpm)
	{
		speedUnits100Rpm = 0;
		if (fanType > 1)
		{
			return false;
		}
		try
		{
			byte[] outData = Invoke(MethodGet, Function.MaxFanSpeed, new byte[1] { fanType });
			if (outData == null || outData.Length <= 5)
			{
				return false;
			}
			speedUnits100Rpm = outData[5];
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteLineIfChanged("baolongda-fanspeed-read", "宝龙达 WMI：读功能号 21 失败：" + ex.Message);
			return false;
		}
	}

	internal bool TryInvokeRawGet(Function function, byte[] payload, out byte[] outData)
	{
		outData = null;
		try
		{
			outData = Invoke(MethodGet, function, payload);
			return outData != null;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达 WMI：原始 Get 失败：" + ex.Message);
			return false;
		}
	}

	internal bool TryInvokeRawSet(Function function, byte[] payload, out byte[] outData)
	{
		outData = null;
		try
		{
			outData = Invoke(MethodSet, function, payload);
			return outData != null;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达 WMI：原始 Set 失败：" + ex.Message);
			return false;
		}
	}
	// ③ CPU 温度
	internal static bool VendorTemperatureUnsupported { get; set; }

	internal bool TryReadCpuTemperature(out int celsius)
	{
		celsius = -1;

		if (VendorTemperatureUnsupported)
		{
			return false;
		}
		try
		{
			byte[] outData = Invoke(MethodGet, Function.CpuThermometer);
			if (outData == null || outData.Length <= 4)
			{
				return false;
			}
			byte raw = outData[4];
			if (raw == 0 || raw == 255)
			{
				return false;
			}
			celsius = raw;
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达 WMI：读 CPU 温度失败：" + ex.Message);
			return false;
		}
	}

	// ══════════════════════════════════════════════════════════════════════

	// ══════════════════════════════════════════════════════════════════════

	internal bool TryReadCpuCustomEnabled(out bool enabled)
	{
		enabled = false;
		if (!TryReadByte(Function.CpuPower, out byte raw))
		{
			return false;
		}
		enabled = raw == (byte)CpuPowerSub.OpenState;
		return true;
	}

	internal bool TrySetCpuCustomEnabled(bool enabled)
	{
		return TryWriteByte(Function.CpuPower, enabled ? (byte)CpuPowerSub.OpenState : (byte)CpuPowerSub.CloseState);
	}

	internal bool TrySetCpuLongPower(byte watts)
	{
		return TryWriteTwo(Function.CpuPower, (byte)CpuPowerSub.LongPower, watts);
	}

	internal bool TrySetCpuShortPower(byte watts)
	{
		return TryWriteTwo(Function.CpuPower, (byte)CpuPowerSub.ShortPower, watts);
	}

	internal bool TrySetCpuTempWall(byte celsius)
	{
		return TryWriteTwo(Function.CpuPower, (byte)CpuPowerSub.CpuTempWallState, celsius);
	}

	// ══════════════════════════════════════════════════════════════════════

	// ══════════════════════════════════════════════════════════════════════

	internal const int GpuModeHybrid = 0;

	internal const int GpuModeDiscrete = 1;

	internal bool TryReadGpuMode(out int mode)
	{
		mode = -1;
		if (!TryReadByteChecked(Function.GpuMode, out byte raw))
		{
			return false;
		}
		if (raw != GpuModeHybrid && raw != GpuModeDiscrete)
		{

			Logger.WriteLineIfChanged("baolongda-gpumode-unknown",
				$"宝龙达 显卡模式：⚠️ 读到**未知取值** {raw}（⭐ 已知只有 0=混合 / 1=独显直连 ⚠️）⇒ ⭐ 当作读不到 ✅");
			return false;
		}
		mode = raw;
		return true;
	}

	internal bool TrySetGpuMode(int mode)
	{
		if (mode != GpuModeHybrid && mode != GpuModeDiscrete)
		{
			Logger.WriteLine($"宝龙达 显卡模式：⭐ 拒绝写入不支持的值 {mode}（⭐ 只接受 0=混合 / 1=独显直连 ✅）");
			return false;
		}

		if (!TryReadGpuMode(out int current))
		{
			Logger.WriteLine("宝龙达 显卡模式：⚠️ **读不到当前模式** ⇒ ⭐ 拒绝盲写（⭐ 功能号 9 真机未验证 ⚠️）"
				+ " ⇒ ⭐ 本次不动，⛔ 一个字节都不写 ✅");
			return false;
		}
		if (current == mode)
		{
			Logger.WriteLine($"宝龙达 显卡模式：⭐ 已经是目标值 {mode} ⇒ ⛔ 无需写入 ✅");
			return true;
		}
		return TryWriteByte(Function.GpuMode, (byte)mode);
	}

	// ══════════════════════════════════════════════════════════════════════

	// ══════════════════════════════════════════════════════════════════════

	internal bool TrySetLogoLight(bool on)
	{
		return TryWriteByte(Function.AmbientLight, on ? (byte)1 : (byte)0);
	}

	internal bool TryReadLogoLight(out bool on)
	{
		on = false;
		if (!TryReadByte(Function.AmbientLight, out byte raw))
		{
			return false;
		}
		on = raw == 1;
		return true;
	}

	internal bool TrySetKeyboardColor(byte r, byte g, byte b)
	{
		try
		{
			Invoke(MethodSet, Function.RgbKeyboardColor, new byte[3] { r, g, b });
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达 WMI：写键盘灯颜色失败：" + ex.Message);
			return false;
		}
	}

	internal bool TrySetKeyboardBrightness(byte level0to4)
	{

		return TryWriteByte(Function.RgbKeyboardBrightness, level0to4 > 4 ? (byte)4 : level0to4);
	}

	internal bool TrySetKeyboardMode(byte mode)
	{
		return TryWriteByte(Function.RgbKeyboardMode, mode);
	}

	public void Dispose()
	{
		lock (_gate)
		{
			_disposed = true;
		}
	}
}
