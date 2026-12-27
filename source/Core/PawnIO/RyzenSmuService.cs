// ==============================================================================================
// MROToolkit — AMD SMU / PawnIO service layer.
//
// SMU command tables and mailbox maps are derived from:
//   - seerge/g-helper (app/Pawn/RyzenSmu.cs), GPL-3.0
//   - irusanov/ZenStates-Core, GPL-3.0
//   - FlyGoat/RyzenAdj (lib/api.c), LGPL-3.0
//   - irusanov/SMUDebugTool and JamesCJ60/Universal-x86-Tuning-Utility, GPL-3.0
//
// See THIRD-PARTY-NOTICES.md and LICENSES/ for source links and license texts.
// PawnIO.Modules RyzenSMU.bin is LGPL-2.1-or-later.
// ==============================================================================================
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace PawnIO;

public sealed class RyzenSmuService : IDisposable
{
	private const int MAILBOX_TIMEOUT_MS = 200;

	private readonly PawnIOWrapper _io = new PawnIOWrapper();

	// SMU 访问通过委托执行，便于在不加载 PawnIO 驱动的情况下测试命令表。
	private readonly Func<string, ulong[]?, ulong[]?, bool> _execute;

	private bool _init;

	private bool _disposed;

	private CpuCodeName _cpu;

	private uint _smuVer;

	private readonly Mutex _smuMutex = new Mutex(initiallyOwned: false, "Global\\Access_PCI");

	public bool IsInitialized => _init;

	public CpuCodeName CpuCodeName => _cpu;

	public uint SmuVersion => _smuVer;

	public CpuFamily Family => GetFamily(_cpu);

	public RyzenSmuService()
	{
		_execute = _io.Execute;
	}

	internal RyzenSmuService(CpuCodeName cpu, Func<string, ulong[]?, ulong[]?, bool> execute)
	{
		_execute = execute;
		_cpu = cpu;
		_smuVer = 1u;
		_init = GetFamily(cpu) != CpuFamily.Unknown;
	}

	public bool Initialize(byte[] moduleData)
	{
		if (_init)
		{
			return true;
		}
		if (_io.Connect() != PawnIOWrapper.ConnectResult.OK || !_io.LoadModule(moduleData))
		{
			return false;
		}
		_init = GetCodeName(out _cpu) && Family != CpuFamily.Unknown && GetSmuVersion(out _smuVer) && _smuVer != 0;
		return _init;
	}

	public static bool IsPawnInstalled()
	{
		using PawnIOWrapper pawnIOWrapper = new PawnIOWrapper();
		return pawnIOWrapper.Connect() != PawnIOWrapper.ConnectResult.NotInstalled;
	}

	public bool Initialize(Assembly assembly)
	{
		using Stream? stream = MROToolkit.Hardware.PawnIOModuleLoader.Open("MROToolkit.RyzenSMU.bin")
			?? throw new InvalidOperationException("RyzenSMU.bin not found. 请确认安装目录 PawnIO\\MROToolkit.RyzenSMU.bin 存在。");
		using MemoryStream memoryStream = new MemoryStream();
		stream.CopyTo(memoryStream);
		return Initialize(memoryStream.ToArray());
	}

	public bool SetAllLimits(int stapmW, int fastW, int slowW)
	{
		return (SetStapm(stapmW) == SmuStatus.OK) & (SetFast(fastW) == SmuStatus.OK) & (SetSlow(slowW) == SmuStatus.OK);
	}

	public void SetAllLimits(int stapmW, int fastW, int slowW, out SmuStatus stapm, out SmuStatus fast, out SmuStatus slow)
	{
		stapm = SetStapm(stapmW);
		fast = SetFast(fastW);
		slow = SetSlow(slowW);
	}
	// 用途：30 系上 PM 表读取失败时，只下发实际修改过的那一项
	public SmuStatus SetStapmLimit(int watts)
	{
		return SetStapm(watts);
	}

	/// <summary>单项：fast limit（= 30 系自定义模式的 PL2 判据，单位 W）。</summary>
	public SmuStatus SetFastLimit(int watts)
	{
		return SetFast(watts);
	}

	/// <summary>单项：slow limit（= 30 系自定义模式的 PL1 判据，单位 W）。</summary>
	public SmuStatus SetSlowLimit(int watts)
	{
		return SetSlow(watts);
	}

	/// <summary>持续电流上限（TDC VDD，单位 A）。</summary>
	public SmuStatus SetTdcLimit(int amps)
	{
		return SetTdc(amps);
	}

	/// <summary>峰值电流上限（EDC VDD，单位 A）。</summary>
	public SmuStatus SetEdcLimit(int amps)
	{
		return SetEdc(amps);
	}

	public SmuStatus SetCoAll(int value)
	{
        uint arg = EncodeCurve(value, _cpu);
		(bool, uint)? tuple = CurveCommand(_cpu);
		if (tuple.HasValue)
		{
			if (!tuple.Value.Item1)
			{
				return SendMp1(tuple.Value.Item2, arg);
			}
			return SendPsmu(tuple.Value.Item2, arg);
		}
		return SmuStatus.UnknownCmd;
	}

	// ==========================================================================================
	// 每核 Curve Optimizer 写入。
	//
	// MP1 0x35 使用 16 位有符号 margin，打包方式为：
	//   arg0 = (ccd << 28) | ((core % 8) << 20) | (margin & 0xFFFF)
	// 未提供 APOB 拓扑时，默认每个 CCD 有 8 个核心。
	// 其它代号使用 CurvePerCoreCommand 中对应的命令；未登记的代号返回 UnknownCmd，不发送命令。
	// ==========================================================================================
	public SmuStatus SetCoPerCore(int coreIndex, int margin)
	{
		if (coreIndex < 0)
		{
			throw new ArgumentOutOfRangeException("coreIndex");
		}
		// 与 EncodeCurve 同一区间：区间按当前设备代号解析（Zen3 及更早只有 -30..0）。
        (int coMin, int coMax) = MROToolkit.Hardware.CpuCoRange.ForCode(_cpu);
        if (!MROToolkit.Hardware.CpuCoRange.IsValid(margin, coMin, coMax))
		{
			throw new ArgumentOutOfRangeException("margin");
		}
		(bool, uint)? tuple = CurvePerCoreCommand(_cpu);
		if (!tuple.HasValue)
		{
			// 未获批准的代号：不猜命令、不发命令。
			return SmuStatus.UnknownCmd;
		}
		uint arg = EncodePerCoreCurveArg(coreIndex, margin);
		return tuple.Value.Item1 ? SendPsmu(tuple.Value.Item2, arg) : SendMp1(tuple.Value.Item2, arg);
	}

	// ==========================================================================================
	// SMU command tables are derived from g-helper, ZenStates-Core, RyzenAdj, and UXTU.
	// See THIRD-PARTY-NOTICES.md for source links, attribution, and license details.
	// ==========================================================================================
	// 按 CPU 代号查询 SMU 命令表。未知代号返回 null，不猜测邮箱命令。
	internal static (bool Psmu, uint Command)? CurveCommand(CpuCodeName cpu)
	{
		switch (cpu)
		{
		case CpuCodeName.Renoir:
		case CpuCodeName.Cezanne:
		case CpuCodeName.Lucienne:
			return (false, 85u);
		case CpuCodeName.Rembrandt:
		case CpuCodeName.Vangogh:
		case CpuCodeName.Phoenix:
		case CpuCodeName.Phoenix2:
		case CpuCodeName.HawkPoint:
		case CpuCodeName.StrixPoint:
		case CpuCodeName.StrixHalo:
		case CpuCodeName.KrackanPoint:
			return (false, 76u);
		case CpuCodeName.Raphael:
		case CpuCodeName.GraniteRidge:
		case CpuCodeName.DragonRange:
			return (true, 7u);
		case CpuCodeName.Vermeer:
			return (true, 11u);
		default:
			return null;
		}
	}

	// ==========================================================================================
	// 每核 Curve Optimizer 命令表。
	//
	// 有对应 SMU 命令的代号允许写入；未登记的代号返回 null，不发送命令。
	// MP1：Renoir/Cezanne/Lucienne 0x54，移动平台/Strix 0x4B，Matisse 0x34，Vermeer 0x35。
	// Raphael/GraniteRidge/DragonRange 使用 PSMU 0x06。
	// Matisse 支持每核写，但没有已验证的每核回读命令。
	// ==========================================================================================

