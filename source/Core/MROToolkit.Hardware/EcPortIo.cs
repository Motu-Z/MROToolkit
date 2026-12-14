using System;
using System.IO;
using System.Reflection;
using System.Threading;
using PawnIO;

namespace MROToolkit.Hardware;

internal static class EcPortIo
{

	private const ushort PortData = 0x62;   // 数据

	private const ushort PortStatus = 0x66; // 状态/命令

	// ── EC 命令白名单（只放已确认的命令）──
	private const byte EcCmdRead = 0x92;

	private const byte EcCmdWrite = 0x93;

	// ── ACPI 标准 EC 命令（RD_EC = 0x80 · 单字节地址 · 访问 0x00~0xFF 标准空间）──

	//	   · 0x80/0x81 → ACPI 标准空间，用【单字节】地址（0x9A 键盘背光 / 0x20 Fn锁 / 0xE4 散热模式）

	//	   DriverBridge.ReadEc: 0x66←0x80, 0x62←(byte)reg, 读 0x62    ← 单字节

	private const byte EcCmdAcpiRead = 0x80;

	private const byte EcCmdAcpiWrite = 0x81;

	// ── 端口 0x66 的状态位 ──
	private const byte StatusObf = 1;  // Output Buffer Full：有数据可读

	private const byte StatusIbf = 2;

	internal const int TimeoutMs = 250; // 照开源实现（250ms 超时、不做 flush/retry）

	private const string ModuleResourceName = "MROToolkit.LpcACPIEC.bin";

	private const string MutexName = "Global\\Access_EC";

	private static readonly object Gate = new object();

	private static PawnIOWrapper _pawn;

	private static bool _loadAttempted;
	private static bool _deviceWasMissing;

	private static string _loadFailure = "";

	private static bool _poisoned;

	private static string _poisonReason = "";

	private static int _ioCount;

	//  ⇒ 改为**分级**：

	//       并累计「连续读失败」；达到 <see cref="MaxConsecutiveReadFailures"/> 才升级为全局中毒

	internal const int MaxConsecutiveReadFailures = 3;

	internal const int InterTransactionDelayMs = 0;

	private static int _consecutiveReadFailures;

	private static string _lastReadFailure = "";

	private static string _pendingSoftFailure = "";

	private static int _lastStatusSeen = -1;

	/// <summary>是否已中毒。中毒后拒绝一切 I/O（<b>失败不自动恢复</b>，保留现场）。</summary>
	internal static bool IsPoisoned
	{
		get
		{
			lock (Gate)
			{
				return _poisoned;
			}
		}
	}

	/// <summary>供诊断：通道可用性的一句话描述（不含任何隐私）。</summary>
	internal static string DescribeChannel()
	{
		lock (Gate)
		{
			if (_poisoned)
			{
				return "⛔ 已中毒 ⇒ 后续拒绝一切 I/O（原因：" + _poisonReason + "）";
			}
			if (!_loadAttempted)
			{
				return "· 尚未尝试（惰性装载：只在真要读 XRAM 时才装载模块）";
			}
			if (_pawn == null || !_pawn.IsModuleLoaded)
			{
				return "⛔ 模块未装载（" + _loadFailure + "）";
			}
			string text = "✅ 模块已装载（LpcACPIEC · 端口白名单仅 0x62/0x66）· 已发端口 I/O " + _ioCount + " 次";
			if (_consecutiveReadFailures > 0)
			{
				text = text + " · ⚠️ 当前已**连续读失败** " + _consecutiveReadFailures + "/" + MaxConsecutiveReadFailures
					+ " 次（⭐ 达到 " + MaxConsecutiveReadFailures + " 次才升级为全局中毒 ⇒ ⭐ 读到 " + MaxConsecutiveReadFailures
					+ " 次仍失败说明通道确实坏了；未达上限说明只是**个别地址**不响应 ✅）";
			}
			return text;
		}
	}

	/// <summary>供诊断：PawnIO 驱动本身是否已安装（不装载模块、不发端口 I/O，代价极低）。</summary>
	internal static string DescribePawnInstalled()
	{
		try
		{
			using PawnIOWrapper probe = new PawnIOWrapper();
			return probe.Connect() switch
			{
				PawnIOWrapper.ConnectResult.OK => "✅ 已安装（设备可打开）",
				PawnIOWrapper.ConnectResult.NotInstalled => "⛔ 未安装（需用户**显式点击**安装，见 Install-PawnIO.ps1）",
				PawnIOWrapper.ConnectResult.AccessDenied => "⚠️ 已安装但拒绝访问（Win32 error 5 —— 需以管理员运行）",
				_ => "⚠️ 连接失败：其它错误",
			};
		}
		catch (Exception ex)
		{
			return "⚠️ 检测失败：" + ex.GetType().Name;
		}
	}

