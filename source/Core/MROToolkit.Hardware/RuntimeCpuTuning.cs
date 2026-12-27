using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;
using System.Threading;
using MROToolkit.Helpers;
using MROToolkit.Properties;
using PawnIO;

namespace MROToolkit.Hardware;

// Intel 电压偏移只在手动调节中使用，按核心/缓存域检测能力并回读确认。
// CO/OC/power 通路调用源自 g-helper / ZenStates-Core / RyzenAdj 的 SMU 命令表；
// 来源与许可见 RyzenSmuService.cs 和 THIRD-PARTY-NOTICES.md。本文件不新增 SMU 命令 ID。
internal sealed partial class RuntimeCpuTuning : IDisposable
{
	internal static readonly object SyncRoot = new object();

	private PawnIOWrapper _io = new PawnIOWrapper();

	private RyzenSmuService? _smu;

	//  intel（⑦B）：Intel OC 邮箱（惰性构造 —— 只有真 Intel 且模块载入成功才有值）。
	private IntelOcMailbox? _intel;

	private readonly HashSet<string> _changed = new HashSet<string>();

	private readonly HashSet<string> _denied = new HashSet<string>();

	private CpuTuningProbe? _probe;

	//  fmax: 最近一次探针得到的 FMax 能力 + 只读回读（null = 这次探针没能判定）。
	// UI 的 FMax 行只读它，不自己发命令。
	private CpuFMaxProbe? _fmax;
	private CpuCurrentLimitsProbe? _currentLimits;
	private int[]? _expectedCo;
	private static volatile CpuTuningResult? _paused;

	internal static string? ConflictDetail => _paused?.Detail;

	private static CpuTuningResult Pause(string parameter)
	{
		var result = new CpuTuningResult(false, false, parameter + " 回读发生变化或无法确认，已暂停 CPU 调节。请关闭其他调节软件并重新读取。");
		_paused = result;
		Logger.WriteError("[cpu-tuning] " + result.Detail);
		return result;
	}

	internal CpuTuningProbe RefreshAfterConflict(bool intel)
	{
		lock (SyncRoot)
		{
			var probe = ProbeCore(intel);
			if (intel ? probe.Options.Any(option => option.CanWrite) :
				_smu != null && (probe.Options.Count > 0 || probe.FMax?.Current != null) &&
				(!probe.Options.Any(o => o.Id == "amd-co") || !RyzenSmuService.SupportsCurveRead(_smu.CpuCodeName) || _expectedCo != null) &&
				(probe.FMax?.Capability != FMaxCapability.ReadWrite || probe.FMax.Current.HasValue))
				_paused = null;
			return probe;
		}
	}

	private bool MatchesCo(IReadOnlyList<int?> actual)
	{
		if (_expectedCo == null || actual.Count > _expectedCo.Length) return false;
		for (int i = 0; i < actual.Count; i++)
			if (actual[i] != _expectedCo[i]) return false;
		return true;
	}

	private bool CoUnchanged() => _smu != null && (!RyzenSmuService.SupportsCurveRead(_smu.CpuCodeName)
		|| MatchesCo(ReadPerCore(PerCoreCapacity)));

	private bool VerifyCoAfterWrite(int target)
	{
		if (!RyzenSmuService.SupportsCurveRead(_smu!.CpuCodeName)) return true;
		var current = ReadPerCore(PerCoreCapacity);
		if (current.Any(value => value != target)) return false;
		Thread.Sleep(150);
		if (!current.SequenceEqual(ReadPerCore(current.Count))) return false;
		_expectedCo = Enumerable.Repeat(target, current.Count).ToArray();
		return true;
	}

	private static readonly Lazy<RuntimeCpuTuning> Tuning = new(() => new RuntimeCpuTuning());

	internal static RuntimeCpuTuning Instance => Tuning.Value;

	internal static string? ManualTuningBlockReason()
	{
		if (IntelTuningConflict.IsThrottleStopActive(out string detail)) return detail;
		return IsIntel() && CheckIntelVoltageAvailability(out detail) != null ? detail : null;
	}

	internal static bool HasIntelMsrConflict(out string detail)
	{
		detail = "";
		if (!IsIntel())
		{
			return false;
		}
		if (IntelTuningConflict.IsThrottleStopActive(out detail))
		{
			return true;
		}
		IntelXtuState state = IntelTuningConflict.Check(out detail);
		if (state == IntelXtuState.Stopped)
		{
			detail = "";
			return false;
		}
		if (string.IsNullOrWhiteSpace(detail))
		{
			detail = state == IntelXtuState.Running
				? "Intel XTU 正在运行。"
				: "无法确认 Intel XTU 运行状态。";
		}
		return true;
	}

	internal static bool OwnsCurve { get; private set; }

	// ---------------------------------------------------------------------------------------
	// Debug visibility switch. LMECHREVO_FORCE_CPU_TUNING=1 forces the tuning entry and window
	// to be visible when capability detection reports no writable interface.
	// The switch only affects visibility. It does not change CanWrite, enable Apply/Reset,
	// or issue any voltage or clock write.
	// ---------------------------------------------------------------------------------------
	internal const string ForceEntryEnvironmentVariable = "LMECHREVO_FORCE_CPU_TUNING";

	internal const int IntelVoltageMinMv = -150;
	internal const int IntelVoltageMaxMv = 0;

	private static readonly (string Id, string LabelKey, int Domain, string SaveKey)[] IntelVoltageOptions =
	[
		("intel-core", "CpuTuneCore", 0, "cpu_intel_voltage_core_mv"),
		("intel-cache", "CpuTuneCache", 2, "cpu_intel_voltage_cache_mv")
	];

	private static bool? _forceEntry;

	internal static bool ForceEntry
	{
		get
		{
			bool? forceEntry = _forceEntry;
			if (!forceEntry.HasValue)
			{
				forceEntry = ReadForceEntry();
				_forceEntry = forceEntry;
			}
			return forceEntry.Value;
		}
	}

	private static bool ReadForceEntry()
	{
		try
		{
			string? text = Environment.GetEnvironmentVariable(ForceEntryEnvironmentVariable)?.Trim();
			if (string.IsNullOrEmpty(text))
			{
				return false;
			}
			if (text == "1")
			{
				return true;
			}
			return text.Equals("true", StringComparison.OrdinalIgnoreCase) || text.Equals("yes", StringComparison.OrdinalIgnoreCase) || text.Equals("on", StringComparison.OrdinalIgnoreCase);
		}
		catch
		{
			return false;
		}
	}

	// Entry point visibility. Capability based by default; the debug switch overrides it.
	// The entry remains visible when any option is writable. SKU filtering applies per option
	// inside Probe rather than disabling the entire entry.
	internal static bool EntryVisible
	{
		get
		{
			if (ForceEntry)
			{
				return true;
			}
			if (!X86Base.IsSupported)
			{
				return false;
			}
			// IsSupportedUV = CO route AND SKU tier allows it.
			// IsSupportedClock = fixed/limited-clock route only (no SKU filter, by design).
			if (CpuInfo.IsSupportedUV() || CpuInfo.IsSupportedUViGPU() || CpuInfo.IsSupportedClock())
			{
				return true;
			}
			return IsIntel();
		}
	}

	internal bool HasChanges
	{
		get
		{
			lock (SyncRoot)
			{
				return _changed.Count > 0;
			}
		}
	}

	//  fmax: 最近一次探针（Probe）得到的 FMax 结果（能力 + 只读回读）。
	// null = 本次探针没走到 SMU（缺驱动 / 非 AMD / 初始化失败）或还没探过。
	internal CpuFMaxProbe? FMaxProbe
	{
		get
		{
			lock (SyncRoot)
			{
				return _fmax;
			}
		}
	}

	internal CpuTuningProbe Probe() => ProbeCore(intelVoltagePanel: false);

	internal CpuTuningProbe ProbeIntelVoltage() => ProbeCore(intelVoltagePanel: true);

