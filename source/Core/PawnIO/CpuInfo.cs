// ==============================================================================================
// MROToolkit — CPU 代号与能力判据。
// 命令表来自 RyzenSmuService，来源与许可见该文件头部和 THIRD-PARTY-NOTICES.md。
// ==============================================================================================
using System;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Threading;
using MROToolkit;
using Microsoft.Win32;

namespace PawnIO;

public static class CpuInfo
{
	public static readonly bool IsAMD = DetectAMD();

	private const string CpuRegKey = "HARDWARE\\DESCRIPTION\\System\\CentralProcessor\\0";

	private static readonly Lazy<(string Name, string Caption)> _data = new Lazy<(string, string)>(Load, LazyThreadSafetyMode.ExecutionAndPublication);

	public static string Name => _data.Value.Name;

	public static string Caption => _data.Value.Caption;

	public static int MinCPUUV => AppConfig.Get("min_uv", -40);

	public static int MaxCPUUV => AppConfig.Get("max_uv", 0);

	public static int MinIGPUUV => AppConfig.Get("min_igpu_uv", -30);

	public static int MaxIGPUUV => AppConfig.Get("max_igpu_uv", 0);

	public static int MinTemp => AppConfig.Get("min_temp", 75);

	public static int DefaultTemp => AppConfig.Get("max_temp", 96);

	// 基于 CPUID（family/model/stepping）识别 AMD 代号，作为降压和超频能力判据。
	internal static CpuCodeName DetectedAmdCodeName
	{
		get
		{
			if (!IsAMD || !X86Base.IsSupported)
			{
				return CpuCodeName.Undefined;
			}
			int item = X86Base.CpuId(1, 0).Eax;
			int num = (item >> 8) & 0xF;
			if (num == 15)
			{
				num += (item >> 20) & 0xFF;
			}
			int num2 = ((item >> 4) & 0xF) | ((item >> 12) & 0xF0);
			int num3 = (X86Base.CpuId(-2147483647, 0).Ebx >> 28) & 0xF;
			switch ((num << 8) | num2)
			{
			case 5889:
				return num3 switch
				{
					7 => CpuCodeName.Threadripper, 
					3 => CpuCodeName.Naples, 
					_ => CpuCodeName.SummitRidge, 
				};
			case 5896:
			{
				bool flag = num3 == 3 || num3 == 7;
				return (!flag) ? CpuCodeName.PinnacleRidge : CpuCodeName.Colfax;
			}
			case 5905:
				return CpuCodeName.RavenRidge;
			case 5912:
				return (num3 == 7) ? CpuCodeName.RavenRidge2 : CpuCodeName.Picasso;
			case 5920:
				return CpuCodeName.Dali;
			case 5937:
				return (num3 == 7) ? CpuCodeName.CastlePeak : CpuCodeName.Rome;
			case 5968:
				return CpuCodeName.FireFlight;
			case 6001:
				return CpuCodeName.Matisse;
			case 6040:
				return CpuCodeName.Mero;
			case 6048:
				return CpuCodeName.Mendocino;
			case 6400:
			case 6401:
				return CpuCodeName.Milan;
			case 6408:
				return CpuCodeName.Chagall;
			case 6417:
				return CpuCodeName.Genoa;
			case 6424:
				return CpuCodeName.StormPeak;
			case 6432:
			case 6433:
				return CpuCodeName.Vermeer;
			case 6560:
				return CpuCodeName.Bergamo;
			case 5984:
				return CpuCodeName.Renoir;
			case 5992:
				return CpuCodeName.Lucienne;
			case 6032:
			case 6033:
				return CpuCodeName.Vangogh;
			case 6468:
				return CpuCodeName.Rembrandt;
			case 6480:
				return CpuCodeName.Cezanne;
			case 6497:
				return (num3 == 1) ? CpuCodeName.DragonRange : CpuCodeName.Raphael;
			case 6516:
			case 6517:
				return CpuCodeName.Phoenix;
			case 6520:
				return CpuCodeName.Phoenix2;
			case 6524:
				return CpuCodeName.HawkPoint;
			case 6664:
				return CpuCodeName.ShimadaPeak;
			case 6658:
				return CpuCodeName.Turin;
			case 6672:
				return CpuCodeName.TurinD;
			case 6688:
			case 6692:
				return CpuCodeName.StrixPoint;
			case 6724:
				return CpuCodeName.GraniteRidge;
			case 6752:
				return CpuCodeName.KrackanPoint;
			case 6760:
				return CpuCodeName.KrackanPoint2;
			case 6768:
				return CpuCodeName.StrixHalo;
			default:
				return CpuCodeName.Undefined;
			}
		}
	}