	internal static (bool Psmu, uint Command)? CurvePerCoreCommand(CpuCodeName cpu)
	{
		switch (cpu)
		{
		case CpuCodeName.Cezanne:
		case CpuCodeName.Lucienne:
		case CpuCodeName.Renoir:
			return (false, 84u);
		case CpuCodeName.Vangogh:
		case CpuCodeName.Rembrandt:
		case CpuCodeName.Mendocino:
		case CpuCodeName.Phoenix:
		case CpuCodeName.Phoenix2:
		case CpuCodeName.HawkPoint:
		case CpuCodeName.StrixPoint:
		case CpuCodeName.StrixHalo:
		case CpuCodeName.KrackanPoint:
			return (false, 75u);
		case CpuCodeName.Raphael:
		case CpuCodeName.GraniteRidge:
		case CpuCodeName.DragonRange:
			return (true, 6u);
		case CpuCodeName.Matisse:
			return (false, 52u);
		case CpuCodeName.Vermeer:
			return (false, 53u);
		default:
			return null;
		}
	}

	// 该代号在 SMU 参考里有没有每核写命令（= UI 能不能给每核输入框 / 重置按钮）。
	//  只看"命令在不在"，不代表该命令已被实测（Vermeer 之外都只有 SMU 参考依据）。
	internal static bool SupportsPerCoreCurve(CpuCodeName cpu)
	{
		return CurvePerCoreCommand(cpu).HasValue;
	}

	// 该代号有没有每核读命令（= 每核写之后能不能回读校验）。这是安全网的前提：
	//   * 有读命令 -> ApplyPerCore 走"写前基线 + 写 + 逐核回读 + 不一致则按写前基线全量回写"；
	//   * 没有读命令（Matisse）-> 仍允许写入，但 ApplyPerCore 返回 `Verified: false`，不声称已校验。
	internal static bool SupportsPerCoreReadback(CpuCodeName cpu)
	{
		return CurveReadCommand(cpu).HasValue;
	}

	// 每核写的 arg0 打包：(ccd << 28) | ((core % 8) << 20) | (margin & 0xFFFF)。
	// 16 位二补码 margin 是关键：-5 -> 0x0000FFFB（不是 EncodeCurve 的 0x000FFFFB）。
	internal static uint EncodePerCoreCurveArg(int coreIndex, int margin)
	{
		int localCore = coreIndex % 8;
		int ccd = coreIndex / 8;
		return (uint)((ccd << 28) | (localCore << 20) | (margin & 0xFFFF));
	}

	// ==========================================================================================
	// Curve Optimizer 只读回读命令表。
	//
	// Phoenix/Phoenix2/HawkPoint 0xE1；Cezanne 0xC3；Rembrandt/Mendocino 0x2F；
	// Strix*/Krackan 0xAF；Raphael/GraniteRidge/DragonRange 0xD5；ShimadaPeak 0xA3；Vermeer 0x7C。
	// 未列出的代号返回 null。KrackanPoint2 没有全核写命令，因此不列入。
	// Matisse 支持每核写但没有已确认的回读，ApplyPerCore 会返回 Verified: false。
	// ==========================================================================================

	internal static uint? CurveReadCommand(CpuCodeName cpu)
	{
		switch (cpu)
		{
		case CpuCodeName.Phoenix:
		case CpuCodeName.Phoenix2:
		case CpuCodeName.HawkPoint:
			return 225u;
		case CpuCodeName.Cezanne:
			return 195u;
		case CpuCodeName.Rembrandt:
		case CpuCodeName.Mendocino:
			return 47u;
		case CpuCodeName.StrixPoint:
		case CpuCodeName.StrixHalo:
		case CpuCodeName.KrackanPoint:
			// KrackanPoint2 故意不列：旧版把 KrackanPoint2 也映射到 APUSettings1_Strix
			// （Hardware\SMU.cs:323，读命令同样是 0xAF），所以"旧版没有它的读命令"这句话
			// 是错的（ vermeer-audit 更正）。真正的原因是程序的 CurveCommand
			// 里没有它的写命令——CO 选项根本不会出现（RuntimeCpuTuning 只在
			// curveCommandPresent 时才看回读），列了只会让"可回读"变成空头支票。仍然不猜。
			return 175u;
		case CpuCodeName.Raphael:
		case CpuCodeName.GraniteRidge:
		case CpuCodeName.DragonRange:
			return 213u;
		case CpuCodeName.ShimadaPeak:
			return 163u;
		case CpuCodeName.Vermeer:
			//  percore-product: 0x7C，台式机实测 CANDIDATE-OK（依据见上方整段注释）。
			// 旧版来源：Zen3Settings 从 Zen2Settings.cs:35 继承的
			// Rsmu.SMU_MSG_GetDldoPsmMargin = 0x7C; // Not sure（同族 RSMU 地址与本文件
			// GetPsmuAddrs(Matisse) 完全一致 = RSMU 就是程序的 PSMU），现已由实测确认。
			return 124u;
		default:
			// Matisse / Chagall / Milan / CastlePeak：故意不列。
			// Matisse 与 Vermeer 共用 Zen2 表的 0x7C，但 Matisse 本身未实测（见上方注释），
			// 依据不足就不写进表。保持 null = 不可回读。
			return null;
		}
	}

	// 该代号家族有没有 CO 回读命令（= UI 能否显示"回读: x CO"还是"不可回读（该平台没有回读命令）"）。
	internal static bool SupportsCurveRead(CpuCodeName cpu)
	{
		return CurveReadCommand(cpu).HasValue;
	}

	internal static (bool Psmu, uint Enable, uint Clock, uint Disable)? ClockCommand(CpuCodeName cpu)
	{
		switch (cpu)
		{
		case CpuCodeName.SummitRidge:
		case CpuCodeName.PinnacleRidge:
			return (false, 35u, 57u, 36u);
		case CpuCodeName.Matisse:
		case CpuCodeName.Vermeer:
			return (false, 36u, 38u, 37u);
		case CpuCodeName.Raphael:
		case CpuCodeName.GraniteRidge:
		case CpuCodeName.DragonRange:
			return (true, 93u, 95u, 94u);
		case CpuCodeName.Renoir:
		case CpuCodeName.Cezanne:
		case CpuCodeName.Lucienne:
			return (false, 47u, 49u, 48u);
		case CpuCodeName.Rembrandt:
		case CpuCodeName.Phoenix:
		case CpuCodeName.Phoenix2:
		case CpuCodeName.HawkPoint:
			return (true, 23u, 25u, 24u);
		default:
			return null;
		}
	}

	internal static bool SupportsClock(CpuCodeName cpu)
	{
		return ClockCommand(cpu).HasValue;
	}

	internal static int MaximumClock(CpuCodeName cpu)
	{
		//  6500 这个上限只属于原实现就已知的 Matisse/Raphael 档代号；
		// 白名单外的代号（Rome/Naples/Genoa/... 家族刚变已知的那些）保留原实现答复 4500，
		// 这样"按代号问上限"的答案与原实现逐字一致（它们本来也走不到 SetOcClock：ClockCommand 为 null）。
		if (!LegacyFamilyCommandsApproved(cpu))
		{
			return 4500;
		}
		CpuFamily family = GetFamily(cpu);
		if (family != CpuFamily.Matisse && family != CpuFamily.Raphael)
		{
			return 4500;
		}
		return 6500;
	}

	public SmuStatus SetOcClock(int mhz)
	{
		if (mhz < 1000 || mhz > MaximumClock(_cpu))
		{
			throw new ArgumentOutOfRangeException("mhz");
		}
		(bool, uint, uint, uint)? tuple = ClockCommand(_cpu);
		if (!tuple.HasValue)
		{
			return SmuStatus.UnknownCmd;
		}
		if (!_init || !AcquirePci())
		{
			return SmuStatus.Failed;
		}
		try
		{
			SmuStatus smuStatus = (tuple.Value.Item1 ? SendPsmu(tuple.Value.Item2, 0u) : SendMp1(tuple.Value.Item2, 0u));
			if (smuStatus != SmuStatus.OK)
			{
				return smuStatus;
			}
			SmuStatus smuStatus2 = (tuple.Value.Item1 ? SendPsmu(tuple.Value.Item3, (uint)mhz) : SendMp1(tuple.Value.Item3, (uint)mhz));
			if (smuStatus2 == SmuStatus.UnknownCmd && Family == CpuFamily.Renoir)
			{
				smuStatus2 = SendPsmu(25u, (uint)mhz);
			}
			if (smuStatus2 != SmuStatus.OK)
			{
				SmuStatus smuStatus3 = DisableOc();
				if (smuStatus3 != SmuStatus.OK)
				{
					throw new InvalidOperationException($"SMU clock rejected: {smuStatus2}; disable OC failed: {smuStatus3}");
				}
			}
			return smuStatus2;
		}
		finally
		{
			_smuMutex.ReleaseMutex();
		}
	}

