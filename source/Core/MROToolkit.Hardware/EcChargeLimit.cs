using System;

using System.Runtime.InteropServices;

using MROToolkit.Properties;

namespace MROToolkit.Hardware;

internal static class EcChargeLimit

{

	// 地址可被声明表覆盖（channelProfiles 里的 chargeLimit.params）；没声明就用这里的默认值。

	public static int UpperRegister => DeclarationRuntime.RegisterAddress("chargeLimit", "upper", 1977);

	public static bool UpperOnly
	{
	    get
	    {
	        try
	        {
	            if (DeclarationRuntime.Flag("chargeLimit", "upperOnly"))
	            {
	                return true;
	            }
	            return MROToolkit.Hardware.BackendRouter.LastDecision?.Backend
	                == MROToolkit.Hardware.MechrevoBackendKind.LegacyMifs;
	        }
	        catch
	        {
	            return false;
	        }
	    }
	}

	// 另有一条只读观察（ScheduleLowerBoundObservation），用来核对固件是否自己推导出了同一个值。

	public static int LowerRegister => DeclarationRuntime.RegisterAddress("chargeLimit", "lower", 2000);

	public const int RechargeHysteresis = 5;

	public const int MinimumPercent = 40;

	public const int MaximumPercent = 100;

	internal static bool UsesSteppedLevels => EcChargeLimitBitPair.InUse;

	// 开头有产品线门控（0x07C3 平台值或 0x0770 ROMID 首字节为 4/5 才执行限充），且持久化靠固件把实时上限

	// 抄进存储区 0x087F（主机不可写的 H2RAM 盲区）。门控默认不成立的机器上，直接写 0x7B9 往往无效或重启即丢。

	// 方案：写入前若门控未开，临时把 0x07C3 写成 4，保持数秒让固件循环执行 store_limit() 把上限抄进存储区

	// （跨重启/断电持久），随后还原原值（用完即还、零残留、不碰 ROMID 身份字节）。

	public static int GateRegister => DeclarationRuntime.RegisterAddress("chargeLimit", "gate", 1987);

    // 不需要重启（此前看起来只能重启恢复，是因为钉住状态下 LM 每 4 秒又把它写回 4）。
    // ⇒ 无界只保留临时开闸，不做长期保持。

    internal static bool GateTouchAllowed()
    {
        // 临时开门控（写 4 → 2.5 秒后还原）与其它同方机型一致保留；
        // 只有显式把 charge_gate_touch 写成 0 才整段跳过（诊断用）。
        return MROToolkit.AppConfig.Get("charge_gate_touch", 1) != 0;
    }

	public const int GateOpenValue = 4;

	public const int GatePersistDelayMs = 2500;

	// 存储区 0x087F 之后，还必须再等约 7s，读 0x0742 的 bit2（=1）才算**真的生效**；

	// 只看 0x07B9 回读只能证明"写进去了"，不能证明"生效了"（上层判据见 ChargeLimitEffectEvidence）。

	public static int EffectRegister => DeclarationRuntime.RegisterAddress("chargeLimit", "effect", 1858);

	public const int EffectBitMask = 4;

	public const int EffectCheckDelayMs = 7000;

	public static int RomIdRegister => DeclarationRuntime.RegisterAddress("chargeLimit", "romId", 1904);

	public const int StoredLimitRegister = 2175;

	private const uint IoctlEcRead = 2621482120u;

	private const uint IoctlEcWrite = 2621482124u;

	private const string DevicePath = "\\\\.\\ACPIDriver";

	internal static readonly object Gate = new object();

	// 没有安排还原时保持 Task.CompletedTask ⇒ 判据立即进入 7s 等待。

	private static System.Threading.Tasks.Task _gateRestoreCompleted = System.Threading.Tasks.Task.CompletedTask;

	// 故在首次开门时注册一次进程退出兜底，退出时同步尽力还原并回读。

	private static int _gateOutstandingOriginal = int.MinValue;

	private static int _gateExitHookRegistered;

	internal static Func<int, (bool Success, int AppliedPercent)>? TrySetOverride { get; set; }