	private CpuTuningProbe ProbeCore(bool intelVoltagePanel)
	{
		lock (SyncRoot)
		{
			if (IsIntel() != intelVoltagePanel)
			{
				return new CpuTuningProbe(CpuInfo.Name, "CpuTuneUnsupported",
					"Intel voltage controls require the Intel CPU tuning panel.", []);
			}
			List<CpuTuningOption> optionList = new List<CpuTuningOption>();
			List<string> detailList = new List<string>();
			if (IntelTuningConflict.IsThrottleStopActive(out string conflict))
			{
				_fmax = null;
				_currentLimits = null;
				return Store("CpuTuneThrottleStopInUse", conflict, optionList);
			}
			if (intelVoltagePanel && CheckIntelVoltageAvailability(out string xtuDetail) is string blockedStatus)
			{
				return Store(blockedStatus, xtuDetail, optionList);
			}
			//  fmax: 每次探针都从"没有 FMax 结论"重新开始 —— 上次的结论不能跨探针存活
			// （否则"驱动被卸载后重探"会继续显示上一次的回读值）。
			_fmax = null;
			_currentLimits = null;
			try
			{
				if (!X86Base.IsSupported)
				{
					return Store("CpuTuneUnsupported", "x64 required", optionList);
				}
				PawnIOWrapper.ConnectResult connectResult = _io.Connect();
				if (connectResult != PawnIOWrapper.ConnectResult.OK)
				{
					return Store(connectResult switch
					{
						PawnIOWrapper.ConnectResult.AccessDenied => "CpuTuneAdminRequired", 
						PawnIOWrapper.ConnectResult.NotInstalled => "CpuTuneDriverMissing", 
						_ => "CpuTuneProbeFailed", 
					}, connectResult.ToString(), optionList);
				}
				if (!intelVoltagePanel && CpuInfo.IsAMD)
				{
					RyzenSmuService? smu = _smu;
					if (smu == null || !smu.IsInitialized)
					{
						_smu?.Dispose();
						_smu = new RyzenSmuService();
					}
					if (!_smu.Initialize(Assembly.GetExecutingAssembly()))
					{
						return Store("CpuTuneProbeFailed", "RyzenSMU initialization rejected", optionList);
					}
					// SKU 过滤仅拒绝 amd-co，不整体禁用该平台的 CPU 调节能力。
					// amd-co：CurveCommand 存在且 SKU 放行时 CanWrite 为 true；被拒绝时仍列出选项并附带原因。
					// amd-clock：不经过 SKU 过滤，ClockCommand 存在即可写。
					// SKU 族名单覆盖 Zen4 APU 与 Zen5 APU。
					string? skuRejection = CpuInfo.SkuTuningRejection(_smu.CpuCodeName);
					bool curveCommandPresent = RyzenSmuService.CurveCommand(_smu.CpuCodeName).HasValue;
					// Detail：第一层信息（代号 + SMU 版本）恒定；随后按选项补充说明。
					string text2 = $"{_smu.CpuCodeName}; SMU 0x{_smu.SmuVersion:X}";
					if (curveCommandPresent)
					{
						// ======================================================================
						//  coread: CO 回读（只读，且只在这里读一次）。
						//
						// 为什么放在 Probe：这里本来就是"检测能力"的入口（UI 按钮 / --cpu-tuning-probe
						// / 窗口打开时各一次），不是轮询路径。每核一条 SMU 命令（8 核 = 8 条），
						// 绝不放进定时刷新。
						//
						// 三种结果分别对应 UI 三种文案（不伪造 0）：
						//   * 平台没有读命令（Renoir/VanGogh...） -> Current=null + CpuTuneNoReadCmd
						//   * 有命令但读失败/解不出 CO 步数 -> Current=null + CpuTuneReadFailed
						//   * 读到了 -> Current=值 + CoreReadback=逐核值
						//     （逐核不一致时 Current=null，UI 显示范围，数值框回退到 0）
						// ======================================================================
						List<int>? coreMargins = null;
						_expectedCo = null;
						if (!RyzenSmuService.SupportsCurveRead(_smu.CpuCodeName))
						{
							text2 += "; CO readback: no read command for this codename";
						}
						else
						{
							int coreCount = CpuInfo.PhysicalCoreCount;
							List<int> values = new List<int>(coreCount);
							bool readFailed = false;
							for (int core = 0; core < coreCount; core++)
							{
								SmuStatus readStatus = _smu.ReadCurveMargin(core, out uint[] readResponse);
								int? margin = ((readStatus == SmuStatus.OK) ? RyzenSmuService.DecodeCurveMargin(readResponse[0]) : ((int?)null));
								if (!margin.HasValue)
								{
									readFailed = true;
									text2 += $"; CO readback failed at core {core} (SMU: {readStatus} (0x{(uint)readStatus:X2}), resp 0x{readResponse[0]:X8})";
									break;
								}
								values.Add(margin.Value);
							}
							if (!readFailed && values.Count > 0)
							{
								coreMargins = values;
								_expectedCo = values.ToArray();
								text2 += $"; CO readback per core [{string.Join(", ", values)}] (SMU current state, this boot only)";
							}
						}
						decimal? current = null;
						if (coreMargins != null && coreMargins.All((int v) => v == coreMargins[0]))
						{
							current = coreMargins[0];
						}
						// ==========================================================================
						// 每核负压写命令按可用性放行，判据只有两条：
						//     (a) 该代号在 SMU 参考里有每核写命令（CurvePerCoreCommand 有值）；
						//     (b) SKU 层级没有被锁（与 amd-co 的 CanWrite 同一把锁）。
						//    不再有"已实测 / SMU 声明·未实测"的分档标注。
						//    只有 Vermeer 是台式机实测过的；其余代号靠 ApplyPerCore 的
						//     "写前基线 + 逐核回读 + 不一致则全量回写"兜住（那是安全网，不是档位）。
						// ==========================================================================
						(bool, uint)? perCoreCommand = RyzenSmuService.CurvePerCoreCommand(_smu.CpuCodeName);
						// SKU 层级只作为界面提示，不再否决写入：不支持电压调节的 SKU 由固件自己拒绝，
// 软件照常下发，避免把「厂商声明不支持」当成「一定不能写」。
					bool perCoreWrite = perCoreCommand.HasValue;
					string? skuNote = (skuRejection == null) ? null : "当前 SKU 不支持电压调节功能";
						bool perCoreReadback = RyzenSmuService.SupportsPerCoreReadback(_smu.CpuCodeName);
						if (perCoreWrite)
						{
							text2 += (string.Format("; per-core CO write: {0} 0x{1:X2} per core (arg0 = core << 20) available",
								perCoreCommand!.Value.Item1 ? "PSMU" : "MP1", perCoreCommand.Value.Item2)
								+ (perCoreReadback
									? "; per-core readback available -> writes are verified per core"
									: "; no per-core read command for this codename -> writes cannot be read back")
								+ "; all-core CO input box removed, use the per-core matrix");
						}
						else if (perCoreCommand.HasValue)
						{
							text2 += "; per-core CO write: available (the current SKU does not declare voltage tuning support; writes are still sent)";
						}
						else
						{
							//  这句只在真的没有每核命令时出现（不是"未实测"的意思）。
							text2 += "; per-core CO write: this codename has no per-core write command in the SMU reference"
								+ (curveCommandPresent ? " (all-core CO write only)" : " (no CO write path at all)");
						}
						// SKU 锁定只限制写入，仍允许读取当前值；可读不代表可写。
						// CanWrite 同时接受每核写路径，使仅有每核写命令的代号也能显示 CO 输入口。
						bool coWritable = curveCommandPresent || perCoreCommand.HasValue;
        (int coMin, int coMax) = CoRange();
        // perCoreWrite 必须真的传进选项对象：漏传时 PerCoreWrite 恒 false，
        // 窗口会把矩阵判成"被 SKU 锁定"、写入路径也拒绝下发每核 CO。
        optionList.Add(new CpuTuningOption("amd-co", "CpuTuneCurve", coMin, coMax, "CO", current,
            CanWrite: coWritable, CoreReadback: coreMargins, PerCoreWrite: perCoreWrite, Note: skuNote));
					}
					bool clockAvailable = RyzenSmuService.SupportsClock(_smu.CpuCodeName);
					if (clockAvailable)
					{
						//  coread: 固定/限制频率确实没有 Getter（旧版也只有 Set*），
						// 这里给一个专门的说明键，免得和"CO 不可回读"混为一谈。
						optionList.Add(new CpuTuningOption("amd-clock", "CpuTuneClock", 1000m, RyzenSmuService.MaximumClock(_smu.CpuCodeName), "MHz", null, CanWrite: true, null, "CpuTuneClockNoReadback"));
					}
					// 只要还有 CO 写路径（全核或每核）被 SKU 锁掉就说明原因；
					// 原实现这里只认 curveCommandPresent，现在"只写每核"的代号也要能说清为什么不可写。
					bool anyCoRoute = curveCommandPresent || RyzenSmuService.SupportsPerCoreCurve(_smu.CpuCodeName);
					if (anyCoRoute && skuRejection != null)
					{
						// CO 被 SKU 层级锁掉，但其它选项（固定/限制频率）不受影响。
						text2 += $"; amd-co unavailable: {skuRejection}";
						if (clockAvailable)
						{
							text2 += "; fixed/limited clock is still available for this SKU";
						}
					}
					if (optionList.Count == 0)
					{
						text2 += "; no SMU curve/clock command for this codename";
					}
					// 将本次会话中固件拒绝过的选项写入 Detail，便于界面和探针解释禁用原因。
					if (_denied.Count > 0)
					{
						text2 += "; firmware rejected in this session: " + string.Join(", ", _denied) + " (option disabled for this session, restart to retry)";
					}
					// ======================================================================
					//  fmax: FMax（PBO 最大频率）能力 + 只读回读。
					//
					// 放在 Probe 里，与 CO 回读同一个理由：这里本来就是"检测能力"的入口
					// （UI 按钮 / --cpu-tuning-probe / 窗口打开时各一次），不是轮询路径。
					// 一条邮箱命令，绝不放进定时刷新。
					//
					// 本探针只调用 GetBoostLimitFrequency；SetBoostLimitFrequencyAllCores 仅在用户点击应用时执行。
					// ======================================================================
					_fmax = ProbeFMax(_smu);
					text2 += "; FMax: " + _fmax.Detail;
					_currentLimits = ProbeCurrentLimits(_smu);
					text2 += "; Current limits: " + _currentLimits.Detail;
					// 状态键：有可写项 + 有被拒项 = 部分可用（CpuTuneSmuPartial）；全部可写 =
					// CpuTuneSmuReady；一个可写项都没有 = CpuTuneUnsupported。键名沿用旧版 CpuTune* 体系。
					string statusKey;
					if (optionList.Any((CpuTuningOption o) => o.CanWrite) || (_currentLimits != null && _currentLimits.Writable))
					{
						statusKey = (optionList.Any((CpuTuningOption o) => !o.CanWrite) ? "CpuTuneSmuPartial" : "CpuTuneSmuReady");
					}
					else
					{
						statusKey = "CpuTuneUnsupported";
					}
					return Store(statusKey, text2, optionList);
				}
				if (!intelVoltagePanel)
				{
					return Store("CpuTuneUnsupported", "Unknown CPU vendor", optionList);
				}
				if (_intel == null)
				{
					using Stream stream = PawnIOModuleLoader.Open("MROToolkit.IntelMSR.bin")
						?? throw new IOException("IntelMSR.bin missing");
					using MemoryStream memoryStream = new MemoryStream();
					stream.CopyTo(memoryStream);
					if (CheckIntelVoltageAvailability(out xtuDetail) is string loadBlockedStatus)
					{
						return Store(loadBlockedStatus, xtuDetail, optionList);
					}
					if (!_io.LoadModule(memoryStream.ToArray()))
					{
						return Store("CpuTuneProbeFailed", "Signed IntelMSR module rejected", optionList);
					}
					_intel = new IntelOcMailbox(_io.Execute,
						() => IntelTuningConflict.IsThrottleStopActive(out string detail) ? detail : null);
				}
				foreach (var (id, labelKey, domain, _) in IntelVoltageOptions)
				{
					try
					{
						IntelOcDomain value = _intel.Probe(domain);
						optionList.Add(new CpuTuningOption(id, labelKey, IntelVoltageMinMv, IntelVoltageMaxMv,
							"mV", value.OffsetMv, value.VoltageSupported && !_denied.Contains(id)));
						detailList.Add($"{id}: offset={value.OffsetMv:F3} mV, voltageSupported={value.VoltageSupported}");
					}
					catch (Exception ex)
					{
						detailList.Add($"{id}: {ex.Message}");
					}
				}
				if (_denied.Count > 0)
				{
					detailList.Add("Firmware rejected in this session: " + string.Join(", ", _denied));
				}
				int writable = optionList.Count(option => option.CanWrite);
				string intelStatus = writable == IntelVoltageOptions.Length ? "CpuTuneIntelReady"
					: writable > 0 ? "CpuTuneIntelPartial"
					: optionList.Count == 0 ? "CpuTuneProbeFailed" : "CpuTuneUnsupported";
				return Store(intelStatus, string.Join(Environment.NewLine, detailList), optionList);
			}
			catch (Exception ex)
			{
				Logger.WriteLine("CPU tuning probe: " + ex);
				return Store("CpuTuneProbeFailed", ex.Message, optionList);
			}
		}
	}

	private static string? CheckIntelVoltageAvailability(out string detail)
	{
		if (IntelTuningConflict.IsThrottleStopActive(out detail)) return "CpuTuneThrottleStopInUse";
		return IntelTuningConflict.Check(out detail) switch
		{
			IntelXtuState.Stopped => null,
			IntelXtuState.Running => "CpuTuneIntelInUse",
			_ => "CpuTuneIntelXtuUnknown"
		};
	}

	private CpuTuningProbe Store(string key, string detail, List<CpuTuningOption> options)
	{
		//  fmax: 把本次探针的 FMax 结论一并带走（_fmax 在非 AMD / 前置条件不满足时恒为 null）。
		return _probe = new CpuTuningProbe(CpuInfo.Name, key, detail, options, _fmax, _currentLimits);
	}

	// ==========================================================================================
	//  fmax: FMax（PBO 最大频率）探针 —— 只读。
	//
	// 三种情形分得开（UI 三种文案，不伪造数值）：
	//   * 代号不在能力表（None） -> 不读、不写，说明"该代号没有 FMax 邮箱命令"；
	//   * 只有写、没有读（ShimadaPeak） -> 不猜也不试读，说明"可写但无法回读校验"；
	//   * 有读命令 -> 真读一条，成功给值（含原始 response[0]），失败给固件状态码。
	//
	// 参数单位尚未确认，因此同时记录掩码后的值与原始 response[0]，便于后续校验。
	// ==========================================================================================
	private CpuFMaxProbe ProbeFMax(RyzenSmuService smu)
	{
		FMaxSpec? spec = RyzenSmuService.ResolveFMax(smu.CpuCodeName);
		if (!spec.HasValue)
		{
			return new CpuFMaxProbe(FMaxCapability.None, null, 0u,
				$"not supported on {smu.CpuCodeName} (no FMax mailbox command; read or write); no command sent");
		}
		FMaxCapability capability = spec.Value.Capability;
		if (spec.Value.GetCommand == 0)
		{
			// ShimadaPeak：只有写。没有读命令就不猜 ID 盲试（沿用本仓库既有规矩）。
			return new CpuFMaxProbe(capability, null, 0u,
				$"write-only on {smu.CpuCodeName} (Set 0x{spec.Value.SetCommand:X2}); no read command -> read-back verification unavailable");
		}
		Stopwatch stopwatch = Stopwatch.StartNew();
		SmuStatus status = smu.GetBoostLimitFrequency(out uint[] response);
		stopwatch.Stop();
		uint raw = response[0];
		if (status != SmuStatus.OK)
		{
			string failed = $"read failed on {smu.CpuCodeName} (Get 0x{spec.Value.GetCommand:X2}, arg0=0x{spec.Value.ReadArgument:X8}): "
				+ $"{DescribeFMaxStatus(status)}, response[0] 0x{raw:X8}, {stopwatch.ElapsedMilliseconds} ms";
			Logger.WriteLine("[cpu-fmax] " + failed);
			return new CpuFMaxProbe(capability, null, raw, failed);
		}
		// 解码掩码与写入的打包掩码一致（EncodeFMaxArg = 低 20 位），这样"写后回读比对"才有意义。
		decimal decoded = raw & 0xFFFFFu;
		// 第一次成功读取就把这个值记成"原值"（cpu_fmax_baseline），
		// 供「重置」恢复。只记一次 —— 之后用户用别的工具改 FMax 也不会把原值冲掉。
		CaptureFMaxBaselineIfMissing((int)decoded, "first successful read");
		string ok = $"read OK on {smu.CpuCodeName} (Get 0x{spec.Value.GetCommand:X2}, arg0=0x{spec.Value.ReadArgument:X8}): "
			+ $"response[0] 0x{raw:X8} -> 0xFFFFF mask = {decoded}; capability {capability}, {stopwatch.ElapsedMilliseconds} ms"
			+ $"; baseline {FMaxBaselineValue?.ToString() ?? "none"} MHz (cpu_fmax_baseline, restored by Reset)";
		Logger.WriteLine("[cpu-fmax] " + ok);
		return new CpuFMaxProbe(capability, decoded, raw, ok);
	}

	private CpuCurrentLimitsProbe ProbeCurrentLimits(RyzenSmuService smu)
	{
		if (!RyzenSmuService.SupportsCurrentLimitWrites(smu.CpuCodeName))
		{
			return new CpuCurrentLimitsProbe(false, false, null, null,
				CurrentLimitMinimum, CurrentLimitMaximum,
				$"not supported on {smu.CpuCodeName} (no TDC/EDC write command); no command sent");
		}
		try
		{
			SmuPowerSnapshot? snapshot = smu.GetPowerSnapshot(writeLog: false);
			decimal? tdc = snapshot?.TdcAmps;
			decimal? edc = snapshot?.EdcAmps;
			if (tdc.HasValue)
			{
				CaptureCurrentBaselineIfMissing(tdc: true, (int)tdc.Value, "first successful read");
			}
			if (edc.HasValue)
			{
				CaptureCurrentBaselineIfMissing(tdc: false, (int)edc.Value, "first successful read");
			}
			string detail = $"TDC/EDC supported on {smu.CpuCodeName}; "
				+ (snapshot == null
					? "PM table read failed (write still available, read-back unavailable)"
					: $"PM table 0x{snapshot.TableVersion:X6}, TDC={(tdc.HasValue ? tdc.Value + "A" : "unreadable")}, "
						+ $"EDC={(edc.HasValue ? edc.Value + "A" : "unreadable")}");
			Logger.WriteLine("[cpu-current] " + detail);
			return new CpuCurrentLimitsProbe(true, true, tdc, edc, CurrentLimitMinimum, CurrentLimitMaximum, detail);
		}
		catch (Exception ex)
		{
			string detail = "PM table read failed: " + ex.Message + " (write still available, read-back unavailable)";
			Logger.WriteLine("[cpu-current] " + detail);
			return new CpuCurrentLimitsProbe(true, true, null, null, CurrentLimitMinimum, CurrentLimitMaximum, detail);
		}
	}

	private static void CaptureCurrentBaselineIfMissing(bool tdc, int amps, string source)
	{
		string key = tdc ? TdcBaselineKey : EdcBaselineKey;
		if (AppConfig.Exists(key))
		{
			return;
		}
		if (!IsValidCurrentLimit(amps))
		{
			Logger.WriteLine($"[cpu-current] baseline NOT captured ({source}): {amps} A is outside {CurrentLimitMinimum}..{CurrentLimitMaximum}; Reset will report it as unknown");
			return;
		}
		AppConfig.Set(key, amps);
		AppConfig.Flush();
		Logger.WriteLine($"[cpu-current] baseline captured ({source}): {(tdc ? "TDC" : "EDC")} {amps} A -> {key}");
	}

	// 将固件状态码转换为可读文本，避免失败时只返回原始数值。
	private static string DescribeFMaxStatus(SmuStatus status)
	{
		string meaning = status switch
		{
			SmuStatus.OK => "OK",
			SmuStatus.CmdRejectedBusy => "rejected: busy (retry later)",
			SmuStatus.CmdRejectedPrereq => "rejected: prerequisite not met",
			SmuStatus.UnknownCmd => "rejected: unknown command (no such mailbox command on this firmware)",
			SmuStatus.Failed => "failed",
			_ => "unrecognized firmware status",
		};
		return $"{status} (0x{(uint)status:X2}, {meaning})";
	}

	// FMax 输入框的允许区间（与 CpuTuningForm 里那个框的 Minimum/Maximum 一致）。
	//  这是"照参考实现当绝对 MHz"的判据；参数语义未确认，见 RyzenSmuService 的 FMax 小节。
	internal const decimal FMaxMinimum = 0m;

	internal const decimal FMaxMaximum = 10000m;