	public SmuStatus DisableOc()
	{
		(bool, uint, uint, uint)? tuple = ClockCommand(_cpu);
		if (!tuple.HasValue)
		{
			return SmuStatus.UnknownCmd;
		}
		SmuStatus smuStatus = (tuple.Value.Item1 ? SendPsmu(tuple.Value.Item4, 0u) : SendMp1(tuple.Value.Item4, 0u));
		if (smuStatus != SmuStatus.UnknownCmd || Family != CpuFamily.Renoir)
		{
			return smuStatus;
		}
		return SendPsmu(29u, 0u);
	}

	public SmuStatus SetCoGfx(int value)
	{
		//  族驱动写入 -> 先过白名单（名单外：不发命令、返回 Failed）。
		if (!LegacyFamilyCommandsApproved(_cpu))
		{
			return RefuseLegacyFamilyCommand(nameof(SetCoGfx));
		}
        uint arg = EncodeCurve(value, _cpu);
		switch (Family)
		{
		case CpuFamily.Renoir:
			return SendMp1(100u, arg);
		case CpuFamily.Mobile:
		case CpuFamily.StrixHalo:
			return SendPsmu(183u, arg);
		default:
			return SmuStatus.Failed;
		}
	}

	public SmuStatus SetThm(int celsius)
	{
		//  族驱动写入 -> 先过白名单（名单外：不发命令、返回 Failed）。
		if (!LegacyFamilyCommandsApproved(_cpu))
		{
			return RefuseLegacyFamilyCommand(nameof(SetThm));
		}
		switch (Family)
		{
		case CpuFamily.Raven:
			return SendMp1(31u, (uint)celsius);
		case CpuFamily.Renoir:
		case CpuFamily.Mobile:
		case CpuFamily.StrixPoint:
		case CpuFamily.StrixHalo:
			return SendMp1(25u, (uint)celsius);
		case CpuFamily.Matisse:
			return SendMp1(62u, (uint)celsius);
		case CpuFamily.Raphael:
			return SendMp1(63u, (uint)celsius);
		default:
			return SmuStatus.Failed;
		}
	}
	// ⇒ 不下发、返回 SmuStatus.NotSupported（ 不猜命令号）。
	public SmuStatus SetSlowTimeSeconds(int seconds)
	{
		if (!LegacyFamilyCommandsApproved(_cpu))
		{
			return RefuseLegacyFamilyCommand(nameof(SetSlowTimeSeconds));
		}
		return Family switch
		{
			CpuFamily.Raven => SendMp1(0x1Du, (uint)seconds),
			CpuFamily.Renoir => SendMp1(0x17u, (uint)seconds),
			CpuFamily.Mobile => SendMp1(0x17u, (uint)seconds),
			CpuFamily.StrixPoint => SendMp1(0x17u, (uint)seconds),
			CpuFamily.StrixHalo => SendMp1(0x17u, (uint)seconds),
			CpuFamily.Raphael => SendMp1(0x60u, (uint)seconds),
			_ => NotSupportedForFamily(nameof(SetSlowTimeSeconds))
		};
	}

	public SmuStatus SetStapmTimeSeconds(int seconds)
	{
		if (!LegacyFamilyCommandsApproved(_cpu))
		{
			return RefuseLegacyFamilyCommand(nameof(SetStapmTimeSeconds));
		}
		return Family switch
		{
			CpuFamily.Raven => SendMp1(0x1Eu, (uint)seconds),
			CpuFamily.Renoir => SendMp1(0x18u, (uint)seconds),
			CpuFamily.Mobile => SendMp1(0x18u, (uint)seconds),
			CpuFamily.StrixPoint => SendMp1(0x18u, (uint)seconds),
			CpuFamily.StrixHalo => SendMp1(0x18u, (uint)seconds),
			CpuFamily.Raphael => SendMp1(0x4Eu, (uint)seconds),
			_ => NotSupportedForFamily(nameof(SetStapmTimeSeconds))
		};
	}

	public SmuStatus SetTctlTemp(int celsius)
	{
		if (!LegacyFamilyCommandsApproved(_cpu))
		{
			return RefuseLegacyFamilyCommand(nameof(SetTctlTemp));
		}
		return Family switch
		{
			CpuFamily.Raven => SendMp1(0x1Fu, (uint)celsius),
			CpuFamily.Renoir => SendMp1(0x19u, (uint)celsius),
			CpuFamily.Mobile => SendMp1(0x19u, (uint)celsius),
			CpuFamily.StrixPoint => SendMp1(0x19u, (uint)celsius),
			CpuFamily.StrixHalo => SendMp1(0x19u, (uint)celsius),
			CpuFamily.Raphael => SendMp1(0x3Fu, (uint)celsius),
			_ => NotSupportedForFamily(nameof(SetTctlTemp))
		};
	}

	// 家族已知但这三条命令没有已核实的命令号（Zen1 桌面 / Matisse 档）。
	// 与 `RefuseLegacyFamilyCommand` 的区别只在返回值：这里明确回 `NotSupported`（"主动不发"），
	// 而不是 `Failed`（"发了失败"）—— 一个寄存器都没写。
	private SmuStatus NotSupportedForFamily(string operation)
	{
		Logger.WriteLine($"[smu-30] {operation} not supported on {_cpu} (family {Family}): no verified command id in the family table -> no command sent");
		return SmuStatus.NotSupported;
	}

	public bool GetCodeName(out CpuCodeName codeName)
	{
		codeName = CpuCodeName.Undefined;
		ulong[] array = new ulong[1];
		if (_io.Execute("ioctl_get_code_name", null, array))
		{
			codeName = (CpuCodeName)array[0];
			return true;
		}
		return false;
	}

	public bool GetSmuVersion(out uint version)
	{
		version = 0u;
		if (!AcquirePci())
		{
			return false;
		}
		try
		{
			ulong[] array = new ulong[1];
			if (_io.Execute("ioctl_get_smu_version", null, array))
			{
				version = (uint)array[0];
				return true;
			}
			return false;
		}
		finally
		{
			_smuMutex.ReleaseMutex();
		}
	}

	public PowerLimits? GetPowerLimits()
	{
		if (!AcquirePci())
		{
			return null;
		}
		try
		{
			ulong[] array = new ulong[2];
			if (!_io.Execute("ioctl_resolve_pm_table", null, array))
			{
				return null;
			}
			uint num = (uint)array[0];
			_io.Execute("ioctl_update_pm_table", null, null);
			Thread.Sleep(100);
			if (!_io.Execute("ioctl_update_pm_table", null, null))
			{
				return null;
			}
			Thread.Sleep(200);
			ulong[] array2 = new ulong[64];
			if (!_io.Execute("ioctl_read_pm_table", null, array2))
			{
				return null;
			}
			ReadOnlySpan<float> readOnlySpan = MemoryMarshal.Cast<ulong, float>(array2);
			StringBuilder stringBuilder = new StringBuilder();
			StringBuilder stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder3 = stringBuilder2;
			StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(22, 1, stringBuilder2);
			handler.AppendLiteral("PMTable ver=0x");
			handler.AppendFormatted(num, "X6");
			handler.AppendLiteral(" floats:");
			stringBuilder3.Append(ref handler);
			for (int i = 0; i < readOnlySpan.Length; i++)
			{
				stringBuilder2 = stringBuilder;
				StringBuilder stringBuilder4 = stringBuilder2;
				handler = new StringBuilder.AppendInterpolatedStringHandler(4, 2, stringBuilder2);
				handler.AppendLiteral(" [");
				handler.AppendFormatted(i);
				handler.AppendLiteral("]=");
				handler.AppendFormatted(readOnlySpan[i], "G6");
				stringBuilder4.Append(ref handler);
			}
			Logger.WriteLine(stringBuilder.ToString());
			if (readOnlySpan[0] == 0f)
			{
				return null;
			}
			int tctlIndex = GetTctlIndex(num);
			if (tctlIndex < 0 || readOnlySpan.Length <= tctlIndex)
			{
				return null;
			}
			return new PowerLimits(readOnlySpan[0], readOnlySpan[2], readOnlySpan[4], readOnlySpan[tctlIndex], HasApuSlowField(num) ? new float?(readOnlySpan[6]) : ((float?)null));
		}
		finally
		{
			_smuMutex.ReleaseMutex();
		}
	}
	// 所以一字未动；本方法只读一行摘要日志（不打印 512 个 float，避免刷屏）。
	private const int PM_TABLE_SNAPSHOT_QWORDS = 512;

