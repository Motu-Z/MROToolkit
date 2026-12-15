using System;
using System.IO;
using System.Text;
using System.Threading;
using PawnIO;

namespace MROToolkit.Hardware;

internal static class EcLpcIo
{

	//

	//    用 `ioctl_select_slot(0|1)` 切换；子寄存器语义（0x11 地址高 · 0x10 地址低 · 0x12 数据）**完全相同**。

	//        或地址本就不存在 —— 三者本探针**分不开**，故不得据此下"不存在"的结论）。
	internal const ulong SlotZero = 0;

	internal const ulong SlotOne = 1;

	internal const ulong DefaultSlot = SlotOne;

	internal static ushort IndexPortFor(ulong slot)
	{
		return (slot == SlotZero) ? ((ushort)0x2E) : ((ushort)0x4E);
	}

	/// <summary>槽位 → 数据端口（= 索引端口 + 1）。</summary>
	internal static ushort DataPortFor(ulong slot)
	{
		return (ushort)(IndexPortFor(slot) + 1);
	}

	private static ulong _lastSlotUsed = DefaultSlot;

	// ── SuperIO 子寄存器（协议事实：只取端口对/寄存器号/访问顺序，未抄任何代码）──
	private const byte SubRegAddressHigh = 0x11;

	private const byte SubRegAddressLow = 0x10;

	private const byte SubRegData = 0x12;

	private const string ModuleFileName = "MROToolkit.LpcIO.bin";

	private const string MutexName = "Global\\Access_ISABUS.HTP.Method";

	internal const int TimeoutMs = 250;

	private static readonly object Gate = new object();

	private static PawnIOWrapper _pawn;

	private static bool _loadAttempted;

	private static string _loadFailure = "";

	private static bool _poisoned;

	private static string _poisonReason = "";

	private static int _ioCount;

	private static readonly StringBuilder _ioTrace = new StringBuilder();

	private static bool _ioTraceEnabled;

	internal static bool LastIoctlOk { get; private set; }

	internal static int LastIoctlError { get; private set; }

	internal static string LastWriteTrace
	{
		get
		{
			lock (Gate)
			{
				return _ioTrace.ToString();
			}
		}
	}

	/// <summary>连续读失败达此次数才升级为全局中毒（软失败）。与 <see cref="EcPortIo"/> 同值。</summary>
	internal const int MaxConsecutiveReadFailures = 3;

	private static int _consecutiveReadFailures;

	private static string _lastReadFailure = "";

	private static string _pendingSoftFailure = "";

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