	internal const decimal CurrentLimitMinimum = 1m;

	internal const decimal CurrentLimitMaximum = 500m;

	// ==========================================================================================
	// FMax 持久化与 CO 共用 AppConfig，并按机型作用域存储。
	//
	// FMax 的持久化 —— 复用与 CO 同一份 AppConfig（同样登记进
	// ModelScopedConfig.ExactMachineScopedKeys = 按机型作用域，绝不把 A 机器的值带到 B 机器）：
	//   * cpu_fmax_baseline —— 原值：第一次成功回读到的那个值。只在"还没有记录"时写一次
	//     （首次成功读取，或第一次写入之前的兜底回读）；「重置」只把它写回去。
	//      判据必须诚实：别的工具先改过 FMax 的机器上，这个值是"上次读到的原值"，不是出厂值，
	//        所以 UI 一律写「上次读到的原值」，绝不许写成"出厂默认"。
	//   * cpu_fmax_saved —— 保存的 FMax 值，由读取和开机自动应用重放。
	//
	//  参数语义未确认（绝对 MHz vs 偏移）这一点没有变：这里存的就是同一个判据的原始数字，
	//    语义确认后要改的是打包/单位，不是这一份持久化格式。
	// ==========================================================================================
	internal const string FMaxBaselineKey = "cpu_fmax_baseline";

	internal const string FMaxSavedKey = "cpu_fmax_saved";

	internal const string TdcBaselineKey = "cpu_tdc_baseline";

	internal const string EdcBaselineKey = "cpu_edc_baseline";

	internal const string TdcSavedKey = "cpu_tdc_saved";

	internal const string EdcSavedKey = "cpu_edc_saved";

	// 本进程里 FMax 是否真的被 SMU 接受过（「重置」据此判断"有没有东西需要恢复"）。
	private bool _fmaxApplied;

	// 记录到的 FMax 原值（null = 还没有成功读到过 -> 「重置」不猜值，UI 照实说"未知"）。
	internal static int? FMaxBaselineValue => AppConfig.Exists(FMaxBaselineKey) ? AppConfig.Get(FMaxBaselineKey) : null;

	internal static int? TdcBaselineValue => AppConfig.Exists(TdcBaselineKey) ? AppConfig.Get(TdcBaselineKey) : null;

	internal static int? EdcBaselineValue => AppConfig.Exists(EdcBaselineKey) ? AppConfig.Get(EdcBaselineKey) : null;

	// 已保存的 FMax 值（null = 未保存过）。
	internal static int? LoadSavedFMax()
	{
		return AppConfig.Exists(FMaxSavedKey) ? AppConfig.Get(FMaxSavedKey) : null;
	}

	internal static int? LoadSavedTdc()
	{
		return AppConfig.Exists(TdcSavedKey) ? AppConfig.Get(TdcSavedKey) : null;
	}

	internal static int? LoadSavedEdc()
	{
		int? edc = AppConfig.Exists(EdcSavedKey) ? AppConfig.Get(EdcSavedKey) : null;
		return NormalizeEdcAgainstTdc(LoadSavedTdc(), edc);
	}

	private static int? NormalizeEdcAgainstTdc(int? tdcAmps, int? edcAmps)
	{
		if (!tdcAmps.HasValue || !edcAmps.HasValue || edcAmps.Value >= tdcAmps.Value)
		{
			return edcAmps;
		}
		Logger.WriteLine($"[cpu-current] EDC {edcAmps.Value} A is below TDC {tdcAmps.Value} A; EDC normalized to {tdcAmps.Value} A");
		return tdcAmps;
	}

	// 「保存」按钮的 FMax 那一半：只写配置文件，不碰 SMU（与 SaveSettings 同一套做法）。
	// 返回 false = 值不在允许区间（与 ApplyFMax 同一把尺子），一个字节都没写。
	internal static bool SaveFMax(int mhz)
	{
		if ((decimal)mhz < FMaxMinimum || (decimal)mhz > FMaxMaximum)
		{
			Logger.WriteLine($"[cpu-fmax] save refused: {mhz} MHz is outside {FMaxMinimum}..{FMaxMaximum}");
			return false;
		}
		AppConfig.Set(FMaxSavedKey, mhz);
		AppConfig.Flush();
		Logger.WriteLine($"[cpu-fmax] saved: {mhz} MHz -> {FMaxSavedKey} (machine-scoped)");
		return true;
	}

	internal static bool SaveCurrentLimits(int? tdcAmps, int? edcAmps)
	{
		edcAmps = NormalizeEdcAgainstTdc(tdcAmps ?? (edcAmps.HasValue ? LoadSavedTdc() : null), edcAmps);
		bool ok = true;
		if (tdcAmps.HasValue)
		{
			if (!IsValidCurrentLimit(tdcAmps.Value))
			{
				ok = false;
			}
			else
			{
				AppConfig.Set(TdcSavedKey, tdcAmps.Value);
			}
		}
		if (edcAmps.HasValue)
		{
			if (!IsValidCurrentLimit(edcAmps.Value))
			{
				ok = false;
			}
			else
			{
				AppConfig.Set(EdcSavedKey, edcAmps.Value);
			}
		}
		if (ok)
		{
			AppConfig.Flush();
		}
		if (tdcAmps.HasValue || edcAmps.HasValue)
		{
			Logger.WriteLine($"[cpu-current] saved: TDC={tdcAmps?.ToString() ?? "-"} A, EDC={edcAmps?.ToString() ?? "-"} A -> {TdcSavedKey}/{EdcSavedKey}");
		}
		return ok;
	}

	private static bool IsValidCurrentLimit(int amps)
	{
		return amps >= CurrentLimitMinimum && amps <= CurrentLimitMaximum;
	}

	// FMax 原值只在"还没有记录"时写一次。mhz = 与写入/回读同一个掩码判据（低 20 位）的数值。
	// 明显不合理的读值（越界）不记 —— 宁可"没有原值"（「重置」会照实说未知），也不记一个垃圾值。
	private static void CaptureFMaxBaselineIfMissing(int mhz, string source)
	{
		if (AppConfig.Exists(FMaxBaselineKey))
		{
			return;
		}
		if ((decimal)mhz < FMaxMinimum || (decimal)mhz > FMaxMaximum)
		{
			Logger.WriteLine($"[cpu-fmax] baseline NOT captured ({source}): {mhz} MHz is outside {FMaxMinimum}..{FMaxMaximum}; Reset will report it as unknown");
			return;
		}
		AppConfig.Set(FMaxBaselineKey, mhz);
		AppConfig.Flush();
		Logger.WriteLine($"[cpu-fmax] baseline captured ({source}): {mhz} MHz -> {FMaxBaselineKey} (machine-scoped); this is the value Reset restores");
	}

	// 能力分类器说这个代号能不能写（ReadWrite / WriteNoReadback）。
	private static bool IsFMaxWritable(FMaxCapability capability)
	{
		return capability == FMaxCapability.ReadWrite || capability == FMaxCapability.WriteNoReadback;
	}

	// 最近一次探针的能力里含写路径（UI 的门控用它；真正的写入守卫仍在 ApplyFMax 里）。
	//  与下面 FMaxRestorePending 同理故意不取 SyncRoot：引用/bool 的单次读是原子的，
	//    而这两个属性是 UI 线程在 UpdateSelection 里频繁调用的；取锁会与"持有 SyncRoot 且
	//    在锁内做 Program.settingsForm.Invoke（Toast）"的后台开机自动应用线程互相等待 = 死锁。
	internal bool FMaxWritableCapability
	{
		get
		{
			CpuFMaxProbe? fmax = _fmax;
			return fmax != null && IsFMaxWritable(fmax.Capability);
		}
	}

	// 本进程里 FMax 被写成功过（UI 的「重置」提示按它分档）。同上：原子读，不取锁。
	internal bool FMaxAppliedThisSession => _fmaxApplied;

	// 「重置」在 FMax 上有没有事可做（UI 用它决定「重置」按钮要不要亮）：
	//   * 当前设备不能写 FMax（只读 / 不支持 / 还没探到）-> false（重置根本不碰它）；
	//   * 本进程写过 FMax -> true（哪怕没有原值，也得让用户点得到"为什么恢复不了"）；
	//   * 有原值且当前回读与之不同 -> true（别人改过 / 上次开机留下的差异）。
	//  不取 SyncRoot：理由是上面那一条（UI 热路径 + 锁内 Invoke 的死锁风险）；读到的 `_fmax`
	//    要么是本次探针的旧值要么是新值，两种都不会让按钮状态变得不安全（最终写命令前的守卫在
	//    ApplyFMax / ResetAll 里，那一层始终在 SyncRoot 内并重新读结论）。
	internal bool FMaxRestorePending
	{
		get
		{
			CpuFMaxProbe? fmax = _fmax;
			if (fmax == null || !IsFMaxWritable(fmax.Capability))
			{
				return false;
			}
			if (_fmaxApplied)
			{
				return true;
			}
			int? baseline = FMaxBaselineValue;
			return baseline.HasValue && fmax.Current.HasValue && (int)fmax.Current.Value != baseline.Value;
		}
	}

	// ==========================================================================================
	//  fmax: FMax（PBO 最大频率）写入路径。
	//
	// 守卫先行（与本仓库既有的"代号守卫"同一写法）：能力分类器说该代号不能写
	// （ReadOnly / None / 还没探过 / SMU 没初始化）-> 直接返回失败，一条 SMU 命令都不发。
	//
	// 写后一定回读（除非该代号根本没有读命令 = ShimadaPeak），并把固件状态码
	// （0x01 OK / 0xFC busy / 0xFD prerequisite / 0xFE unknown cmd / 0xFF failed）原样带进
	// 结果文本里给用户看 —— 要求"绝不静默失败"。
	//
	// 持久化与恢复规则：
	//   * 开机自动应用只重放 cpu_fmax_saved，并要求能力可写且 cpu_co_auto_apply 已开启；
	//   * 重置时恢复 cpu_fmax_baseline；没有原值时不发送命令，也不猜测写入值；
	//   * FMax 使用独立的 _fmaxApplied 状态，不进入 _changed，避免与 CO 或固定频率的恢复路径混淆。
	//
	//  参数语义未确认：写的是 `mhz & 0xFFFFF`（照参考实现），回读比对也用同一掩码，
	//    所以"匹配/不匹配"的结论在两种语义下都成立（比对的是 SMU 自己存的那 20 位）。
	// ==========================================================================================
	internal CpuTuningResult ApplyFMax(decimal mhz)
	{
		lock (SyncRoot)
		{
			if (_paused is { } paused) return paused;
			if (IntelTuningConflict.IsThrottleStopActive(out string conflict)) return new(false, false, conflict);
			if (IsIntel())
			{
				return new CpuTuningResult(false, false, "FMax is available only on supported AMD CPUs.");
			}
			CpuFMaxProbe? fmax = _fmax;
			if (fmax == null)
			{
				return new CpuTuningResult(Success: false, Verified: false, "FMax: no capability result yet (run Detect first); no command sent.");
			}
			if (fmax.Capability == FMaxCapability.None)
			{
				return new CpuTuningResult(Success: false, Verified: false, "FMax: not supported on this CPU (no PBO mailbox command for this codename); no command sent.");
			}
			if (fmax.Capability == FMaxCapability.ReadOnly)
			{
				return new CpuTuningResult(Success: false, Verified: false, "FMax: read-only on this CPU (no FMax write command for this codename); no command sent.");
			}
			if (mhz < FMaxMinimum || mhz > FMaxMaximum || mhz != decimal.Truncate(mhz))
			{
				return new CpuTuningResult(Success: false, Verified: false, $"FMax value {mhz} is outside the permitted range {FMaxMinimum}..{FMaxMaximum} MHz; no command sent.");
			}
			if (_smu == null || !_smu.IsInitialized)
			{
				return new CpuTuningResult(Success: false, Verified: false, "FMax: the SMU service is not initialized; no command sent.");
			}
			FMaxSpec? spec = RyzenSmuService.ResolveFMax(_smu.CpuCodeName);
			if (!spec.HasValue || spec.Value.SetCommand == 0)
			{
				// 与能力结论矛盾（理论上到不了这里）：仍然按"不能写"处理，不发命令。
				return new CpuTuningResult(Success: false, Verified: false, $"FMax: no write command for {_smu.CpuCodeName}; no command sent.");
			}
			// 第一次写入之前必须有原值可恢复 —— 探针那次读失败
			// （所以还没有记录）时在这里补一次只读回读，把"写之前的样子"记下来。
			// 补读也失败 -> 不记（宁可没有原值、「重置」照实说未知，也不记一个猜的值）。
			if (spec.Value.GetCommand != 0)
			{
				if (_smu.GetBoostLimitFrequency(out uint[] preResponse) != SmuStatus.OK
					|| fmax.Current != RyzenSmuService.EncodeFMaxArg(preResponse[0])) return Pause("FMax");
				CaptureFMaxBaselineIfMissing((int)fmax.Current.Value, "pre-write read");
			}
			uint arg = RyzenSmuService.EncodeFMaxArg((uint)mhz);
			Stopwatch stopwatch = Stopwatch.StartNew();
			if (IntelTuningConflict.IsThrottleStopActive(out string boostConflict)) return new(false, false, boostConflict);
			SmuStatus writeStatus = _smu.SetBoostLimitFrequencyAllCores((uint)mhz);
			Logger.WriteLine($"[cpu-fmax] write {mhz} MHz -> {_smu.CpuCodeName} Set 0x{spec.Value.SetCommand:X2} (mailbox 0x{spec.Value.MailboxCommand:X}) arg0=0x{arg:X8}: {DescribeFMaxStatus(writeStatus)}");
			if (writeStatus != SmuStatus.OK)
			{
				stopwatch.Stop();
				return new CpuTuningResult(Success: false, Verified: false,
					$"FMax write rejected by the firmware: {DescribeFMaxStatus(writeStatus)}; "
					+ $"Set 0x{spec.Value.SetCommand:X2}, arg0=0x{arg:X8} ({mhz} MHz), {stopwatch.ElapsedMilliseconds} ms");
			}
			if (spec.Value.GetCommand == 0)
			{
				// ShimadaPeak：可写但没有回读命令 —— 如实说"无法校验"，绝不假装 verified。
				stopwatch.Stop();
				_fmaxApplied = true;
				Logger.WriteLine($"[cpu-fmax] write accepted, read-back unavailable ({_smu.CpuCodeName} has no FMax read command)");
				return new CpuTuningResult(Success: true, Verified: false,
					$"FMax write accepted: {DescribeFMaxStatus(writeStatus)}, arg0=0x{arg:X8} ({mhz} MHz). "
					+ $"Read-back verification is unavailable: {_smu.CpuCodeName} has no FMax read command. "
					+ $"Semantics of this parameter is unconfirmed (absolute MHz vs offset), {stopwatch.ElapsedMilliseconds} ms");
			}
			SmuStatus readStatus = _smu.GetBoostLimitFrequency(out uint[] response);
			stopwatch.Stop();
			uint raw = response[0];
			uint readBack = RyzenSmuService.EncodeFMaxArg(raw);
			bool readOk = readStatus == SmuStatus.OK;
			if (!readOk || readBack != (uint)mhz) return Pause("FMax");
			Thread.Sleep(150);
			if (_smu.GetBoostLimitFrequency(out uint[] settled) != SmuStatus.OK
				|| RyzenSmuService.EncodeFMaxArg(settled[0]) != readBack) return Pause("FMax");
			_fmax = fmax with { Current = readBack, RawResponse = settled[0] };
			string detail = $"FMax: wrote {mhz} MHz (Set 0x{spec.Value.SetCommand:X2}, arg0=0x{arg:X8}) -> {DescribeFMaxStatus(writeStatus)}; "
				+ $"read back (Get 0x{spec.Value.GetCommand:X2}) -> {DescribeFMaxStatus(readStatus)}, response[0]=0x{raw:X8} (0xFFFFF mask = {readBack}) "
				+ $"-> match, {stopwatch.ElapsedMilliseconds} ms";
			Logger.WriteLine("[cpu-fmax] " + detail);
			// 写入被接受即 Success=true；Verified 只在"回读到了且与写入值一致"时为真。
			_fmaxApplied = true;
			return new CpuTuningResult(Success: true, Verified: true, detail);
		}
	}