	//  返回 null = 读不到（ 不编默认值）；本工程未开 #nullable ⇒ 故意不写 `?` 注解（避免新增 CS8632 告警）。
	public SmuPowerSnapshot GetPowerSnapshot(bool writeLog = true)
	{
		if (!TryReadPmTable(PM_TABLE_SNAPSHOT_QWORDS, out uint tableVersion, out float[] floats))
		{
			return null;
		}
		if (floats.Length < 7 || floats[0] == 0f)
		{
			// 与 GetPowerLimits 同一判据：首字段为 0 = 表还没刷出来（参考实现：Raven/Picasso 开机首读常见）
			return null;
		}
		int tctlIndex = GetTctlIndex(tableVersion);
		if (tctlIndex < 0 || floats.Length <= tctlIndex)
		{
			return null;
		}
		int timeOffset = GetPmTimeOffset(tableVersion);
		int? stapmTime = (timeOffset < 0) ? ((int?)null) : ReadSecondsAt(floats, timeOffset);
		int? slowTime = (timeOffset < 0) ? ((int?)null) : ReadSecondsAt(floats, timeOffset + 4);
		int? tdcAmps = ReadCurrentAt(floats, GetVrmCurrentIndex(tableVersion));
		int? edcAmps = ReadCurrentAt(floats, GetVrmMaxCurrentIndex(tableVersion));
		SmuPowerSnapshot result = new SmuPowerSnapshot(floats[0], floats[2], floats[4], floats[tctlIndex],
			stapmTime, slowTime, tableVersion, tdcAmps, edcAmps);
		if (writeLog)
		{
			Logger.WriteLine($"[smu-30] PM snapshot: ver=0x{tableVersion:X6} SPL={result.Stapm:F1}W sPPT={result.Slow:F1}W "
				+ $"fPPT={result.Fast:F1}W tctl={result.TctlTemp:F0}℃ stapm_time={(stapmTime.HasValue ? stapmTime.Value + "s" : "?")} "
				+ $"slow_time={(slowTime.HasValue ? slowTime.Value + "s" : "?")} "
				+ $"TDC={(tdcAmps.HasValue ? tdcAmps.Value + "A" : "?")} EDC={(edcAmps.HasValue ? edcAmps.Value + "A" : "?")}");
		}
		return result;
	}

	// PM 表读路径的公共骨架（只读）；`GetPowerLimits` 没走这里（它的时序/日志保持原实现逐字不变）。
	private bool TryReadPmTable(int qwordCount, out uint tableVersion, out float[] floats)
	{
		tableVersion = 0u;
		floats = Array.Empty<float>();
		if (!AcquirePci())
		{
			return false;
		}
		try
		{
			ulong[] resolveOut = new ulong[2];
			if (!_io.Execute("ioctl_resolve_pm_table", null, resolveOut))
			{
				return false;
			}
			tableVersion = (uint)resolveOut[0];
			_io.Execute("ioctl_update_pm_table", null, null);
			Thread.Sleep(100);
			if (!_io.Execute("ioctl_update_pm_table", null, null))
			{
				return false;
			}
			Thread.Sleep(200);
			ulong[] words = new ulong[qwordCount];
			if (!_io.Execute("ioctl_read_pm_table", null, words))
			{
				return false;
			}
			floats = MemoryMarshal.Cast<ulong, float>(words).ToArray();
			return true;
		}
		finally
		{
			_smuMutex.ReleaseMutex();
		}
	}

	// 读 PM 表某个字节偏移处的 float 并四舍五入成整数秒；明显不像"秒"的值 ⇒ null（ 不硬转）。
	private static int? ReadSecondsAt(float[] floats, int byteOffset)
	{
		int index = byteOffset / 4;
		if (index < 0 || index >= floats.Length)
		{
			return null;
		}
		float value = floats[index];
		if (float.IsNaN(value) || float.IsInfinity(value) || value <= 0f || value > 100000f)
		{
			return null;
		}
		return (int)Math.Round(value, MidpointRounding.AwayFromZero);
	}

	// PM 表里的电流上限单位是 A；异常值（未传输残留 / NaN / 越界）视为没读到。
	private static int? ReadCurrentAt(float[] floats, int index)
	{
		if (index < 0 || index >= floats.Length)
		{
			return null;
		}
		float value = floats[index];
		if (float.IsNaN(value) || float.IsInfinity(value) || value < 1f || value > 1000f)
		{
			return null;
		}
		return (int)Math.Round(value, MidpointRounding.AwayFromZero);
	}

	// PM 表 TDC / EDC 上限字段的 float 下标。按表版本精确匹配，未核对过的版本返回 -1（不猜偏移）。
	private static int GetVrmCurrentIndex(uint tableVersion)
	{
		switch (tableVersion)
		{
		case 0x001E0001u:
		case 0x001E0002u:
		case 0x001E0003u:
		case 0x001E0004u:
		case 0x001E0005u:
		case 0x001E000Au:
		case 0x001E0101u:
			return 6;
		case 0x00370000u:
		case 0x00370001u:
		case 0x00370002u:
		case 0x00370003u:
		case 0x00370004u:
		case 0x00370005u:
		case 0x00400001u:
		case 0x00400002u:
		case 0x00400003u:
		case 0x00400004u:
		case 0x00400005u:
		case 0x00450004u:
		case 0x00450005u:
		case 0x004C0006u:
		case 0x004C0007u:
		case 0x004C0008u:
		case 0x004C0009u:
		case 0x00540208u:
			return 8;
		case 0x005D0008u:
		case 0x005D0009u:
		case 0x005D000Bu:
		case 0x00650005u:
			return 12;
		default:
			return -1;
		}
	}

	// 0x00540208 与 0x00650005 没有单独可回读的 EDC 字段，返回 -1 避免把 TDC 当成 EDC。
	private static int GetVrmMaxCurrentIndex(uint tableVersion)
	{
		switch (tableVersion)
		{
		case 0x001E0001u:
		case 0x001E0002u:
		case 0x001E0003u:
		case 0x001E0004u:
		case 0x001E0005u:
		case 0x001E000Au:
		case 0x001E0101u:
			return 10;
		case 0x00370000u:
		case 0x00370001u:
		case 0x00370002u:
		case 0x00370003u:
		case 0x00370004u:
		case 0x00370005u:
		case 0x00400001u:
		case 0x00400002u:
		case 0x00400003u:
		case 0x00400004u:
		case 0x00400005u:
		case 0x00450004u:
		case 0x00450005u:
		case 0x004C0006u:
		case 0x004C0007u:
		case 0x004C0008u:
		case 0x004C0009u:
		case 0x005D0008u:
		case 0x005D0009u:
		case 0x005D000Bu:
			return 12;
		default:
			return -1;
		}
	}

	//  `stapm_time` 的 PM 表偏移（按表版本精确匹配；与 GetTctlIndex 同一判据：未知版本 ⇒ -1）。
	//  事实来源（只取偏移，未复制代码）：RyzenAdj `get_stapm_time` / `get_slow_time` 的
	//    per-table-version switch；`slow_time` 恒为 `stapm_time + 4`（两张表的每一版都如此）。
	//  不是所有版本都有这两个字段（Raven 的 0x1E 系列有；Cezanne 的 0x3F0000 没有）⇒ -1。
	private static int GetPmTimeOffset(uint tableVersion)
	{
		switch (tableVersion)
		{
		// --- Raven / Picasso / Dali ---
		case 0x001E0002u: return 0x564;
		case 0x001E0003u: return 0x55C;
		case 0x001E0004u:
		case 0x001E0005u:
		case 0x001E000Au:
		case 0x001E0101u: return 0x5E0;
		// --- Renoir / Lucienne ---
		case 0x00370000u: return 0x768;
		case 0x00370001u: return 0x858;
		case 0x00370002u: return 0x860;
		case 0x00370003u:
		case 0x00370004u: return 0x880;
		case 0x00370005u: return 0x89C;
		// --- Rembrandt / Phoenix / HawkPoint（0x40 / 0x45 系列）---
		case 0x00400001u: return 0x8E4;
		case 0x00400002u: return 0x8FC;
		case 0x00400003u: return 0x920;
		case 0x00400004u:
		case 0x00400005u:
		case 0x00450004u:
		case 0x00450005u: return 0x918;
		// --- Phoenix 2 / HawkPoint2 / Strix / Krackan（0x4C / 0x5D / 0x65）---
		case 0x004C0006u:
		case 0x004C0007u:
		case 0x004C0008u:
		case 0x004C0009u: return 0x918;
		case 0x005D0008u:
		case 0x005D0009u:
		case 0x005D000Bu: return 0x9BC;
		case 0x00650005u: return 0x90C;
		default:
			return -1;
		}
	}