	/// <summary>供诊断：最后一次读失败的具体原因（成功时为空串）。</summary>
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
				return "· 尚未尝试（惰性装载：只在真要读 LPC EC 时才装载模块）";
			}
			if (_pawn == null || !_pawn.IsModuleLoaded)
			{
				return "⛔ 模块未装载（" + _loadFailure + "）";
			}
			string text = "✅ 模块已装载（LpcIO · 支持 slot 0 = 0x2E/0x2F 与 slot 1 = 0x4E/0x4F"
				+ " · 同一套子寄存器语义 · 最近一次事务用 slot " + _lastSlotUsed
				+ "（0x" + IndexPortFor(_lastSlotUsed).ToString("X2")
				+ "/0x" + DataPortFor(_lastSlotUsed).ToString("X2") + "）"
				+ " · 子寄存器白名单仅 0x10/0x11/0x12）· 已发 Execute " + _ioCount + " 次";
			if (_consecutiveReadFailures > 0)
			{
				text = text + " · ⚠️ 当前已**连续读失败** " + _consecutiveReadFailures + "/"
					+ MaxConsecutiveReadFailures + " 次（⭐ 达到 " + MaxConsecutiveReadFailures
					+ " 次才升级为全局中毒 ⇒ ⭐ 未达上限说明只是**个别地址**不响应 ✅）";
			}
			return text;
		}
	}

	/// <summary>供诊断：PawnIO 驱动本身是否已安装（不装载模块、不发 I/O，代价极低）。</summary>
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

	internal static bool TryReadByte(int address, out int value)
	{
		return TryReadByteOnSlot(DefaultSlot, address, out value);
	}

	internal static bool TryReadByteOnSlot(ulong slot, int address, out int value)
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
			if (!TryEnterMutex(out Mutex mutex, out bool held))
			{
				Poison("无法获取 " + MutexName + " 互斥体");
				return false;
			}
			try
			{
				bool ok = ReadByteCore(slot, address, out value);
				NoteReadOutcome(ok);
				return ok;
			}
			catch (Exception ex)
			{
				Poison("读 LPC EC slot " + slot + " 0x" + address.ToString("X4") + " 抛异常：" + ex.GetType().Name);
				return false;
			}
			finally
			{
				ReleaseMutex(mutex, held);
			}
		}
	}

	/// <summary>只读：连续读若干字节（逐字节走同一时序）。</summary>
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

	// ══════════════════════════════════════════════════════════════════

	// ══════════════════════════════════════════════════════════════════

	internal const int Fan1TargetAddress = 0xC83C;

	internal const int Fan2TargetAddress = 0xC83D;

	internal const int FanManualMaskAddress = 0xB20;

	internal const int FanTargetMaxUnits100Rpm = BaolongdaProfile.FanManualMaxUnits100Rpm;

	private const int ManualMaskBits = 0x0A;

	private const int ManualMaskBitFan1 = 0x02;

	private const int ManualMaskBitFan2 = 0x08;

	internal const int EcUnlockAddress = 0x1060;

	private const int EcUnlockBit = 0x80;

	internal static bool IsFanWriteAddress(int address)
	{
		return address == Fan1TargetAddress || address == Fan2TargetAddress || address == FanManualMaskAddress;
	}

	/// <summary>宝龙达充电阈值白名单地址（0x8150/0x8151/0x8153/0x8154）。</summary>
	internal static bool IsBatteryWriteAddress(int address)
	{
		return address == 0x8150 || address == 0x8151 || address == 0x8153 || address == 0x8154;
	}
	// <summary> （30 系键盘背光亮度）：EC 亮度寄存器 0x1807（值 = PWM：0x00/0x66/0xB3/0xFF）。</summary>
	internal const int KeyboardBrightnessAddress = 0x1807;

	private static readonly byte[] KeyboardBrightnessValues = new byte[4] { 0x00, 0x66, 0xB3, 0xFF };

	internal static bool IsKeyboardBrightnessWriteAddress(int address)
	{
		return address == KeyboardBrightnessAddress;
	}

	internal static bool IsKeyboardBrightnessValue(byte value)
	{
		return Array.IndexOf(KeyboardBrightnessValues, value) >= 0;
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

	internal static bool TryReadEcIdentity(out int chipId, out int version, out string note)
	{
		chipId = -1;
		version = -1;
		bool idRead = TryReadByteStable(0x2000, out chipId, out string idNote);
		bool verRead = TryReadByteStable(0xC411, out version, out string verNote);

		bool idValid = idRead && chipId == 0x55;
		bool verValid = verRead && version != 0x00 && version != 0xFF;
		note = "0x2000 " + idNote + "（" + (idValid ? "0x55 ✅" : "⚠️ 判不可访问") + "）"
			+ " · 0xC411 " + verNote + "（" + (verValid ? "非 0 ✅" : "无效 ⚠️") + "）";
		return idValid && verValid;
	}
	// 以及 起键盘背光亮度 <c>0x1807</c> 的 4 个 PWM 值）+ **立刻回读比对** 。
	internal static bool TryWriteByte(int address, byte value, out int readBack)
	{
		readBack = -1;
		if (IsKeyboardBrightnessWriteAddress(address))
		{
			if (!IsKeyboardBrightnessValue(value))
			{
				_lastReadFailure = "0x1807 只允许 0x00/0x66/0xB3/0xFF（拒绝写 0x" + value.ToString("X2") + "）";
				return false;
			}
		}
		else if (!IsFanWriteAddress(address))
		{
			Poison("EC 写被拒：地址 0x" + address.ToString("X4") + " 不在白名单（只允许 0xC83C/0xC83D/0xB20 及 0x1807 的 4 个亮度值）");
			_lastReadFailure = "写地址不在白名单";
			return false;
		}
		return TryWriteByteOperation(address, value, out readBack);
	}

	private static bool TryWriteByteOperation(int address, byte value, out int readBack)
	{
		return TryWriteByteOperation(address, value, out readBack, verifyReadback: true);
	}

	private static bool TryWriteByteOperation(int address, byte value, out int readBack, bool verifyReadback)
	{
		readBack = -1;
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
			if (!TryEnterMutex(out Mutex mutex, out bool held))
			{
				Poison("无法获取 " + MutexName + " 互斥体");
				return false;
			}
			try
			{

				_ioTrace.Clear();
				_ioTraceEnabled = true;

				bool ibfClear = EcPortIo.TryWaitAcpiIbfClear(50, out string ibfDetail);
				_ioTrace.Append("0x66 IBF 预检：").Append(ibfClear ? "已清" : "⚠️ 未清/不可读（继续）")
					.Append(" · ").Append(ibfDetail).Append('\n');
				bool wrote = WriteByteCore(DefaultSlot, address, value);
				int check = -1;
				bool readOk = wrote && ReadByteCore(DefaultSlot, address, out check);
				readBack = check;
				bool ok = wrote && (verifyReadback ? (readOk && check == value) : true);
				if (!ok)
				{
					ReportSoftFailure("EC 写 0x" + address.ToString("X4") + "=" + value
						+ " 回读=" + (readOk ? check.ToString() : "读不到") + "（比对不一致）");
				}
				NoteReadOutcome(ok);
				return ok;
			}
			catch (Exception ex)
			{
				Poison("写 LPC EC 0x" + address.ToString("X4") + " 抛异常：" + ex.GetType().Name);
				return false;
			}
			finally
			{
				_ioTraceEnabled = false;
				ReleaseMutex(mutex, held);
			}
		}
	}

	internal static bool TryUnlockEcRam(out int before, out int after, out string note)
	{
		before = -1;
		after = -1;
		if (!TryReadEcIdentity(out int chipId, out int version, out string idNote))
		{
			note = "身份未通过 ⇒ ⛔ 不执行解锁（" + idNote + "）";
			return false;
		}
		if (!TryReadByte(EcUnlockAddress, out before))
		{
			note = "读 0x1060 失败 ⇒ ⛔ 不执行解锁";
			return false;
		}
		int wanted = before | EcUnlockBit;
		if (before == wanted)
		{
			after = before;
			note = "0x1060=0x" + before.ToString("X2") + " ⇒ ⭐ 已解锁（bit7=1），无需写 ✅";
			return true;
		}
		if (!TryWriteByteOperation(EcUnlockAddress, (byte)wanted, out after))
		{
			note = "写 0x1060 失败（0x" + before.ToString("X2") + " → 回读="
				+ (after < 0 ? "读不到" : "0x" + after.ToString("X2")) + "）⇒ ⛔ 不继续";
			return false;
		}
		bool ok = (after & EcUnlockBit) != 0 && after == wanted;
		note = "解锁写：0x1060 0x" + before.ToString("X2") + " → 0x" + after.ToString("X2")
			+ "（bit7=" + (((after & EcUnlockBit) != 0) ? "1" : "0") + " ⇒ " + (ok ? "确认 ✅" : "未确认 ⚠️") + "）"
			+ " · 身份 " + idNote;
		return ok;
	}

	internal static bool TryRestoreEcUnlockRegister(int originalValue, out int readBack)
	{
		readBack = -1;
		if (originalValue < 0 || originalValue > 0xFF)
		{
			return false;
		}
		if (!TryWriteByteOperation(EcUnlockAddress, (byte)originalValue, out readBack))
		{
			return false;
		}
		return readBack == originalValue;
	}

	internal static bool TryWriteFanTarget(int address, int units100Rpm, out int readBack)
	{
		readBack = -1;
		if (address != Fan1TargetAddress && address != Fan2TargetAddress)
		{
			return false;
		}
		if (units100Rpm < 0 || units100Rpm > FanTargetMaxUnits100Rpm)
		{
			return false;
		}
		return TryWriteByte(address, (byte)units100Rpm, out readBack);
	}

	internal static bool TryWriteFanManualMask(bool fan1Manual, bool fan2Manual, out int readBack)
	{
		readBack = -1;
		if (!TryReadByte(FanManualMaskAddress, out int current))
		{
			return false;
		}
		int wanted = (current & ~ManualMaskBits)
			| (fan1Manual ? ManualMaskBitFan1 : 0)
			| (fan2Manual ? ManualMaskBitFan2 : 0);
		int bits = wanted & ManualMaskBits;
		if (bits != 0x00 && bits != ManualMaskBitFan1 && bits != ManualMaskBitFan2 && bits != ManualMaskBits)
		{
			return false;
		}
		if (current == wanted)
		{
			readBack = current;
			return true;
		}
		return TryWriteByte(FanManualMaskAddress, (byte)wanted, out readBack);
	}

	internal static bool TryRestoreFanFirmware(out string detail)
	{
		// ① 先交出控制权（清掩码）
		bool mask = TryWriteFanManualMask(fan1Manual: false, fan2Manual: false, out int rbMask);
		bool maskClear = rbMask >= 0 && (rbMask & 0x0A) == 0;
		// ② 再清残值（此时目标已不被 EC 使用）
		bool fan1 = TryWriteFanTarget(Fan1TargetAddress, 0, out int rb1);
		bool fan2 = TryWriteFanTarget(Fan2TargetAddress, 0, out int rb2);
		bool targetsZero = rb1 == 0 && rb2 == 0;
		detail = "先清掩码 0xB20→0x" + (rbMask < 0 ? "读不到" : rbMask.ToString("X2"))
			+ "（bit1/bit3=" + (maskClear ? "已清 ✅" : "⚠️ 未清") + "）"
			+ " · 再清目标 0xC83C→" + (rb1 < 0 ? "读不到" : rb1.ToString())
			+ " · 0xC83D→" + (rb2 < 0 ? "读不到" : rb2.ToString())
			+ "（" + (targetsZero ? "已归零 ✅" : "⚠️ 未归零") + "）";
		return mask && maskClear && fan1 && fan2 && targetsZero;
	}

	// ══════════════════════════════════════════════════════════════════
	//  LPC EC-RAM 时序（调用方必须已持锁 + 已确保模块 + 已取互斥体）
	//

	//     · +0（0x4E）= 命令口：0x2E = 设置索引寄存器；0x2F = 访问数据
	//     · +1（0x4F）= 数据口：命令 0x2E 后写索引号；命令 0x2F 后写数据 / 读回数据
	//  读一个 EC 字节：
	//    ① 选槽位（ioctl_select_slot <slot> ⇒ 端口基址 0x2E（slot 0）或 0x4E（slot 1））
	//    ② 命令 0x2E + 索引 0x11 + 命令 0x2F + 地址高字节
	//    ③ 命令 0x2E + 索引 0x10 + 命令 0x2F + 地址低字节
	//    ④ 命令 0x2E + 索引 0x12 + 命令 0x2F + 读数据口 ⇒ 数据字节

	// ══════════════════════════════════════════════════════════════════

	//     · 命令 0x2E =「设置索引寄存器」⇒ 0x4E←0x2E, 0x4F←寄存器号
	//     · 命令 0x2F =「访问数据」    ⇒ 0x4E←0x2F, 0x4F←值（写）/ 读 0x4F（读）
	//   ⇒ 一次寄存器访问 = **4 个端口写**（命令+寄存器号 2 个，命令+数据 2 个），不是 2 个 ❌

	//       WritePort(0x4E,0x2E); WritePort(0x4F,0x11);   // 索引 = 0x11（地址高）
	//       WritePort(0x4E,0x2F); WritePort(0x4F,high);   // 数据 = high
	//       WritePort(0x4E,0x2E); WritePort(0x4F,0x10); WritePort(0x4E,0x2F); WritePort(0x4F,low);
	//       WritePort(0x4E,0x2E); WritePort(0x4F,0x12); WritePort(0x4E,0x2F);
	//       ReadPort(0x4F);                               // 数据 = 该地址的值

	private const byte EcCmdSetIndex = 0x2E;

	private const byte EcCmdAccessData = 0x2F;

	private static bool ReadByteCore(ulong slot, int address, out int value)
	{
		value = -1;

		//    且其他调用方（含本类的另一槽位读）可能改过它 ⇒ 重设一次最稳（代价 1 次 Execute）
		if (!SelectSlot(slot))
		{
			return false;
		}
		if (!EcWriteIndex(SubRegAddressHigh, (byte)((address >> 8) & 0xFF)))
		{
			return false;
		}
		if (!EcWriteIndex(SubRegAddressLow, (byte)(address & 0xFF)))
		{
			return false;
		}
		if (!EcReadIndex(SubRegData, out byte data))
		{
			return false;
		}
		value = data;
		return true;
	}

	private static bool WriteByteCore(ulong slot, int address, byte value)
	{
		if (!SelectSlot(slot))
		{
			return false;
		}
		if (!EcWriteIndex(SubRegAddressHigh, (byte)((address >> 8) & 0xFF)))
		{
			return false;
		}
		if (!EcWriteIndex(SubRegAddressLow, (byte)(address & 0xFF)))
		{
			return false;
		}
		return EcWriteIndex(SubRegData, value);
	}

	private static bool EcWriteIndex(byte indexRegister, byte value)
	{
		ushort indexPort = IndexPortFor(_lastSlotUsed);
		ushort dataPort = DataPortFor(_lastSlotUsed);
		return PioOutb(indexPort, EcCmdSetIndex, "命令 0x2E（设置索引）")
			&& PioOutb(dataPort, indexRegister, "索引寄存器 0x" + indexRegister.ToString("X2"))
			&& PioOutb(indexPort, EcCmdAccessData, "命令 0x2F（访问数据）")
			&& PioOutb(dataPort, value, "写入数据");
	}

	private static bool EcReadIndex(byte indexRegister, out byte value)
	{
		value = 0;
		ushort indexPort = IndexPortFor(_lastSlotUsed);
		ushort dataPort = DataPortFor(_lastSlotUsed);
		if (!PioOutb(indexPort, EcCmdSetIndex, "命令 0x2E（设置索引）")
			|| !PioOutb(dataPort, indexRegister, "索引寄存器 0x" + indexRegister.ToString("X2"))
			|| !PioOutb(indexPort, EcCmdAccessData, "命令 0x2F（访问数据）"))
		{
			return false;
		}
		return PioInb(dataPort, out value);
	}

	private static bool PioOutb(ushort port, byte value, string what)
	{
		try
		{
			bool ok = _pawn.Execute("ioctl_pio_outb", new ulong[2] { port, value }, null);
			LastIoctlOk = ok;
			LastIoctlError = ok ? 0 : _pawn.LastError;
			Trace("pio_outb", port, value, null, ok, LastIoctlError, what);
			if (!ok)
			{
				ReportSoftFailure("ioctl_pio_outb(0x" + port.ToString("X2") + ",0x" + value.ToString("X2") + " · " + what
					+ ") 失败（PawnIO 不可用，Win32=" + LastIoctlError + "）");
				return false;
			}
			_ioCount++;
			return true;
		}
		catch (Exception ex)
		{
			Trace("pio_outb", port, value, null, false, -1, "异常：" + ex.GetType().Name);
			Poison("PIO 写 0x" + port.ToString("X2") + " 抛异常：" + ex.GetType().Name);
			return false;
		}
	}

	/// <summary>实验：直接读任意端口（受 LpcIO 模块白名单限制；失败返回 false 并给原因）。</summary>
	internal static bool TryRawPortRead(ushort port, out byte value, out string note)
	{
		value = 0;
		note = "";
		lock (Gate)
		{
			if (_poisoned)
			{
				note = "通道已中毒：" + _poisonReason;
				return false;
			}
			if (!EnsureModule())
			{
				note = "模块未装载：" + _loadFailure;
				return false;
			}
			if (!TryEnterMutex(out Mutex mutex, out bool held))
			{
				note = "无法获取互斥体";
				return false;
			}
			try
			{
				bool ok = PioInb(port, out byte v);
				value = v;
				note = ok ? "成功" : ("被拒（Win32=" + LastIoctlError + "）");
				return ok;
			}
			catch (Exception ex)
			{
				note = "异常：" + ex.GetType().Name;
				return false;
			}
			finally
			{
				ReleaseMutex(mutex, held);
			}
		}
	}

	/// <summary>实验：直接写任意端口（受 LpcIO 模块白名单限制；失败返回 false 并给原因）。</summary>
	internal static bool TryRawPortWrite(ushort port, byte value, out string note)
	{
		note = "";
		lock (Gate)
		{
			if (_poisoned)
			{
				note = "通道已中毒：" + _poisonReason;
				return false;
			}
			if (!EnsureModule())
			{
				note = "模块未装载：" + _loadFailure;
				return false;
			}
			if (!TryEnterMutex(out Mutex mutex, out bool held))
			{
				note = "无法获取互斥体";
				return false;
			}
			try
			{
				bool ok = PioOutb(port, value, "原始端口写");
				note = ok ? "成功" : ("被拒（Win32=" + LastIoctlError + "）");
				return ok;
			}
			catch (Exception ex)
			{
				note = "异常：" + ex.GetType().Name;
				return false;
			}
			finally
			{
				ReleaseMutex(mutex, held);
			}
		}
	}

	private static bool PioInb(ushort port, out byte value)
	{
		value = 0;
		try
		{
			ulong[] output = new ulong[1];
			bool ok = _pawn.Execute("ioctl_pio_inb", new ulong[1] { port }, output);
			LastIoctlOk = ok;
			LastIoctlError = ok ? 0 : _pawn.LastError;
			byte read = ok ? (byte)(output[0] & 0xFF) : (byte)0;
			Trace("pio_inb", port, null, ok ? (int?)read : null, ok, LastIoctlError, "读回");
			if (!ok)
			{
				ReportSoftFailure("ioctl_pio_inb(0x" + port.ToString("X2") + ") 失败（PawnIO 不可用，Win32=" + LastIoctlError + "）");
				return false;
			}
			_ioCount++;
			value = read;
			return true;
		}
		catch (Exception ex)
		{
			Trace("pio_inb", port, null, null, false, -1, "异常：" + ex.GetType().Name);
			Poison("PIO 读 0x" + port.ToString("X2") + " 抛异常：" + ex.GetType().Name);
			return false;
		}
	}

	private static void Trace(string ioctl, ushort port, byte? writeValue, int? readValue, bool ok, int win32, string what)
	{
		if (!_ioTraceEnabled)
		{
			return;
		}
		_ioTrace.Append(ioctl).Append("(0x").Append(port.ToString("X2")).Append(", ");
		if (writeValue.HasValue)
		{
			_ioTrace.Append("0x").Append(writeValue.Value.ToString("X2"));
		}
		else
		{
			_ioTrace.Append('—');
		}
		_ioTrace.Append(")");
		if (readValue.HasValue)
		{
			_ioTrace.Append(" ⇒ 读回=0x").Append(readValue.Value.ToString("X2"));
		}
		_ioTrace.Append(" · ioctl_rc=").Append(ok ? "0(OK)" : "FAIL(Win32=" + win32 + ")");
		_ioTrace.Append(" · ").Append(what).Append('\n');
	}

	private static bool SelectSlot(ulong slot)
	{
		try
		{
			if (!_pawn.Execute("ioctl_select_slot", new ulong[1] { slot }, null))
			{
				ReportSoftFailure("选择 LPC 槽位 " + slot + " 失败（ioctl_select_slot）");
				return false;
			}
			_lastSlotUsed = slot;
			return true;
		}
		catch (Exception ex)
		{
			Poison("ioctl_select_slot 抛异常：" + ex.GetType().Name);
			return false;
		}
	}

	/// <summary>写 SuperIO 子寄存器（<b>仅用于寻址窗口</b>；受子寄存器白名单约束）。</summary>
	private static bool SuperIoOutb(byte reg, byte val, string what)
	{
		if (!IsSubRegAllowed(reg))
		{
			Poison("子寄存器 0x" + reg.ToString("X2") + " 不在白名单（只允许 0x10/0x11/0x12）");
			return false;
		}
		try
		{
			if (!_pawn.Execute("ioctl_superio_outb", new ulong[2] { reg, val }, null))
			{
				ReportSoftFailure("SuperIO 写子寄存器 0x" + reg.ToString("X2") + "（" + what + "）失败");
				return false;
			}
			_ioCount++;
			return true;
		}
		catch (Exception ex)
		{
			Poison("SuperIO 写 0x" + reg.ToString("X2") + " 抛异常：" + ex.GetType().Name);
			return false;
		}
	}

	/// <summary>读 SuperIO 子寄存器（受子寄存器白名单约束）。</summary>
	private static bool SuperIoInb(byte reg, out byte val)
	{
		val = 0;
		if (!IsSubRegAllowed(reg))
		{
			Poison("子寄存器 0x" + reg.ToString("X2") + " 不在白名单（只允许 0x10/0x11/0x12）");
			return false;
		}
		try
		{
			ulong[] output = new ulong[1];
			if (!_pawn.Execute("ioctl_superio_inb", new ulong[1] { reg }, output))
			{
				ReportSoftFailure("SuperIO 读子寄存器 0x" + reg.ToString("X2") + " 失败");
				return false;
			}
			_ioCount++;
			val = (byte)(output[0] & 0xFF);
			return true;
		}
		catch (Exception ex)
		{
			Poison("SuperIO 读 0x" + reg.ToString("X2") + " 抛异常：" + ex.GetType().Name);
			return false;
		}
	}

	/// <summary>子寄存器白名单（C# 侧的第二道校验；模块本身只按槽位放行端口）。</summary>
	private static bool IsSubRegAllowed(byte reg)
	{
		return reg == SubRegAddressHigh || reg == SubRegAddressLow || reg == SubRegData;
	}

	// ── 模块惰性装载 ──

	private static bool EnsureModule()
	{
		if (_pawn != null && _pawn.IsModuleLoaded)
		{
			return true;
		}
		if (_loadAttempted)
		{
			return false;
		}
		_loadAttempted = true;
		PawnIOWrapper pawn = null;
		try
		{
			pawn = new PawnIOWrapper();
			PawnIOWrapper.ConnectResult connect = pawn.Connect();
			if (connect != PawnIOWrapper.ConnectResult.OK)
			{
				_loadFailure = connect switch
				{
					PawnIOWrapper.ConnectResult.NotInstalled => "PawnIO 驱动未安装（Win32 error 2/3）",
					PawnIOWrapper.ConnectResult.AccessDenied => "PawnIO 设备拒绝访问（Win32 error 5，需管理员）",
					_ => "PawnIO 连接失败：" + connect,
				};
				pawn.Dispose();
				return false;
			}
			byte[] blob = LoadModuleFile();
			if (blob == null || blob.Length == 0)
			{
				_loadFailure = @"PawnIO 模块文件缺失、为空或无法读取（PawnIO\" + ModuleFileName + "）";
				pawn.Dispose();
				return false;
			}
			if (!pawn.LoadModule(blob))
			{
				_loadFailure = "LpcIO 模块装载被拒（LoadModule 返回 false）";
				pawn.Dispose();
				return false;
			}
			_pawn = pawn;
			return true;
		}
		catch (Exception ex)
		{
			_loadFailure = "装载抛异常：" + ex.GetType().Name;
			try
			{
				pawn?.Dispose();
			}
			catch (Exception)
			{
			}
			return false;
		}
	}

	private static byte[] LoadModuleFile()
	{
		using Stream? stream = PawnIOModuleLoader.Open(ModuleFileName);
		if (stream == null)
		{
			return null;
		}
		using MemoryStream memoryStream = new MemoryStream();
		stream.CopyTo(memoryStream);
		return memoryStream.ToArray();
	}

	// ── 互斥体（best-effort：拿不到也继续，但记录）──

	private static bool TryEnterMutex(out Mutex mutex, out bool held)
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

	private static void ReleaseMutex(Mutex mutex, bool held)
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

	// ── 失败分级 ──

	/// <summary>
	/// 收尾一次读事务：成功则清零；<b>软失败</b>只累计计数（达上限才升级为全局中毒）；
	/// <b>硬失败</b>（白名单违规 / 异常）已直接中毒 ⇒ 此处不再计数。与 <see cref="EcPortIo"/> 同构。
	/// </summary>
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

	private static void ReportSoftFailure(string what)
	{
		_pendingSoftFailure = what;
	}

	private static void Poison(string reason)
	{
		if (!_poisoned)
		{
			_poisoned = true;
			_poisonReason = reason;
		}
	}
}