	internal CpuTuningResult ApplyTdcLimit(int amps)
	{
		return ApplyCurrentLimit(tdc: true, amps);
	}

	internal CpuTuningResult ApplyEdcLimit(int amps)
	{
		return ApplyCurrentLimit(tdc: false, amps);
	}

	private CpuTuningResult ApplyCurrentLimit(bool tdc, int amps)
	{
		lock (SyncRoot)
		{
			if (_paused is { } paused) return paused;
			if (IntelTuningConflict.IsThrottleStopActive(out string conflict)) return new(false, false, conflict);
			if (IsIntel())
			{
				return new CpuTuningResult(false, false, "Current limits are available only on supported AMD CPUs.");
			}
			string name = tdc ? "TDC" : "EDC";
			if (_smu == null || !_smu.IsInitialized)
			{
				return new CpuTuningResult(false, false, $"{name}: the SMU service is not initialized; no command sent.");
			}
			if (!RyzenSmuService.SupportsCurrentLimitWrites(_smu.CpuCodeName))
			{
				return new CpuTuningResult(false, false, $"{name}: no TDC/EDC write command for {_smu.CpuCodeName}; no command sent.");
			}
			if (!IsValidCurrentLimit(amps))
			{
				return new CpuTuningResult(false, false, $"{name}: {amps} A is outside {CurrentLimitMinimum}..{CurrentLimitMaximum} A; no command sent.");
			}
			int? before = tdc
				? (_currentLimits?.TdcAmps is decimal tdcBefore ? (int)tdcBefore : (int?)null)
				: (_currentLimits?.EdcAmps is decimal edcBefore ? (int)edcBefore : (int?)null);
			if (before.HasValue && (int)before.Value == amps)
			{
				return new CpuTuningResult(true, true, $"{name}: already at {amps} A; no command sent.");
			}
			if (IntelTuningConflict.IsThrottleStopActive(out string writeConflict)) return new(false, false, writeConflict);
			SmuStatus status = tdc ? _smu.SetTdcLimit(amps) : _smu.SetEdcLimit(amps);
			Logger.WriteLine($"[cpu-current] write {name} {amps} A -> {_smu.CpuCodeName}: {DescribeFMaxStatus(status)}");
			if (status != SmuStatus.OK)
			{
				return new CpuTuningResult(false, false,
					$"{name} write rejected: {DescribeFMaxStatus(status)}; requested {amps} A, no change confirmed.");
			}
			SmuPowerSnapshot? snapshot = null;
			try
			{
				Thread.Sleep(150);
				snapshot = _smu.GetPowerSnapshot(writeLog: false);
			}
			catch (Exception ex)
			{
				Logger.WriteLine($"[cpu-current] {name} readback failed: {ex.Message}");
			}
			if (snapshot != null && _currentLimits != null)
			{
				_currentLimits = _currentLimits with { TdcAmps = snapshot.TdcAmps, EdcAmps = snapshot.EdcAmps };
			}
			int? actual = tdc ? snapshot?.TdcAmps : snapshot?.EdcAmps;
			if (!actual.HasValue)
			{
				string detail = $"{name}: {amps} A command accepted, read-back unavailable (PM table did not return {name}); not verified";
				Logger.WriteLine("[cpu-current] " + detail);
				return new CpuTuningResult(true, false, detail);
			}
			if (actual.Value == amps)
			{
				string detail = $"{name}: {amps} A written and read back (PM table) -> match";
				Logger.WriteLine("[cpu-current] " + detail);
				return new CpuTuningResult(true, true, detail);
			}
			bool unchanged = before.HasValue && before.Value == actual.Value;
			string mismatch = $"{name}: requested {amps} A, read back {actual.Value} A"
				+ (unchanged ? " (value did not change)" : " (firmware may clamp)");
			Logger.WriteLine("[cpu-current] " + mismatch);
			return unchanged
				? new CpuTuningResult(false, false, mismatch)
				: new CpuTuningResult(true, false, mismatch);
		}
	}

	internal CpuTuningResult Apply(string id, decimal value)
	{
		lock (SyncRoot)
		{
			if (_paused is { } paused) return paused;
			bool intelOption = id is "intel-core" or "intel-cache";
			if (!intelOption && IntelTuningConflict.IsThrottleStopActive(out string conflict)) return new(false, false, conflict);
			if ((intelOption && !IsIntel()) || (IsIntel() && !intelOption))
			{
				return new CpuTuningResult(false, false, "The requested tuning option does not match the CPU vendor.");
			}
			if (intelOption && CheckIntelVoltageAvailability(out string intelBlocked) != null)
			{
				return new CpuTuningResult(false, false, intelBlocked);
			}
			CpuTuningOption? cpuTuningOption = _probe?.Options.FirstOrDefault((CpuTuningOption o) => o.Id == id);
			// 失败原因分开说：以前四类情况共用一句英文，用户只看到「超出范围」，不知道是哪一条不满足。
			if (cpuTuningOption == null)
			{
				return new CpuTuningResult(Success: false, Verified: false, "本机没有这一项（未探测到 SMU 能力，或当前代号不支持）。");
			}
			if (!cpuTuningOption.CanWrite || (intelOption && _denied.Contains(id)))
			{
				return new CpuTuningResult(Success: false, Verified: false, $"本机不支持写入这一项（{id}）：该 SKU 被锁或没有可用的写入命令。");
			}
			// 超范围不拒绝：按当前设备可写上限/下限压回去再写（SMU 本来也会自己夹，明确压回并告知更好）。
			decimal requested = value;
			decimal effective = decimal.Truncate(value);
			if (effective < cpuTuningOption.Minimum)
			{
				effective = cpuTuningOption.Minimum;
			}
			if (effective > cpuTuningOption.Maximum)
			{
				effective = cpuTuningOption.Maximum;
			}
			string clampNote = (effective == requested)
				? string.Empty
				: $"取值 {requested} 超出本机可写范围（{cpuTuningOption.Minimum} ~ {cpuTuningOption.Maximum}）⇒ 已压回 {effective}";
			if (clampNote.Length != 0)
			{
				Logger.WriteLine("[cpu-tune] " + id + " " + clampNote);
			}
			value = effective;
			if (id == "amd-co" && !CoUnchanged()) return Pause("CO");
			bool flag = _changed.Contains(id);
			try
			{
				if (intelOption && _intel == null)
				{
					return new CpuTuningResult(false, false, "Intel OC mailbox is not open; refresh the voltage panel first.");
				}
				_changed.Add(id);
				if (intelOption)
				{
					int domain = id == "intel-core" ? 0 : 2;
					IntelOcDomain applied = _intel!.Apply(domain, offsetMv: value);
					_intel.VerifySettled(domain);
					return new CpuTuningResult(true, true, $"{id}: {applied.OffsetMv:F3} mV (readback verified)");
				}
				if (id == "amd-co")
				{
					OwnsCurve = true;
				}
				if (IntelTuningConflict.IsThrottleStopActive(out string tuningConflict)) return new(false, false, tuningConflict);
				SmuStatus smuStatus = ((id == "amd-co") ? _smu.SetCoAll((int)value) : _smu.SetOcClock((int)value));
				if (id == "amd-co" && smuStatus == SmuStatus.OK && !VerifyCoAfterWrite((int)value)) return Pause("CO");
				return new CpuTuningResult(smuStatus == SmuStatus.OK, Verified: id == "amd-co" && smuStatus == SmuStatus.OK && RyzenSmuService.SupportsCurveRead(_smu.CpuCodeName),
					$"SMU: {smuStatus} (0x{(uint)smuStatus:X2})" + (clampNote.Length == 0 ? string.Empty : " · " + clampNote));
			}
			catch (Exception ex)
			{
				if (ex.Data.Contains("TuningConflict")) return Pause(ex.Message);
				if (ex.Data.Contains("MailboxWriteRejected"))
				{
					_denied.Add(id);
				}
				if (!flag && ex.Data.Contains("PreviousValueUnchanged"))
				{
					_changed.Remove(id);
				}
				Logger.WriteLine("CPU tuning apply: " + ex);
				return new CpuTuningResult(Success: false, Verified: false, ex.Message);
			}
		}
	}

	private CpuTuningResult RestoreIntelVoltageLocked()
	{
		if (!IntelVoltageOptions.Any(option => _changed.Contains(option.Id)))
		{
			return new CpuTuningResult(true, true, "No Intel voltage offsets changed in this session.");
		}
		if (CheckIntelVoltageAvailability(out string intelBlocked) != null)
		{
			return new CpuTuningResult(false, false, intelBlocked);
		}
		if (_intel == null)
		{
			return new CpuTuningResult(false, false, "The original Intel voltage offsets are unavailable.");
		}
		bool restored = true;
		List<string> details = new List<string>();
		foreach (var (id, _, domain, _) in IntelVoltageOptions)
		{
			if (!_changed.Contains(id))
			{
				continue;
			}
			try
			{
				_intel.RestoreOffset(domain);
				_intel.VerifySettled(domain);
				_changed.Remove(id);
				details.Add(id + ": original offset restored (readback verified)");
			}
			catch (Exception ex)
			{
				if (ex.Data.Contains("TuningConflict")) return Pause(ex.Message);
				restored = false;
				details.Add(id + ": " + ex.Message);
			}
		}
		return new CpuTuningResult(restored, restored, string.Join(Environment.NewLine, details));
	}

	internal CpuTuningResult Restore()
	{
		lock (SyncRoot)
		{
			if (_paused is { } paused) return paused;
			if (IntelTuningConflict.IsThrottleStopActive(out string conflict)) return new(false, false, conflict);
			if (IsIntel())
			{
				return RestoreIntelVoltageLocked();
			}
			List<string> list = new List<string>();
			bool verified = true;
			string[] array = _changed.ToArray();
			foreach (string text in array)
			{
				try
				{
					verified = false;
					SmuStatus smuStatus;
					if (text == "amd-co")
					{
						//  percore-product: 每核路径可用的代号（目前只有 Vermeer）上，
						// 恢复也必须把每核值写回 0 —— 否则逐核写进去的偏移会活过 Restore
						// （SetCoAll 走 PSMU 0x0B，每核写走 MP1 0x35，不是同一张表）。
						// SetCoAll(0) 的既有语义一字未改，这里只是在它之前多走一遍逐核 0。
						if (!CoUnchanged()) return Pause("CO");
						WriteAllCoresZero("restore", out _);
						if (_paused is { } stopped) return stopped;
						if (IntelTuningConflict.IsThrottleStopActive(out string restoreConflict)) return new(false, false, restoreConflict);
						smuStatus = _smu.SetCoAll(0);
						if (smuStatus == SmuStatus.OK && !VerifyCoAfterWrite(0)) return Pause("CO");
					}
					else
					{
						if (IntelTuningConflict.IsThrottleStopActive(out string clockConflict)) return new(false, false, clockConflict);
						smuStatus = _smu.DisableOc();
					}
					if (smuStatus != SmuStatus.OK)
					{
						throw new InvalidOperationException($"{text}: {smuStatus}");
					}
					if (text == "amd-co")
					{
						OwnsCurve = false;
					}
					_changed.Remove(text);
				}
				catch (Exception ex)
				{
					list.Add(ex.Message);
					Logger.WriteLine("CPU tuning restore: " + ex);
				}
			}
			return new CpuTuningResult(list.Count == 0, verified, string.Join(Environment.NewLine, list));
		}
	}

	// ==========================================================================================
	//  percore-product: 每核 CO（Curve Optimizer）—— 逐核写 / 重置(每核写0) / 保存 /
	// 开机自动应用。
	//
	// 每核 CO 支持逐核写入、重置、保存与开机自动应用。
	//
	// 安全约束：
	//   1. 写入前检查每核写命令与 SKU 放行状态；不满足时直接返回失败，不发送 SMU 命令。
	//   2. SKU 未放行时 PerCoreWrite 为 false：输入框只显示实读值，按钮置灰，开机自动应用也会被拦截。
	//   3. 写入前在同一把锁内保存基线，逐核写入并为被拒核心重试一次；写后逐核回读，
	//      任一项失败时用基线全量回写。被拒或回退过的选项加入 _denied，并在 Detail 中说明原因。
	//   4. 开机自动应用默认关闭；开启后每次启动写入保存值，界面必须提示该行为。
	//
	// 配置键（都是按机型的设置，已登记进 ModelScopedConfig.ExactMachineScopedKeys）：
	//   * cpu_co_core0..cpu_co_coreN —— 每核 CO 值（N = 物理核数，8 核机就是 0..7）
	//   * cpu_co_all —— 历史键，已无 UI 输入口（要求删掉"全核负压框"）。
	//                                  旧配置里残留的值仍然读得到（LoadSavedAllCore）：
	//                                  「读取」在没有每核写的代号上会用它走一次既有 SetCoAll；
	//                                  开机自动应用只重放每核表（见 ApplySavedOnStartup），
	//                                  UI 上不再有任何控件写这个键（重置会把它清 0）。
	//   * cpu_co_auto_apply —— 开机自动应用开关，默认关（同时管 CO 与 FMax）。
	// FMax 的两把键同一份持久化、同一套按机型作用域
	// （见文件上方 FMaxBaselineKey / FMaxSavedKey 那一节）：
	//   * cpu_fmax_baseline —— 首次成功读到的 FMax 原值（「重置」写回它）；
	//   * cpu_fmax_saved —— 「保存」存下的 FMax 值（「读取」/开机自动应用重放它）。
	// ==========================================================================================
	internal const string PerCoreAutoApplyKey = "cpu_co_auto_apply";