	internal static bool TryReadStatus(out int status)
	{
		status = -1;
		lock (Gate)
		{
			if (_poisoned)
			{
				_lastReadFailure = "通道已中毒：" + _poisonReason;
				return false;
			}
			if (!EnsureModule())
			{
				_lastReadFailure = "模块未装载：" + _loadFailure;
				return false;
			}
			if (!TryEnterEcMutex(out Mutex mutex, out bool held))
			{
				_lastReadFailure = "无法获取 " + MutexName + " 互斥体";
				return false;
			}
			try
			{
				if (!PortIn(PortStatus, out byte value, IoKind.Read))
				{
					return false;
				}
				_lastStatusSeen = value;
				status = value;
				return true;
			}
			catch (Exception ex)
			{
				_lastReadFailure = "读 0x66 异常：" + ex.GetType().Name;
				return false;
			}
			finally
			{
				ReleaseEcMutex(mutex, held);
			}
		}
	}

	internal static bool TryWaitAcpiIbfClear(int timeoutMs, out string detail)
	{
		detail = "";
		int tries = 0;
		long deadline = Environment.TickCount64 + Math.Max(1, timeoutMs);
		while (true)
		{
			if (!TryReadStatus(out int status))
			{
				detail = "读 0x66 失败：" + LastReadFailure;
				return false;
			}
			if ((status & StatusIbf) == 0)
			{
				detail = "0x66=0x" + status.ToString("X2") + " · IBF=0（轮询 " + tries + " 次）";
				return true;
			}
			if (Environment.TickCount64 >= deadline)
			{
				detail = "0x66=0x" + status.ToString("X2") + " · IBF=1 超时 " + timeoutMs + "ms（" + tries + " 次）";
				return false;
			}
			tries++;
			Thread.Sleep(1);
		}
	}

	/// <summary>
	/// 只读：读 XRAM 一个字节。
	/// <para>任何失败都返回 false，并按需标记中毒（超时/异常）。<b>绝不抛出</b>。</para>
	/// </summary>
	internal static bool TryReadByte(int address, out int value)
	{
		value = -1;
		lock (Gate)
		{
			if (_poisoned)
			{

				_lastReadFailure = "通道已中毒：" + _poisonReason;
				return false;
			}
			if (!EnsureModule())
			{

				_lastReadFailure = "模块未装载：" + _loadFailure;
				return false;
			}
			if (!TryEnterEcMutex(out Mutex mutex, out bool held))
			{
				Poison("无法获取 " + MutexName + " 互斥体");
				return false;
			}
			try
			{
				bool ok = ReadByteCore(address, out value);

				NoteReadOutcome(ok);
				return ok;
			}
			catch (Exception ex)
			{

				Poison("读 0x" + address.ToString("X4") + " 抛异常：" + ex.GetType().Name);
				return false;
			}
			finally
			{
				ReleaseEcMutex(mutex, held);
			}
		}
	}

	/// <summary>只读：连续读若干字节（逐字节调用 <see cref="TryReadByte"/> 的时序）。</summary>
	internal static bool TryReadBytes(int address, int count, out int[] values)
	{
		values = new int[count];
		bool allOk = true;
		for (int i = 0; i < count; i++)
		{
			if (!TryReadByte(address + i, out int v))
			{
				values[i] = -1;
				allOk = false;
			}
			else
			{
				values[i] = v;
			}
		}
		return allOk;
	}
	// 读失败就返回 false（ 不重试、 不污染正常读写路径的失败计数/中毒判定）。</para>
	internal static bool TryReadByteFast(int address, out int value, int timeoutMs = 4)
	{
		value = -1;
		lock (Gate)
		{
			if (_poisoned)
			{
				return false;
			}
			if (!EnsureModule())
			{
				return false;
			}
			if (!TryEnterEcMutex(out Mutex mutex, out bool held))
			{
				return false;
			}
			try
			{
				return ReadByteCoreFast(address, out value, timeoutMs);
			}
			catch
			{

				return false;
			}
			finally
			{
				ReleaseEcMutex(mutex, held);
			}
		}
	}

	internal static bool TryReadBytesFast(int address, int count, out int[] values, int timeoutMs = 4)
	{
		values = new int[count];
		bool allOk = true;
		for (int i = 0; i < count; i++)
		{
			if (!TryReadByteFast(address + i, out int v, timeoutMs))
			{
				values[i] = -1;
				allOk = false;
			}
			else
			{
				values[i] = v;
			}
		}
		return allOk;
	}

	private static bool ReadByteCoreFast(int address, out int value, int timeoutMs)
	{
		value = -1;
		if (!WriteCommand(EcCmdRead, IoKind.Read, timeoutMs))
		{
			return false;
		}
		if (!WriteData((byte)((address >> 8) & 0xFF), IoKind.Read, timeoutMs))
		{
			return false;
		}
		if (!WriteData((byte)(address & 0xFF), IoKind.Read, timeoutMs))
		{
			return false;
		}
		if (!ReadData(out byte data, timeoutMs))
		{
			return false;
		}
		value = data;
		return true;
	}