	private static int GetTctlIndex(uint tableVersion)
	{
		switch (tableVersion >> 16)
		{
		case 30u:
		case 100u:
			return 22;
		case 55u:
		case 63u:
		case 64u:
		case 69u:
		case 76u:
		case 93u:
		case 101u:
			return 16;
		case 84u:
		case 98u:
			return 10;
		default:
			return -1;
		}
	}

	private static bool HasApuSlowField(uint tableVersion)
	{
		switch (tableVersion >> 16)
		{
		case 55u:
		case 63u:
		case 64u:
		case 69u:
		case 76u:
		case 93u:
		case 100u:
		case 101u:
			return true;
		default:
			return false;
		}
	}

	// ==========================================================================================
	// 将 CPU 代号映射到 SMU 家族。
	// 新加入的家族只用于能力查询；族命令写入仍由 LegacyFamilyCommandsApproved 白名单限制。
	// ==========================================================================================

	public static CpuFamily GetFamily(CpuCodeName cpu)
	{
		switch (cpu)
		{
		case CpuCodeName.Colfax:
		case CpuCodeName.Threadripper:
		case CpuCodeName.CastlePeak:
		case CpuCodeName.SummitRidge:
		case CpuCodeName.PinnacleRidge:
		//  Naples（Zen1 EPYC，17h/01）在 k_addridx 是组1（= 本档的
		// 0x3B1051C/0x3B10568/0x3B10590），RyzenSMU.p 的每条 PM 表 case 都与本档同列 -> Zen1 桌面档。
		case CpuCodeName.Naples:
			return CpuFamily.Zen1Desktop;
		case CpuCodeName.Picasso:
		case CpuCodeName.RavenRidge:
		case CpuCodeName.RavenRidge2:
		case CpuCodeName.Dali:
			return CpuFamily.Raven;
		case CpuCodeName.Renoir:
		case CpuCodeName.Cezanne:
		case CpuCodeName.Lucienne:
			return CpuFamily.Renoir;
		case CpuCodeName.Matisse:
		case CpuCodeName.Vermeer:
		//  Milan（Zen3 EPYC，CPUID 19h/00-01）/ Chagall（Zen3 Threadripper PRO，
		// 19h/08）与 Vermeer 同为 Zen3 桌面档：RyzenSMU.p 的 PM 表 case（:442-443, :468-469, :496-499）
		// 把 Milan/Chagall 与 Matisse/Vermeer/CastlePeak/Rome 排在同一条，k_addridx 也是组0；
		// 修改日志.txt:6682 也把 "Vermeer/Chagall/Milan" 当作同一档读命令候选。
		case CpuCodeName.Milan:
		case CpuCodeName.Chagall:
		//  Rome（Zen2 EPYC，17h/31）与 Matisse/Vermeer 同为 Zen2 桌面档：
		// k_addridx 组0，RyzenSMU.p 的三条 PM 表 case 都与本档同列，旧版是 `Zen2Settings_Rome`
		// （修改日志.txt:6684）-> 与 Matisse 同档。
		case CpuCodeName.Rome:
			return CpuFamily.Matisse;
		case CpuCodeName.Rembrandt:
		case CpuCodeName.Vangogh:
		case CpuCodeName.Phoenix:
		case CpuCodeName.Phoenix2:
		case CpuCodeName.Mendocino:
		case CpuCodeName.HawkPoint:
		//  Mero（CPUID 17h/98）与 VanGogh（17h/90-91）在 RyzenSMU.p 同一条
		// APU case、k_addridx 同为组2，且旧版把 Mero 与 VanGogh 放进同一个 APUSettings1_VanGogh
		// （修改日志.txt:6686）-> 与 VanGogh 同档（Mobile），不新造族。
		case CpuCodeName.Mero:
			return CpuFamily.Mobile;
		case CpuCodeName.Raphael:
		case CpuCodeName.GraniteRidge:
		case CpuCodeName.DragonRange:
		//  Genoa/StormPeak（Zen4 EPYC/Threadripper，19h/11、19h/18）与
		// Bergamo/Turin/TurinD（Zen4c/Zen5 服务器，19h/A0、1Ah/02、1Ah/11）都落 k_addridx 组0
		// （= 本档同一组 PSMU 地址），且在 RyzenSMU.p 的 PM 表 case 与 Raphael/DragonRange/GraniteRidge
		// 同一条；旧版把 Genoa 档归入 Zen4Settings/Zen5Settings（修改日志.txt:6678-6680）。
		// 它们此前是 Unknown -> 服务不初始化 -> FMax 能力表里的 ReadWrite 永远到不了邮箱。
		case CpuCodeName.Genoa:
		case CpuCodeName.StormPeak:
		case CpuCodeName.Bergamo:
		case CpuCodeName.Turin:
		case CpuCodeName.TurinD:
			return CpuFamily.Raphael;
		case CpuCodeName.FireFlight:
			return CpuFamily.Mobile;
		case CpuCodeName.StrixPoint:
		case CpuCodeName.KrackanPoint:
		case CpuCodeName.KrackanPoint2:
			return CpuFamily.StrixPoint;
		case CpuCodeName.StrixHalo:
			return CpuFamily.StrixHalo;
		case CpuCodeName.ShimadaPeak:
			return CpuFamily.ShimadaPeak;
		default:
			//  走到这里的只剩 Undefined（非 AMD / CPUID 表外，没有任何依据）。
			// 其余代号在 已被逐条补齐（Rome/Naples 见上方 注释）。
			return CpuFamily.Unknown;
		}
	}

	// ==========================================================================================
	// 允许发送族驱动 SMU 命令的代号白名单。
	// 家族已知与允许写入分离：名单外代号可以初始化并查询显式地址能力，但拒绝族命令写入。
	// ==========================================================================================

	internal static bool LegacyFamilyCommandsApproved(CpuCodeName cpu)
	{
		switch (cpu)
		{
		// --- Zen1 桌面（= 原实现 Zen1Desktop 档）---
		case CpuCodeName.Colfax:
		case CpuCodeName.Threadripper:
		case CpuCodeName.CastlePeak:
		case CpuCodeName.SummitRidge:
		case CpuCodeName.PinnacleRidge:
		// --- Raven 档 ---
		case CpuCodeName.Picasso:
		case CpuCodeName.RavenRidge:
		case CpuCodeName.RavenRidge2:
		case CpuCodeName.Dali:
		// --- Renoir 档 ---
		case CpuCodeName.Renoir:
		case CpuCodeName.Cezanne:
		case CpuCodeName.Lucienne:
		// --- Matisse 档（不含 Milan / Chagall / Rome）---
		case CpuCodeName.Matisse:
		case CpuCodeName.Vermeer:
		// --- Mobile 档（注意：不含 Mero）---
		case CpuCodeName.Rembrandt:
		case CpuCodeName.Vangogh:
		case CpuCodeName.Phoenix:
		case CpuCodeName.Phoenix2:
		case CpuCodeName.Mendocino:
		case CpuCodeName.HawkPoint:
		case CpuCodeName.FireFlight:
		// --- Raphael 档（注意：不含 Genoa / StormPeak / Bergamo / Turin / TurinD）---
		case CpuCodeName.Raphael:
		case CpuCodeName.GraniteRidge:
		case CpuCodeName.DragonRange:
		// --- Strix / ShimadaPeak 档 ---
		case CpuCodeName.StrixPoint:
		case CpuCodeName.KrackanPoint:
		case CpuCodeName.KrackanPoint2:
		case CpuCodeName.StrixHalo:
		case CpuCodeName.ShimadaPeak:
			return true;
		default:
			// Milan / Chagall / Rome / Naples / Genoa / StormPeak / Bergamo / Turin / TurinD / Mero /
			// Undefined：家族已知（或本就无依据），但族驱动命令未获批准 -> 不发。
			return false;
		}
	}

	// 白名单外的代号：族驱动命令一律拒绝，不写任何寄存器，并记录拒绝原因。
	private SmuStatus RefuseLegacyFamilyCommand(string operation)
	{
		Logger.WriteLine($"[smu-legacy] {operation} refused: {_cpu} (family {GetFamily(_cpu)}) is not in the approved legacy family-command allow-list (RyzenSmuService.LegacyFamilyCommandsApproved) -> no command sent");
		return SmuStatus.Failed;
	}