	internal const string PerCoreAllCoreKey = "cpu_co_all";

	private const int MaximumSavedCores = 64;
    /// <summary>当前设备代号对应的可写区间（Zen3 及更早只有 −30..0）。</summary>
    internal static (int Minimum, int Maximum) CoRange()
    {
        (int minimum, int maximum) = CpuCoRange.ForCode(PawnIO.CpuInfo.DetectedAmdCodeName);
        try
        {
            // 若曾观测到 SMU 把更低的请求夹住，就按学到的真实下限收窄（只收窄，不放宽）。
            if (AppConfig.Exists(LearnedMinimumKey))
            {
                int learned = AppConfig.Get(LearnedMinimumKey, minimum);
                if (learned > minimum && learned <= maximum)
                {
                    minimum = learned;
                }
            }
        }
        catch
        {
        }
        return (minimum, maximum);
    }


    private const string LearnedMinimumKey = "cpu_co_min_learned";
    private static readonly Lazy<(int Minimum, int Maximum)> PerCoreRange = new(CoRange);

	private static int _autoApplyRan;

	//  （要求④「保底机制」）：本进程这一次「开机自动应用」的判定与结果。
	//   * GuardVerdict —— 上次是否正常关机（NotEvaluated = 本进程还没判定）；
	//   * SkippedByGuard —— 这次是不是因为"上次非正常关机"而跳过；
	//   * LastAutoApplyDetail —— 给 --cpu-co-auto-apply / UI 看的一行结论。
	internal static CpuCoShutdownVerdict GuardVerdict => CpuCoAutoApplyGuard.LastVerdict;

	internal static bool SkippedByGuard { get; private set; }

	internal static string LastAutoApplyDetail { get; private set; } = "";

	internal static string PerCoreValueKey(int coreIndex)
	{
		return "cpu_co_core" + coreIndex;
	}

	// 每核表最多记多少核（按物理核数，8 核机 -> 8；16 核 5950X -> 16）。
	internal static int PerCoreCapacity => Math.Clamp(CpuInfo.PhysicalCoreCount, 1, MaximumSavedCores);

	internal static bool PerCoreAutoApplyEnabled => AppConfig.Is(PerCoreAutoApplyKey);

	// 读回"保存过的"每核值（没保存过的核返回 null，与"保存了 0"区分开）。
	internal static IReadOnlyList<int?> LoadSavedPerCore(int coreCount)
	{
		List<int?> list = new List<int?>(coreCount);
		for (int i = 0; i < coreCount; i++)
		{
			string key = PerCoreValueKey(i);
			list.Add(AppConfig.Exists(key) ? AppConfig.Get(key, 0) : ((int?)null));
		}
		return list;
	}

	internal static int? LoadSavedAllCore()
	{
		return AppConfig.Exists(PerCoreAllCoreKey) ? AppConfig.Get(PerCoreAllCoreKey, 0) : ((int?)null);
	}

	// 保存（只写配置文件，不碰 SMU）。这是"保存超频设置"的落地：显式保存按钮 / 应用成功 /
	// 重置 三条路径都走它。
	internal static void SaveSettings(IReadOnlyList<int> perCore, int allCore)
	{
		for (int i = 0; i < perCore.Count && i < MaximumSavedCores; i++)
		{
			AppConfig.Set(PerCoreValueKey(i), perCore[i]);
		}
		AppConfig.Set(PerCoreAllCoreKey, allCore);
		AppConfig.Flush();
		Logger.WriteLine($"[cpu-co] saved: per-core [{string.Join(", ", perCore)}], all-core {allCore}, auto-apply {(AppConfig.Is(PerCoreAutoApplyKey) ? "ON" : "OFF")}");
	}

	internal static void SetAutoApply(bool enabled)
	{
		AppConfig.Set(PerCoreAutoApplyKey, enabled ? 1 : 0);
		AppConfig.Flush();
		Logger.WriteLine($"[cpu-co] auto-apply switch -> {(enabled ? "ON" : "OFF")} (cpu_co_auto_apply)");
	}

	// 每核写 0（"重置"按钮 + Restore 共用）。返回是否真的写了以及哪些核失败。
	private bool WriteAllCoresZero(string reason, out List<int> failedCores)
	{
		failedCores = new List<int>();
		if (!EnsurePerCoreWrite(out _, out string why))
		{
			Logger.WriteLine($"[cpu-co] per-core zero ({reason}) skipped: {why}; no command sent");
			return false;
		}
		int coreCount = PerCoreCapacity;
		for (int core = 0; core < coreCount; core++)
		{
			if (RyzenSmuService.SupportsCurveRead(_smu!.CpuCodeName)
				&& (_expectedCo == null || core >= _expectedCo.Length || !CoreStillMatches(core, _expectedCo[core])))
			{
				Pause($"CO Core {core}");
				return false;
			}
			if (IntelTuningConflict.IsThrottleStopActive(out _)) return false;
			SmuStatus status = _smu.SetCoPerCore(core, 0);
			Logger.WriteLine($"[cpu-co] per-core zero ({reason}) core{core} = 0 CO -> {status} (0x{(uint)status:X2}) arg0=0x{RyzenSmuService.EncodePerCoreCurveArg(core, 0):X8}");
			if (status != SmuStatus.OK)
			{
				failedCores.Add(core);
			}
		}
		return true;
	}

	private bool EnsurePerCoreWrite(out CpuTuningOption option, out string reason)
	{
		option = null!;
		if (IntelTuningConflict.IsThrottleStopActive(out reason)) return false;
		CpuTuningOption? candidate = _probe?.Options.FirstOrDefault((CpuTuningOption o) => o.Id == "amd-co");
		if (candidate == null)
		{
			reason = "the amd-co option is absent from the last probe (no CO route for this codename)";
			return false;
		}
		// （蛟龙 AMD：逐核降压点应用直接崩）：这里原来只取到 candidate 却没赋给 out option，
		// 调用方随后读 option.Minimum/Maximum 就 NullReferenceException —— SMU 命令一条都没发出去。
		option = candidate;
		if (_smu == null || !_smu.IsInitialized)
		{
			reason = "the SMU service is not initialized";
			return false;
		}
		if (!candidate.CanWrite)
		{
			reason = "amd-co is not writable (SKU tier / probe rejection)";
			return false;
		}
		if (!candidate.PerCoreWrite)
		{
			// 只可能因为两条之一——(a) 该代号在 SMU 参考里没有每核写命令，
			// 或 (b) SKU 层级没放行。不再是"未实测/未批准"的意思（那个分档已按要求删除）。
			// 两种可能都要写清：代号在协议里有每核命令，但能力对象上的每核写标志没被置上
			// （SKU 否决，或探测时没把该标志传进能力对象）。不区分就会把"漏传标志"误报成"被 SKU 锁"。
			reason = RyzenSmuService.SupportsPerCoreCurve(_smu.CpuCodeName)
				? "amd-co per-core write is not enabled for this probe (SKU tier rejected it, or the probe did not pass the per-core flag)"
				: "this codename has no per-core CO write command in the SMU reference";
			return false;
		}
		reason = "";
		return true;
	}

	private bool CoreStillMatches(int core, int? expected) => expected.HasValue
		&& _smu!.ReadCurveMargin(core, out uint[] response) == SmuStatus.OK
		&& RyzenSmuService.DecodeCurveMargin(response[0]) == expected;

	private List<int?> ReadPerCore(int coreCount)
	{
		List<int?> list = new List<int?>(coreCount);
		for (int core = 0; core < coreCount; core++)
		{
			SmuStatus status = _smu!.ReadCurveMargin(core, out uint[] response);
			list.Add((status == SmuStatus.OK) ? RyzenSmuService.DecodeCurveMargin(response[0]) : ((int?)null));
		}
		return list;
	}

	private static string Describe(List<int?> values)
	{
		return "[" + string.Join(", ", values.Select((int? v) => v.HasValue ? v.Value.ToString() : "?")) + "]";
	}

	// 逐核写（"应用每核"按钮 / 开机自动应用共用）。只发每核写命令，不动全核 SetCoAll。
	//
	// ==========================================================================================
	// 写入流程：
	//   1. 在同一把 SyncRoot 锁内读取写前基线；
	//   2. 逐核写入，对被拒绝的核重试一次；
	//   3. 写后逐核回读，确认每个核都达到请求值；
	//   4. 任一项被拒绝或回读不一致时，用写前基线回写全部核心，并在结果中如实报告。
	// 没有每核读命令时返回 Verified=false。基线超出可写范围时仍可校验写入值，
	// 但重置不会回写该基线。
	// ==========================================================================================
	internal CpuTuningResult ApplyPerCore(IReadOnlyList<int> margins)
	{
		lock (SyncRoot)
		{
			if (_paused is { } paused) return paused;
			if (IsIntel())
			{
				return new CpuTuningResult(false, false, "Curve Optimizer is available only on supported AMD CPUs.");
			}
			if (!EnsurePerCoreWrite(out CpuTuningOption option, out string reason))
			{
				return new CpuTuningResult(Success: false, Verified: false, "per-core CO write refused: " + reason);
			}
			if (margins.Count == 0 || margins.Count > MaximumSavedCores)
			{
				return new CpuTuningResult(Success: false, Verified: false, $"per-core count out of range (1..{MaximumSavedCores}).");
			}
			// 每核超范围同样压回当前设备上下限，而不是整批拒绝（SMU 自己也会夹，明确压回更好）。
			var range = PerCoreRange.Value;
			int perCoreMin = Math.Max((int)option.Minimum, range.Minimum);
			int perCoreMax = Math.Min((int)option.Maximum, range.Maximum);
			List<int> clampedMargins = new List<int>(margins.Count);
			int adjustedCores = 0;
			foreach (int margin in margins)
			{
				int clamped = Math.Clamp(margin, perCoreMin, perCoreMax);
				if (clamped != margin)
				{
					adjustedCores++;
				}
				clampedMargins.Add(clamped);
			}
			if (adjustedCores != 0)
			{
				Logger.WriteLine($"[cpu-co] {adjustedCores} 个核超出可写范围 ⇒ 已压回（{perCoreMin} ~ {perCoreMax}）");
			}
			margins = clampedMargins;
			int coreCount = margins.Count;
			// ① 写前基线（同锁、只读、每核一条）。null 元素 = 该核读不到（没有读命令 / 读失败）。
			List<int?> baseline = ReadPerCore(coreCount);
			bool baselineComplete = baseline.All((int? v) => v.HasValue);
			bool readbackAvailable = RyzenSmuService.SupportsPerCoreReadback(_smu!.CpuCodeName);
			if (readbackAvailable && !MatchesCo(baseline)) return Pause("CO");
			Stopwatch stopwatch = Stopwatch.StartNew();
			List<int> failed = new List<int>();
			int accepted = 0;
			for (int core = 0; core < coreCount; core++)
			{
				if (readbackAvailable && !CoreStillMatches(core, baseline[core])) return Pause($"CO Core {core}");
				if (IntelTuningConflict.IsThrottleStopActive(out string coreConflict)) return new(false, false, coreConflict);
				SmuStatus status = _smu.SetCoPerCore(core, margins[core]);
				Logger.WriteLine($"[cpu-co] per-core write core{core} = {margins[core]} CO -> {status} (0x{(uint)status:X2}) arg0=0x{RyzenSmuService.EncodePerCoreCurveArg(core, margins[core]):X8}");
				if (status != SmuStatus.OK)
				{
					// ② 瞬时拒绝重试一次（同值、同核、同命令；参数与打包一字未改）。
					if (readbackAvailable && !CoreStillMatches(core, baseline[core])) return Pause($"CO Core {core}");
					if (IntelTuningConflict.IsThrottleStopActive(out string retryConflict)) return new(false, false, retryConflict);
					SmuStatus retry = _smu.SetCoPerCore(core, margins[core]);
					Logger.WriteLine($"[cpu-co] per-core write core{core} retry (once) -> {retry} (0x{(uint)retry:X2})");
					status = retry;
				}
				if (status == SmuStatus.OK)
				{
					accepted++;
				}
				else
				{
					failed.Add(core);
				}
			}
			stopwatch.Stop();
			// 只要有一条命令被 SMU 接受就记进 _changed（恢复按钮要能出来），并在至少一条被接受时
			// 接管曲线的所有权 —— 与手动 Apply("amd-co") 的保护一致，防止模式控制事后覆盖。
			_changed.Add("amd-co");
			if (accepted > 0)
			{
				OwnsCurve = true;
			}
			// ③ 写后回读校验（只读，每核一条）。读不回来（不能读/读失败）时 verified 必须为 false。
			List<int?> readback = ReadPerCore(coreCount);
			if (readbackAvailable)
			{
				Thread.Sleep(150);
				if (!readback.SequenceEqual(ReadPerCore(coreCount))) return Pause("CO");
				for (int i = 0; i < coreCount; i++)
				{
					if (readback[i] != margins[i] && readback[i] != baseline[i]) return Pause($"CO Core {i}");
				}
			}
        // 学到当前设备真实下限：请求更低但回读停在某个值、且没有核失败 ⇒ SMU 自己夹住了，记住它。
        if (readbackAvailable && baselineComplete && failed.Count == 0 && readback.All(v => v.HasValue))
        {
            int? clamped = CpuCoRange.DetectClampedMinimum(
                margins, readback.Select(v => v!.Value).ToList(), range.Minimum);
            if (clamped.HasValue)
            {
                AppConfig.Set(LearnedMinimumKey, clamped.Value);
                AppConfig.Flush();
                Logger.WriteLine("[cpu-co] learned effective floor: " + clamped.Value
                    + " (requested lower than accepted; SMU clamped it)");
            }
        }
			bool verified = false;
			string note;
			if (readbackAvailable && baselineComplete)
			{
				verified = readback.All((int? v) => v.HasValue);
				if (verified)
				{
					for (int i = 0; i < coreCount; i++)
					{
						if (readback[i]!.Value != margins[i])
						{
							verified = false;
							break;
						}
					}
				}
				note = verified
					? "readback matches the requested values on every core"
					: "readback does not match the requested values";
			}
			else
			{
				note = "read-back verification unavailable on " + _smu.CpuCodeName
					+ " (no per-core read command), so the write cannot be confirmed";
			}
			// ④ 不一致 / 有核被拒 -> 用写前基线全量回写（每个核同样重试一次）。
			bool rolledBack = false;
			bool rollbackOk = false;
			bool rollbackIncomplete = false;
			if (note.StartsWith("readback does not match", StringComparison.Ordinal)
				|| note.StartsWith("read-back verification unavailable", StringComparison.Ordinal)
				|| failed.Count > 0)
			{
				if (!baselineComplete)
				{
					rollbackIncomplete = true;
					Logger.WriteLine("[cpu-co] rollback skipped: the pre-write baseline could not be read on every core"
						+ $" (baseline {Describe(baseline)}); no value guessed");
				}
				else
				{
					rolledBack = true;
					rollbackOk = true;
					for (int core = 0; core < coreCount; core++)
					{
						int target = baseline[core]!.Value;
						if (readback[core] == target) continue;
						if (!CoreStillMatches(core, readback[core])) return Pause($"CO Core {core}");
						if (IntelTuningConflict.IsThrottleStopActive(out string rollbackConflict)) return new(false, false, rollbackConflict);
						SmuStatus status = _smu.SetCoPerCore(core, target);
						if (status != SmuStatus.OK)
						{
							if (!CoreStillMatches(core, readback[core])) return Pause($"CO Core {core}");
							if (IntelTuningConflict.IsThrottleStopActive(out string rollbackRetryConflict)) return new(false, false, rollbackRetryConflict);
							SmuStatus retry = _smu.SetCoPerCore(core, target);
							Logger.WriteLine($"[cpu-co] rollback core{core} -> {target} CO retry (once) -> {retry} (0x{(uint)retry:X2})");
							status = retry;
						}
						Logger.WriteLine($"[cpu-co] rollback core{core} -> {target} CO (pre-write baseline): {status} (0x{(uint)status:X2})");
						if (status != SmuStatus.OK)
						{
							rollbackOk = false;
						}
					}
					// 回写之后再读一次：能读的代号要求读回值与基线逐核一致；读不回来只能如实记"无法确认"。
					if (readbackAvailable)
					{
						List<int?> afterRollback = ReadPerCore(coreCount);
						for (int i = 0; i < coreCount; i++)
						{
							if (!afterRollback[i].HasValue || afterRollback[i]!.Value != baseline[i]!.Value)
							{
								rollbackOk = false;
								break;
							}
						}
						Logger.WriteLine($"[cpu-co] rollback readback {Describe(afterRollback)} (baseline {Describe(baseline)})");
					}
				}
			}
			string detail = $"per-core CO: requested {Describe(margins.Select((int v) => (int?)v).ToList())}, "
				+ $"pre-write baseline {Describe(baseline)}, readback {Describe(readback)}, "
				+ $"SMU accepted {accepted}/{coreCount}"
				+ ((failed.Count == 0) ? "" : $", rejected cores [{string.Join(", ", failed)}]")
				+ "; " + note
				+ (rollbackIncomplete
					? "; NOT rolled back: the pre-write baseline is incomplete (no value guessed) - the CPU may keep a partial change"
					: (rolledBack
						? $"; rolled back every core to the pre-write baseline: {(rollbackOk ? "confirmed" : "NOT confirmed (a write or a readback failed)")}"
						: ""))
				+ $", {stopwatch.ElapsedMilliseconds} ms";
			Logger.WriteLine("[cpu-co] " + detail);
			if (failed.Count > 0 || rolledBack)
			{
				// 有核被拒 / 已回退 = 本次写入没有落地：把 amd-co 记进 `_denied`
				// （要求：被拒选项进 `_denied`、本会话置灰；恢复仍走「重置」而非本选项的 Apply）。
				_denied.Add("amd-co");
			}
			// Success 只在"没有被拒、且（能校验时）回读逐核一致"时为真 —— 回退过的写入不算成功。
			if (verified && !rolledBack && _expectedCo != null)
				for (int i = 0; i < coreCount; i++) _expectedCo[i] = margins[i];
			return new CpuTuningResult(failed.Count == 0 && verified, verified, detail);
		}
	}