	internal static bool TryWriteByte(int address, int value)
	{
		lock (Gate)
		{
			if (_poisoned)
			{
				return false;
			}
			if (!EnsureModule())
			{
				return false;
			}
			if (!TryEnterEcMutex(out Mutex mutex, out bool held))
			{
				Poison("无法获取 " + MutexName + " 互斥体");
				return false;
			}
			try
			{
				return WriteByteCore(address, value);
			}
			catch (Exception ex)
			{
				Poison("写 0x" + address.ToString("X4") + " 抛异常：" + ex.GetType().Name);
				return false;
			}
			finally
			{
				ReleaseEcMutex(mutex, held);
			}
		}
	}

	// ══════════════════════════════════════════════════════════════════

	// ══════════════════════════════════════════════════════════════════

	internal const int AcpiFan1TargetAddress = 0xC83C;

	internal const int AcpiFan2TargetAddress = 0xC83D;

	internal const int AcpiFanManualMaskAddress = 0xB20;

	internal const int AcpiEcUnlockAddress = 0x1060;

	internal const int AcpiFanTargetMaxUnits100Rpm = 68;

	private const int AcpiManualMaskBits = 0x0A;

	private const int AcpiManualMaskBitFan1 = 0x02;

	private const int AcpiManualMaskBitFan2 = 0x08;

	private const int AcpiUnlockBit = 0x80;

	private static string _lastAcpiWriteTrace = "";

	internal static string LastAcpiWriteTrace
	{
		get
		{
			lock (Gate)
			{
				return _lastAcpiWriteTrace;
			}
		}
	}

	internal const int WujieFan1DutyAddress = 0x1804;

	internal const int WujieFan2DutyAddress = 0x1809;

	internal const int WujieFanDutyMaxRaw = 200;

	internal static bool IsAcpiFanWriteAddress(int address)
	{
		return address == AcpiFan1TargetAddress
			|| address == AcpiFan2TargetAddress
			|| address == AcpiFanManualMaskAddress
			|| address == AcpiEcUnlockAddress
			|| address == WujieFan1DutyAddress
			|| address == WujieFan2DutyAddress;
	}

	internal static bool TryReadByteStable(int address, out int value, out string note, int attempts = 3)
	{
		value = -1;
		int[] values = new int[attempts];
		int okCount = 0;
		string all = "";
		for (int i = 0; i < attempts; i++)
		{
			bool ok = TryReadByte(address, out values[i]);
			if (ok)
			{
				okCount++;
			}
			all += (i > 0 ? "/" : "") + (ok ? "0x" + values[i].ToString("X2") : "读不到");
		}
		if (okCount < 2)
		{
			note = "读 " + attempts + " 次仅成功 " + okCount + " 次（" + all + "）";
			return false;
		}
		int best = -1;
		int bestCount = 0;
		for (int i = 0; i < attempts; i++)
		{
			if (values[i] < 0)
			{
				continue;
			}
			int count = 0;
			for (int j = 0; j < attempts; j++)
			{
				if (values[j] == values[i])
				{
					count++;
				}
			}
			if (count > bestCount)
			{
				bestCount = count;
				best = values[i];
			}
		}
		if (bestCount < 2)
		{
			note = "读数不一致（" + all + "）⇒ 无法判定";
			return false;
		}
		value = best;
		note = all + " ⇒ 取 0x" + best.ToString("X2") + "（" + bestCount + "/" + okCount + "）";
		return true;
	}

	internal static bool TryReadEcIdentityAcpi(out int chipId, out int version, out string note)
	{
		chipId = -1;
		version = -1;
		bool idOk = TryReadByteStable(0x2000, out chipId, out string idNote);
		bool verOk = TryReadByteStable(0xC411, out version, out string verNote);
		bool valid = idOk && verOk && chipId == 0x55 && version != 0x00 && version != 0xFF;
		note = "0x2000 " + idNote + " · 0xC411 " + verNote + " ⇒ " + (valid ? "身份通过 ✅" : "身份未通过 ⚠️");
		return valid;
	}

	private static bool TryWriteByteVerified(int address, int value, out int readBack)
	{
		readBack = -1;
		if (!IsAcpiFanWriteAddress(address))
		{
			return false;
		}

		bool ibfClear = TryWaitAcpiIbfClear(50, out string ibfDetail);
		string ibfNote = "0x66 IBF 预检：" + (ibfClear ? "已清" : "⚠️ 未清/不可读（继续）") + " · " + ibfDetail;
		bool writeOk = TryWriteByte(address, value);
		string writeNote = writeOk ? "write=OK" : "write=FAIL(" + LastReadFailure + ")";
		bool readOk = TryReadByteStable(address, out readBack, out string readNote);
		string trace = "ACPI EC 写：cmd=0x93 · addr=0x" + address.ToString("X4")
			+ " · data=0x" + (value & 0xFF).ToString("X2") + " · " + ibfNote
			+ " · " + writeNote
			+ " · 回读 " + (readOk ? "0x" + readBack.ToString("X2") : "读不到")
			+ "（" + readNote + "）";
		lock (Gate)
		{
			_lastAcpiWriteTrace = trace;
		}
		return writeOk && readOk && readBack == (value & 0xFF);
	}