	// ==========================================================================================
	//  coread: 物理核心数。
	//
	// 用途：CO 回读是"每核一条 SMU 命令"（PSMU 0xE1 等），核数必须准 —— 多读几条会白白多发命令，
	// 少读会漏核。Linux/Windows 上都以"物理核"为单位编 CO 表，所以这里不能用
	// Environment.ProcessorCount 返回包含 SMT 的逻辑处理器数，不能直接作为物理核心数。
	//
	// 取值：GetLogicalProcessorInformationEx(RelationProcessorCore) 的记录条数，逐条按 Size 步进
	// （只看条数，不解析 PROCESSOR_RELATIONSHIP 内容）。这是 Windows 上最稳的判据：
	// 尊重 BIOS 里关掉 SMT / 关核的实际情况。失败时退回 Environment.ProcessorCount（可能偏大，
	// 调用方对"读失败"要能容错）。
	//
	//  只读、不涉及任何 SMU 访问。
	// ==========================================================================================
	private const int RelationProcessorCore = 0;

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern bool GetLogicalProcessorInformationEx(int relationshipType, IntPtr buffer, ref uint returnedLength);

	private static readonly Lazy<int> _physicalCoreCount = new Lazy<int>(CountPhysicalCores, LazyThreadSafetyMode.ExecutionAndPublication);

	public static int PhysicalCoreCount => _physicalCoreCount.Value;

	private static int CountPhysicalCores()
	{
		try
		{
			uint length = 0u;
			GetLogicalProcessorInformationEx(RelationProcessorCore, IntPtr.Zero, ref length);
			if (length == 0)
			{
				return Math.Max(1, Environment.ProcessorCount);
			}
			IntPtr buffer = Marshal.AllocHGlobal((int)length);
			try
			{
				uint returned = length;
				if (!GetLogicalProcessorInformationEx(RelationProcessorCore, buffer, ref returned))
				{
					return Math.Max(1, Environment.ProcessorCount);
				}
				int count = 0;
				int offset = 0;
				while (offset + 8 <= returned)
				{
					int size = Marshal.ReadInt32(buffer, offset + 4);
					if (size <= 0)
					{
						break;
					}
					count++;
					offset += size;
				}
				return (count > 0) ? count : Math.Max(1, Environment.ProcessorCount);
			}
			finally
			{
				Marshal.FreeHGlobal(buffer);
			}
		}
		catch (Exception)
		{
			return Math.Max(1, Environment.ProcessorCount);
		}
	}

	private static bool DetectAMD()
	{
		if (!X86Base.IsSupported)
		{
			return false;
		}
		(int Eax, int Ebx, int Ecx, int Edx) tuple = X86Base.CpuId(0, 0);
		int item = tuple.Ebx;
		int item2 = tuple.Ecx;
		int item3 = tuple.Edx;
		return ((ReadOnlySpan<byte>)MemoryMarshal.Cast<uint, byte>(stackalloc uint[3]
		{
			(uint)item,
			(uint)item3,
			(uint)item2
		})).SequenceEqual("AuthenticAMD"u8);
	}

	// ==========================================================================================
	// UV 能力判据使用两层合取。
	//
	// AMD 调节能力使用两层判据：
	//   1. CPUID/代号必须映射到对应的 SMU 命令。
	//   2. Zen4/Zen5 APU 还要满足 SKU 层级限制。
	//
	// Ryzen AI MAX、Ryzen 9、Ryzen AI 9、Z1/Z2 和无法识别层级的型号允许 Curve Optimizer；
	// Ryzen 7/5/3 与 Ryzen AI 7/5/3 在此路径拒绝。其它家族保持“命令存在即放行”的规则。
	//
	// SKU 过滤按选项生效：
	//   - amd-co：SMU 命令存在，且 SkuTuningRejection 为空。
	//   - amd-clock：只检查 CPUID/家族命令，不受 SKU 层级过滤。
	//   - 入口可见性：任一选项可用时显示。
	//
	// 名称匹配大小写不敏感，顺序为 AI MAX、AI 9、Ryzen 9、Z1/Z2、7、5、3。
	//    陷阱与对策：`Ryzen AI 9` 不含子串 `Ryzen 9`（中间隔着 "AI "），所以两条都得判；
	//      判定顺序 AI MAX -> AI 9 -> Ryzen 9 -> Z1/Z2 -> 7 -> 5 -> 3，命中即返回，
	//      保证 `Ryzen AI 7` 不会被任何放行分支误命中。
	//
	// 本小节只改"SkuTuningRejection 的族名单 + 层级判定写法"，
	// 仍然只否决 amd-co；amd-clock 的"第一层通过即可用"策略（fix2）原样保留。
	// ==========================================================================================
	public static bool IsSupportedUV()
	{
		return IsSupportedUV(DetectedAmdCodeName);
	}