	// "重置"按钮 = 先把每个核心写 0，再走一次全核 SetCoAll(0) 兜底（要求）。
	// 另外把保存的每核值一并清零 —— 否则开着"开机自动应用"的机器下次启动会把刚清掉的偏移再写回来。
	internal CpuTuningResult ResetAllCores()
	{
		lock (SyncRoot)
		{
			if (_paused is { } paused) return paused;
			if (!EnsurePerCoreWrite(out _, out string reason))
			{
				return new CpuTuningResult(Success: false, Verified: false, "reset refused: " + reason);
			}
			Stopwatch stopwatch = Stopwatch.StartNew();
			//  （安全网）：写前先记下每核基线 —— 这一次动作本身"就是要写 0"，
			// 所以不为写 0 回退（写 0 是要求的终点）；基线只用于两件事：
			//   ① 读不回来时（Matisse）如实把"基线未知"写进 Detail，不假装 verified；
			//   ② 失败不清保存值（见下），避免"硬件没清掉、配置里的每核值也被抹掉"这种不可逆的组合。
			List<int?> baseline = ReadPerCore(PerCoreCapacity);
			if (RyzenSmuService.SupportsCurveRead(_smu!.CpuCodeName) && !MatchesCo(baseline)) return Pause("CO");
			WriteAllCoresZero("reset", out List<int> failed);
			if (_paused is { } stopped) return stopped;
			// 全核兜底：既有 SetCoAll(0) 路径（语义未改），只在这一步调用。
			if (IntelTuningConflict.IsThrottleStopActive(out string allCoreConflict)) return new(false, false, allCoreConflict);
			SmuStatus allCoreStatus = _smu!.SetCoAll(0);
			Logger.WriteLine($"[cpu-co] reset all-core fallback SetCoAll(0) -> {allCoreStatus} (0x{(uint)allCoreStatus:X2})");
			int coreCount = PerCoreCapacity;
			bool readbackAvailable = RyzenSmuService.SupportsPerCoreReadback(_smu.CpuCodeName);
			List<int?> readback = ReadPerCore(coreCount);
			bool verified = readbackAvailable && readback.TrueForAll((int? v) => v.HasValue && v.Value == 0);
			bool ok = failed.Count == 0 && allCoreStatus == SmuStatus.OK;
			if (ok && readbackAvailable && (!verified || !VerifyCoAfterWrite(0))) return Pause("CO");
			if (ok)
			{
				OwnsCurve = false;
				_changed.Remove("amd-co");
			}
			// 保存的每核值同步清零（清的是"保存的超频设置"，不碰开机自动应用开关本身）。
			// 只在本次重置成功时清 —— 失败还清掉保存值会让用户连重试
			// 的输入都没有（失败不静默，见下面的 Detail）。
			if (ok)
			{
				for (int core = 0; core < coreCount; core++)
				{
					AppConfig.Set(PerCoreValueKey(core), 0);
				}
				AppConfig.Set(PerCoreAllCoreKey, 0);
				AppConfig.Flush();
			}
			stopwatch.Stop();
			string rejected = (failed.Count == 0) ? "" : $", rejected cores [{string.Join(", ", failed)}]";
			string detail = $"reset: per-core 0 written ({coreCount - failed.Count}/{coreCount} accepted{rejected}), "
				+ $"all-core SetCoAll(0) -> {allCoreStatus}, pre-write baseline {Describe(baseline)}, readback {Describe(readback)}"
				+ (readbackAvailable ? "" : " (no per-core read command -> cannot verify)")
				+ (ok ? ", saved per-core values cleared" : ", saved per-core values KEPT (reset did not complete)")
				+ $", {stopwatch.ElapsedMilliseconds} ms";
			Logger.WriteLine("[cpu-co] " + detail);
			return new CpuTuningResult(ok, verified, detail);
		}
	}

	// ==========================================================================================
	// 统一重置流程：
	//   * CO：优先逐核写 0，并用全核 SetCoAll(0) 兜底；没有每核写路径时只调用 SetCoAll(0)；
	//   * 固定频率：仅在本次会话应用过 amd-clock 时调用 DisableOc；
	//   * FMax：恢复 cpu_fmax_baseline；没有记录原值时不下发命令。
	// 该方法只组合既有写路径，不新增命令，也不放宽能力检查。
	// ==========================================================================================
	internal CpuTuningResult ResetAll()
	{
		lock (SyncRoot)
		{
			if (_paused is { } paused) return paused;
			if (IntelTuningConflict.IsThrottleStopActive(out string conflict)) return new(false, false, conflict);
			if (IsIntel())
			{
				return ResetIntelVoltageLocked();
			}
			Stopwatch stopwatch = Stopwatch.StartNew();
			List<string> notes = new List<string>();
			bool success = true;
			bool verified = true;
			// 每核写路径是否可用（该代号有每核写命令 + SKU 放行）。不可用时退回旧 Restore 的全核分支。
			bool perCoreReady = EnsurePerCoreWrite(out _, out string perCoreWhy);
			if (perCoreReady)
			{
				// 复用旧「重置」：逐核写 0 + 全核兜底 + 清空保存的每核值。
				CpuTuningResult co = ResetAllCores();
				if (_paused is { } coPause) return coPause;
				success = co.Success;
				verified = co.Verified;
				notes.Add(co.Detail);
			}
			else if (_changed.Contains("amd-co") && _smu != null)
			{
				// 没有每核写路径：只发一次既有 SetCoAll(0)（旧 Restore 的 amd-co 分支，语义未改）。
				if (!CoUnchanged()) return Pause("CO");
				if (IntelTuningConflict.IsThrottleStopActive(out string coConflict)) return new(false, false, coConflict);
				SmuStatus allCoreStatus = _smu.SetCoAll(0);
				if (allCoreStatus == SmuStatus.OK && !VerifyCoAfterWrite(0)) return Pause("CO");
				Logger.WriteLine($"[cpu-co] reset all-core SetCoAll(0) -> {allCoreStatus} (0x{(uint)allCoreStatus:X2})"
					+ $" (per-core write path unavailable: {perCoreWhy})");
				verified = false;
				if (allCoreStatus == SmuStatus.OK)
				{
					OwnsCurve = false;
					_changed.Remove("amd-co");
				}
				else
				{
					success = false;
				}
				notes.Add($"all-core SetCoAll(0) -> {allCoreStatus} (per-core write unavailable: {perCoreWhy})");
			}
			else
			{
				// 本轮窗口里没碰过 CO：一条 CO 命令都不发（"重置"不该动它没动过的东西）。
				verified = false;
				notes.Add("CO untouched in this window: no CO command sent"
					+ (perCoreReady ? "" : $" (per-core write unavailable: {perCoreWhy})"));
			}
			// 固定频率：只有本轮应用过才退出（旧 Restore 的 amd-clock 分支，语义未改）。
			if (_changed.Contains("amd-clock") && _smu != null)
			{
				if (IntelTuningConflict.IsThrottleStopActive(out string ocConflict)) return new(false, false, ocConflict);
				SmuStatus clockStatus = _smu.DisableOc();
				Logger.WriteLine($"[cpu-co] reset DisableOc() -> {clockStatus} (0x{(uint)clockStatus:X2})");
				if (clockStatus == SmuStatus.OK)
				{
					_changed.Remove("amd-clock");
				}
				else
				{
					success = false;
				}
				notes.Add($"fixed/limited clock exited (DisableOc -> {clockStatus})");
			}

			// ==================================================================================
			// FMax 恢复为 cpu_fmax_baseline：
			//   * 不支持写入时不发送命令；
			//   * 当前值已等于基线时不发送命令；
			//   * 缺少基线时不下发，并在结果中说明没有原值可恢复；
			//   * 否则复用 ApplyFMax 写入并回读校验。
			//  恢复走的是 ApplyFMax（与手动「应用」同一条写入路径），不新增任何 SMU 命令。
			// ==================================================================================
			CpuFMaxProbe? fmaxProbe = _fmax;
			if (fmaxProbe != null && IsFMaxWritable(fmaxProbe.Capability))
			{
				int? fmaxBaseline = FMaxBaselineValue;
				if (!fmaxBaseline.HasValue)
				{
					verified = false;
					notes.Add($"FMax left unchanged: no baseline recorded ({FMaxBaselineKey} is absent);"
						+ " no value guessed and no command sent (the FMax row shows the baseline as unknown)");
				}
				else if (fmaxProbe.Current.HasValue && (int)fmaxProbe.Current.Value == fmaxBaseline.Value)
				{
					_fmaxApplied = false;
					notes.Add($"FMax already at the recorded baseline {fmaxBaseline.Value} MHz; no command sent");
				}
				else
				{
					CpuTuningResult fmaxResult = ApplyFMax(fmaxBaseline.Value);
					success = success && fmaxResult.Success;
					verified = verified && fmaxResult.Verified;
					if (fmaxResult.Success)
					{
						_fmaxApplied = false;
					}
					notes.Add($"FMax restored to the recorded baseline {fmaxBaseline.Value} MHz -> "
						+ $"success={fmaxResult.Success} verified={fmaxResult.Verified}: {fmaxResult.Detail}");
				}
			}
			else
			{
				notes.Add("FMax untouched: this codename has no FMax write path (read-only or unsupported)");
			}
			CpuCurrentLimitsProbe? currentLimitsProbe = _currentLimits;
			if (currentLimitsProbe != null && currentLimitsProbe.Writable)
			{
				RestoreCurrentLimitBaseline(tdc: true, currentLimitsProbe, notes, ref success, ref verified);
				RestoreCurrentLimitBaseline(tdc: false, currentLimitsProbe, notes, ref success, ref verified);
			}
			else
			{
				notes.Add("TDC/EDC current limits untouched: no writable current-limit path");
			}
			stopwatch.Stop();
			string detail = "reset: " + string.Join("; ", notes) + $", {stopwatch.ElapsedMilliseconds} ms";
			Logger.WriteLine("[cpu-co] " + detail);
			return new CpuTuningResult(success, verified, detail);
		}
	}