	internal static bool TryWriteAcpiFanTarget(int address, int units100Rpm, out int readBack)
	{
		readBack = -1;
		if (address != AcpiFan1TargetAddress && address != AcpiFan2TargetAddress)
		{
			return false;
		}
		if (units100Rpm < 0 || units100Rpm > AcpiFanTargetMaxUnits100Rpm)
		{
			return false;
		}
		return TryWriteByteVerified(address, units100Rpm, out readBack);
	}

	internal static bool TryWriteWujieFanDuty(int address, int rawValue, out int readBack)
	{
		readBack = -1;
		if (address != WujieFan1DutyAddress && address != WujieFan2DutyAddress)
		{
			return false;
		}
		if (rawValue < 0 || rawValue > WujieFanDutyMaxRaw)
		{
			return false;
		}
		return TryWriteByteVerified(address, rawValue, out readBack);
	}

	internal static bool TryWriteAcpiFanManualMask(bool fan1Manual, bool fan2Manual, out int readBack, out string note)
	{
		readBack = -1;
		note = "";
		if (!TryReadByteStable(AcpiFanManualMaskAddress, out int current, out string curNote))
		{
			note = "读当前 0xB20 失败：" + curNote;
			return false;
		}
		int wanted = (current & ~AcpiManualMaskBits)
			| (fan1Manual ? AcpiManualMaskBitFan1 : 0)
			| (fan2Manual ? AcpiManualMaskBitFan2 : 0);
		if (current == wanted)
		{
			readBack = current;
			note = "0xB20 已是目标值 0x" + current.ToString("X2") + "，无需写 ✅";
			return true;
		}
		bool ok = TryWriteByteVerified(AcpiFanManualMaskAddress, wanted, out readBack);
		note = "0xB20 0x" + current.ToString("X2") + " → 回读 0x"
			+ (readBack < 0 ? "读不到" : readBack.ToString("X2")) + " ⇒ ok=" + ok;
		return ok;
	}

	internal static bool TryUnlockEcRamAcpi(out int before, out int after, out string note)
	{
		before = -1;
		after = -1;
		if (!TryReadEcIdentityAcpi(out _, out _, out string idNote))
		{
			note = "身份未通过 ⇒ ⛔ 不解锁（" + idNote + "）";
			return false;
		}
		if (!TryReadByteStable(AcpiEcUnlockAddress, out before, out string readNote))
		{
			note = "读 0x1060 失败：" + readNote;
			return false;
		}
		int wanted = before | AcpiUnlockBit;
		if (before == wanted)
		{
			after = before;
			note = "0x1060=0x" + before.ToString("X2") + " ⇒ 已解锁（bit7=1），无需写 ✅";
			return true;
		}
		bool ok = TryWriteByteVerified(AcpiEcUnlockAddress, wanted, out after);
		bool bit7 = (after & AcpiUnlockBit) != 0;
		note = "解锁 0x1060 0x" + before.ToString("X2") + " → 回读 0x"
			+ (after < 0 ? "读不到" : after.ToString("X2")) + "（bit7=" + (bit7 ? "1" : "0") + "）⇒ ok=" + (ok && bit7);
		return ok && bit7;
	}

	internal static bool TryRestoreEcUnlockRegisterAcpi(int originalValue, out int readBack)
	{
		readBack = -1;
		if (originalValue < 0 || originalValue > 0xFF)
		{
			return false;
		}
		return TryWriteByteVerified(AcpiEcUnlockAddress, originalValue, out readBack);
	}

	internal static bool TryRestoreFanFirmwareAcpi(out string detail)
	{
		// ① 先交出控制权（清掩码）
		bool mask = TryWriteAcpiFanManualMask(fan1Manual: false, fan2Manual: false, out int rbMask, out string maskNote);
		string tMask = LastAcpiWriteTrace;
		bool maskClear = rbMask >= 0 && (rbMask & 0x0A) == 0;
		// ② 再清残值
		bool fan1 = TryWriteAcpiFanTarget(AcpiFan1TargetAddress, 0, out int rb1);
		string t1 = LastAcpiWriteTrace;
		bool fan2 = TryWriteAcpiFanTarget(AcpiFan2TargetAddress, 0, out int rb2);
		string t2 = LastAcpiWriteTrace;
		bool targetsZero = rb1 == 0 && rb2 == 0;
		detail = "先清掩码 0xB20→0x" + (rbMask < 0 ? "读不到" : rbMask.ToString("X2"))
			+ "（bit1/bit3=" + (maskClear ? "已清 ✅" : "⚠️ 未清") + " · " + maskNote + "）"
			+ " · 再清目标 0xC83C→" + (rb1 < 0 ? "读不到" : rb1.ToString())
			+ " · 0xC83D→" + (rb2 < 0 ? "读不到" : rb2.ToString())
			+ "（" + (targetsZero ? "已归零 ✅" : "⚠️ 未归零") + "）";
		lock (Gate)
		{
			_lastAcpiWriteTrace = tMask + "\n" + t1 + "\n" + t2;
		}
		return mask && maskClear && fan1 && fan2 && targetsZero;
	}

