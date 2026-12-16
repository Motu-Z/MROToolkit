using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using PawnIO;

namespace MROToolkit.Hardware;

/// <summary>星耀 14（P916F）的 PMC2 电池限充读写。诊断可另从 ACPI-EC 读取阈值。</summary>
internal static partial class XingyaoPmc2
{
	private const string ModuleFileName = "MROToolkit.XingyaoPmc2.bin";
	private const string MutexName = @"Global\Access_ISABUS.HTP.Method";

	private const short DataPort = 0x68;
	private const short StatusPort = 0x6C;
	private const byte OutputBufferFull = 0x01;
	private const byte InputBufferFull = 0x02;
	private const int TimeoutMs = 250;

	private const byte CmdReadState = 0x12;

	private const byte CmdReadT1 = 0x13;

	private const byte CmdReadT2 = 0x14;

	private const byte CommandFamily = 0xF1;

	private delegate bool ChargeRead(byte command, out byte value, out string detail);
	private delegate bool ChargeWrite(byte command, byte value, out string detail);
	private delegate bool Transaction(ChargeRead read, ChargeWrite write, out string detail);
	private delegate bool LockedOperation(out string detail);

	/// <summary>星耀 14 平台只认 P916F 板号；单独出现“星耀/XINGYAO”不作为判据，避免把其它星耀模具当成 14。</summary>
	internal static bool IsXingyaoPlatform()
	{
		try
		{
			BoardWhitelist.BoardProductEvidence evidence = BoardWhitelist.GetBoardProductEvidence();
			string board = ((evidence.Product ?? string.Empty) + " " + (evidence.RegBaseBoard ?? string.Empty) + " " + (evidence.WmiBaseBoard ?? string.Empty)).Trim();
			if (board.IndexOf("P916F", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				return true;
			}
		}
		catch
		{
		}
		return false;
	}

	/// <summary>诊断包用：只读输出平台识别、驱动可用性、PMC2 限充状态（enabled/T1/T2）与参考语义。</summary>
	internal static string Describe()
	{
		StringBuilder sb = new StringBuilder();
		sb.AppendLine("[星耀 P916F PMC2 电池限充（只读）]");
		try
		{
			sb.AppendLine("平台识别：" + (IsXingyaoPlatform() ? "命中（板号含 P916F）" : "未命中（本机不是星耀 P916F，跳过）"));
			if (!IsXingyaoPlatform())
			{
				return sb.ToString();
			}
			TryReadChargeLimit(out _, out _, out _, out string detail, out _);
			sb.AppendLine(detail);
			if (TryReadXramValues(out byte enabled, out byte t1, out byte t2, out string xramDetail))
			{
				sb.AppendLine($"ACPI-EC 诊断读数：enabled={enabled} · T1={t1}% · T2={t2}%");
			}
			else
			{
				sb.AppendLine("ACPI-EC 诊断读取失败：" + xramDetail);
			}
		}
		catch (Exception ex)
		{
			sb.AppendLine("PMC2 只读探针异常（已忽略）：" + ex.GetType().Name + " " + ex.Message);
		}
		sb.AppendLine();
		return sb.ToString();
	}

	/// <summary>只读探针：单独测试 ACPI-EC XRAM 限充读数，不触碰 PMC2 命令端口。</summary>
	internal static string DescribeAcpiXramProbe()
	{
		StringBuilder sb = new StringBuilder();
		sb.AppendLine("[星耀 P916F ACPI-EC 限充只读探针]");
		if (!IsXingyaoPlatform())
		{
			sb.AppendLine("平台未命中 P916F；未发送 EC I/O。");
			return sb.ToString();
		}
		sb.AppendLine("通道：PawnIO LpcACPIEC · 0x62/0x66 · 厂商 XRAM 读取命令 0x92。");
		sb.AppendLine("范围：XRAM[0x0D01]、[0x0D13]、[0x0D14]；只读，不扫描、不写入。");
		if (TryReadXramValues(out byte enabled, out byte t1, out byte t2, out string detail))
		{
			sb.AppendLine($"结果：enabled={enabled} · T1={t1}% · T2={t2}%");
		}
		else
		{
			sb.AppendLine("结果：读取失败 · " + detail);
		}
		sb.AppendLine("通道状态：" + EcPortIo.DescribeChannel());
		return sb.ToString();
	}

	/// <summary>只读：经 PawnIO ACPI-EC（0x62/0x66 + 命令 0x92 双字节地址）读星耀限充状态/阈值。</summary>
	private static bool TryReadXramValues(out byte enabled, out byte t1, out byte t2, out string detail)
	{
		enabled = 0;
		t1 = 0;
		t2 = 0;
		try
		{
			if (!EcPortIo.TryReadByte(0x0D01, out int state) || state < 0)
			{
				detail = "读 XRAM[0x0D01] 失败（PawnIO/EC 通道不可用）";
				return false;
			}
			enabled = (byte)((state >> 4) & 1);
			if (!EcPortIo.TryReadByte(0x0D13, out int rawT1) || rawT1 < 0 || rawT1 > 100)
			{
				detail = "读 XRAM[0x0D13] 失败或越界（raw=" + rawT1 + "）";
				return false;
			}
			if (!EcPortIo.TryReadByte(0x0D14, out int rawT2) || rawT2 < 0 || rawT2 > 100)
			{
				detail = "读 XRAM[0x0D14] 失败或越界（raw=" + rawT2 + "）";
				return false;
			}
			t1 = (byte)rawT1;
			t2 = (byte)rawT2;
			detail = "ok";
			return true;
		}
		catch (Exception ex)
		{
			detail = ex.GetType().Name + " " + ex.Message;
			return false;
		}
	}

	internal static bool TryReadChargeLimit(out bool enabled, out int t1, out int t2, out string detail, out bool usedInpOut,
		bool downloadIfMissing = false)
	{
		bool state = false;
		int low = 0, high = 0;
		bool ok = Run((ChargeRead read, ChargeWrite _, out string note) => TryRead(read, out state, out low, out high, out note),
			downloadIfMissing, out detail, out usedInpOut);
		enabled = state;
		t1 = low;
		t2 = high;
		return ok;
	}

	internal static bool TryApplyChargeLimit(bool enabled, int t1, int t2, out string detail, out bool usedInpOut)
	{
		if (Helpers.OfficialConsoleIsolation.EcReadOnly)
		{
			usedInpOut = false;
			detail = "官方控制台未接管，当前只读";
			return false;
		}
		if (enabled && (t1 < 0 || t2 > 100 || t1 > t2))
		{
			usedInpOut = false;
			detail = "限充阈值必须满足 0 ≤ T1 ≤ T2 ≤ 100";
			return false;
		}
		return Run((ChargeRead read, ChargeWrite write, out string note) => Apply(read, write, enabled, t1, t2, out note), true, out detail, out usedInpOut);
	}

	private static bool Apply(ChargeRead read, ChargeWrite write, bool enabled, int t1, int t2, out string detail)
	{
		if (enabled && (!write(0xF2, (byte)t1, out detail) || !write(0xF3, (byte)t2, out detail)))
			return false;
		if (!write(CommandFamily, enabled ? (byte)0x11 : (byte)0x10, out detail))
			return false;
		Thread.Sleep(80);
		if (!TryRead(read, out bool actual, out int low, out int high, out detail))
		{
			detail = "PMC2 写后无法确认：" + detail;
			return false;
		}
		if (actual != enabled || (enabled && (low != t1 || high != t2)))
		{
			detail = "PMC2 回读与请求不符：" + detail;
			return false;
		}
		return true;
	}

	private static bool TryRead(ChargeRead read, out bool enabled, out int t1, out int t2, out string detail)
	{
		enabled = false;
		t1 = t2 = 0;
		if (!read(CmdReadState, out byte state, out detail)
			|| !read(CmdReadT1, out byte low, out detail)
			|| !read(CmdReadT2, out byte high, out detail))
			return false;
		if (state > 1 || low > 100 || high > 100)
		{
			detail = $"PMC2 读数无效：state={state} T1={low} T2={high}";
			return false;
		}
		enabled = state == 1;
		t1 = low;
		t2 = high;
		detail = $"PMC2 限充 enabled={enabled} T1={t1}% T2={t2}%";
		return true;
	}

	private static bool Get(XingyaoInpOut driver, byte command, byte subcommand, out byte value, out string detail)
	{
		value = 0;
		if (Send(driver, command, subcommand, out detail) && ReadReply(driver, out value, out detail))
			return true;
		detail = $"PMC2 读取 {command:X2} {subcommand:X2} 失败 · {detail}";
		return false;
	}

	private static bool SetThreshold(XingyaoInpOut driver, byte command, byte value, out string detail)
	{
		if (!Send(driver, command, value, out detail) || !ReadReply(driver, out byte reply, out detail))
		{
			detail = $"PMC2 写入 {command:X2} {value:X2} 失败 · {detail}";
			return false;
		}
		if (reply == value)
			return true;
		detail = $"PMC2 写入 {command:X2} {value:X2} 回包不符 · 实际 {reply:X2}";
		return false;
	}

	private static bool Send(XingyaoInpOut driver, byte command, byte value, out string detail)
	{
		if (!WaitStatus(driver, InputBufferFull, 0, out byte status, out detail))
			return false;
		if ((status & OutputBufferFull) != 0)
		{
			detail = "PMC2 有未读取的数据，本次命令未发送";
			return false;
		}
		driver.Write(StatusPort, command);
		if (!WaitStatus(driver, InputBufferFull, 0, out _, out detail))
			return false;
		driver.Write(DataPort, value);
		return WaitStatus(driver, InputBufferFull, 0, out _, out detail);
	}

	private static bool ReadReply(XingyaoInpOut driver, out byte value, out string detail)
	{
		value = 0;
		if (!WaitStatus(driver, OutputBufferFull, OutputBufferFull, out _, out detail))
			return false;
		value = driver.Read(DataPort);
		return true;
	}

	private static bool WaitStatus(XingyaoInpOut driver, byte mask, byte expected, out byte status, out string detail)
	{
		status = 0;
		var timer = Stopwatch.StartNew();
		while (timer.ElapsedMilliseconds < TimeoutMs)
		{
			status = driver.Read(StatusPort);
			if (status == 0xFF)
			{
				detail = "PMC2 通道未就绪";
				return false;
			}
			if ((status & mask) == expected)
			{
				detail = "";
				return true;
			}
			Thread.Sleep(1);
		}
		detail = mask == InputBufferFull ? "等待 PMC2 输入缓冲区清空超时" : "等待 PMC2 回包超时";
		return false;
	}

	private static bool Run(Transaction transaction, bool downloadIfMissing, out string detail, out bool usedInpOut)
	{
		usedInpOut = false;
		if (!IsXingyaoPlatform())
		{
			detail = "此通道仅用于星耀 14 P916F";
			return false;
		}
		try
		{
			using PawnIOWrapper? pawn = TryOpenPawnIo(out string pawnDetail);
			if (pawn != null)
			{
				bool success = WithPmcLock((out string note) => transaction(
					(byte subcommand, out byte value, out string readDetail) => ReadPawnCharge(pawn, subcommand, out value, out readDetail),
					(byte command, byte value, out string writeDetail) => ExecutePawn(pawn, "ioctl_charge_set",
						new ulong[] { command, value }, null, out writeDetail), out note), out detail);
				detail = "PawnIO · " + detail;
				return success;
			}
			usedInpOut = true;
			Logger.WriteLineIfChanged("xingyao-charge-inpout", "[xingyao-pmc2] 回退至 InpOutx64：" + pawnDetail);
			return RunInpOut(transaction, downloadIfMissing, out detail);
		}
		catch (Exception ex)
		{
			detail = "星耀限充通道失败：" + ex.GetType().Name + " · " + ex.Message;
			return false;
		}
	}

	private static bool RunInpOut(Transaction transaction, bool downloadIfMissing, out string detail)
	{
		try
		{
			XingyaoInpOut driver = XingyaoInpOut.GetOrLoad(downloadIfMissing);
			bool success = WithPmcLock((out string note) => transaction(
				(byte subcommand, out byte value, out string readDetail) => Get(driver, CommandFamily, subcommand, out value, out readDetail),
				(byte command, byte value, out string writeDetail) => command == CommandFamily
					? Send(driver, command, value, out writeDetail)
					: SetThreshold(driver, command, value, out writeDetail), out note), out detail);
			detail = "InpOutx64 · " + detail;
			return success;
		}
		catch (Exception ex)
		{
			detail = "InpOutx64 · " + ex.Message;
			return false;
		}
	}

	private static PawnIOWrapper? TryOpenPawnIo(out string detail)
	{
		using Stream? module = PawnIOModuleLoader.Open(ModuleFileName);
		if (module == null)
		{
			detail = "缺少 PawnIO 星耀模块";
			return null;
		}
		using var buffer = new MemoryStream();
		module.CopyTo(buffer);
		var pawn = new PawnIOWrapper();
		bool loaded = false;
		try
		{
			PawnIOWrapper.ConnectResult connection = pawn.Connect();
			loaded = connection == PawnIOWrapper.ConnectResult.OK && pawn.LoadModule(buffer.ToArray());
			detail = loaded ? "" : $"PawnIO 模块未就绪 · {connection} · Win32={pawn.LastError}";
			return loaded ? pawn : null;
		}
		finally
		{
			if (!loaded)
				pawn.Dispose();
		}
	}

	private static bool ReadPawnCharge(PawnIOWrapper pawn, byte subcommand, out byte value, out string detail)
	{
		ulong[] response = new ulong[1];
		value = 0;
		if (!ExecutePawn(pawn, "ioctl_charge_get", new ulong[] { subcommand }, response, out detail))
			return false;
		if (response[0] > byte.MaxValue)
		{
			detail = "PawnIO 限充回包超出字节范围";
			return false;
		}
		value = (byte)response[0];
		return true;
	}

	private static bool ExecutePawn(PawnIOWrapper pawn, string function, ulong[]? input, ulong[]? output, out string detail)
	{
		bool ok = pawn.Execute(function, input, output);
		detail = ok ? "" : $"{function} 失败 · Win32={pawn.LastError}";
		return ok;
	}

	private static bool WithPmcLock(LockedOperation operation, out string detail)
	{
		try
		{
			using Mutex mutex = new Mutex(false, MutexName);
			bool held = false;
			try
			{
				try { held = mutex.WaitOne(500); }
				catch (AbandonedMutexException)
				{
					held = true;
					detail = "上一次 PMC2 事务异常退出，本次未执行";
					return false;
				}
				if (held)
					return operation(out detail);
				detail = "PMC2 通道忙，本次未执行";
				return false;
			}
			finally { if (held) mutex.ReleaseMutex(); }
		}
		catch (Exception ex)
		{
			detail = "PMC2 通道失败：" + ex.GetType().Name + " · " + ex.Message;
			return false;
		}
	}
}