	internal static Func<int>? ReadPercentOverride { get; set; }

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]

	private static extern nint CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

	[DllImport("kernel32.dll", SetLastError = true)]

	private static extern bool CloseHandle(nint handle);

	[DllImport("kernel32.dll", SetLastError = true)]

	private static extern bool DeviceIoControl(nint handle, uint code, nint inBuffer, int inSize, nint outBuffer, int outSize, out int returned, nint overlapped);

	internal static int ValueFor(int percent)

	{

		if (percent < 100)

		{

			return percent;

		}

		return 0;

	}

	internal static int LowerValueFor(int percent)

	{

		if (percent < 100)

		{

			return Math.Max(0, percent - 5);

		}

		return 0;

	}

	//   上限 80% ⇒ 0x07B9=0xD0（= 0x80 | 0x50=80）、复充下限 0x07D0=0x4B（75 = 80−5）；

	//   上限 60% ⇒ 0x07B9=0xBC（= 0x80 | 0x3C=60）、0x07D0=0x37（55 = 60−5）；

	//   不限充（0x07B9 写 0）⇒ 0x07B9=0x00（全日志 7 次读数均为 0x00，bit7 从不置位）。

	// ⇒ 凡"语义上是百分数"的读取都必须**先掩 bit7 再 Clamp**，否则 0xD0(208)/0xBC(188) 一律被读成 100%

	//   （症状：UI 显示"不限充"、每 10s 一条"回读不一致"噪音、每次 GCU 上报都白重写一次限充）。

	public const int EnabledFlagMask = 128;

	public const int PercentMask = 127;

	internal static int PercentFor(int registerValue)

	{

		if (registerValue <= 0)

		{

			return 100;

		}

		int num = registerValue & PercentMask;

		if (num > 0)

		{

			return Math.Clamp(num, 40, 100);

		}

		return 100;

	}

	internal const string VerdictKey = "ec_charge_limit_verdict";

	public static ChargeLimitVerdict Verdict

	{

		get

		{

			string text = AppConfig.GetString("ec_charge_limit_verdict");

			if (!(text == "verified"))

			{

				if (text == "ineffective")

				{

					return ChargeLimitVerdict.Ineffective;

				}

				return ChargeLimitVerdict.Pending;

			}

			return ChargeLimitVerdict.Verified;

		}

	}

	public static string PendingNotice => Strings.ChargeLimitPending;

	public static string VerifiedNotice => Strings.ChargeLimitVerified;

	public static string IneffectiveNotice => Strings.ChargeLimitIneffective;

	public static void RecordVerdict(ChargeLimitVerdict verdict)

	{

		AppConfig.Set("ec_charge_limit_verdict", verdict switch

		{

			ChargeLimitVerdict.Verified => "verified",

			ChargeLimitVerdict.Ineffective => "ineffective",

			_ => "",

		});

		AppConfig.Flush();

	}

	public static bool IsSupportedLimit(int percent)

	{

		if (percent >= 40)

		{

			return percent <= 100;

		}

		return false;

	}

	public static bool IsSupportedMachine(SupportDecision support, FeatureMatrix matrix)

	{

		ArgumentNullException.ThrowIfNull(support, "support");

		ArgumentNullException.ThrowIfNull(matrix, "matrix");

		// 逃生口：ec_charge_limit=1 强制放行（界面已无“关闭 EC 直写”开关，不再支持 =0）。

		if (AppConfig.GetString("ec_charge_limit") == "1")

		{

			return true;

		}

		return support.IsSupported;

	}

	// 而白名单内但固件门控不成立的机型又「盲写 0x07B9、静默无效」。现在改为**实际尝试打开一次设备**

	// (\\.\ACPIDriver)：打得开 ⇒ 支持；打不开 ⇒ 不支持。

	//    这样「驱动尚未加载 ⇒ 判不支持」不会永久粘住（装好驱动后最多一个 TTL 就自愈）。

	//    TrySet 会成功（只读打开成功而写打开失败会造成「判支持却写不进」的假阳性）。

	private static readonly object AvailabilityGate = new object();

	/// <summary>能力探测缓存有效期：正/负结果都只信这么久，过期重探（避免「驱动晚加载」被永久判死）。</summary>

	private static readonly TimeSpan ChannelProbeTtl = TimeSpan.FromSeconds(60L);

	// -1 = 未探测/已过期；0 = 打不开（不支持）；1 = 打得开（支持）。

	private static int _channelProbeCache = -1;

	private static DateTime _channelProbeAtUtc = DateTime.MinValue;

	internal static bool ProbeChannelAvailable()

	{

		lock (AvailabilityGate)

		{

			bool cacheFresh = _channelProbeCache >= 0 && DateTime.UtcNow - _channelProbeAtUtc < ChannelProbeTtl;

			if (cacheFresh)

			{

				return _channelProbeCache == 1;

			}

			bool opened = false;

			nint handle = CreateFile("\\\\.\\ACPIDriver", 3221225472u, 3u, IntPtr.Zero, 3u, 0u, IntPtr.Zero);

			if (handle != new IntPtr(-1))

			{

				opened = true;

				CloseHandle(handle);

			}

			_channelProbeCache = (opened ? 1 : 0);

			_channelProbeAtUtc = DateTime.UtcNow;

			Logger.WriteLine($"限充能力探测（只读）：\\\\.\\ACPIDriver {(opened ? "可打开 ⇒ 判定支持" : "打不开 ⇒ 判定不支持")}（结果缓存 {ChannelProbeTtl.TotalSeconds:0}s；⛔ 未写任何寄存器）");

			return opened;

		}

	}

	/// <summary>丢弃能力探测缓存（驱动装/卸之后可由调用方显式失效）。</summary>

	internal static void InvalidateChannelProbe()

	{

		lock (AvailabilityGate)

		{

			_channelProbeCache = -1;

			_channelProbeAtUtc = DateTime.MinValue;

		}

	}

	public static bool IsAvailableOnThisMachine()

	{

		// 强制覆盖优先（且不缓存）：仅保留 ec_charge_limit=1 放行这一条逃生口。

		if (AppConfig.GetString("ec_charge_limit") == "1")

		{

			return true;

		}

		if (IsTemporarilyHiddenModel(out string hiddenReason))

		{

			Logger.WriteLineIfChanged("charge-limit-hidden-model",

				"限充可用性：暂时隐藏（" + hiddenReason + "）⇒ 判定不可用（未写任何 EC）");

			return false;

		}

		// 本方法回答的是「EC 通道能不能用」，而界面侧还用它决定**整张电池卡片**的可见性

		// （ApplyChargeLimitSliderGating 的 panelBattery.Visible）与三档按钮的启用态。若把代际门控塞进来，

		// ⇒ 代际门控只作用在「EC 直写」这一件事上，见 IsEcDirectWriteAllowed()（并作为 TrySet 的兜底）。

		// UI 审计模式：与改前逐字一致（RuntimeModelSupport.Current() 在审计模式返回 Supported("audit") ⇒ 恒真），

		// 否则审计/回归会在没有驱动的机器上少掉整块电池布局。

		if (Program.UiAuditMode)

		{

			return true;

		}

		ChannelDecision declared = DeclarationRuntime.Decide("chargeLimit", "ec");

		if (declared.Blocks)

		{

			Logger.WriteLineIfChanged("charge-limit-declaration",

				"限充可用性：声明表判定不可用（" + declared + "）⇒ 判定不可用（未写任何 EC）");

			return false;

		}

		// 位对式方案（部分平台固件用两位表示档位）：能力判据换成读能力标志位，不再走下面的百分数判据。

		if (EcChargeLimitBitPair.InUse)

		{

			return EcChargeLimitBitPair.IsSupported();

		}

		if (Program.hw?.UsesBaolongda == true)

		{

			bool vendorEcOk = BaolongdaVendorEc.TryReadEcIdentity(out _, out _, out string vendorNote);
			bool vendorBatteryRead = BaolongdaVendorEc.TryReadByte(BatteryLimitWriter.SocRegister, out byte vendorSoc);
			bool pawnInstalled = PawnIO.RyzenSmuService.IsPawnInstalled();
			bool pawnioStateAvailable = !vendorEcOk && pawnInstalled && EcPortIo.TryReadEcIdentityAcpi(out _, out _, out _);
			Logger.WriteLineIfChanged("charge-limit-baolongda", "限充状态：厂商 EC 身份=" + vendorNote
				+ " · 厂商 SOC=" + (vendorBatteryRead ? "0x" + vendorSoc.ToString("X2") : "读不到")
				+ " · 写入使用 PawnIO ACPI-EC（" + (pawnInstalled ? "写入前核验 EC 身份" : "未检测到 PawnIO") + "）");
			return vendorEcOk || pawnioStateAvailable;

		}

		//   ① 既有判据（机型白名单 / GCU 已服务）判支持 ⇒ 支持 —— 与改前逐字一致；

		if (IsSupportedMachine(RuntimeModelSupport.Current(), FeatureMatrix.Current()))

		{

			return true;

		}

		return ProbeChannelAvailable();

	}

	/// 判据：CPU 名匹配 Core Ultra xxxV，或 CPUID family 6 / model 0xBD（Lunar Lake）。只读，不写任何东西。</summary>

	private static bool IsLunarLakeCpu()

	{

		try

		{

			string cpuName = PawnIO.CpuInfo.Name ?? string.Empty;

			if (cpuName.IndexOf("Ultra", StringComparison.OrdinalIgnoreCase) >= 0

				&& System.Text.RegularExpressions.Regex.IsMatch(cpuName, @"\b\d{3}V\b"))

			{

				return true;

			}

		}

		catch

		{

		}

		try

		{

			if (System.Runtime.Intrinsics.X86.X86Base.IsSupported)

			{

				int eax = System.Runtime.Intrinsics.X86.X86Base.CpuId(1, 0).Eax;

				int family = (int)((eax >> 8) & 0xF);

				int model = (int)((eax >> 4) & 0xF);

				int extModel = (int)((eax >> 16) & 0xF);

				if (family == 6 && extModel != 0)

				{

					model |= extModel << 4;

				}

				if (family == 6 && model == 0xBD)

				{

					return true;

				}

			}

		}

		catch

		{

		}

		return false;

	}

	private static bool IsTemporarilyHiddenModel(out string reason)

	{

		reason = string.Empty;

		try

		{

			// 星耀：GCU 载荷为 WJ（安装器登记 / 包特征识别）

			if (string.Equals(GcuIdentity.Variant, "WJ", StringComparison.OrdinalIgnoreCase)

				|| string.Equals(GcuIdentity.Variant, "WJXY", StringComparison.OrdinalIgnoreCase))

			{

				reason = "星耀机型（GCU 载荷 WJ）暂未验证 EC 限充地址";

				return true;

			}

			try

			{

				BoardWhitelist.BoardProductEvidence evidence = BoardWhitelist.GetBoardProductEvidence();

				string model = ((evidence.RegSystemProduct ?? string.Empty) + " " + (evidence.WmiModel ?? string.Empty)).Trim();

				bool wujieName = model.IndexOf("无界", StringComparison.OrdinalIgnoreCase) >= 0

					|| model.IndexOf("WUJIE", StringComparison.OrdinalIgnoreCase) >= 0;

				if (XingyaoPmc2.IsXingyaoPlatform())

				{

					reason = "星耀14（P916F）暂未验证 EC 限充地址（model=" + model + "）";

					return true;

				}

				if (wujieName && IsLunarLakeCpu())

				{

					reason = "无界 Intel（LNL）机型暂未验证 EC 限充地址（model=" + model + "）";

					return true;

				}

			}

			catch

			{

			}

		}

		catch

		{

		}

		return false;

	}

	// 判据选**安装器登记的 GCU 变体** HKLM\SOFTWARE\L-Mechrevo\GcuVariant —— 它直接编码代际

	// （Select-GcuPayload.ps1：'1020' = legacy 10/16/20-series、'30' = 30-series），随程序集持久化，

	// 硬件没连上也能判，且与 GCU 载荷选择同源。

	//    既分不出 10/16/20 与 30，又会在「识别不出独显」的机器上误判。

	private static int _legacyGenerationCache = -1;

	private static readonly object LegacyGenerationGate = new object();

	/// <summary>

	/// 「<see cref="IsAvailableOnThisMachine"/>（通道可用）**且** 不是 10/16/20/30 系（可能损坏硬件）」。

	/// 三档的 EC 分支）；而 <see cref="IsAvailableOnThisMachine"/> 继续回答「通道能不能用」，界面侧据此

	/// 决定整张卡片与三档按钮的可见/启用 ⇒ 老机型仍然保留 GCU 路。</para>

	/// </summary>

	internal static bool IsEcDirectWriteAllowed()

	{

		// 声明表把限充方案写成位对式时以声明为准：「没有独显 ⇒ 保守拦截」是拿不到正面证据时的兜底，

		// 而位对式方案本身就带固件支持位（0x78E bit3）——真机上它读到「支持」却被这条兜底整条挡掉，

		// 表现就是界面能选档、日志有选档记录，但一次都不写。

		if (EcChargeLimitBitPair.InUse)

		{

			return !DeclarationRuntime.FeatureBlocked("chargeLimit", "ec");

		}

		return IsAvailableOnThisMachine() && !IsLegacyGenerationBlocked() && !IsNoDgpuConservativeBlock();

	}

	internal static bool IsLegacyGenerationBlocked()

	{

		lock (LegacyGenerationGate)

		{

			if (_legacyGenerationCache >= 0)

			{

				return _legacyGenerationCache == 1;

			}

			bool blocked = false;

			string variant = null;

			try

			{

				using Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\L-Mechrevo");

				variant = key?.GetValue("GcuVariant") as string;

			}

			catch (Exception ex)

			{

				Logger.WriteLine("限充代系门控：读 GcuVariant 失败（按「不阻断」处理，零回归）：" + ex.Message);

			}

			string family = GcuVariantFamily.Resolve(variant);

			blocked = family == "1020";

			_legacyGenerationCache = (blocked ? 1 : 0);

			if (blocked)

			{

				Logger.WriteLine($"限充代系门控：GcuVariant={family} 属 10/16/20 系 ⇒ EC 直写方式判为不可用（规则 B：可能损坏硬件，只保留 GCU 路；⛔ 未写任何寄存器/注册表）");

			}

			return blocked;

		}

	}

	/// <summary>

	/// <para>依据：代际/载荷选择曾经被注册表里的残留显卡记录带偏（真机实例：在线只有核显，

	/// 却按"幽灵独显"判成 30 系并放行 EC 直写），而这类机器的 EC 未必有限充控制环路，

	/// 写了只是把百分数存下来、使能位永远不成立。</para>

	/// </summary>

	internal static bool IsNoDgpuConservativeBlock()

	{

		if (AppConfig.GetString("ec_charge_limit") == "1")

		{

			return false;

		}

		if (DeclarationRuntime.Flag("chargeLimit", "allowNoDgpu"))

		{

			return false;

		}

		try

		{

			MROToolkit.Gpu.DgpuPresence presence = MROToolkit.Gpu.GpuRouteProbe.ReadPresence();

			return presence == MROToolkit.Gpu.DgpuPresence.Absent;

		}

		catch

		{

			return false;

		}

	}

	public static bool TrySet(int percent, out int appliedPercent)

	{

		return TrySet(percent, out appliedPercent, out _);

	}

	/// <summary>

	/// （`门控 0x7C3=0x07（非 4/5）、0x770=0xFF（非 4/5）、存储区 0x87F=0xFF（无内容）`），

	/// 反复点了 60+ 次 ⇒ 观感就是"打不开"，还刷了一屏错误日志。</para>

	/// 门控 0x7C3 读得到且 ∉{4,5} ＋ ROMID 0x770 ∉{4,5} ＋ 存储区 0x87F 无内容

	/// </summary>

	internal static bool IsFirmwareLimitSupported()

	{

		// 0x0770 的 0xFF 疑似未映射填充、0x087F 只在一次成功写入后才被固件抄写 ⇒ 循环论证）。

		//    （0x07B9 写后回读确认 ＋ 0x0742 bit2 效果证据）。

		return true;

	}

	/// <summary>

	/// </summary>

	public static bool TrySet(int percent, out int appliedPercent, out bool refusedByFirmware)

	{

		appliedPercent = -1;

		refusedByFirmware = false;

		if (!IsSupportedLimit(percent))

		{

			return false;

		}

		Func<int, (bool, int)> trySetOverride = TrySetOverride;

		if (trySetOverride != null)

		{

			(bool, int) tuple = trySetOverride(percent);

			bool item = tuple.Item1;

			int item2 = tuple.Item2;

			appliedPercent = (item ? item2 : (-1));

			return item;

		}

		// 本方法（TrySet）是**全部** 0x07B9 写入的唯一汇聚点（BatteryControl / ChargeLimitMonitor / Program

		if (IsLegacyGenerationBlocked())

		{

			Logger.WriteLine($"限充写入被拒绝：本机 GcuVariant 属 10/16/20/30 系 ⇒ EC 直写方式整体禁用（可能损坏硬件，只保留 GCU 路）；请求 {percent}% 未下发，⛔ 未写任何寄存器");

			return false;

		}

		// 声明表优先（同 IsAvailableOnThisMachine）：声明明文写 none 或走未实现的通道时，连写都不尝试。

		ChannelDecision declaredChannel = DeclarationRuntime.Decide("chargeLimit", "ec");

		if (declaredChannel.Blocks)

		{

			refusedByFirmware = true;

			Logger.WriteLine($"限充写入被拒绝：声明表判定本机无此功能（{declaredChannel}）⇒ 请求 {percent}% 未下发，⛔ 未写任何寄存器");

			return false;

		}

		// 位对式方案：不走百分数写入路径（没有门控/持久化/7s 生效位这套），单独一套读-改-写。

		if (EcChargeLimitBitPair.InUse)

		{

			return EcChargeLimitBitPair.TrySet(percent, out appliedPercent, out refusedByFirmware);

		}

		if (IsNoDgpuConservativeBlock())

		{

			refusedByFirmware = true;

			Logger.WriteLine($"限充写入被拒绝：本机没有在线独显（设备列表里查不到 NVIDIA 显示设备）⇒ 走保守分支，请求 {percent}% 未下发，⛔ 未写任何寄存器；需要限充请安装 GCU 走 MQTT，或用 ec_charge_limit=1 强制放行");

			return false;

		}

		lock (Gate)

		{

			nint num = CreateFile("\\\\.\\ACPIDriver", 3221225472u, 3u, IntPtr.Zero, 3u, 0u, IntPtr.Zero);

			if (num == new IntPtr(-1))

			{

				return false;

			}

			try

			{

				// 门控本就没开（0x07C3 原值非 4/5）时，先临时写成 4，写入并回读确认后保持 2.5s

				// 让固件 store_limit() 把上限抄进存储区 0x087F（跨重启/断电持久），最后还原原值。

				// 全程尽力而为：读不到或写门控失败都跳过，行为与改前逐字一致，不影响原有写入/回读。

				// 恢复到 100% 时先解除钉住：门控常开配上限 0 没有意义，还原成原值更干净。

				if (percent >= 100 && ChargeGatePin.IsPinnedByUs)

				{

					ChargeGateKeepAlive.Stop();

					if (!ChargeGatePin.TryReleaseNow()) return false;

				}

				int gateOriginal = Read(num, GateRegister);

				// 门控有两个位置：0x7C3（平台值）与 0x770（ROM ID 首字节），任一处为 4/5 即门控成立。

				int romIdGate = Read(num, RomIdRegister);

				bool gateWasOpen = gateOriginal == 4 || gateOriginal == 5

					|| romIdGate == 4 || romIdGate == 5;

				string gateSource = (gateOriginal == 4 || gateOriginal == 5) ? "0x7C3"

					: ((romIdGate == 4 || romIdGate == 5) ? "0x770(ROMID)" : "无");

				// 经复核：**三条都不是正面证据**，故整条拒绝**删除**（只读预读与默认级别可见日志保留）：

				//   ① 门控 0x07C3 ∉{4,5} 是**正常初值**、不是「不支持」的证据 —— 本方法紧接着（见下面 gateTouched 分支）

				//      正是因为它非 4/5 才**自己把它写成 4** 来开闸；把开闸前的状态当否定证据，语义自相矛盾。

				//   ② ROMID 0x0770 读成 0xFF：同一 H2RAM 窗口里的 0x07C3 / 0x07B9 都读得到真实值 ⇒ 0x0770 的 0xFF

				//      更可能是「该地址未映射时的填充值」（上面旧注释自己也这么写），不是「固件说没有」。

				//   ③ 存储区 0x087F 无内容：该地址是**固件在一次成功写入之后**（门控保持 2.5s 期间）才抄写的

				//      ⇒ 拿它当「写入前的准入条件」是**循环论证**：永不写入 ⇒ 0x087F 永为 0xFF ⇒ 永远被拒。

				//    0x07B9 写后回读确认（掩 bit7，见下面）＋ ChargeLimitEffectEvidence（门控还原后等 >=7s 读 0x0742 bit2）。

				//    （那由写后证据与可见文案承担），也不再拿未经证实的判据把可用机型挡在门外（无极限充滑块 ⇒ 恢复可用）。

				//    ec_charge_limit=1 依旧作为逃生口放行。

				{

					int romId = Read(num, RomIdRegister);

					int stored = Read(num, StoredLimitRegister);

					string gateText = gateWasOpen ? ("已开（来源=" + gateSource + "）") : "未开（由本方法按上游判据临时开闸）";

					string romText = ((romId == 4 || romId == 5) ? "为 4/5（正面证据）" : "非 4/5（含 0xFF，按未映射处理、不作否定证据）");

					string storedText = ((stored >= 0 && stored != 255) ? "有内容" : "无内容/不可读（0x87F 由固件在一次成功写入后才抄写 ⇒ ⛔ 不作为写入前条件）");

					string precheckFingerprint = $"{gateOriginal}|{romId}|{stored}";

					if (Logger.TryMarkChanged("charge-limit-precheck", precheckFingerprint))

					{

						Logger.WriteError($"限充写入前预读（⭐ 只读 · ⭐ 仅作诊断 · ⛔ 不再据此拒绝）：0x{GateRegister:X3}={ChargeLimitEcProbe.FormatRaw(gateOriginal)}、0x{RomIdRegister:X3}={ChargeLimitEcProbe.FormatRaw(romId)}、0x{StoredLimitRegister:X3}={ChargeLimitEcProbe.FormatRaw(stored)}；门控 {gateText}、0x{RomIdRegister:X3} {romText}、存储区 {storedText}；⭐ 按上游判据继续尝试写入 0x{UpperRegister:X3}");

					}

				}

				bool pinnedThisWrite = false;   // 本次是否按配置把门控钉住（钉住则不排还原）

				bool gateTouched = false;

                if (gateOriginal >= 0 && !gateWasOpen && !UpperOnly
                && GateTouchAllowed())

				{

					if (ChargeGatePin.Enabled && percent < 100 && ChargeGatePin.SelectedSlot == 2)
					{
						if (!ChargeGatePin.TryPin(percent)) return false;
					}
					else
						gateTouched = Write(num, GateRegister, (byte)GateOpenValue);

					if (gateTouched && ChargeGatePin.Enabled && percent < 100)

					{

						pinnedThisWrite = true;

						ChargeGatePin.MarkPinned(gateOriginal, percent);

						Logger.WriteLine($"限充门控钉住：0x{GateRegister:X3} 原值 0x{gateOriginal:X2} → 保持 {GateOpenValue}（配置 charge_gate_pin=1；关掉该开关后下次写入会还原）");

					}

					else if (gateTouched)

					{

						// 记下未决的原值 + 注册进程退出兜底（幂等），防"退出时门控残留"。

						System.Threading.Volatile.Write(ref _gateOutstandingOriginal, gateOriginal);

						EnsureGateExitHook();

						Logger.WriteLine($"限充门控持久化：0x{GateRegister:X3} 原值 0x{gateOriginal:X2} → 临时置 {GateOpenValue}（等待固件抄上限进存储区）");

					}

				}

				else if (!ChargeGatePin.Enabled && ChargeGatePin.IsPinnedByUs)

				{

					if (!ChargeGatePin.TryReleaseNow()) return false;

				}

				bool upperWritten = false;

				try

				{

					int num2 = ValueFor(percent);

					if (!Write(num, UpperRegister, (byte)num2))

					{

						return false;

					}

					// bit7 只是"已启用"标志、不携带百分数信息 ⇒ 容忍它不会放过真失败（写丢了或

					// 固件改回时低 7 位就不是目标值，例如目标是 60 而回读仍是 0x50=80）；

					int upperReadback = Read(num, UpperRegister);

					if (upperReadback < 0 || (upperReadback & PercentMask) != (num2 & PercentMask))

					{

						return false;

					}

					upperWritten = true;

					if (percent < 100 && !UpperOnly)

					{

						int wantLower = LowerValueFor(percent);

						int nowLower = Read(num, LowerRegister);

						if (nowLower != wantLower)

						{

							bool lowerWrite = Write(num, LowerRegister, (byte)wantLower);

							int lowerRead = Read(num, LowerRegister);

							Logger.WriteLine("[charge-limit] 复充下限 0x" + LowerRegister.ToString("X3")

								+ " 原=" + (nowLower < 0 ? "不可读" : nowLower.ToString())

								+ " → " + wantLower + " 写=" + lowerWrite

								+ " 回读=" + (lowerRead < 0 ? "不可读" : lowerRead.ToString())

								+ "（best-effort，不影响上限成败）");

						}

					}

					// 复充下限 0x07D0 的定位（当前实现，以此为准）：

					// · 整次成败只由 0x07B9（掩掉 bit7 后）决定，避免多出一个本不该存在的失败模式；

					// · 另有只读观察（ScheduleLowerBoundObservation）：2.5s 后等固件推完，核对两者是否一致。

					//   —— 历史注释里"只读不写"的说法已作废，现实现是"写一次 + 只读观察"。

					bool applied = appliedPercent == PercentFor(num2);

					if (applied)

					{
						if (ChargeGatePin.Enabled && ChargeGatePin.IsPinnedByUs && percent < 100)
							ChargeGatePin.UpdateTarget(percent);

						// best-effort：把同一上限写进存储区 0x087F（不参与成败判定）

						if (WmiStoredLimitProbe.TryWriteStoredLimit(percent, out string bPersistDetail))

						{

							Logger.WriteError("[charge-limit] 已将上限写入存储区 0x087F（持久化）：" + bPersistDetail);

						}

					}

					return applied;

				}

				finally

				{

					if (gateTouched && !pinnedThisWrite)

					{

						// 保持门控开着等固件完成存储，再还原原值（用完即还、零残留）。

						// 而 TrySet 全程持 Gate 锁 —— UI 侧同锁的 EC 回读（SyncChargeLimitSwitch →

						// ResolveDisplayLimitPercent → ReadPercent）会被堵住最多 2.5s，界面表现为卡一下。

						// 持久化语义不变（门控在存储窗口内保持打开），还原失败有日志兜底。

						int original = gateOriginal;

						System.Threading.Tasks.Task restore = System.Threading.Tasks.Task.Run(async () =>

						{

							await System.Threading.Tasks.Task.Delay(GatePersistDelayMs);

							lock (Gate)

							{

								nint handle = CreateFile("\\\\.\\ACPIDriver", 3221225472u, 3u, IntPtr.Zero, 3u, 0u, IntPtr.Zero);

								if (handle == new IntPtr(-1))

								{

									Logger.WriteError($"限充门控持久化：还原时打不开 ACPIDriver，0x{GateRegister:X3} 保持临时值 {GateOpenValue}（可能不充电；重启后固件回默认值自愈）");

									return;

								}

								try

								{

									bool restored = Write(handle, GateRegister, (byte)original);

									int readback = Read(handle, GateRegister);

									if (readback != original)

									{

										bool retryWrite = Write(handle, GateRegister, (byte)original);

										int retryReadback = Read(handle, GateRegister);

										Logger.WriteLine($"限充门控持久化：还原后回读 0x{GateRegister:X3}={(readback < 0 ? "不可读" : "0x" + readback.ToString("X2"))} ≠ 原值 0x{original:X2}，重试一次 → 写{(retryWrite ? "已下发" : "下发失败")}、回读 0x{(retryReadback < 0 ? "不可读" : retryReadback.ToString("X2"))}");

										restored = retryWrite;

										readback = retryReadback;

									}

									if (readback == original)

									{

										System.Threading.Volatile.Write(ref _gateOutstandingOriginal, int.MinValue);

										Logger.WriteLine($"限充门控持久化：等待 {GatePersistDelayMs}ms 后还原并回读确认 0x{GateRegister:X3}=0x{original:X2}（成功）");

									}

									else

									{

										Logger.WriteError($"⚠️⚠️ 充电上限门控未还原，可能导致不充电：0x{GateRegister:X3} 期望 0x{original:X2}，回读 0x{(readback < 0 ? "不可读" : readback.ToString("X2"))}（写返回 {restored}）。请关闭充电上限开关再打开，或重启一次让固件恢复默认值。");

									}

								}

								finally

								{

									CloseHandle(handle);

								}

							}

						});

						System.Threading.Volatile.Write(ref _gateRestoreCompleted, restore);

					}

					if (upperWritten)

					{

						ScheduleLowerBoundObservation(percent);

					}

				}

			}

			finally

			{

				CloseHandle(num);

			}

		}

	}

	private static void ScheduleLowerBoundObservation(int percent)

	{

		int expectedLower = LowerValueFor(percent);

		_ = System.Threading.Tasks.Task.Run(async delegate

		{

			try

			{

				await System.Threading.Tasks.Task.Delay(GatePersistDelayMs);

				lock (Gate)

				{

					nint handle = CreateFile("\\\\.\\ACPIDriver", 3221225472u, 3u, IntPtr.Zero, 3u, 0u, IntPtr.Zero);

					if (handle == new IntPtr(-1))

					{

						Logger.WriteLine($"复充下限 0x{LowerRegister:X3}（上游不写、交由固件推导）只读观察：打不开 ACPIDriver，未取到值");

						return;

					}

					try

					{

						ObserveLowerBound(handle, expectedLower);

					}

					finally

					{

						CloseHandle(handle);

					}

				}

			}

			catch (Exception ex)

			{

				Logger.WriteLine("复充下限只读观察失败（不影响限充本身）：" + ex.Message);

			}

		});

	}

	private static void ObserveLowerBound(nint handle, int expectedLower)

	{

		int num = Read(handle, LowerRegister);

		if (num < 0)

		{

			Logger.WriteLine($"复充下限 0x{LowerRegister:X3}（上游不写、交由固件推导）只读观察：不可读");

			return;

		}

		if (num == expectedLower)

		{

			Logger.WriteLine($"复充下限 0x{LowerRegister:X3}=0x{num:X2}（{num}）== 上限 − {RechargeHysteresis} = {expectedLower} ⇒ 固件自己推的（已按上游停写 0x{LowerRegister:X3}，只读观察）");

		}

		else

		{

			Logger.WriteLine($"⚠️ 复充下限 0x{LowerRegister:X3}=0x{num:X2}（{num}）≠ 上限 − {RechargeHysteresis} = {expectedLower}（期望值，仅比对）⇒ 本机固件可能不推导下限、0x{LowerRegister:X3} 仍是旧值：只影响回充时机，**不影响充电上限**（上限只由 0x{UpperRegister:X3} 决定）；已按上游判据停写，若回充表现异常请反馈");

		}

	}

	public static int ReadPercent()

	{

		Func<int> readPercentOverride = ReadPercentOverride;

		if (readPercentOverride != null)

		{

			return readPercentOverride();

		}

		// 位对式方案：档位从两位解码，不回读百分数寄存器。

		if (EcChargeLimitBitPair.InUse)

		{

			return EcChargeLimitBitPair.ReadPercent();

		}

		lock (Gate)

		{

			nint num = CreateFile("\\\\.\\ACPIDriver", 3221225472u, 3u, IntPtr.Zero, 3u, 0u, IntPtr.Zero);

			if (num == new IntPtr(-1))

			{

				return -1;

			}

			try

			{

				int num2 = Read(num, UpperRegister);

				return (num2 < 0) ? (-1) : PercentFor(num2);

			}

			finally

			{

				CloseHandle(num);

			}

		}

	}

	internal static System.Threading.Tasks.Task GateRestoreCompleted => System.Threading.Volatile.Read(ref _gateRestoreCompleted);

	internal static ChargeLimitEcProbe ProbeRegisters()

	{

		lock (Gate)

		{

			nint handle = CreateFile("\\\\.\\ACPIDriver", 3221225472u, 3u, IntPtr.Zero, 3u, 0u, IntPtr.Zero);

			if (handle == new IntPtr(-1))

			{

				return new ChargeLimitEcProbe(-1, -1, -1, -1, -1, -1, false, "不可读（\\\\.\\ACPIDriver 打不开：UWACPIDriver.sys 未装/未加载，或权限不足）");

			}

			try

			{

				return new ChargeLimitEcProbe(Read(handle, UpperRegister), Read(handle, LowerRegister), Read(handle, GateRegister), Read(handle, EffectRegister), Read(handle, StoredLimitRegister), Read(handle, RomIdRegister), true, "\\\\.\\ACPIDriver（UWACPIDriver.sys · H2RAM 0x700–0x7FF）");

			}

			finally

			{

				CloseHandle(handle);

			}

		}

	}

	//   **H2RAM 0x700–0x7FF**（见 ProbeRegisters 的 channelNote），0x8410 远超该窗口。

	internal const int XramEcVersionRegister = 33808;

	/// <summary>

	/// </summary>

	/// <param name="address">EC 地址（H2RAM 或 XRAM 的完整 16 位地址）。</param>

	/// <param name="value">读到的原始字节；失败时为 -1。</param>

	internal static bool TryReadByteAt(int address, out int value)

	{

		value = -1;

		if (address < 0)

		{

			return false;

		}

		lock (Gate)

		{

			nint handle = CreateFile("\\\\.\\ACPIDriver", 3221225472u, 3u, IntPtr.Zero, 3u, 0u, IntPtr.Zero);

			if (handle == new IntPtr(-1))

			{

				return false;

			}

			try

			{

				value = Read(handle, address);

				return value >= 0;

			}

			finally

			{

				CloseHandle(handle);

			}

		}

	}

	/// <summary>按地址写单字节（\.\ACPIDriver 窗口通道）；只写一个字节，不做任何门控/持久化动作。</summary>

	internal static bool TryWriteByteAt(int address, int value)

	{

		if (address < 0)

		{

			return false;

		}

		if (value < 0 || value > 255)

		{

			return false;

		}

		lock (Gate)

		{

			nint handle = CreateFile("\\\\.\\ACPIDriver", 3221225472u, 3u, IntPtr.Zero, 3u, 0u, IntPtr.Zero);

			if (handle == new IntPtr(-1))

			{

				return false;

			}

			try

			{

				return Write(handle, address, (byte)value);

			}

			finally

			{

				CloseHandle(handle);

			}

		}

	}

	private static void EnsureGateExitHook()

	{

		if (System.Threading.Interlocked.Exchange(ref _gateExitHookRegistered, 1) != 0)

		{

			return;

		}

		try

		{

			AppDomain.CurrentDomain.ProcessExit += delegate

			{

				RestoreGateOnExit();

			};

		}

		catch (Exception ex)

		{

			Logger.WriteLine("限充门控持久化：注册进程退出兜底失败（门控残留只能靠重启自愈）：" + ex.Message);

		}

	}

	private static void RestoreGateOnExit()

	{

		int original = System.Threading.Volatile.Read(ref _gateOutstandingOriginal);

		if (original == int.MinValue)

		{

			return;

		}

		System.Threading.Volatile.Write(ref _gateOutstandingOriginal, int.MinValue);

		try

		{

			nint handle = CreateFile("\\\\.\\ACPIDriver", 3221225472u, 3u, IntPtr.Zero, 3u, 0u, IntPtr.Zero);

			if (handle == new IntPtr(-1))

			{

				Logger.WriteError($"⚠️⚠️ 充电上限门控未还原，可能导致不充电：进程退出时打不开 ACPIDriver，0x{GateRegister:X3} 可能仍是临时值 {GateOpenValue}（重启后固件回默认值自愈）");

				return;

			}

			try

			{

				bool written = Write(handle, GateRegister, (byte)original);

				int readback = Read(handle, GateRegister);

				if (readback == original)

				{

					Logger.WriteLine($"限充门控持久化：进程退出兜底已完成还原并回读确认 0x{GateRegister:X3}=0x{original:X2}");

				}

				else

				{

					Logger.WriteError($"⚠️⚠️ 充电上限门控未还原，可能导致不充电：进程退出兜底写回 0x{GateRegister:X3}=0x{original:X2}（下发{(written ? "成功" : "失败")}）后回读 0x{(readback < 0 ? "不可读" : readback.ToString("X2"))}，重启一次让固件恢复默认值。");

				}

			}

			finally

			{

				CloseHandle(handle);

			}

		}

		catch (Exception ex)

		{

			Logger.WriteError("⚠️⚠️ 充电上限门控未还原，可能导致不充电：进程退出兜底异常 " + ex.Message);

		}

	}

	private static int Read(nint handle, int address)

	{

		nint num = Marshal.AllocHGlobal(4);

		nint num2 = Marshal.AllocHGlobal(16);

		try

		{

			Marshal.WriteInt32(num, 0, address);

			int returned;

			return (DeviceIoControl(handle, 2621482120u, num, 4, num2, 16, out returned, IntPtr.Zero) && returned > 0) ? Marshal.ReadByte(num2) : (-1);

		}

		finally

		{

			Marshal.FreeHGlobal(num);

			Marshal.FreeHGlobal(num2);

		}

	}

	private static bool Write(nint handle, int address, byte value)

	{

		nint num = Marshal.AllocHGlobal(8);

		nint num2 = Marshal.AllocHGlobal(16);

		try

		{

			Marshal.WriteInt32(num, 0, address);

			Marshal.WriteByte(num, 4, value);

			int returned;

			return DeviceIoControl(handle, 2621482124u, num, 5, num2, 16, out returned, IntPtr.Zero);

		}

		finally

		{

			Marshal.FreeHGlobal(num);

			Marshal.FreeHGlobal(num2);

		}

	}

}