	// ══════════════════════════════════════════════════════════════════

	//    白名单**仅 4 个地址**：
	//      · 0x8153 / 0x8154 = 阈值高/低（**仅 1..100**）
	//      · 0x8151 = 命令字（**仅 0x0D 启用 / 0x0E 准备 / 0x0F 关闭**）
	//      · 0x8150 = 触发（**仅 0x10**）

	// ══════════════════════════════════════════════════════════════════
	internal const int BatteryHighParamRegister = 0x8153;

	internal const int BatteryLowParamRegister = 0x8154;

	internal const int BatteryCommandRegister = 0x8151;

	internal const int BatteryTriggerRegister = 0x8150;

	internal static bool TryWriteBatteryByte(int address, byte value, out int readBack)
	{
		readBack = -1;
		if (address != BatteryHighParamRegister && address != BatteryLowParamRegister
			&& address != BatteryCommandRegister && address != BatteryTriggerRegister)
		{
			return false;
		}
		if ((address == BatteryHighParamRegister || address == BatteryLowParamRegister)
			&& (value < 1 || value > 100))
		{
			return false;
		}
		if (address == BatteryCommandRegister && value != 0x0D && value != 0x0E && value != 0x0F)
		{
			return false;
		}
		if (address == BatteryTriggerRegister && value != 0x10)
		{
			return false;
		}
		bool writeOk = TryWriteByte(address, value);
		if (!writeOk)
		{
			return false;
		}
		bool readOk = TryReadByteStable(address, out readBack, out _);
		return readOk && readBack == value;
	}

	internal static bool TryWriteBatteryTriggerPulse(out int readBack)
	{
		readBack = -1;
		if (TryWriteByte(BatteryTriggerRegister, 0x10))
		{

			TryReadByteStable(BatteryTriggerRegister, out readBack, out _);
			return true;
		}
		return false;
	}

	internal static bool TryWriteByteEc81Experiment(int reg, int value, out string trace)
	{
		trace = "";
		if (reg != 0x60)
		{
			trace = "拒绝：0x81 实验只允许 reg=0x60（0x1060 低字节）";
			return false;
		}
		if (value < 0 || value > 0xFF)
		{
			trace = "拒绝：value 超出 byte";
			return false;
		}
		lock (Gate)
		{
			if (_poisoned)
			{
				trace = "通道已中毒：" + _poisonReason;
				return false;
			}
			if (!EnsureModule())
			{
				trace = "模块未装载：" + _loadFailure;
				return false;
			}
			if (!TryEnterEcMutex(out Mutex mutex, out bool held))
			{
				Poison("无法获取 " + MutexName + " 互斥体");
				trace = "无法获取 " + MutexName + " 互斥体";
				return false;
			}
			try
			{
				_lastStatusSeen = -1;
				if (!WriteCommand(EcCmdAcpiWrite, IoKind.Write))
				{
					trace = "0x66←0x81 失败（等 IBF 超时）· " + DescribeLastStatus();
					return false;
				}
				trace += "0x66←0x81（写命令）· " + DescribeLastStatus() + "\n";
				if (!WriteData((byte)reg, IoKind.Write))
				{
					trace += "0x62←0x" + reg.ToString("X2") + "（地址）失败 · " + DescribeLastStatus();
					return false;
				}
				trace += "0x62←0x" + reg.ToString("X2") + "（8 位地址）· " + DescribeLastStatus() + "\n";
				if (!WriteData((byte)value, IoKind.Write))
				{
					trace += "0x62←0x" + value.ToString("X2") + "（数据）失败 · " + DescribeLastStatus();
					return false;
				}
				trace += "0x62←0x" + value.ToString("X2") + "（数据）· " + DescribeLastStatus();
				return true;
			}
			catch (Exception ex)
			{
				Poison("0x81 实验写抛异常：" + ex.GetType().Name);
				trace = "异常：" + ex.GetType().Name;
				return false;
			}
			finally
			{
				ReleaseEcMutex(mutex, held);
			}
		}
	}

	internal static bool TryRestoreEc81Experiment(int originalValue, out string trace)
	{
		return TryWriteByteEc81Experiment(0x60, originalValue, out trace);
	}

	// ══════════════════════════════════════════════════════════════════
	//  EC mailbox 时序（调用方必须已持锁 + 已确保模块 + 已取互斥体）
	//
	//  读：向 0x66 发 0x92 → 经 0x62 依次传「地址高字节、地址低字节」→ 从 0x62 读数据
	//  写：向 0x66 发 0x93 → 经 0x62 传「地址高字节、地址低字节、数据」

	// ══════════════════════════════════════════════════════════════════