	// 两层判据（cpu 为调用方已探测到的代号；probe 用驱动返回的代号，其余用 CPUID 代号）。
	internal static bool IsSupportedUV(CpuCodeName cpu)
	{
		// 第一层：代号家族必须有这条 SMU curve 命令（旧版 CPUID 判据，原样保留）。
		if (!RyzenSmuService.CurveCommand(cpu).HasValue)
		{
			return false;
		}
		// 第二层：SKU 层级必须放行（null = 放行）。
		// SKU 层级不再否决：协议里有 curve 命令就开放写入，不支持的 SKU 由固件自己拒绝，
		// 界面只以「当前 SKU 不支持电压调节功能」提示（见 SkuTuningRejection 的显示用途）。
		return true;
	}

	// ------------------------------------------------------------------------------------------
	// 固定/限制频率（amd-clock）的判据：只有第一层（该代号家族有没有这条 SMU OC clock 命令）。
	//
	// amd-clock 不叠加 SkuTuningRejection；能否写入由 Apply 时的 SMU 返回值确认，
	// canWrite 只表示命令路径存在。
	// ------------------------------------------------------------------------------------------
	public static bool IsSupportedClock()
	{
		return IsSupportedClock(DetectedAmdCodeName);
	}

	internal static bool IsSupportedClock(CpuCodeName cpu)
	{
		return RyzenSmuService.SupportsClock(cpu);
	}

	// ------------------------------------------------------------------------------------------
	// 第二层判据本体：SKU 层级（厂商是否放行）。
	// 返回 null = 该 SKU 允许运行时 CPU 调节；返回字符串 = 拒绝原因（供 --cpu-tuning-probe 的
	// Detail 与日志解释"为什么判不支持"）。
	//
	// 族名单同时覆盖 Zen4 APU 与 Zen5 APU。
	// ------------------------------------------------------------------------------------------
	internal static string? SkuTuningRejection(CpuCodeName cpu)
	{
		return SkuTuningRejection(cpu, Name);
	}

	// CPU 代号 + 型号名 -> 拒绝原因（null = 放行）。
	// name 显式传入是为了让自检工具能拿"合成型号名"验证命名匹配，不必依赖当前设备 CPU
	// （生产调用永远走上面的单参重载，即 CpuInfo.Name）。
	internal static string? SkuTuningRejection(CpuCodeName cpu, string? name)
	{
		if (!IsSkuTierFilteredApuFamily(cpu))
		{
			// 其它家族：保持旧版 CPUID 行为，不收紧。
			return null;
		}
		// 桌面部件不进黑名单：桌面 APU（AM5 的 8700G / 8600G / 8500GE、AM4 的 5600G / 5700G 等）
		// 与移动 APU 共用代号（Phoenix / Cezanne …），只能靠型号命名区分。
		if (IsDesktopApuName(name))
		{
			return null;
		}
		// 黑名单判据：只有明确属于 7 / 5 / 3 档才否决，其余（含 Unknown）一律放行，
		// 能不能真正写入交给第一层的协议能力判定。
		switch (ClassifyUvSkuTier(name))
		{
		case UvSkuTier.Tier7:
		case UvSkuTier.Tier5:
		case UvSkuTier.Tier3:
			return $"{TierLabel(name)} APU tier is blacklisted (blocked: Ryzen 7 / AI 7 / Ryzen 5 / AI 5 / Ryzen 3; allowed: Ryzen 9 / AI 9 / AI MAX / Z1-Z2 / unclassified names)";
		default:
			return null;
		}
	}