    internal static uint EncodeCurve(int steps, CpuCodeName code = CpuCodeName.Undefined)
	{
        (int coMin, int coMax) = MROToolkit.Hardware.CpuCoRange.ForCode(code);
        if (!MROToolkit.Hardware.CpuCoRange.IsValid(steps, coMin, coMax))
		{
			throw new ArgumentOutOfRangeException("steps");
		}
		return (uint)(steps & 0xFFFFF);
	}

	private SmuStatus SetStapm(int watts)
	{
		//  族驱动写入 -> 先过白名单（名单外：不发命令、返回 Failed）。
		if (!LegacyFamilyCommandsApproved(_cpu))
		{
			return RefuseLegacyFamilyCommand(nameof(SetStapm));
		}
		uint arg = (uint)(watts * 1000);
		switch (Family)
		{
		case CpuFamily.Raven:
			return SendMp1(26u, arg);
		case CpuFamily.Renoir:
		{
			SmuStatus result = SendMp1(20u, arg);
			SendPsmu(49u, arg);
			return result;
		}
		case CpuFamily.Mobile:
		case CpuFamily.StrixPoint:
		case CpuFamily.StrixHalo:
			return SendMp1(20u, arg);
		case CpuFamily.Raphael:
			return SendMp1(79u, arg);
		default:
			return SmuStatus.Failed;
		}
	}

	private SmuStatus SetFast(int watts)
	{
		//  族驱动写入 -> 先过白名单（名单外：不发命令、返回 Failed）。
		if (!LegacyFamilyCommandsApproved(_cpu))
		{
			return RefuseLegacyFamilyCommand(nameof(SetFast));
		}
		uint arg = (uint)(watts * 1000);
		switch (Family)
		{
		case CpuFamily.Raven:
			return SendMp1(27u, arg);
		case CpuFamily.Renoir:
		{
			SmuStatus result = SendMp1(21u, arg);
			SendPsmu(50u, arg);
			return result;
		}
		case CpuFamily.Mobile:
		case CpuFamily.StrixPoint:
		case CpuFamily.StrixHalo:
			return SendMp1(21u, arg);
		case CpuFamily.Raphael:
			return SendMp1(62u, arg);
		default:
			return SmuStatus.Failed;
		}
	}

	private SmuStatus SetSlow(int watts)
	{
		//  族驱动写入 -> 先过白名单（名单外：不发命令、返回 Failed）。
		if (!LegacyFamilyCommandsApproved(_cpu))
		{
			return RefuseLegacyFamilyCommand(nameof(SetSlow));
		}
		uint arg = (uint)(watts * 1000);
		switch (Family)
		{
		case CpuFamily.Raven:
			return SendMp1(28u, arg);
		case CpuFamily.Renoir:
		{
			SmuStatus result = SendMp1(22u, arg);
			SendPsmu(51u, arg);
			SendPsmu(52u, arg);
			return result;
		}
		case CpuFamily.Mobile:
		case CpuFamily.StrixPoint:
		case CpuFamily.StrixHalo:
			return SendMp1(22u, arg);
		case CpuFamily.Raphael:
			return SendMp1(95u, arg);
		default:
			return SmuStatus.Failed;
		}
	}

	private SmuStatus SetTdc(int amps)
	{
		if (!LegacyFamilyCommandsApproved(_cpu))
		{
			return RefuseLegacyFamilyCommand(nameof(SetTdcLimit));
		}
		if (amps <= 0)
		{
			return SmuStatus.Failed;
		}
		uint arg = (uint)(amps * 1000);
		switch (Family)
		{
		case CpuFamily.Raven:
			return SendMp1(0x20u, arg);
		case CpuFamily.Renoir:
		case CpuFamily.Mobile:
		case CpuFamily.StrixPoint:
		case CpuFamily.StrixHalo:
			return SendMp1(0x1Au, arg);
		case CpuFamily.Raphael:
			return SendMp1(0x3Cu, arg);
		default:
			return SmuStatus.Failed;
		}
	}

	private SmuStatus SetEdc(int amps)
	{
		if (!LegacyFamilyCommandsApproved(_cpu))
		{
			return RefuseLegacyFamilyCommand(nameof(SetEdcLimit));
		}
		if (amps <= 0)
		{
			return SmuStatus.Failed;
		}
		uint arg = (uint)(amps * 1000);
		switch (Family)
		{
		case CpuFamily.Raven:
			return SendMp1(0x22u, arg);
		case CpuFamily.Renoir:
		case CpuFamily.Mobile:
		case CpuFamily.StrixPoint:
		case CpuFamily.StrixHalo:
			return SendMp1(0x1Cu, arg);
		case CpuFamily.Raphael:
			return SendMp1(0x3Du, arg);
		default:
			return SmuStatus.Failed;
		}
	}

	internal static bool SupportsCurrentLimitWrites(CpuCodeName cpu)
	{
		if (!LegacyFamilyCommandsApproved(cpu))
		{
			return false;
		}
		return GetFamily(cpu) switch
		{
			CpuFamily.Raven or CpuFamily.Renoir or CpuFamily.Mobile
				or CpuFamily.Raphael or CpuFamily.StrixPoint or CpuFamily.StrixHalo => true,
			_ => false,
		};
	}

	private bool ReadReg(uint addr, out uint value)
	{
		value = 0u;
		ulong[] array = new ulong[1];
		if (_execute("ioctl_read_smu_register", new ulong[1] { addr }, array))
		{
			value = (uint)array[0];
			return true;
		}
		return false;
	}

	/// <summary>
	///  （SMU 只读探索 · 阶段 1）：只读一个 SMU 寄存器（`ioctl_read_smu_register`）。
	/// <para> 只读；不发邮箱命令、不写任何寄存器；`lastError` 返回 PawnIO 的 Win32 错误码（0=成功）</para>
	/// </summary>
	internal bool TryReadSmuRegister(uint address, out uint value, out int lastError)
	{
		value = 0u;
		bool ok = ReadReg(address, out value);
		lastError = _io.LastError;
		return ok;
	}

	private bool WriteReg(uint addr, uint value)
	{
		return _execute("ioctl_write_smu_register", new ulong[2] { addr, value }, null);
	}