	private static bool ReadByteCore(int address, out int value)
	{
		value = -1;
		SettleBeforeTransaction();
		if (!WriteCommand(EcCmdRead, IoKind.Read))
		{
			return false;
		}
		if (!WriteData((byte)((address >> 8) & 0xFF), IoKind.Read))
		{
			return false;
		}
		if (!WriteData((byte)(address & 0xFF), IoKind.Read))
		{
			return false;
		}
		if (!ReadData(out byte data))
		{
			return false;
		}
		value = data;
		return true;
	}

	private static bool ReadByteAcpiCore(int reg, out int value)
	{
		value = -1;
		SettleBeforeTransaction();
		if (!WriteCommand(EcCmdAcpiRead, IoKind.Read))
		{
			return false;
		}
		if (!WriteData((byte)(reg & 0xFF), IoKind.Read))
		{
			return false;
		}

		//   依据：斗战者 DriverBridge.ReadEc = `0x66←0x80` → `0x62←reg` → `Sleep(5)` → **直接读** `0x62`

		Thread.Sleep(5);

		//   ⇒ 其余地址全 0x00 亦同此理（无残留时读到空值）。

		if (PortIn(PortStatus, out byte st, IoKind.Read))
		{
			_lastStatusSeen = st;
		}
		if (!PortIn(PortData, out byte data, IoKind.Read))
		{
			return false;
		}
		value = data;
		return true;
	}

	internal static bool TryReadByteAcpi(int reg, out int value)
	{
		value = -1;
		if (reg < 0 || reg > 0xFF)
		{
			_lastReadFailure = "标准空间地址越界：0x" + reg.ToString("X4") + "（只允许 0x00~0xFF）";
			return false;
		}
		lock (Gate)
		{
			if (_poisoned)
			{
				_lastReadFailure = "通道已中毒：" + _poisonReason;
				return false;
			}
			if (!EnsureModule())
			{
				_lastReadFailure = "模块未装载：" + _loadFailure;
				return false;
			}
			if (!TryEnterEcMutex(out Mutex mutex, out bool held))
			{
				Poison("无法获取 " + MutexName + " 互斥体");
				return false;
			}
			try
			{
				bool ok = ReadByteAcpiCore(reg, out value);
				NoteReadOutcome(ok);
				return ok;
			}
			catch (Exception ex)
			{
				Poison("读标准空间 0x" + reg.ToString("X2") + " 抛异常：" + ex.GetType().Name);
				return false;
			}
			finally
			{
				ReleaseEcMutex(mutex, held);
			}
		}
	}

	private static bool WriteByteCore(int address, int value)
	{
		SettleBeforeTransaction();
		if (!WriteCommand(EcCmdWrite, IoKind.Write))
		{
			return false;
		}
		if (!WriteData((byte)((address >> 8) & 0xFF), IoKind.Write))
		{
			return false;
		}
		if (!WriteData((byte)(address & 0xFF), IoKind.Write))
		{
			return false;
		}
		return WriteData((byte)(value & 0xFF), IoKind.Write);
	}

	/// <summary>向 0x66 发命令（先等 IBF 清空）。<paramref name="command"/> 受命令白名单约束。</summary>
	private static bool WriteCommand(byte command, IoKind kind, int timeoutMs = TimeoutMs)
	{
		if (command != EcCmdRead && command != EcCmdWrite && command != EcCmdAcpiRead && command != EcCmdAcpiWrite)
		{
			Poison("命令 0x" + command.ToString("X2") + " 不在白名单（只允许 0x92/0x93/0x80/0x81）");
			return false;
		}
		if (!WaitIbfClear(kind, timeoutMs))
		{
			return false;
		}
		return PortOut(PortStatus, command, kind);
	}

	/// <summary>向 0x62 写一个数据字节（先等 IBF 清空）。</summary>
	private static bool WriteData(byte data, IoKind kind, int timeoutMs = TimeoutMs)
	{
		if (!WaitIbfClear(kind, timeoutMs))
		{
			return false;
		}
		return PortOut(PortData, data, kind);
	}

	/// <summary>从 0x62 读一个数据字节（先等 OBF 置位）。</summary>
	private static bool ReadData(out byte data, int timeoutMs = TimeoutMs)
	{
		data = 0;
		if (!WaitObfSet(IoKind.Read, timeoutMs))
		{
			return false;
		}
		return PortIn(PortData, out data, IoKind.Read);
	}

	private static bool WaitIbfClear(IoKind kind, int timeoutMs = TimeoutMs)
	{
		long deadline = Environment.TickCount64 + timeoutMs;
		while (true)
		{
			if (!PortIn(PortStatus, out byte status, kind))
			{
				return false;
			}
			_lastStatusSeen = status;
			if ((status & StatusIbf) == 0)
			{
				return true;
			}
			if (Environment.TickCount64 >= deadline)
			{
				ReportSoftFailure(kind, "等 IBF 清空超时（" + timeoutMs + "ms · 最后状态 = 0x"
					+ status.ToString("X2") + " ⇒ EC 未取走我们写入的字节）");
				return false;
			}
			Thread.Sleep(1);
		}
	}