	// 桌面 APU 命名判定：型号段为 4 位数字且紧跟 G（含 GE 变体），如 8700G / 8600G / 8500GE / 5700G。
	// 桌面部件一律不进 APU 黑名单；移动 APU 不使用 G 后缀，因此这条不会放宽移动 R7 / R5。
	private static bool IsDesktopApuName(string? name)
	{
		if (string.IsNullOrEmpty(name))
		{
			return false;
		}
		for (int i = 0; i + 4 < name.Length; i++)
		{
			if (!char.IsAsciiDigit(name[i]) || !char.IsAsciiDigit(name[i + 1])
				|| !char.IsAsciiDigit(name[i + 2]) || !char.IsAsciiDigit(name[i + 3]))
			{
				continue;
			}
			// 型号段前必须是分隔符，避免命中更长的数字串中段。
			if (i > 0 && char.IsLetterOrDigit(name[i - 1]))
			{
				continue;
			}
			int g = i + 4;
			if (char.ToUpperInvariant(name[g]) != 'G')
			{
				continue;
			}
			// G 之后是 GE 的 E、或结束 / 非字母数字 ⇒ 认作桌面 APU 型号。
			if (g + 1 >= name.Length || !char.IsLetterOrDigit(name[g + 1]) || name[g + 1] == 'E' || name[g + 1] == 'e')
			{
				return true;
			}
		}
		return false;
	}

	// 需要走 SKU 层级过滤的 APU 家族 = Zen4 APU ∪ Zen5 APU。
	// 代号取值见上面的 DetectedAmdCodeName 表与 RyzenSmuService.CurveCommand 的命令表：
	//   Zen4 APU：Phoenix（7x4xH，如 7840H/8845H）、Phoenix2（8x4xU 一档）、HawkPoint（8x4xH）。
	//   Zen5 APU：StrixPoint（Ryzen AI 3xx，CPUID 6688/6692）、StrixHalo（RYZEN AI MAX，CPUID 6768）、
	//             KrackanPoint（CPUID 6752，Ryzen AI 3xx 低阶）、KrackanPoint2（CPUID 6760；
	//             CurveCommand 里暂无它，第一层就会否决，列在这里只为将来一致）。
	private static bool IsSkuTierFilteredApuFamily(CpuCodeName cpu)
	{
		switch (cpu)
		{
		case CpuCodeName.Phoenix:
		case CpuCodeName.Phoenix2:
		case CpuCodeName.HawkPoint:
		case CpuCodeName.StrixPoint:
		case CpuCodeName.StrixHalo:
		case CpuCodeName.KrackanPoint:
		case CpuCodeName.KrackanPoint2:
			return true;
		default:
			return false;
		}
	}

	// SKU 层级（只区分"是否 9 级放行"与拒绝原因用的档位）。
	internal enum UvSkuTier
	{
		Tier9,
		// 掌机 Z 系列（Z1 / Z1 Extreme / Z2 / Z2 Extreme）：整系放行，不按 Ryzen N 分级。
		TierZ,
		Tier7,
		Tier5,
		Tier3,
		Unknown
	}

	// 名称 -> 层级。大小写不敏感（Name 来自注册表 ProcessorNameString，例如
	// 形如 "AMD Ryzen 7 ... w/ Radeon ..." / "AMD RYZEN AI MAX+ ... w/ Radeon ..."）。
	//
	//  显式有序判定：命中即返回，绝不做宽松的"含 9 就放行"。
	//    顺序 = AI MAX -> "Ryzen AI 9" -> "Ryzen 9" -> 7 -> 5 -> 3。
	//    理由：`Ryzen AI 9` 不含子串 `Ryzen 9`（中间隔着 "AI "），两条都必须有；而把放行分支
	//    的字面量限定为带 "9" / "AI MAX" 的整串，能保证 `Ryzen AI 7` / `Ryzen AI 5` 不会
	//    从任何放行分支漏过去。
	internal static UvSkuTier ClassifyUvSkuTier(string? name)
	{
		if (string.IsNullOrEmpty(name))
		{
			return UvSkuTier.Unknown;
		}
		// ---- 放行档（层级 9）----
		// Strix Halo：AMD RYZEN AI MAX+ 395 / RYZEN AI MAX 385（注意 "MAX+" 变体也含本串）。
		if (name.Contains("RYZEN AI MAX", StringComparison.OrdinalIgnoreCase))
		{
			return UvSkuTier.Tier9;
		}
		// Strix Point / Krackan Point：AMD Ryzen AI 9 HX 370 / Ryzen AI 9 HX PRO 370 / Ryzen AI 9 365。
		if (name.Contains("RYZEN AI 9", StringComparison.OrdinalIgnoreCase))
		{
			return UvSkuTier.Tier9;
		}
		// 传统命名：AMD Ryzen 9 8945H / Ryzen 9 9955HX 等。
		if (name.Contains("RYZEN 9", StringComparison.OrdinalIgnoreCase))
		{
			return UvSkuTier.Tier9;
		}
		// 掌机 Z 系列（AMD Ryzen Z1 / Z1 Extreme / Z2 / Z2 Extreme）：整系放行。
		// 命名里没有 "Ryzen N" 分级，若不单独放行会落进 unknown 档被拒。
		if (name.Contains("RYZEN Z1", StringComparison.OrdinalIgnoreCase)
			|| name.Contains("RYZEN Z2", StringComparison.OrdinalIgnoreCase))
		{
			return UvSkuTier.TierZ;
		}
		// ---- 拒绝档（层级 7 / 5 / 3）----
		if (name.Contains("RYZEN AI 7", StringComparison.OrdinalIgnoreCase) || name.Contains("RYZEN 7", StringComparison.OrdinalIgnoreCase))
		{
			return UvSkuTier.Tier7;
		}
		if (name.Contains("RYZEN AI 5", StringComparison.OrdinalIgnoreCase) || name.Contains("RYZEN 5", StringComparison.OrdinalIgnoreCase))
		{
			return UvSkuTier.Tier5;
		}
		if (name.Contains("RYZEN AI 3", StringComparison.OrdinalIgnoreCase) || name.Contains("RYZEN 3", StringComparison.OrdinalIgnoreCase))
		{
			return UvSkuTier.Tier3;
		}
		// 认不出层级（例如 OEM 自定义命名）：归 Unknown，由 SkuTuningRejection 按黑名单判据放行，
		// 真正能不能写仍由协议层（该代号有没有 SMU curve 命令）决定。
		return UvSkuTier.Unknown;
	}