	private void RestoreCurrentLimitBaseline(bool tdc, CpuCurrentLimitsProbe probe, List<string> notes, ref bool success, ref bool verified)
	{
		string name = tdc ? "TDC" : "EDC";
		int? baseline = tdc ? TdcBaselineValue : EdcBaselineValue;
		int? current = tdc ? (int?)probe.TdcAmps : (int?)probe.EdcAmps;
		if (!baseline.HasValue)
		{
			verified = false;
			notes.Add($"{name} left unchanged: no baseline recorded; no value guessed and no command sent");
			return;
		}
		if (current.HasValue && current.Value == baseline.Value)
		{
			notes.Add($"{name} already at recorded baseline {baseline.Value} A; no command sent");
			return;
		}
		CpuTuningResult result = ApplyCurrentLimit(tdc, baseline.Value);
		success = success && result.Success;
		verified = verified && result.Verified;
		notes.Add($"{name} restored to recorded baseline {baseline.Value} A -> "
			+ $"success={result.Success} verified={result.Verified}: {result.Detail}");
	}

	// ------------------------------------------------------------------------------------------
	// 开机自动应用默认关闭。仅在开关开启且能力检查通过时写入 SMU，
	// 记录应用值、结果和耗时，每个进程只执行一次。
	// 只重放每核 CO 表；cpu_co_all 仅用于持久化与回显，避免全核写覆盖逐核值。
	// FMax 保存值由同一开关和同一流程重放。
	// simulate 模式只检查并打印计划，不发送写命令。写入前通过 CpuCoAutoApplyGuard
	// 检查上次是否正常关机；异常关机或首次运行时跳过自动写入。
	// ------------------------------------------------------------------------------------------
	// ------------------------------------------------------------------------------------------
	//  resume-reapply：休眠 / 睡眠唤醒后，SMU 侧的每核 CO 与 FMax 会被固件重新初始化。
	// 以前只有"开机"重放一次（ApplySavedOnStartup 在进程内只跑一次），唤醒后不补 ⇒ 现象就是
	// "睡一觉起来负压 / FMax 自己没了"。这里补一条唤醒后的重放，判据与开机那条同级：
	//   * 开关 cpu_co_auto_apply 关着 ⇒ 一条命令都不发（用户主动关掉的，唤醒时也不偷偷写）；
	//   * 没保存过任何值 ⇒ 一条命令都不发；
	//   * 能力检查不过（Intel / 无可写路径）⇒ 一条命令都不发，只记日志；
	//   * FMax 段复用 AutoApplyFMax：回读值与保存值相同时它自己就不写；
	//   * 只重放用户保存过的值，不做任何推算；
	//   * 每次重放前先重建 PawnIO 句柄与 SMU 会话（休眠恢复后旧句柄不可用）；
	//   * 第一次写失败时等 15 s 重连再试一次，两次都不行才如实报失败；
	//   * 结论按"全部成功才算成功"合并，避免每核 CO 失败被 FMax 成功掩盖。
	// 唤醒恢复也复用本次开机的关机保护判定。
	// ------------------------------------------------------------------------------------------
	// 唤醒重放的尝试次数与间隔：休眠恢复后驱动/固件初始化可能滞后于第一次写，
	// 因此第一次失败不算结论，等一会儿重连再试一次。
	private const int ResumeReapplyAttempts = 2;
	private const int ResumeReapplyRetryDelayMs = 15000;

	// 重建驱动句柄与 SMU 会话：休眠 / 睡眠恢复后硬件重新初始化，旧句柄不再可用，
	// 而连接与初始化都带"已连接就直接返回"的短路，所以必须显式释放后再重建。
	internal void ResetDeviceConnection()
	{
		lock (SyncRoot)
		{
			try
			{
				_smu?.Dispose();
			}
			catch
			{
			}
			_smu = null;
			try
			{
				_io.Dispose();
			}
			catch
			{
			}
			_io = new PawnIOWrapper();
			_intel = null;
			_fmax = null;
			_currentLimits = null;
			Logger.WriteLine("[cpu-co] 驱动连接已重置（唤醒重放前重建 PawnIO 句柄与 SMU 会话）");
		}
	}

	internal static CpuTuningResult ReapplyAfterResume()
	{
		CpuTuningResult result = new CpuTuningResult(Success: false, Verified: false, "resume re-apply did not run.");
		for (int attempt = 1; attempt <= ResumeReapplyAttempts; attempt++)
		{
			result = ReapplySavedAfterResumeOnce(out bool attempted);
			if (_paused != null || result.Success || !attempted || attempt >= ResumeReapplyAttempts)
			{
				return result;
			}
			Logger.WriteError($"[cpu-co] 唤醒重放第 {attempt} 次未成功，{ResumeReapplyRetryDelayMs} ms 后重连再试：{result.Detail}");
			Thread.Sleep(ResumeReapplyRetryDelayMs);
		}
		return result;
	}

	private static CpuTuningResult ReapplySavedAfterResumeOnce(out bool attempted)
	{
		attempted = false;
		lock (SyncRoot)
		{
			if (_paused is { } paused) return paused;
			if (!AppConfig.Is(PerCoreAutoApplyKey))
			{
				Logger.WriteLine("[cpu-co] 唤醒重放：cpu_co_auto_apply=关 ⇒ 不下发（尊重用户关闭）");
				return new CpuTuningResult(Success: false, Verified: false, "resume re-apply is off (cpu_co_auto_apply).");
			}
			if (CpuVendor.IsIntel)
			{
				Logger.WriteLine("[cpu-co] 唤醒重放：Intel 机型无对应项 ⇒ 跳过");
				return new CpuTuningResult(Success: false, Verified: false, "Intel CPU: resume re-apply not applicable.");
			}
			Stopwatch stopwatch = Stopwatch.StartNew();
			try
			{
				int coreCount = PerCoreCapacity;
				IReadOnlyList<int?> saved = LoadSavedPerCore(coreCount);
				int? savedFMax = LoadSavedFMax();
				int? savedTdc = LoadSavedTdc();
				int? savedEdc = LoadSavedEdc();
				bool anySavedCore = saved.Any(margin => margin.HasValue);
				if (!anySavedCore && !savedFMax.HasValue && !savedTdc.HasValue && !savedEdc.HasValue)
				{
					Logger.WriteLine("[cpu-co] 唤醒重放：没有保存的 CO 或 FMax");
					return new CpuTuningResult(false, false, "resume re-apply: no saved CO or FMax.");
				}
				if (CpuCoAutoApplyGuard.EvaluateForThisBoot() == CpuCoShutdownVerdict.Abnormal)
					return new(false, false, "唤醒重放已跳过。本次启动触发了关机保护。");
				if (IntelTuningConflict.IsThrottleStopActive(out string conflict))
					return new(false, false, conflict);
				// 休眠 / 睡眠恢复后旧句柄不可用，先重建再探并写。
				RuntimeCpuTuning tuning = Instance;
				tuning.ResetDeviceConnection();
				tuning.Probe();
				string detail = "";
				bool anyWrite = false;
				bool success = true;
				bool verified = true;
				if (!anySavedCore)
				{
					Logger.WriteLine("[cpu-co] 唤醒重放：没有保存过每核值 ⇒ 不下发");
				}
				else if (!tuning.EnsurePerCoreWrite(out _, out string reason))
				{
					Logger.WriteLine("[cpu-co] 唤醒重放跳过每核 CO：" + reason);
					detail = "per-core CO skipped: " + reason;
				}
				else
				{
					int[] values = saved.Select(margin => margin ?? 0).ToArray();
					Logger.WriteLine($"[cpu-co] 唤醒重放：写回每核 CO [{string.Join(", ", values)}]");
					CpuTuningResult coResult = tuning.ApplyPerCore(values);
					Logger.WriteLine($"[cpu-co] 唤醒重放：每核 CO -> success={coResult.Success} verified={coResult.Verified} detail={coResult.Detail}");
					anyWrite = true;
					success &= coResult.Success;
					verified &= coResult.Verified;
					detail = coResult.Detail;
				}
				if (savedFMax.HasValue)
				{
					CpuTuningResult fmaxResult = tuning.AutoApplyFMax(savedFMax.Value, simulate: false, stopwatch, out string fmaxSummary, out bool fmaxAttempted, "唤醒重放");
					anyWrite |= fmaxAttempted;
					success &= fmaxResult.Success;
					verified &= fmaxResult.Verified;
					detail = (detail.Length == 0 ? "" : detail + " || ") + fmaxSummary + (fmaxAttempted ? "" : " (未下发)");
				}
				if (savedTdc.HasValue)
				{
					CpuTuningResult tdcResult = tuning.AutoApplyCurrentLimit(tdc: true, savedTdc.Value, simulate: false,
						stopwatch, out string tdcSummary, out bool tdcAttempted, "唤醒重放");
					if (tdcAttempted)
					{
						anyWrite = true;
						success &= tdcResult.Success;
						verified &= tdcResult.Verified;
					}
					detail = (detail.Length == 0 ? "" : detail + " || ") + tdcSummary + (tdcAttempted ? "" : " (未下发)");
				}
				if (savedEdc.HasValue)
				{
					CpuTuningResult edcResult = tuning.AutoApplyCurrentLimit(tdc: false, savedEdc.Value, simulate: false,
						stopwatch, out string edcSummary, out bool edcAttempted, "唤醒重放");
					if (edcAttempted)
					{
						anyWrite = true;
						success &= edcResult.Success;
						verified &= edcResult.Verified;
					}
					detail = (detail.Length == 0 ? "" : detail + " || ") + edcSummary + (edcAttempted ? "" : " (未下发)");
				}
				stopwatch.Stop();
				attempted = anyWrite;
				if (!anyWrite)
				{
					success = false;
					verified = false;
				}
				Logger.WriteLine($"[cpu-co] 唤醒重放完成：success={success} verified={verified} written={anyWrite} elapsed={stopwatch.ElapsedMilliseconds} ms detail={detail}");
				return new CpuTuningResult(success, verified, detail.Length == 0 ? "resume re-apply: nothing to write." : detail);
			}
			catch (Exception ex)
			{
				Logger.WriteLine("[cpu-co] 唤醒重放失败：" + ex.Message);
				return new CpuTuningResult(Success: false, Verified: false, "resume re-apply failed: " + ex.Message);
			}
		}
	}

	internal static CpuTuningResult ApplySavedOnStartup(bool simulate = false)
	{
		if (Interlocked.CompareExchange(ref _autoApplyRan, 1, 0) != 0)
		{
			return new CpuTuningResult(Success: false, Verified: false, "auto-apply already ran in this process.");
		}
		return AutoApplySaved(simulate);
	}