	/// <summary>轮询 0x66 直到 OBF（bit0）为 1，即 EC 已准备好一个可读字节。</summary>
	private static bool WaitObfSet(IoKind kind, int timeoutMs = TimeoutMs)
	{
		long deadline = Environment.TickCount64 + timeoutMs;
		while (true)
		{
			if (!PortIn(PortStatus, out byte status, kind))
			{
				return false;
			}
			_lastStatusSeen = status;
			if ((status & StatusObf) != 0)
			{
				return true;
			}
			if (Environment.TickCount64 >= deadline)
			{
				ReportSoftFailure(kind, "等 OBF 置位超时（" + timeoutMs + "ms · 最后状态 = 0x"
					+ status.ToString("X2") + " ⇒ EC 未给出可读字节）");
				return false;
			}
			Thread.Sleep(1);
		}
	}

	/// <summary>读一个端口字节（白名单双重校验：即便模块已限制，这里再挡一次）。</summary>
	private static bool PortIn(ushort port, out byte value, IoKind kind)
	{
		value = 0;
		if (!IsPortAllowed(port))
		{

			Poison("端口 0x" + port.ToString("X2") + " 不在白名单（只允许 0x62/0x66）");
			return false;
		}
		try
		{
			if (_pawn != null && _pawn.IsModuleLoaded)
			{
				ulong[] output = new ulong[1];
				if (!_pawn.Execute("ioctl_pio_read", new ulong[1] { port }, output))
				{
					ReportSoftFailure(kind, "端口读 0x" + port.ToString("X2") + " 失败（Execute 返回 false）");
					return false;
				}
				_ioCount++;
				value = (byte)(output[0] & 0xFF);
				return true;
			}
			ReportSoftFailure(kind, "端口读 0x" + port.ToString("X2") + " 失败（PawnIO 不可用）");
			return false;
		}
		catch (Exception ex)
		{

			Poison("端口读 0x" + port.ToString("X2") + " 抛异常：" + ex.GetType().Name);
			return false;
		}
	}

	/// <summary>写一个端口字节（白名单双重校验）。</summary>
	private static bool PortOut(ushort port, byte value, IoKind kind)
	{
		if (!IsPortAllowed(port))
		{
			Poison("端口 0x" + port.ToString("X2") + " 不在白名单（只允许 0x62/0x66）");
			return false;
		}
		try
		{
			if (_pawn != null && _pawn.IsModuleLoaded)
			{
				if (!_pawn.Execute("ioctl_pio_write", new ulong[2]
				{
					port,
					value
				}, null))
				{
					ReportSoftFailure(kind, "端口写 0x" + port.ToString("X2") + " 失败（Execute 返回 false）");
					return false;
				}
				_ioCount++;
				return true;
			}
			ReportSoftFailure(kind, "端口写 0x" + port.ToString("X2") + " 失败（PawnIO 不可用）");
			return false;
		}
		catch (Exception ex)
		{
			Poison("端口写 0x" + port.ToString("X2") + " 抛异常：" + ex.GetType().Name);
			return false;
		}
	}

	private static bool IsPortAllowed(ushort port)
	{
		return port == PortData || port == PortStatus;
	}

	internal static bool TryPrepareBatteryAccess(out string detail)
	{
		lock (Gate)
		{
			if (_poisoned)
			{
				detail = "EC 通道已停用：" + _poisonReason;
				return false;
			}
			// 进入限充操作时允许重新连接此前尚未出现的设备。
			bool retrying = _deviceWasMissing;
			if (!EnsureModule(retryMissingDevice: true))
			{
				detail = _loadFailure;
				return false;
			}
			detail = "LpcACPIEC 模块已就绪";
			if (retrying)
			{
				Logger.WriteLine("[battery-ec] PawnIO 已重新连接，LpcACPIEC 模块已装载");
			}
			return true;
		}
	}

	// ── 模块惰性装载 ──

	private static bool EnsureModule(bool retryMissingDevice = false)
	{
		if (_pawn != null && _pawn.IsModuleLoaded)
		{
			return true;
		}
		if (_loadAttempted && !(retryMissingDevice && _deviceWasMissing))
		{
			return false;
		}
		_loadAttempted = true;
		_deviceWasMissing = false;
		PawnIOWrapper pawn = null;
		try
		{
			pawn = new PawnIOWrapper();
			PawnIOWrapper.ConnectResult connect = pawn.Connect();
			if (connect != PawnIOWrapper.ConnectResult.OK)
			{
				_deviceWasMissing = connect == PawnIOWrapper.ConnectResult.NotInstalled;
				_loadFailure = connect switch
				{
					PawnIOWrapper.ConnectResult.NotInstalled => "PawnIO 驱动未安装（Win32 error 2/3）",
					PawnIOWrapper.ConnectResult.AccessDenied => "PawnIO 设备拒绝访问（Win32 error 5，需管理员）",
					_ => "PawnIO 连接失败：" + connect,
				};
				pawn.Dispose();
				return false;
			}
			byte[] moduleData = LoadModuleResource();
			if (moduleData == null || moduleData.Length == 0)
			{
				_loadFailure = "PawnIO 模块文件 " + ModuleResourceName + " 缺失或为空";
				pawn.Dispose();
				return false;
			}
			if (!pawn.LoadModule(moduleData))
			{
				_loadFailure = "模块装载被拒（LoadModule 返回 false）";
				pawn.Dispose();
				return false;
			}
			_pawn = pawn;
			_loadFailure = "";
			return true;
		}
		catch (Exception ex)
		{
			_loadFailure = "装载抛异常：" + ex.GetType().Name + "：" + ex.Message;
			pawn?.Dispose();
			return false;
		}
	}

