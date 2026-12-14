using System;
using System.Linq;
using System.Management;
using System.Threading.Tasks;
using MROToolkit.Gpu;
using Microsoft.Win32;

namespace MROToolkit.Hardware;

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

	internal string Bios { get; init; } = "";

	internal string BiosSource { get; init; } = "";

	/// <summary>星耀 14（板号 P916F）：有自己的后端（本地 WMAA），不走同方 GCU/EC。</summary>
	internal bool Xingyao14Family { get; init; }

	internal bool BaolongdaT14Family { get; init; }

	internal bool Xingyao15Family { get; init; }

	internal bool WujieLnlFamily { get; init; }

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
		// 独显存在性只看**在线设备**：核显模式下 dGPU 会被停用或摘出设备树，而注册表里装过驱动的旧条目

		bool hasNvidiaDgpu = false;
		try
		{
			MROToolkit.Gpu.DgpuPresence presence = MROToolkit.Gpu.GpuRouteProbe.ReadPresence();
			hasNvidiaDgpu = presence == MROToolkit.Gpu.DgpuPresence.Present
				|| presence == MROToolkit.Gpu.DgpuPresence.Disabled;
		}
		catch { }
		bool hasEcEvidence = false;
		try { hasEcEvidence = TongfangEcEvidence.IsPresent; } catch { }
		bool hasUwacpiService = false;
		try
		{
			using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
				@"SYSTEM\CurrentControlSet\Services\UWACPIDriver");
			hasUwacpiService = key != null;
		}
		catch { }
		bool hasFunctionalMulong = false;
		try { hasFunctionalMulong = MROToolkit.Hardware.TurboSubModeWmi.IsSupported(); } catch { }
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
        bool knownNonGcuBackend = whitelisted || baolongdaT14Family || xingyao14Family || nucUmiFamily
            || wujieBoard == WujieBoardKind.Ip3;
        string tongfangSource = wujieBoard == WujieBoardKind.Ip3
            ? Ip3IdentitySource(board)
            : knownNonGcuBackend ? "dedicated-local-backend" : "unknown";
        bool tongfangFamily = !knownNonGcuBackend && ProbeTongfangFamily(board, model, processorVendor, whitelisted,
            hasTongfangNvram, hasNvidiaDgpu, hasUwacpiService, hasFunctionalMulong, hasEcEvidence, out tongfangSource);
        if (tongfangFamily && includeGcuFacts)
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
			WujieLnlFamily = wujieBoard != WujieBoardKind.Ip3 && !wujieApu && CpuVendor.IsIntel
				&& (model.Contains("无界", StringComparison.OrdinalIgnoreCase)
					|| model.Contains("WUJIE", StringComparison.OrdinalIgnoreCase)),
            GcuPayloadPresent = gcuPayloadPresent,
            GcuPayloadSource = gcuPayloadSource,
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
				+ " 无界LNL=" + (wujieBoard != WujieBoardKind.Ip3 && !wujieApu && CpuVendor.IsIntel
					&& (model.Contains("无界", StringComparison.OrdinalIgnoreCase) || model.Contains("WUJIE", StringComparison.OrdinalIgnoreCase)))
		};
	}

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
        CpuVendorKind processorVendor = CpuVendorKind.Unknown)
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
		bool tongfangFamily = ProbeTongfangFamily(boardText, modelText, processorVendor, whitelisted,
			hasTongfangNvram: false, hasNvidiaDgpu: false, hasUwacpiService: false, hasFunctionalMulong: false, hasEcEvidence: false,
			out string tongfangSource);
		return new MachineIdentity(boardText, boardSource, whitelisted, generationText, gcuInstalled,
			modelText, modelSource, mifsText, mifsClass, mifsClass,
			projectIdText, projectIdText.Length == 0 ? "unknown" : "test",
			variantText, variantFamily,
			wujieApu, "test", string.Empty)
		{
			TongfangFamily = wujieBoard != WujieBoardKind.Ip3 && tongfangFamily && !xingyaoBoard
				&& !IsBaolongdaT14(boardText, modelText) && !MatchesIntelNuc(processorVendor, boardText, modelText),
			ProcessorVendor = processorVendor,
			Xingyao14Family = xingyaoBoard,
			Xingyao15Family = xingyao15,
            GcuPayloadPresent = gcuInstalled && gcuPayload,
			BaolongdaT14Family = wujieBoard != WujieBoardKind.Ip3 && IsBaolongdaT14(boardText, modelText),
			WujieBoard = wujieBoard,
			TongfangFamilySource = wujieBoard == WujieBoardKind.Ip3 ? Ip3IdentitySource(boardText) : tongfangSource,
			Summary = BuildSummary(boardText, boardSource, whitelisted, generationText, gcuInstalled,
				modelText, modelSource, mifsText, projectIdText,
				projectIdText.Length == 0 ? "unknown" : "test", variantText, variantFamily,
            wujieApu, "test", gcuPayload, "")
		};
	}

	private static string Ip3IdentitySource(string board) =>
		WujieBoardProbe.IsIp3Board(board) ? "ip3-arn39-board" : "ip3-acpi-devices";

	private static bool IsBaolongdaT14(string? board, string? model)
	{
		return T14Mold.IsMold(board ?? string.Empty, model ?? string.Empty, out string _);
	}

	private static bool ProbeTongfangFamily(string board, string model, CpuVendorKind processorVendor,
		bool whitelisted, bool hasTongfangNvram, bool hasNvidiaDgpu,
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
		// 判据顺序：NVRAM（厂商自己写的变量）> EC 布局证据 > 在线独显 > 服务/板号。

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
		if (hasNvidiaDgpu)
		{
			source = "nvidia-dgpu";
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