	private bool WaitForMailboxIdle(uint rspAddr)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();
		int num = 0;
		while (stopwatch.ElapsedMilliseconds < 200)
		{
			if (!ReadReg(rspAddr, out var value))
			{
				return false;
			}
			if (value != 0)
			{
				return true;
			}
			num++;
			if (num > 256)
			{
				Thread.Sleep(1);
			}
			else if (num > 32)
			{
				Thread.Yield();
			}
		}
		return false;
	}

	private SmuStatus SendMp1(uint cmd, uint arg)
	{
		GetMp1Addrs(out var cmd2, out var rsp, out var arg2);
		if (cmd2 == 0)
		{
			return SmuStatus.Failed;
		}
		uint[] response;
		return MailboxRaw(cmd2, rsp, arg2, cmd, new uint[1] { arg }, out response);
	}

	private SmuStatus SendPsmu(uint cmd, uint arg)
	{
		uint[] response;
		return SendPsmuRaw(cmd, new uint[1] { arg }, out response);
	}

	//  coread: SendPsmu 的"带返回值"版本。语义与 SendPsmu 完全一致（同一个 PSMU 邮箱、
	// 同一组地址、同一条 MailboxRaw 通路），只是不再把 MailboxRaw 已经读回的 6 个 response word
	// 丢掉。只读改造：写入路径（SetCoAll / SetOcClock / DisableOc / SetXxx）一字未改，
	// 它们仍然走 SendPsmu/SendMp1，只是内部实现改为委托到这里。
	private SmuStatus SendPsmuRaw(uint cmd, uint[] args, out uint[] response)
	{
		GetPsmuAddrs(out var cmd2, out var rsp, out var arg2);
		if (cmd2 == 0)
		{
			response = new uint[6];
			return SmuStatus.Failed;
		}
		return MailboxRaw(cmd2, rsp, arg2, cmd, args, out response);
	}

	// ==========================================================================================
	//  coread: CO（Curve Optimizer）只读回读。
	//
	// 语义：
	//   * 命令 = CurveReadCommand(_cpu)（每核一条；没有读命令的代号返回 UnknownCmd）；
	//   * 通道 = PSMU 邮箱（与旧版 ZenStates-Core 的 Rsmu 邮箱相同，= GetPsmuAddrs(Mobile)）；
	//   * arg0 = 裸核号（与旧版 Cpu.GetPsmMarginSingleCore(core) 对 APU 的用法一致；
	//     当前设备实测 0..7 全部 OK）；
	//   * response[0] = SMU 当前的每核 margin（原始值，未解码；解码见 SmuCoRoundtrip.DecodeCurveMargin）。
	//
	//  纯读：不写任何寄存器（除了 MailboxRaw 为了发命令必须走的"清 RSP / 填 ARG / 写 MSG"，
	//    这与 GetSmuVersion / GetPowerLimits 的现有行为一致——发一条读命令本身也是发一条 SMU 命令）。
	//  绝不放进轮询：每核一条命令，8 核 = 8 条；只在"检测能力"时读一次。
	// ==========================================================================================
	public SmuStatus ReadCurveMargin(int coreIndex, out uint[] response)
	{
		if (coreIndex < 0)
		{
			throw new ArgumentOutOfRangeException("coreIndex");
		}
		return ReadCurveMarginRaw(EncodeCurveReadArg(_cpu, coreIndex), out response);
	}

	// ==========================================================================================
	// 每核读的 arg0 编码按代号选择。
	// APU 使用裸核号；Vermeer、Raphael、GraniteRidge、DragonRange 使用 core mask：
	//   (ccd << 28) | ((core % 8) << 20)
	// ==========================================================================================
	internal static uint EncodeCurveReadArg(CpuCodeName cpu, int coreIndex)
	{
		// （蛟龙 DragonRange 逐核写后回读“对不上”）：桌面 Zen3/Zen4 的每核读，arg0 与每核写
		// 用的是同一套 core mask —— (ccd<<28)|((core%8)<<20)；只有 APU 侧才是裸核号。
		// 旧实现只给 Vermeer 用了 mask，Raphael/GraniteRidge/DragonRange 仍发裸核号 ⇒ 写后回读读错核心，
		// 误判为“回读不一致”并触发安全网回滚（写入其实已被 SMU 接受）。
		switch (cpu)
		{
		case CpuCodeName.Vermeer:
		case CpuCodeName.Raphael:
		case CpuCodeName.GraniteRidge:
		case CpuCodeName.DragonRange:
			return (uint)(((coreIndex / 8) << 28) | ((coreIndex % 8) << 20));
		default:
			return (uint)coreIndex;
		}
	}

	// 同一条读命令，但 arg0 由调用方原样给出。给台式机验证工具用：
	// 它需要分别用「裸核号」与「core<<20」两种编码读同一核，才能判定哪种编码有效。
	internal SmuStatus ReadCurveMarginRaw(uint arg0, out uint[] response)
	{
		response = new uint[6];
		uint? cmd = CurveReadCommand(_cpu);
		if (!cmd.HasValue)
		{
			return SmuStatus.UnknownCmd;
		}
		if (!_init)
		{
			return SmuStatus.Failed;
		}
		return SendPsmuRaw(cmd.Value, new uint[1] { arg0 }, out response);
	}

	// 读回原始 response[0] 的"CO 步数"解码。
	// 为什么不能只写一种：(int) 一把梭：
	//   * 旧版 ZenStates-Core 用 Utils.MakePsmMarginArg 把 margin 编成 低 16 位（-5 -> 0xFFFB），
	//     而 LM 自己的 EncodeCurve 编成 低 20 位（-5 -> 0xFFFFB）；
	//   * 不同代 SMU 到底把哪一段塞进 response[0]（16 位 / 20 位 / 32 位符号扩展）未实测确认
	//     （当前设备读到的是 0，三种解都一样）。
	// 因此按"最像 CO 步数"的优先级挑：32 位有符号 -> 20 位有符号 -> 16 位有符号，
	// 三者都不在 CO 合理区间（-50..50）时返回 null = 无法解码（UI 侧按"读失败"处理）。
	internal static int? DecodeCurveMargin(uint raw)
	{
		int asInt32 = unchecked((int)raw);
		if (asInt32 >= -50 && asInt32 <= 50)
		{
			return asInt32;
		}
		int asInt20 = (asInt32 << 12) >> 12;
		if (asInt20 >= -50 && asInt20 <= 50)
		{
			return asInt20;
		}
		int asInt16 = (short)(raw & 0xFFFFu);
		if (asInt16 >= -50 && asInt16 <= 50)
		{
			return asInt16;
		}
		return null;
	}

	// ==========================================================================================
	// FMax（PBO boost limit）能力表与邮箱命令。
	//
	// 读写能力按代号区分：
	// - APU2/移动平台：读 0x42，写 0x47。
	// - Zen4/Zen5 桌面：读 0x6E，写 0x70。
	// - Zen2/Zen3 桌面与 APU1：只读；桌面使用 0x6E，APU1 使用 0x42。
	// - APU0：只读 0x12，读取前 arg0 必须为 3。
	// - ShimadaPeak：只写 0x70，没有回读。
	// - 未列出的代号不支持 FMax。
	//
	// ReadOnly 平台允许读取但拒绝写入；None 平台不执行读写。
	// 参数单位尚未确认，当前按参考实现将输入打包为 frequency & 0xFFFFF。
	// ==========================================================================================

	private const uint FMaxApuMailboxCommand = 0x3B10A20u;
	private const uint FMaxApuMailboxResponse = 0x3B10A80u;
	private const uint FMaxApuMailboxArgument = 0x3B10A88u;
	private const uint FMaxDesktopMailboxCommand = 0x3B10524u;
	private const uint FMaxDesktopMailboxResponse = 0x3B10570u;
	private const uint FMaxDesktopMailboxArgument = 0x3B10A40u;
	private const uint FMaxShimadaMailboxCommand = 0x3B10924u;
	private const uint FMaxShimadaMailboxResponse = 0x3B10970u;
	private const uint FMaxShimadaMailboxArgument = 0x3B10A40u;

	internal static FMaxSpec? ResolveFMax(CpuCodeName cpu)
	{
		switch (cpu)
		{
		// ---- APU2：读 + 写 ----
		case CpuCodeName.Phoenix:
		case CpuCodeName.Phoenix2:
		case CpuCodeName.HawkPoint:
		case CpuCodeName.Rembrandt:
		case CpuCodeName.Mendocino:
		case CpuCodeName.StrixPoint:
		case CpuCodeName.StrixHalo:
		case CpuCodeName.KrackanPoint:
		// KrackanPoint2 与 Strix 同族，使用相同的读写能力。
		case CpuCodeName.KrackanPoint2:
			return new FMaxSpec(0x42u, 0x47u, FMaxApuMailboxCommand, FMaxApuMailboxResponse, FMaxApuMailboxArgument, 0u);
		// ---- Zen4 桌面：读 + 写 ----
		case CpuCodeName.Raphael:
		case CpuCodeName.Genoa:
		case CpuCodeName.StormPeak:
		case CpuCodeName.DragonRange:
		// ---- Zen5 桌面：读 + 写（与 Zen4 桌面同一组地址）----
		case CpuCodeName.GraniteRidge:
		case CpuCodeName.Bergamo:
		case CpuCodeName.Turin:
		case CpuCodeName.TurinD:
			return new FMaxSpec(0x6Eu, 0x70u, FMaxDesktopMailboxCommand, FMaxDesktopMailboxResponse, FMaxDesktopMailboxArgument, 0u);
		// ---- ShimadaPeak (Zen5)：只写，没有回读（Get = 0）----
		case CpuCodeName.ShimadaPeak:
			return new FMaxSpec(0u, 0x70u, FMaxShimadaMailboxCommand, FMaxShimadaMailboxResponse, FMaxShimadaMailboxArgument, 0u);
		// ---- Zen2/Zen3 桌面：只读（Set = 0 -> 写入路径在本层就不存在）----
		case CpuCodeName.Matisse:
		case CpuCodeName.CastlePeak:
		case CpuCodeName.Vermeer:
		case CpuCodeName.Chagall:
		case CpuCodeName.Milan:
			return new FMaxSpec(0x6Eu, 0u, FMaxDesktopMailboxCommand, FMaxDesktopMailboxResponse, FMaxDesktopMailboxArgument, 0u);
		// ---- APU1：只读 ----
		case CpuCodeName.Renoir:
		case CpuCodeName.Lucienne:
		case CpuCodeName.Cezanne:
		case CpuCodeName.Vangogh:
		case CpuCodeName.Mero:
			return new FMaxSpec(0x42u, 0u, FMaxApuMailboxCommand, FMaxApuMailboxResponse, FMaxApuMailboxArgument, 0u);
		// ---- APU0：只读，读取前 arg0 必须为 3 ----
		// RavenRidge2 与 RavenRidge 使用相同的 APU0 只读命令，没有写路径。
		case CpuCodeName.RavenRidge:
		case CpuCodeName.RavenRidge2:
		case CpuCodeName.FireFlight:
			return new FMaxSpec(0x12u, 0u, FMaxApuMailboxCommand, FMaxApuMailboxResponse, FMaxApuMailboxArgument, 3u);
		// ---- Dali / Picasso：只读 ----
		case CpuCodeName.Dali:
		case CpuCodeName.Picasso:
			return new FMaxSpec(0x86u, 0u, FMaxApuMailboxCommand, FMaxApuMailboxResponse, FMaxApuMailboxArgument, 0u);
		default:
			// 未列出的代号不支持 FMax，不猜测命令 ID。
			return null;
		}
	}

	// 该代号家族有没有 FMax 能力（None = 没有）。
	internal static FMaxCapability ClassifyFMax(CpuCodeName cpu)
	{
		return ResolveFMax(cpu)?.Capability ?? FMaxCapability.None;
	}

	// 该代号能不能写 FMax（ReadWrite / WriteNoReadback）。这是写入路径的唯一守卫。
	internal static bool SupportsFMaxWrite(CpuCodeName cpu)
	{
		FMaxCapability capability = ClassifyFMax(cpu);
		return capability == FMaxCapability.ReadWrite || capability == FMaxCapability.WriteNoReadback;
	}

	// 该代号能不能读 FMax（ReadWrite / ReadOnly）。WriteNoReadback（ShimadaPeak）为 false。
	internal static bool SupportsFMaxRead(CpuCodeName cpu)
	{
		FMaxCapability capability = ClassifyFMax(cpu);
		return capability == FMaxCapability.ReadWrite || capability == FMaxCapability.ReadOnly;
	}

	// ==========================================================================================
	// FMax 读（一条邮箱命令，返回 6 个 response word）。
	//   * 没有读命令的代号（ShimadaPeak / None）：直接 UnknownCmd，一条命令都不发；
	//   * arg0 按代号给（APU0 需要预置 3，其余 0）；
	//   * 通道 = 该代号的 FMax 邮箱地址组，走本文件既有的 MailboxRaw。
	//  只读：除了 MailboxRaw 为了发这条命令必须做的"清 RSP / 填 ARG / 写 MSG"之外，不写任何寄存器
	//    （与 GetSmuVersion / GetPowerLimits / ReadCurveMarginRaw 的既有行为完全同级）。
	//  绝不放进轮询：只在"检测能力"（Probe）时读一次。
	// ==========================================================================================
	public SmuStatus GetBoostLimitFrequency(out uint[] response)
	{
		response = new uint[6];
		FMaxSpec? spec = ResolveFMax(_cpu);
		if (!spec.HasValue || spec.Value.GetCommand == 0)
		{
			return SmuStatus.UnknownCmd;
		}
		if (!_init)
		{
			return SmuStatus.Failed;
		}
		return MailboxRaw(spec.Value.MailboxCommand, spec.Value.MailboxResponse, spec.Value.MailboxArgument, spec.Value.GetCommand, new uint[1] { spec.Value.ReadArgument }, out response);
	}

	// ==========================================================================================
	// FMax 全核写：arg0 = value & 0xFFFFF，其余参数为 0。
	// 参数单位和语义尚未确认，当前保持参考实现的打包方式。
	// 不支持写入或未初始化的代号返回 UnknownCmd，不发送命令。
	// ==========================================================================================

	internal static uint EncodeFMaxArg(uint mhz)
	{
		return mhz & 0xFFFFFu;
	}

	public SmuStatus SetBoostLimitFrequencyAllCores(uint mhz)
	{
		FMaxSpec? spec = ResolveFMax(_cpu);
		if (!spec.HasValue || spec.Value.SetCommand == 0)
		{
			// 只读平台 / 不支持的平台：写入路径在这一层就不存在。
			return SmuStatus.UnknownCmd;
		}
		if (!_init)
		{
			return SmuStatus.Failed;
		}
		return MailboxRaw(spec.Value.MailboxCommand, spec.Value.MailboxResponse, spec.Value.MailboxArgument, spec.Value.SetCommand, new uint[1] { EncodeFMaxArg(mhz) }, out _);
	}

	private SmuStatus MailboxRaw(uint cmdAddr, uint rspAddr, uint argAddr, uint cmd, uint[] args, out uint[] response)
	{
		response = new uint[6];
		if (!_init || !AcquirePci())
		{
			return SmuStatus.Failed;
		}
		try
		{
			if (_disposed)
			{
				return SmuStatus.Failed;
			}
			if (!WaitForMailboxIdle(rspAddr))
			{
				return SmuStatus.CmdRejectedBusy;
			}
			if (!WriteReg(rspAddr, 0u))
			{
				return SmuStatus.Failed;
			}
			for (int i = 0; i < 6; i++)
			{
				uint value = ((args != null && i < args.Length) ? args[i] : 0u);
				if (!WriteReg(argAddr + (uint)(i * 4), value))
				{
					return SmuStatus.Failed;
				}
			}
			if (!WriteReg(cmdAddr, cmd))
			{
				return SmuStatus.Failed;
			}
			uint value2 = 0u;
			Stopwatch stopwatch = Stopwatch.StartNew();
			int num = 0;
			while (stopwatch.ElapsedMilliseconds < 200)
			{
				if (!ReadReg(rspAddr, out value2))
				{
					return SmuStatus.Failed;
				}
				if (value2 != 0)
				{
					break;
				}
				num++;
				if (num > 256)
				{
					Thread.Sleep(1);
				}
				else if (num > 32)
				{
					Thread.Yield();
				}
			}
			switch (value2)
			{
			case 0u:
				return SmuStatus.Failed;
			default:
				return (SmuStatus)value2;
			case 1u:
			{
				for (int j = 0; j < 6; j++)
				{
					if (!ReadReg(argAddr + (uint)(j * 4), out response[j]))
					{
						return SmuStatus.Failed;
					}
				}
				return SmuStatus.OK;
			}
			}
		}
		finally
		{
			_smuMutex.ReleaseMutex();
		}
	}

	private bool AcquirePci()
	{
		if (_disposed)
		{
			return false;
		}
		try
		{
			return _smuMutex.WaitOne(1500);
		}
		catch (AbandonedMutexException)
		{
			return true;
		}
	}

	private void GetMp1Addrs(out uint cmd, out uint rsp, out uint arg)
	{
		switch (Family)
		{
		case CpuFamily.Zen1Desktop:
			cmd = 61932840u;
			rsp = 61932900u;
			arg = 61932952u;
			break;
		case CpuFamily.Raven:
		case CpuFamily.Renoir:
			cmd = 61932840u;
			rsp = 61932900u;
			arg = 61933976u;
			break;
		case CpuFamily.Mobile:
			cmd = 61932840u;
			rsp = 61932920u;
			arg = 61933976u;
			break;
		case CpuFamily.StrixPoint:
		case CpuFamily.StrixHalo:
			cmd = 61933864u;
			rsp = 61933944u;
			arg = 61933976u;
			break;
		case CpuFamily.Matisse:
		case CpuFamily.Raphael:
			cmd = 61932848u;
			rsp = 61932924u;
			arg = 61934020u;
			break;
		default:
			cmd = 0u;
			rsp = 0u;
			arg = 0u;
			break;
		}
	}

	private void GetPsmuAddrs(out uint cmd, out uint rsp, out uint arg)
	{
		switch (Family)
		{
		case CpuFamily.Zen1Desktop:
			cmd = 61932828u;
			rsp = 61932904u;
			arg = 61932944u;
			break;
		case CpuFamily.Matisse:
		case CpuFamily.Raphael:
			cmd = 61932836u;
			rsp = 61932912u;
			arg = 61934144u;
			break;
		case CpuFamily.Raven:
		case CpuFamily.Renoir:
		case CpuFamily.Mobile:
		case CpuFamily.StrixPoint:
		case CpuFamily.StrixHalo:
			cmd = 61934112u;
			rsp = 61934208u;
			arg = 61934216u;
			break;
		case CpuFamily.ShimadaPeak:
			cmd = 61933860u;
			rsp = 61933936u;
			arg = 61934144u;
			break;
		default:
			cmd = 0u;
			rsp = 0u;
			arg = 0u;
			break;
		}
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			_io.Dispose();
			_smuMutex.Dispose();
			_disposed = true;
		}
	}
}