	private static CpuTuningResult AutoApplySaved(bool simulate)
	{
		lock (SyncRoot)
		{
			if (_paused is { } paused) return paused;
			// ----------------------------------------------------------------------------------
			//  （要求④）：执行前先判断上次是不是正常关机。
			//   * 这一步只读/写配置，完全不碰 SMU（连 PawnIO 都不打开）；
			//   * 每次开机只判定一次（CpuCoAutoApplyGuard 内部按开机身份缓存）；
			//   * 判定为"上次非正常关机"时跳过自动应用（一条写命令都不发），
			//     并写日志 + 一次轻量提示；正常/首次运行则照常走下面的能力检查。
			// ----------------------------------------------------------------------------------
			CpuCoShutdownVerdict guard = CpuCoAutoApplyGuard.EvaluateForThisBoot();
			if (IsIntel())
			{
				CpuTuningResult result = AutoApplyIntelVoltage(guard, simulate);
				LastAutoApplyDetail = result.Detail;
				Logger.WriteLine("[cpu-intel-voltage] startup auto-apply: " + result.Detail);
				return result;
			}
			bool switchOn = AppConfig.Is(PerCoreAutoApplyKey);
			Logger.WriteLine($"[cpu-co] startup auto-apply: shutdown guard = {CpuCoAutoApplyGuard.Name(guard)} ({CpuCoAutoApplyGuard.Describe(guard)})");
			if (guard == CpuCoShutdownVerdict.Abnormal)
			{
				if (!switchOn)
				{
					// 开关本来就是关的：没有任何东西会被写，不打扰用户，只留一行日志。
					LastAutoApplyDetail = "auto-apply is off (unclean last shutdown noted, nothing would have been written anyway)";
					Logger.WriteLine("[cpu-co] startup auto-apply: OFF (cpu_co_auto_apply); nothing written (unclean shutdown noted, no action needed)");
					return new CpuTuningResult(Success: false, Verified: false, "auto-apply is off.");
				}
				SkippedByGuard = true;
				// 上次非正常关机 ⇒ 本次跳过，并自动关掉开关，避免“不稳定值→重启→再自动应用”的循环。
				AppConfig.Set(PerCoreAutoApplyKey, 0);
				AppConfig.Flush();
				LastAutoApplyDetail = "auto-apply skipped by the shutdown guard and the switch was disabled: the clean-exit marker was missing (last shutdown was not clean)";
				Logger.WriteError("[cpu-co] startup auto-apply SKIPPED: previous shutdown was not clean (crash / power loss / forced kill);"
					+ " the saved per-core CO values and the saved FMax were NOT written this boot, so a possibly unstable setting is not re-applied;"
					+ " cpu_co_auto_apply was turned OFF to prevent a reboot loop.");
				NotifyGuardSkip();
				return new CpuTuningResult(Success: false, Verified: false,
					"auto-apply skipped: previous shutdown was not clean (no write command sent).");
			}
			if (!switchOn)
			{
				LastAutoApplyDetail = "auto-apply is off (cpu_co_auto_apply)";
				Logger.WriteLine("[cpu-co] startup auto-apply: OFF (cpu_co_auto_apply); nothing written");
				return new CpuTuningResult(Success: false, Verified: false, "auto-apply is off.");
			}
			if (simulate || IntelTuningConflict.IsThrottleStopActive(out _))
			{
				LastAutoApplyDetail = simulate ? "启动模拟未加载 CPU 调节模块。" : "ThrottleStop 正在运行或无法确认状态，已跳过 CPU 自动应用。";
				Logger.WriteLine("[cpu-co] " + LastAutoApplyDetail);
				return new(false, false, LastAutoApplyDetail);
			}
			Stopwatch stopwatch = Stopwatch.StartNew();
			Logger.WriteLine($"[cpu-co] startup auto-apply: ON{(simulate ? " (SIMULATE, --yes not given)" : "")}; checking capability before touching the SMU");
			Logger.WriteLine("[cpu-co] startup auto-apply: clean startup, proceeding with the normal capability check");
			int coreCount = PerCoreCapacity;
			// 保存过的 FMax 值（只读配置，不碰 SMU）。
			//  没有保存过 FMax 的机器 -> 下面的路径与原实现逐字一致（LastAutoApplyDetail / 日志 /
			//    返回值都由 CO 那一份决定），所以既有验收（--cpu-co-auto-apply）看到的文本不变。
			int? savedFMax = LoadSavedFMax();
			int? savedTdc = LoadSavedTdc();
			int? savedEdc = LoadSavedEdc();
			try
			{
				IReadOnlyList<int?> saved = LoadSavedPerCore(coreCount);
				if (!savedFMax.HasValue && !savedTdc.HasValue && !savedEdc.HasValue
					&& saved.All(margin => !margin.HasValue))
				{
					LastAutoApplyDetail = "auto-apply skipped: no saved CO or FMax.";
					Logger.WriteLine("[cpu-co] " + LastAutoApplyDetail);
					return new CpuTuningResult(false, false, LastAutoApplyDetail);
				}
				// 能力检查：先探一次（这一步同时完成 PawnIO + RyzenSMU 初始化）。
				RuntimeCpuTuning tuning = Instance;
				tuning.Probe();
				CpuTuningResult coResult = tuning.AutoApplyPerCoreCo(simulate, saved, stopwatch, out string coSummary, out bool coAttempted);
				if (!savedFMax.HasValue && !savedTdc.HasValue && !savedEdc.HasValue)
				{
					LastAutoApplyDetail = coSummary;
					Logger.WriteLine($"[cpu-co] startup auto-apply finished: success={coResult.Success} verified={coResult.Verified} elapsed={stopwatch.ElapsedMilliseconds} ms detail={coResult.Detail}");
					return coResult;
				}
				bool attempted = coAttempted;
				bool success = !coAttempted || coResult.Success;
				bool verified = !coAttempted || coResult.Verified;
				StringBuilder summary = new StringBuilder(coSummary);
				StringBuilder detail = new StringBuilder(coResult.Detail);
				void Merge(CpuTuningResult result, bool wasAttempted, string itemSummary)
				{
					if (wasAttempted)
					{
						attempted = true;
						success = success && result.Success;
						verified = verified && result.Verified;
					}
					if (summary.Length > 0)
					{
						summary.Append("; ");
					}
					summary.Append(itemSummary);
					if (detail.Length > 0)
					{
						detail.Append(" || ");
					}
					detail.Append(result.Detail);
				}
				if (savedFMax.HasValue)
				{
					CpuTuningResult fmaxResult = tuning.AutoApplyFMax(savedFMax.Value, simulate, stopwatch, out string fmaxSummary, out bool fmaxAttempted);
					Merge(fmaxResult, fmaxAttempted, fmaxSummary);
				}
				if (savedTdc.HasValue)
				{
					CpuTuningResult tdcResult = tuning.AutoApplyCurrentLimit(tdc: true, savedTdc.Value, simulate,
						stopwatch, out string tdcSummary, out bool tdcAttempted);
					Merge(tdcResult, tdcAttempted, tdcSummary);
				}
				if (savedEdc.HasValue)
				{
					CpuTuningResult edcResult = tuning.AutoApplyCurrentLimit(tdc: false, savedEdc.Value, simulate,
						stopwatch, out string edcSummary, out bool edcAttempted);
					Merge(edcResult, edcAttempted, edcSummary);
				}
				stopwatch.Stop();
				success = attempted && success;
				verified = attempted && verified;
				LastAutoApplyDetail = summary.ToString();
				string detailText = detail.ToString();
				Logger.WriteLine($"[cpu-co] startup auto-apply finished: success={success} verified={verified} elapsed={stopwatch.ElapsedMilliseconds} ms detail={detailText}");
				return new CpuTuningResult(success, verified, detailText);
			}
			catch (Exception ex)
			{
				// 开机流程里绝不让异常冒出去（也绝不弹窗）。
				stopwatch.Stop();
				LastAutoApplyDetail = "auto-apply failed: " + ex.Message;
				Logger.WriteLine($"[cpu-co] startup auto-apply failed after {stopwatch.ElapsedMilliseconds} ms: {ex}");
				return new CpuTuningResult(Success: false, Verified: false, ex.Message);
			}
		}
	}

	// ------------------------------------------------------------------------------------------
	// 把原实现 AutoApplySaved 里那一段每核 CO 原样抽出来
	// （语义、文案、日志格式一字未改，只是不再用 return 提前结束整个开机流程，
	//  好让 FMax 那一步能跟在它后面）。
	//   * coAttempted —— 真的打算写（能力通过 + 有保存值 + 非 simulate）；
	//   * summary —— 与原实现 LastAutoApplyDetail 完全相同的字符串。
	// ------------------------------------------------------------------------------------------
	private CpuTuningResult AutoApplyPerCoreCo(bool simulate, IReadOnlyList<int?> saved, Stopwatch stopwatch, out string summary, out bool coAttempted)
	{
		coAttempted = false;
		if (!EnsurePerCoreWrite(out _, out string reason))
		{
			// 能力不满足：跳过，一条命令都不发，只记日志（不弹窗）。
			summary = "auto-apply skipped: " + reason;
			Logger.WriteLine($"[cpu-co] startup auto-apply skipped: {reason}; no write command sent ({stopwatch.ElapsedMilliseconds} ms)");
			return new CpuTuningResult(Success: false, Verified: false, "auto-apply skipped: " + reason);
		}
		if (saved.All((int? v) => !v.HasValue))
		{
			summary = "auto-apply skipped: no saved per-core values";
			Logger.WriteLine("[cpu-co] startup auto-apply skipped: no saved per-core values (cpu_co_core0.." + (saved.Count - 1) + " are absent); nothing written");
			return new CpuTuningResult(Success: false, Verified: false, "auto-apply skipped: no saved per-core values.");
		}
		int[] values = saved.Select(margin => margin ?? 0).ToArray();
		if (simulate)
		{
			// 检查全部通过，但不写：这正是"不带 --yes 只打印计划"的语义。
			summary = $"simulate: capability OK; would write per-core CO [{string.Join(", ", values)}]; nothing written";
			Logger.WriteLine($"[cpu-co] auto-apply SIMULATE: capability OK; would write per-core CO [{string.Join(", ", values)}]; nothing written ({stopwatch.ElapsedMilliseconds} ms)");
			return new CpuTuningResult(Success: false, Verified: false, summary);
		}
		Logger.WriteLine($"[cpu-co] startup auto-apply writing per-core CO (missing entries treated as 0): [{string.Join(", ", values)}]");
		coAttempted = true;
		CpuTuningResult result = ApplyPerCore(values);
		summary = $"applied per-core CO [{string.Join(", ", values)}]: success={result.Success} verified={result.Verified}";
		Logger.WriteLine($"[cpu-co] startup auto-apply: per-core CO -> success={result.Success} verified={result.Verified} detail={result.Detail}");
		return result;
	}

	// ------------------------------------------------------------------------------------------
	//  （决定①「开机自动应用可以自动应用」+ ②「保存/读取」）：
	// 开机时重放保存过的 FMax。守卫与 CO 那一步完全同级，一条都不放宽：
	//   * 开关 cpu_co_auto_apply（与 CO 共用同一个开关）必须为开 —— 在 AutoApplySaved 开头已经查过；
	//   * 关机守卫（上次非正常关机）在 AutoApplySaved 开头已经拦下整段流程，FMax 一起被跳过；
	//   * `_fmax` 必须存在且能力含写路径（ReadWrite / WriteNoReadback）：
	//     None / ReadOnly 的机器一条命令都不发，只记日志（UI 上写入按钮也是灰的）；
	//   * simulate（`--cpu-co-auto-apply` 不带 --yes）只打印计划，绝不写；
	//   * 回读值与保存值已经相同时也不写（没有需要改变的 SMU 状态）。
	//   * fmaxAttempted —— 真的打算写（能力通过 + 非 simulate + 回读值不同）。
	// ------------------------------------------------------------------------------------------
	private CpuTuningResult AutoApplyFMax(int savedFMax, bool simulate, Stopwatch stopwatch, out string summary, out bool fmaxAttempted, string phase = "startup auto-apply")
	{
		fmaxAttempted = false;
		CpuFMaxProbe? fmax = _fmax;
		if (fmax == null)
		{
			summary = "FMax skipped: no FMax capability result (probe did not reach the SMU)";
			Logger.WriteLine($"[cpu-fmax] {phase} skipped: no FMax capability result; no command sent");
			return new CpuTuningResult(Success: false, Verified: false, "FMax auto-apply skipped: no capability result.");
		}
		if (!IsFMaxWritable(fmax.Capability))
		{
			summary = $"FMax skipped: capability {fmax.Capability} has no write path (read-only or unsupported)";
			Logger.WriteLine($"[cpu-fmax] {phase} skipped: capability {fmax.Capability} on this codename; no write command sent");
			return new CpuTuningResult(Success: false, Verified: false, $"FMax auto-apply skipped: capability {fmax.Capability}.");
		}
		if (fmax.Current.HasValue && (int)fmax.Current.Value == savedFMax)
		{
			summary = $"FMax already at the saved value {savedFMax} MHz; no command sent";
			Logger.WriteLine($"[cpu-fmax] {phase}: saved FMax {savedFMax} MHz already matches the read-back; no command sent");
			return new CpuTuningResult(Success: false, Verified: false, summary);
		}
		if (simulate)
		{
			summary = $"simulate: FMax capability {fmax.Capability} OK; would write FMax {savedFMax} MHz; nothing written";
			Logger.WriteLine($"[cpu-fmax] auto-apply SIMULATE: capability {fmax.Capability} OK; would write FMax {savedFMax} MHz; nothing written ({stopwatch.ElapsedMilliseconds} ms)");
			return new CpuTuningResult(Success: false, Verified: false, summary);
		}
		Logger.WriteLine($"[cpu-fmax] {phase} writing FMax {savedFMax} MHz (saved value, cpu_fmax_saved)");
		fmaxAttempted = true;
		CpuTuningResult result = ApplyFMax(savedFMax);
		summary = $"applied FMax {savedFMax} MHz: success={result.Success} verified={result.Verified}";
		Logger.WriteLine($"[cpu-fmax] {phase}: FMax -> success={result.Success} verified={result.Verified} detail={result.Detail}");
		return result;
	}

	private CpuTuningResult AutoApplyCurrentLimit(bool tdc, int savedAmps, bool simulate, Stopwatch stopwatch, out string summary, out bool attempted, string phase = "startup auto-apply")
	{
		attempted = false;
		string name = tdc ? "TDC" : "EDC";
		CpuCurrentLimitsProbe? probe = _currentLimits;
		if (probe == null || !probe.Writable)
		{
			summary = $"{name} skipped: no writable current-limit path";
			Logger.WriteLine($"[cpu-current] {phase} skipped: {summary}; no command sent");
			return new CpuTuningResult(Success: false, Verified: false, $"{name} auto-apply skipped: no writable current-limit path.");
		}
		int? current = tdc ? (int?)probe.TdcAmps : (int?)probe.EdcAmps;
		if (current.HasValue && current.Value == savedAmps)
		{
			summary = $"{name} already at the saved value {savedAmps} A; no command sent";
			Logger.WriteLine($"[cpu-current] {phase}: {name} {savedAmps} A already matches the read-back; no command sent");
			return new CpuTuningResult(Success: false, Verified: false, summary);
		}
		if (simulate)
		{
			summary = $"simulate: {name} capability OK; would write {name} {savedAmps} A; nothing written";
			Logger.WriteLine($"[cpu-current] auto-apply SIMULATE: {summary} ({stopwatch.ElapsedMilliseconds} ms)");
			return new CpuTuningResult(Success: false, Verified: false, summary);
		}
		Logger.WriteLine($"[cpu-current] {phase} writing {name} {savedAmps} A (saved value)");
		attempted = true;
		CpuTuningResult result = ApplyCurrentLimit(tdc, savedAmps);
		summary = $"applied {name} {savedAmps} A: success={result.Success} verified={result.Verified}";
		Logger.WriteLine($"[cpu-current] {phase}: {name} -> success={result.Success} verified={result.Verified} detail={result.Detail}");
		return result;
	}

	//  （要求④）：判定为"上次非正常关机"时的轻量提示。
	// 沿用本仓库既有的 Toast（与 GpuRestartVerifier 的开机提示同一套），只在
	// 开关为开、而且真的跳过了这一次才提示 —— 一次开机最多一条，绝不弹窗轰炸。
	// 日志是始终写的那一份（见 AutoApplySaved）；CLI 里 Program.toast 为 null，这里自然静默。
	private static void NotifyGuardSkip()
	{
		try
		{
			ToastForm.ShowNotice(Strings.CpuTuneGuardSkipToast);
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[cpu-co] shutdown-guard notice failed: " + ex.Message);
		}
	}

	internal static bool IsIntel()
	{
		if (!X86Base.IsSupported)
		{
			return false;
		}
		(int Eax, int Ebx, int Ecx, int Edx) tuple = X86Base.CpuId(0, 0);
		int item = tuple.Ebx;
		int item2 = tuple.Ecx;
		int item3 = tuple.Edx;
		return ((ReadOnlySpan<byte>)MemoryMarshal.AsBytes(stackalloc int[3] { item, item3, item2 })).SequenceEqual("GenuineIntel"u8);
	}

	//  intel（⑦B）：混合架构（P 核 + E 核）判定 —— CPUID.07H:EDX bit15 = Hybrid。
	// 旧版拿它决定"要不要给 intel-ratio（倍频）这一项"：混合架构上倍频语义不明确，故不给。
	//  这个位在老 Intel（非混合）上是 0 -> 照常给倍频；在 AMD/未知厂商上也返回 false，
	//    但那时 Intel 分支根本走不到（调用点只在 IsIntel 之后）。
	internal static bool IsHybrid()
	{
		if (X86Base.IsSupported)
		{
			return (X86Base.CpuId(7, 0).Edx & 0x8000) != 0;
		}
		return false;
	}

	public void Dispose()
	{
		lock (SyncRoot)
		{
			_intel?.Dispose();
			_smu?.Dispose();
			_io.Dispose();
		}
	}
}