	private static byte[] LoadModuleResource()
	{
		using Stream? stream = PawnIOModuleLoader.Open(ModuleResourceName);
		if (stream == null)
		{
			return null;
		}
		using MemoryStream memoryStream = new MemoryStream();
		stream.CopyTo(memoryStream);
		return memoryStream.ToArray();
	}

	// ── 互斥体（best-effort：拿不到也继续，但记录）──

	private static bool TryEnterEcMutex(out Mutex mutex, out bool held)
	{
		mutex = null;
		held = false;
		try
		{
			mutex = new Mutex(initiallyOwned: false, MutexName);
			held = mutex.WaitOne(TimeoutMs);
			if (!held)
			{
				mutex.Dispose();
				mutex = null;
				return false;
			}
			return true;
		}
		catch (Exception)
		{
			// Global\ 命名空间可能因权限而无法创建 —— 不因此否决整条通道
			mutex?.Dispose();
			mutex = null;
			held = false;
			return true;
		}
	}

	private static void ReleaseEcMutex(Mutex mutex, bool held)
	{
		try
		{
			if (held)
			{
				mutex.ReleaseMutex();
			}
			mutex?.Dispose();
		}
		catch (Exception)
		{
		}
	}

	/// <summary>端口 I/O 所属的**事务类型** —— 决定失败时是「只计数」还是「立即中毒」。</summary>
	private enum IoKind
	{

		Read,

		Write
	}

	/// <summary>软失败上报：读 ⇒ 只记录原因（由连续失败计数决定是否升级）；写 ⇒ 立即中毒。</summary>
	private static void ReportSoftFailure(IoKind kind, string reason)
	{
		if (kind == IoKind.Write)
		{
			Poison("写路径 · " + reason);
		}
		else
		{
			_pendingSoftFailure = reason;
		}
	}

	/// <summary>读事务收尾：成功清零计数；软失败累计，达到上限才升级为全局中毒。</summary>
	private static void NoteReadOutcome(bool ok)
	{
		if (ok)
		{
			_consecutiveReadFailures = 0;
			_lastReadFailure = "";
			_pendingSoftFailure = "";
			return;
		}
		if (_poisoned)
		{

			return;
		}
		_consecutiveReadFailures++;
		_lastReadFailure = ((_pendingSoftFailure.Length > 0) ? _pendingSoftFailure : "读失败（未记录具体原因）");
		_pendingSoftFailure = "";
		if (_consecutiveReadFailures >= MaxConsecutiveReadFailures)
		{
			Poison("连续读失败 " + _consecutiveReadFailures + " 次（最后一次：" + _lastReadFailure + "）");
		}
	}

	private static void SettleBeforeTransaction()
	{
		if (InterTransactionDelayMs <= 0)
		{
			return;
		}

		//    保留整段是为了将来在**真机证据**支持下"只改一个数字"即可重新启用
		//    （诊断段仍在读它的值，`DiagnosticBaolongdaInfo` 会如实打印"当前事务间隔 = 0ms"）。

#pragma warning disable CS0162
		try
		{
			Thread.Sleep(InterTransactionDelayMs);
		}
		catch (Exception)
		{
		}
#pragma warning restore CS0162
	}

	internal static string LastReadFailure
	{
		get
		{
			lock (Gate)
			{
				return _lastReadFailure;
			}
		}
	}

	/// <summary>供诊断：最近一次在 0x66 上看到的状态字节（-1 = 尚未读过）。</summary>
	internal static int LastStatusSeen
	{
		get
		{
			lock (Gate)
			{
				return _lastStatusSeen;
			}
		}
	}

	internal static string DescribeLastStatus()
	{
		int status = _lastStatusSeen;
		if (status < 0)
		{
			return "status=未读到";
		}
		return "status=0x" + status.ToString("X2")
			+ "（IBF=" + (((status & StatusIbf) != 0) ? "1" : "0")
			+ " · OBF=" + (((status & StatusObf) != 0) ? "1" : "0") + "）";
	}

	// ── 中毒（失败不自动恢复，保留现场）──

	private static void Poison(string reason)
	{
		if (!_poisoned)
		{
			_poisoned = true;
			_poisonReason = reason;
		}
	}
}
