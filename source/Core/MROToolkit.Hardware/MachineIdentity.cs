using System;
using System.Linq;
using System.Management;
using System.Threading.Tasks;
using MROToolkit.Gpu;
using Microsoft.Win32;

namespace MROToolkit.Hardware;

/// <summary>
/// 机型事实集（只读、带来源、可审计）。
/// <para>第一层「机型识别」只产出事实，不做路由；路由见 <see cref="BackendRouter" />。</para>
/// <para>每个事实失败都退化成 Unknown/空，不抛、不猜、不影响后端探测本身。</para>
/// <para> （ 机型分流审计）：按设计文档
/// <c>docs/notes/后端匹配-声明式架构-设计-20261020.md</c> §1 补齐事实：
/// <c>model</c> · <c>mifsClass</c> · <c>projectId</c> · <c>gcuVariant</c> · <c>wujieApu</c>。
/// 全部只读（注册表 / WMI 类查询 / 已缓存代际），失败=Unknown，不写注册表、不碰 EC/NVRAM。</para>
/// <para> 事实与后端无关：同一台机器在任何后端下 <see cref="Build" /> 的结果一致；
///  不读 <c>MechrevoDeviceCapabilities</c> 快照（UI 审计会注入假能力位，会污染机型事实）。</para>
/// </summary>
internal sealed record MachineIdentity(
	string Board,
	string BoardSource,
	bool BaolongdaWhitelisted,
	string GpuGeneration,
	bool GcuServiceInstalled,
	string Model,
	string ModelSource,
	string MifsClass,
	bool MifsClassPresent,
	bool MifsLegacyCompatible,
	string ProjectId,
	string ProjectIdSource,
	string GcuVariant,
	string GcuVariantFamily,
	bool WujieApu,
	string WujieApuSource,
	string Summary)
{
	/// <summary>使用同方通用通道的机型家族。</summary>
	internal bool TongfangFamily { get; init; }

	internal string TongfangFamilySource { get; init; } = "";

	/// <summary>BIOS 版本（如实读出；T14 一支以 T140 / T141 开头，可作机型声明的第三条依据）。</summary>
	internal string Bios { get; init; } = "";

	internal string BiosSource { get; init; } = "";

	/// <summary>星耀 14（板号 P916F）：有自己的后端（本地 WMAA），不走同方 GCU/EC。</summary>
	internal bool Xingyao14Family { get; init; }

	/// <summary>
	/// 宝龙达 T14 模具办公本（板号 <c>WUJIE14 Series-*</c>、型号 <c>WUJIE14*</c>）。
	/// <para>这类型号有独立机型声明，控制不走 GCU；不是 MRID6 白名单，不能按宝龙达 WMI 处理。</para>
	/// </summary>
	internal bool BaolongdaT14Family { get; init; }

	/// <summary>
	/// 星耀 15：机型身份单独识别，但暂时挂靠 GCU 控制（有当前设备未反馈、且带 GCU 载荷）。
	/// 将来要切自己的后端时只改规则表，不动这里。
	/// </summary>
	internal bool Xingyao15Family { get; init; }

	/// <summary>
	/// 无界 Lunar Lake：仅限无界产品 + Intel + Lunar Lake。
	/// 与无界 APU（AMD，走本地 SMU/EC）及其他英特尔无界机型区分开。
	/// </summary>
	internal bool WujieLnlFamily { get; init; }

	/// <summary>无界 Lunar Lake 的亿道（Emdoor）EWMI 平台身份。</summary>
	internal bool EmdoorEwmiFamily { get; init; }

	/// <summary>亿道 EWMI 主 WMI 类与实例是否存在（尚未执行握手）。</summary>
	internal bool EmdoorEwmiAvailable { get; init; }

	internal string EmdoorEwmiSource { get; init; } = "";

	/// <summary>
	/// 无界 16 Pro：独立 OEM WMI 性能档通道（<c>SetOemPowerSwitch</c>），
	/// 不属于同方家族，不参与 GCU / 同方 EC 路由。
	/// </summary>
	internal bool Wujie16ProFamily { get; init; }

	internal string Wujie16ProSource { get; init; } = "";

	/// <summary>无界办公本的板号分支（X 系 / IP3 / BLD）；未命中为 None。只用于身份识别，不改后端与写入。</summary>
	internal WujieBoardKind WujieBoard { get; init; }

	/// <summary>无界 X 系（14X/15X，同方 X 系板）。</summary>
	internal bool WujieXSeries => WujieBoard == WujieBoardKind.XSeries;

	/// <summary>无界 14（IP3 / ARN39 板）。</summary>
	internal bool WujieIp3 => WujieBoard == WujieBoardKind.Ip3;

	/// <summary>无界 14 Pro（宝龙达 T140 板）—— 宝龙达的办公本，不是蛟龙。</summary>
	internal bool WujieBld => WujieBoard == WujieBoardKind.Bld;

    /// <summary>后端控制组件的可执行载荷是否存在（服务登记残留时为 false）。</summary>
    internal bool GcuPayloadPresent { get; init; } = true;

    internal string GcuPayloadSource { get; init; } = "";

	/// <summary>EC 0x0740 的项目号；未读到时为 -1。</summary>
	internal int TongfangEcProjectId { get; init; } = -1;

	/// <summary>
	/// 同方 10/16/20 系身份：以本地 EC 项目号为准。
	/// </summary>
	internal bool Tongfang1020Family =>
		TongfangFamily && !IsIntelNuc && !BaolongdaWhitelisted && !BaolongdaT14Family
		&& !Xingyao14Family && !WujieIp3 && !WujieLnlFamily
		&& (IsTongfang1020ProjectId(TongfangEcProjectId)
			|| IsX10TiSBoard);

	private bool IsX10TiSBoard => Board.Trim().Equals("GM7MPHS", StringComparison.OrdinalIgnoreCase)
		&& Model.Contains("X10Ti-S", StringComparison.OrdinalIgnoreCase);

	/// <summary>10/16/20 系且已读到有效 0x0740 项目号（ACPIDriver 或 WMI）。</summary>
	internal bool Tongfang1020EcReady => Tongfang1020Family && IsTongfang1020ProjectId(TongfangEcProjectId);

	internal CpuVendorKind ProcessorVendor { get; init; }

	public bool IsUmi => ProcessorVendor == CpuVendorKind.Intel && HasUmiName(Model);

	public bool IsIntelNuc => MatchesIntelNuc(ProcessorVendor, Board, Model);

	internal static bool MatchesIntelNuc(CpuVendorKind vendor, string? board, string? model) =>
		vendor == CpuVendorKind.Intel && (HasUmiName(model)
			|| (model ?? "").Contains("NUC", StringComparison.OrdinalIgnoreCase)
			|| (model ?? "").Contains("X15", StringComparison.OrdinalIgnoreCase)
			|| (board ?? "").StartsWith("LAPKC", StringComparison.OrdinalIgnoreCase));

	private static bool HasUmiName(string? model) => (model ?? "").Contains("Umi", StringComparison.OrdinalIgnoreCase);

	internal bool IsGenericTongfang30(string gcuVariant) =>
		TongfangFamily && !IsIntelNuc && !BaolongdaWhitelisted && !BaolongdaT14Family
		&& !Xingyao14Family && !WujieIp3
		&& (string.Equals(gcuVariant, "30", StringComparison.Ordinal)
			|| (string.IsNullOrEmpty(gcuVariant) && GpuGeneration == nameof(DgpuGenerationKind.Gen30)));


	/// <summary>WMI 类 <c>root\WMI:MICommonInterface</c>（老同方 / 宝龙达共用入口）。</summary>
	private const string MifsWmiClass = "root\\WMI:MICommonInterface";

	/// <summary>MICommonInterface 类的探测上限：WMI 卡死时最多拖 2 s，超过按 Unknown 处理。</summary>
	private const int MifsProbeTimeoutMs = 2000;

	/// <summary>项目码（BIOS_PROJECT_ID）可能的注册表位置：ItemSupport 优先、GpuConfig 兜底。</summary>
	private static readonly string[] ProjectRegistryPaths =
	{
		"SOFTWARE\\OEM\\GamingCenter2\\ItemSupport",
		"SOFTWARE\\OEM\\GamingCenter\\ItemSupport",
		"SOFTWARE\\OEM\\ControlCenter\\ItemSupport",
		"SOFTWARE\\OEM\\GamingCenter2\\MySetting\\GpuConfig",
		"SOFTWARE\\OEM\\GamingCenter\\MySetting\\GpuConfig",
		"SOFTWARE\\OEM\\ControlCenter\\MySetting\\GpuConfig"
	};

	/// <summary>项目码可能的注册表值名（与 MechrevoDeviceCapabilities 读取的别名表同判据）。</summary>
	private static readonly string[] ProjectValueNames =
	{
		"BIOS_PROJECT_ID",
		"BIOSProjectID",
		"BIOSProjectId",
		"ProjectID",
		"ProjectId"
	};

	/// <summary>安装器登记的 GCU 变体（<c>HKLM\SOFTWARE\L-Mechrevo\GcuVariant</c>）。</summary>
	private const string GcuRegistryKey = "SOFTWARE\\L-Mechrevo";

	/// <summary>
	///  采集当前设备机型事实。只读；每个事实独立 try/catch，失败退化为 Unknown/空。
	/// <para> 每次调用都重新采集（不做进程级缓存）：调用点只有「路由一次」与「诊断包」，
	/// 这样诊断包能如实反映采集当时的事实；运行期判定与日志共用同一份实例（见
	/// <see cref="BackendRouter.LastDecision" />）。</para>
	/// </summary>
	internal static MachineIdentity Collect() => CollectForDiagnostics(includeGcuFacts: true);

	internal static MachineIdentity CollectForDiagnostics(bool includeGcuFacts)
	{
		string board = string.Empty;
		string boardSource = "unknown";
		bool whitelisted = false;
		string model = string.Empty;
		string modelSource = "unknown";
		try
		{
			BoardWhitelist.BoardProductEvidence evidence = BoardWhitelist.GetBoardProductEvidence();
			board = evidence.Product ?? string.Empty;
			boardSource = string.IsNullOrEmpty(evidence.Source) ? "unknown" : evidence.Source;
			whitelisted = BoardWhitelist.Matches(board);
			//  设计里的 model：Win32_ComputerSystem.Model / SystemProductName。
			//   BoardWhitelist 已经为板号白名单读过这两项（缓存），直接复用、不重复 WMI 查询。
			model = evidence.WmiModel ?? string.Empty;
			modelSource = "wmi.ComputerSystem.Model";
			if (model.Length == 0)
			{
				model = evidence.RegSystemProduct ?? string.Empty;
				modelSource = "reg.SystemProductName";
			}
			if (model.Length == 0)
			{
				modelSource = "unknown";
			}
		}
		catch
		{
		}

		string bios = T14Mold.Bios(out string biosSource);
		bool emdoorBoardCandidate = IsEmdoorWujieLnlPlatform(model, board, bios)
			&& CpuVendor.Kind == CpuVendorKind.Intel && EcChargeLimit.IsLunarLakeCpu();
		WujieBoardKind wujieBoard = WujieBoardProbe.Classify(board, model);
		if (wujieBoard == WujieBoardKind.None && WujieBoardProbe.HasIp3AcpiDevices)
		{
			wujieBoard = WujieBoardProbe.Classify(board, model, hasIp3AcpiDevices: true);
		}

		string generation = "Unknown";
		try
		{
			generation = GpuGenerationProvider.Current().Generation.ToString();
		}
		catch
		{
		}

		bool gcuInstalled = false;
        bool gcuPayloadPresent = true;
        string gcuPayloadSource = "";

		string mifsClass;
		bool mifsPresent;
		bool mifsLegacyCompatible;
		try
		{
			mifsClass = ProbeMifsClass(out mifsPresent, out mifsLegacyCompatible);
		}
		catch
		{
			mifsClass = "Unknown(collect exception)";
			mifsPresent = false;
			mifsLegacyCompatible = false;
		}

		string projectId;
		string projectIdSource;
		try
		{
			projectId = ReadProjectId(out projectIdSource);
		}
		catch
		{
			projectId = string.Empty;
			projectIdSource = "unknown";
		}

		string gcuVariant = string.Empty;
		string gcuVariantFamily = string.Empty;

		bool wujieApu = false;
		string wujieApuSource = "unknown";
		try
		{
			wujieApu = ProbeWujieApu(model, board, wujieBoard, out wujieApuSource);
		}
		catch
		{
		}

		bool hasTongfangNvram = false;
		try { hasTongfangNvram = UefiGpuMux.HasMuxVariable; } catch { }
		bool hasEcEvidence = false;
		int tongfangEcProjectId = -1;
		try
		{
			hasEcEvidence = !emdoorBoardCandidate && TongfangEcEvidence.IsPresent;
			tongfangEcProjectId = emdoorBoardCandidate ? -1 : TongfangEcEvidence.ProjectId;
			hasEcEvidence |= IsTongfang1020ProjectId(tongfangEcProjectId);
		}
		catch
		{
		}
		bool hasUwacpiService = false;
		try
		{
			using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
				@"SYSTEM\CurrentControlSet\Services\UWACPIDriver");
			hasUwacpiService = key != null;
		}
		catch { }
		bool hasFunctionalMulong = false;
		try { hasFunctionalMulong = !emdoorBoardCandidate && MROToolkit.Hardware.TurboSubModeWmi.IsSupported(); } catch { }
		// 星耀 15：名字里有"星耀"但板号不是 P916F（P916F = 星耀 14，有自己的后端）。
		string xingyaoModel = model ?? "";
		bool xingyaoBoard = MROToolkit.Hardware.XingyaoPmc2.IsXingyaoPlatform();
		bool xingyaoNamed = xingyaoModel.Contains("星耀", StringComparison.OrdinalIgnoreCase)
			|| xingyaoModel.Contains("XINGYAO", StringComparison.OrdinalIgnoreCase);
		bool xingyao15 = xingyaoNamed && !xingyaoBoard;
        bool xingyao14Family = xingyaoBoard && !xingyao15;
        bool baolongdaT14Family = wujieBoard != WujieBoardKind.Ip3 && IsBaolongdaT14(board, model);
        CpuVendorKind processorVendor = CpuVendor.Kind;
        bool nucUmiFamily = MatchesIntelNuc(processorVendor, board, model);
        bool wujie16Pro = Wujie16ProMold.IsMold(board, model, bios, out string wujie16ProSource);
        bool knownNonGcuBackend = whitelisted || baolongdaT14Family || xingyao14Family || nucUmiFamily
            || wujieBoard == WujieBoardKind.Ip3 || wujie16Pro;
        string tongfangSource = wujieBoard == WujieBoardKind.Ip3
            ? Ip3IdentitySource(board)
            : knownNonGcuBackend ? "dedicated-local-backend" : "unknown";
        bool wujieProduct = IsWujieProduct(model, board);
        bool wujieLnl = !knownNonGcuBackend && !wujieApu
            && wujieProduct && processorVendor == CpuVendorKind.Intel
            && IsWujieLnlCandidate(wujieProduct, processorVendor, EcChargeLimit.IsLunarLakeCpu());
        bool emdoorPlatform = false;
        bool emdoorWmiAvailable = false;
        string emdoorSource = string.Empty;
        if (wujieLnl)
        {
            if (IsEmdoorWujieLnlPlatform(model, board, bios))
            {
                emdoorPlatform = true;
                emdoorSource = board.Contains("Lark4-LNL", StringComparison.OrdinalIgnoreCase)
                    ? "board:Lark4-LNL"
                    : "bios:EM_LNL";
            }
            try
            {
                EmdoorEwmiProbeResult probe = EmdoorEwmi.ProbeAvailability();
                if (!emdoorPlatform && probe.HasEmdAcpiSignature)
                {
                    emdoorPlatform = true;
                    emdoorSource = "wmi:EmdAcpi_*";
                }
                emdoorWmiAvailable = emdoorPlatform && probe.Available;
            }
            catch
            {
            }
        }
		bool tongfangFamily = !knownNonGcuBackend && !emdoorPlatform
			&& ProbeTongfangFamily(board, model, processorVendor, whitelisted,
				hasTongfangNvram, hasUwacpiService, hasFunctionalMulong, hasEcEvidence, out tongfangSource);
        if (emdoorPlatform) tongfangSource = "emdoor-ewmi";
        if (tongfangFamily && !wujieLnl && includeGcuFacts)
        {
            try { gcuInstalled = MechrevoHw.IsGcuServiceInstalled; } catch { }
            if (gcuInstalled)
            {
                try { GcuPayloadProbe.TryDetect(out gcuPayloadPresent, out gcuPayloadSource); } catch { gcuPayloadPresent = true; }
            }
            try
            {
                gcuVariant = ReadGcuVariant();
                if (gcuVariant.Length > 0) gcuVariantFamily = MROToolkit.Hardware.GcuVariantFamily.Resolve(gcuVariant);
            }
            catch { }
        }
		return new MachineIdentity(board, boardSource, whitelisted, generation, gcuInstalled,
			model, modelSource, mifsClass, mifsPresent, mifsLegacyCompatible,
			projectId, projectIdSource, gcuVariant, gcuVariantFamily,
			wujieApu, wujieApuSource, string.Empty)
		{
			TongfangFamily = tongfangFamily,
			ProcessorVendor = processorVendor,
			Xingyao15Family = (model ?? "").Contains("星耀15", StringComparison.OrdinalIgnoreCase)
				|| (model ?? "").Contains("XINGYAO15", StringComparison.OrdinalIgnoreCase),
			Xingyao14Family = xingyao14Family,
			BaolongdaT14Family = baolongdaT14Family,
			WujieBoard = wujieBoard,
			WujieLnlFamily = wujieLnl,
			EmdoorEwmiFamily = emdoorPlatform,
			EmdoorEwmiAvailable = emdoorWmiAvailable,
			EmdoorEwmiSource = emdoorSource,
			Wujie16ProFamily = wujie16Pro,
			Wujie16ProSource = wujie16ProSource,
            GcuPayloadPresent = gcuPayloadPresent,
            GcuPayloadSource = gcuPayloadSource,
			TongfangEcProjectId = tongfangEcProjectId,
			TongfangFamilySource = tongfangSource,
			Bios = bios,
			BiosSource = biosSource,
			Summary = BuildSummary(board, boardSource, whitelisted, generation, gcuInstalled,
				model, modelSource, mifsClass, projectId, projectIdSource, gcuVariant, gcuVariantFamily,
				wujieApu, wujieApuSource, gcuPayloadPresent, gcuPayloadSource)
				+ " · cpu=" + processorVendor + " · tongfang=" + tongfangFamily + "(" + tongfangSource + ")"
				+ " · 无界板=" + wujieBoard
				+ " · 星耀14=" + (xingyaoBoard && !xingyao15)
				+ " 星耀15=" + xingyao15
				+ " · EC项目=" + (tongfangEcProjectId >= 0 ? "0x" + tongfangEcProjectId.ToString("X2") : "?")
				+ " 无界LNL=" + wujieLnl
				+ " · EmdoorEWMI=" + emdoorPlatform
				+ (emdoorWmiAvailable ? "(WMI可用)" : "")
				+ " · 无界16Pro=" + wujie16Pro
		};
	}

	internal static bool IsWujieLnlCandidate(bool wujieProduct, CpuVendorKind vendor, bool lunarLakeCpu) =>
		wujieProduct && vendor == CpuVendorKind.Intel && lunarLakeCpu;

	internal static bool IsEmdoorWujieLnlPlatform(string? model, string? board, string? bios) =>
		IsWujieProduct(model ?? string.Empty, board ?? string.Empty)
		&& ((board ?? string.Empty).Contains("Lark4-LNL", StringComparison.OrdinalIgnoreCase)
			|| (bios ?? string.Empty).StartsWith("EM_LNL", StringComparison.OrdinalIgnoreCase));

	private static bool IsWujieProduct(string model, string board) =>
		model.Contains("无界", StringComparison.OrdinalIgnoreCase)
		|| model.Contains("WUJIE", StringComparison.OrdinalIgnoreCase)
		|| board.Contains("WUJIE", StringComparison.OrdinalIgnoreCase)
		|| board.StartsWith("WJ", StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// 仅供离线自测/探针构造合成事实（不触碰真实硬件）。
	/// <para>参数默认值 = "什么都没识别到"；路由规则矩阵（<see cref="BackendRouter.RunSelfTest" />）用它。</para>
	/// </summary>
	internal static MachineIdentity ForTest(
		string board = "",
		bool whitelisted = false,
		string generation = "Unknown",
		bool gcuInstalled = false,
		bool mifsClass = false,
		string model = "",
		string projectId = "",
		string gcuVariant = "",
        bool wujieApu = false,
        bool gcuPayload = true,
        bool hasIp3AcpiDevices = false,
        CpuVendorKind processorVendor = CpuVendorKind.Unknown,
        int ecProjectId = -1)
	{
		string boardText = board ?? string.Empty;
		string generationText = string.IsNullOrEmpty(generation) ? "Unknown" : generation;
		string modelText = model ?? string.Empty;
		string projectIdText = projectId ?? string.Empty;
		string variantText = gcuVariant ?? string.Empty;
		string variantFamily = variantText.Length == 0 ? string.Empty : MROToolkit.Hardware.GcuVariantFamily.Resolve(variantText);
		string mifsText = mifsClass ? "present(guid=legacy)" : "absent";
		string boardSource = boardText.Length == 0 ? "unknown" : "test";
		string modelSource = modelText.Length == 0 ? "unknown" : "test";
		// 星耀 15：名字里有"星耀"但板号不是 P916F（P916F = 星耀 14，有自己的后端）。
		string xingyaoModel = model ?? "";
		bool xingyaoBoard = boardText.StartsWith("P916F", StringComparison.OrdinalIgnoreCase);
		bool xingyao15 = !xingyaoBoard && (xingyaoModel.Contains("星耀", StringComparison.OrdinalIgnoreCase)
			|| xingyaoModel.Contains("XINGYAO", StringComparison.OrdinalIgnoreCase));
		WujieBoardKind wujieBoard = WujieBoardProbe.Classify(boardText, modelText, hasIp3AcpiDevices);
		bool wujie16Pro = Wujie16ProMold.IsMold(boardText, modelText, "", out string wujie16ProSource);
		bool tongfangFamily = ProbeTongfangFamily(boardText, modelText, processorVendor, whitelisted,
			hasTongfangNvram: false, hasUwacpiService: false, hasFunctionalMulong: false, hasEcEvidence: false,
			out string tongfangSource);
		if (!tongfangFamily && IsTongfang1020ProjectId(ecProjectId))
		{
			tongfangFamily = true;
			tongfangSource = "ec-project";
		}
		return new MachineIdentity(boardText, boardSource, whitelisted, generationText, gcuInstalled,
			modelText, modelSource, mifsText, mifsClass, mifsClass,
			projectIdText, projectIdText.Length == 0 ? "unknown" : "test",
			variantText, variantFamily,
			wujieApu, "test", string.Empty)
		{
			TongfangFamily = wujieBoard != WujieBoardKind.Ip3 && (tongfangFamily || IsTongfang1020ProjectId(ecProjectId)) && !xingyaoBoard
				&& !IsBaolongdaT14(boardText, modelText) && !MatchesIntelNuc(processorVendor, boardText, modelText)
				&& !wujie16Pro,
			ProcessorVendor = processorVendor,
			Xingyao14Family = xingyaoBoard,
			Xingyao15Family = xingyao15,
            GcuPayloadPresent = gcuInstalled && gcuPayload,
			TongfangEcProjectId = ecProjectId,
			BaolongdaT14Family = wujieBoard != WujieBoardKind.Ip3 && IsBaolongdaT14(boardText, modelText),
			WujieBoard = wujieBoard,
			Wujie16ProFamily = wujie16Pro,
			Wujie16ProSource = wujie16ProSource,
			TongfangFamilySource = wujieBoard == WujieBoardKind.Ip3 ? Ip3IdentitySource(boardText) : tongfangSource,
			Summary = BuildSummary(boardText, boardSource, whitelisted, generationText, gcuInstalled,
				modelText, modelSource, mifsText, projectIdText,
				projectIdText.Length == 0 ? "unknown" : "test", variantText, variantFamily,
            wujieApu, "test", gcuPayload, "")
		};
	}

	private static string Ip3IdentitySource(string board) =>
		WujieBoardProbe.IsIp3Board(board) ? "ip3-arn39-board" : "ip3-acpi-devices";

	internal static bool IsTongfang1020ProjectId(int projectId)
	{
		return projectId switch
		{
			0x01 or 0x02 or 0x03 or 0x04 or 0x05 or 0x06 or 0x07 or 0x08 or 0x0A => true,
			_ => false
		};
	}

	/// <summary>
	/// 宝龙达 T14 模具办公本的只读判定（板号 / 型号字样，或 BIOS 前缀 T140 / T141）。
	/// <para>这支模具不止一个品牌在用 ⇒ 型号字样认不出来时用 BIOS 兜；判不出来就返回 false，行为回到原有路由。</para>
	/// </summary>
	private static bool IsBaolongdaT14(string? board, string? model)
	{
		return T14Mold.IsMold(board ?? string.Empty, model ?? string.Empty, out string _);
	}

	internal static bool ProbeTongfangFamily(string board, string model, CpuVendorKind processorVendor,
		bool whitelisted, bool hasTongfangNvram,
		bool hasUwacpiService, bool hasFunctionalMulong, bool hasEcEvidence, out string source)
	{
		source = "";
		if (whitelisted)
		{
			source = "baolongda-whitelist";
			return false;
		}
		string boardText = (board ?? "").Trim().ToUpperInvariant();
		string modelText = (model ?? "").Trim();
		if (modelText.Contains("无界14X", StringComparison.OrdinalIgnoreCase)
			|| modelText.Contains("无界15X", StringComparison.OrdinalIgnoreCase)
			|| modelText.Contains("WUJIE14X", StringComparison.OrdinalIgnoreCase)
			|| modelText.Contains("WUJIE15X", StringComparison.OrdinalIgnoreCase)
			|| boardText.StartsWith("WJ", StringComparison.Ordinal))
		{
			source = "wujie-x";
			return true;
		}
		if (boardText.StartsWith("YAOSHI", StringComparison.OrdinalIgnoreCase))
		{
			source = "yaoshi";
			return true;
		}
		// 判据顺序：NVRAM 与 EC 布局证据优先，其次是服务和机型事实。
		if (hasTongfangNvram)
		{
			source = "tongfang-nvram";
			return true;
		}
		if (hasEcEvidence)
		{
			source = "tongfang-ec";
			return true;
		}
		if (hasUwacpiService)
		{
			source = "uwacpi-service";
			return true;
		}
		if (hasFunctionalMulong)
		{
			source = "mulong";
			return true;
		}
		if (processorVendor == CpuVendorKind.Amd && HasUmiName(modelText))
		{
			source = "amd-umi-model";
			return true;
		}
		// 机型名兜底：只有上面那些硬件事实全都没命中时才用。Code 01 这类商用机的型号串里
		// 直接带系列名（"Code 01 Series PF5NU1G"），可以当最后一级证据。
		if (modelText.Contains("CODE 01", StringComparison.OrdinalIgnoreCase)
			|| modelText.Contains("CODE01", StringComparison.OrdinalIgnoreCase))
		{
			source = "code-01-name";
			return true;
		}
		if (boardText.StartsWith("GM", StringComparison.Ordinal)
			|| boardText.StartsWith("NP", StringComparison.Ordinal)
			|| boardText.StartsWith("NH", StringComparison.Ordinal))
		{
			source = "tongfang-board:" + boardText;
			return true;
		}
		return false;
	}

	private static string BuildSummary(
		string board, string boardSource, bool whitelisted, string generation, bool gcuInstalled,
		string model, string modelSource, string mifsClass, string projectId, string projectIdSource,
        string gcuVariant, string gcuVariantFamily, bool wujieApu, string wujieApuSource,
        bool gcuPayloadPresent, string gcuPayloadSource)
	{
		return "board=" + (board.Length == 0 ? "?" : board) + "(" + boardSource + ")"
			+ " · whitelist=" + whitelisted
			+ " · gen=" + generation
			+ " · gcuInstalled=" + gcuInstalled
			+ " · model=" + (model.Length == 0 ? "?" : model) + "(" + modelSource + ")"
			+ " · mifs=" + mifsClass
			+ " · projectId=" + (projectId.Length == 0 ? "?" : projectId) + "(" + projectIdSource + ")"
			+ " · gcuVariant=" + (gcuVariant.Length == 0 ? "?" : gcuVariant)
			+ (gcuVariantFamily.Length == 0 ? "" : "(family=" + gcuVariantFamily + ")")
            + " · wujieApu=" + wujieApu + "(" + wujieApuSource + ")"
            + " · payload=" + gcuPayloadPresent + (gcuPayloadSource.Length == 0 ? "" : "(" + gcuPayloadSource + ")");
	}

	private readonly record struct MifsProbeResult(bool Present, bool LegacyCompatible, string Text);

	/// <summary>
	/// 只读探测 WMI 类 <c>root\WMI:MICommonInterface</c> 是否存在，并记录其 GUID 是否等于老同方那份
	/// （<see cref="LegacyMifsWmi.InterfaceGuid" />，<c>LegacyMifsWmi.TryCreate</c> 会硬校验它）。
	/// <para> 有 2 s 上限：WMI 挂死时退化为 <c>Unknown(超时)</c>，不拖住启动路由。</para>
	/// </summary>
	private static string ProbeMifsClass(out bool present, out bool legacyCompatible)
	{
		present = false;
		legacyCompatible = false;
		try
		{
			Task<MifsProbeResult> task = Task.Run(ProbeMifsClassCore);
			if (!task.Wait(MifsProbeTimeoutMs))
			{
				return "Unknown(探测超时 " + MifsProbeTimeoutMs + "ms)";
			}
			MifsProbeResult result = task.Result;
			present = result.Present;
			legacyCompatible = result.LegacyCompatible;
			return result.Text;
		}
		catch (AggregateException ex)
		{
			Exception inner = ex.InnerException ?? ex;
			return "Unknown(" + inner.GetType().Name + ")";
		}
		catch (Exception ex2)
		{
			return "Unknown(" + ex2.GetType().Name + ")";
		}
	}

	private static MifsProbeResult ProbeMifsClassCore()
	{
		try
		{
			using ManagementClass managementClass = new ManagementClass(MifsWmiClass);
			// 类不存在 ⇒ ManagementException(NotFound/InvalidClass)；这里不读实例、不发 WMI 方法调用。
			managementClass.Get();
			string guid = (managementClass.Qualifiers["Guid"]?.Value?.ToString() ?? string.Empty)
				.Trim().Trim('{', '}');
			bool legacyCompatible = string.Equals(guid, LegacyMifsWmi.InterfaceGuid, StringComparison.OrdinalIgnoreCase);
			string text = guid.Length == 0
				? "present(guid=无)"
				: "present(guid=" + guid + (legacyCompatible ? "=legacy" : "") + ")";
			return new MifsProbeResult(true, legacyCompatible, text);
		}
		catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.NotFound || ex.ErrorCode == ManagementStatus.InvalidClass)
		{
			return new MifsProbeResult(false, false, "absent");
		}
		catch (Exception ex2)
		{
			return new MifsProbeResult(false, false, "Unknown(" + ex2.GetType().Name + ")");
		}
	}

	/// <summary>只读读项目码：ItemSupport 优先、GpuConfig 兜底；读不到返回空 + source=unknown。</summary>
	private static string ReadProjectId(out string source)
	{
		for (int i = 0; i < ProjectRegistryPaths.Length; i++)
		{
			try
			{
				using RegistryKey key = Registry.LocalMachine.OpenSubKey(ProjectRegistryPaths[i], writable: false);
				if (key == null)
				{
					continue;
				}
				for (int j = 0; j < ProjectValueNames.Length; j++)
				{
					string text = (key.GetValue(ProjectValueNames[j]) as string ?? string.Empty).Trim();
					if (text.Length > 0)
					{
						source = "registry." + ProjectRegistryPaths[i] + "." + ProjectValueNames[j];
						return text;
					}
				}
			}
			catch
			{
			}
		}
		source = "unknown";
		return string.Empty;
	}

	/// <summary>只读读安装器登记的 GCU 变体（原值，不归一）。</summary>
	private static string ReadGcuVariant()
	{
		try
		{
			using RegistryKey key = Registry.LocalMachine.OpenSubKey(GcuRegistryKey, writable: false);
			return (key?.GetValue("GcuVariant") as string ?? string.Empty).Trim();
		}
		catch
		{
			return string.Empty;
		}
	}

	/// <summary>
	/// 只读判定「无界 APU」：型号/板号关键字（无界/WUJIE/WJ）+ AMD CPU + 无 NVIDIA 独显。
	/// <para> 与 <c>WujieSmuGate.Evaluate</c> 的 <c>ApuOk</c> 同判据，但不触发 SMU 可用性探测
	/// （那需要 PawnIO / SMU 往返，属后端能力，不属于机型识别）；family/SKU 字段不参与判定
	/// —— 事实来源里如实注明这一点。</para>
	/// </summary>
	private static bool ProbeWujieApu(string model, string board, WujieBoardKind wujieBoard, out string source)
	{
		source = "unknown";
		try
		{
			bool isWujie = WujieSmuGate.IsWujieMachine(model, string.Empty, string.Empty, board, out string hitField, out string hitValue);
			bool isAmd = CpuVendor.IsAmd;
			bool hasNvidia;
			try
			{
				hasNvidia = GpuAdapterReader.ReadFromRegistry(out bool _).Any((GpuAdapter adapter) => adapter.IsNvidia);
			}
			catch
			{
				// 读不到适配器 ⇒ 不能证明"没有 NVIDIA 独显" ⇒ 按有处理（与 WujieSmuGate 同方向）。
				hasNvidia = true;
			}
			bool apu = isWujie && isAmd && !hasNvidia && wujieBoard != WujieBoardKind.Ip3;
			source = "关键字" + (hitField.Length == 0 ? "(未命中)" : "(" + hitField + "=" + hitValue + ")")
				+ "+CPU厂商(AMD=" + isAmd + ")+无NVIDIA独显=" + (!hasNvidia)
				+ "（不含 family/SKU 与 SMU 可用性）";
			return apu;
		}
		catch
		{
			source = "Unknown";
			return false;
		}
	}
}