	// R9 级对应层级 9（Ryzen 9 / Ryzen AI 9 / RYZEN AI MAX）。
	internal static bool IsRyzen9Tier()
	{
		return ClassifyUvSkuTier(Name) == UvSkuTier.Tier9;
	}

	// 仅用于把拒绝原因写得可读（R9/R7/R5/R3/unknown）。
	private static string TierLabel(string? name)
	{
		switch (ClassifyUvSkuTier(name))
		{
		case UvSkuTier.Tier9:
			return "R9";
		case UvSkuTier.TierZ:
			return "Z 系";
		case UvSkuTier.Tier7:
			return "R7";
		case UvSkuTier.Tier5:
			return "R5";
		case UvSkuTier.Tier3:
			return "R3";
		default:
			return "unknown";
		}
	}

	public static bool IsSupportedUViGPU()
	{
		return IsSupportedUViGPU(DetectedAmdCodeName);
	}

	// iGPU 降压（SetCoGfx）使用独立的能力判据：
	//   1. SMU 家族必须提供 iGPU Curve 邮箱；
	//   2. 保留 6900H 系列白名单，并要求 SKU 为 Ryzen 9。
	// 当前实现不按 CPU UV 规则泛化到其它型号。
	internal static bool IsSupportedUViGPU(CpuCodeName cpu)
	{
		if (!HasIgpuCurveMailbox(cpu))
		{
			return false;
		}
		return IsRyzen9Tier() && Name.Contains("6900H", StringComparison.OrdinalIgnoreCase);
	}

	// 与 RyzenSmuService.SetCoGfx 的平台白名单保持一致。
	private static bool HasIgpuCurveMailbox(CpuCodeName cpu)
	{
		// 只有白名单平台支持 iGPU Curve 邮箱。
		// 与 SetCoGfx 共用 LegacyFamilyCommandsApproved 平台白名单。
		if (!RyzenSmuService.LegacyFamilyCommandsApproved(cpu))
		{
			return false;
		}
		switch (RyzenSmuService.GetFamily(cpu))
		{
		case CpuFamily.Renoir:
		case CpuFamily.Mobile:
		case CpuFamily.StrixHalo:
			return true;
		default:
			return false;
		}
	}

	private static (string Name, string Caption) Load()
	{
		try
		{
			using RegistryKey registryKey = Registry.LocalMachine.OpenSubKey("HARDWARE\\DESCRIPTION\\System\\CentralProcessor\\0");
			if (registryKey != null)
			{
				string item = registryKey.GetValue("ProcessorNameString")?.ToString()?.Trim() ?? string.Empty;
				string item2 = registryKey.GetValue("Identifier")?.ToString()?.Trim() ?? string.Empty;
				return (Name: item, Caption: item2);
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLine("CPU registry read failed: HARDWARE\\DESCRIPTION\\System\\CentralProcessor\\0 " + ex.GetType().Name + " " + ex.Message);
		}
		return (Name: string.Empty, Caption: string.Empty);
	}
}
