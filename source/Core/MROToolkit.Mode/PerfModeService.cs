using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MROToolkit.Gpu;
using MROToolkit.Hardware;
using Microsoft.Win32;

namespace MROToolkit.Mode;

internal sealed class PerfModeService
{
	private readonly MechrevoHw _hw;

	private readonly IPerfModeBackend _backend;

	private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

	private readonly object _requestLock = new object();

	private readonly SemaphoreSlim _boundCurveGate = new SemaphoreSlim(1, 1);

	private int _boundCurveApplySeq;

	private CancellationTokenSource? _activationCts;

	private CancellationTokenSource? _editCts;

	private readonly object _redirectLock = new object();

	private readonly Queue<long> _recentRedirects = new Queue<long>();

	private IReadOnlyList<PerfModeDefinition>? _modes;

	private int _requestSeq;
	/// <summary>：最近一次用户/面板下发时刻（TickCount64；0=还没发过）。启动重放据此避让。</summary>
	private static long _lastApplyTick;

	private int _guardSeq;

	private int _activating;

	private int _reconcileSeq;

	private string? _pendingModeId;
	private bool _ecCustomPowerIssuedThisSession;

	internal bool EcCustomPowerIssuedThisSession => _ecCustomPowerIssuedThisSession;
	// 本次开机重放是否已经拿到结论（切了/已一致/无意图）；false 表示要保留档位保护。
	private bool _bootReplayConcluded;

	// (b)懒验证 —— 把"已下发·待确认(Sent)"的步骤连同期望值留着，
	// 在 300ms/2s/4s 多拍重读 + 每次 GCU 状态刷新上再读，读到一致原地升级为已确认（重抛 Applied 刷新界面）。
	private readonly PerfLazyVerifier _lazyVerifier;

	// (c)：reconcile 重应用循环收敛用的状态 ——
	// ① 记下"本进程刚下发的字段/值"，比对时排除掉（抑制"自己改的配置被自己判为外部变化"）；
	// ② _applyInFlight：有下发在飞行中时不得并发重应用；③ _lastReconcileTicks：同档位重应用冷却。
	private readonly object _selfIssueLock = new object();

	private readonly Dictionary<string, SelfIssuedWrite> _selfIssuedWrites = new Dictionary<string, SelfIssuedWrite>(StringComparer.Ordinal);

	private int _applyInFlight;

	private long _lastReconcileTicks;

	private int _reconcileRetryScheduled;

	private const string SelfKeyPowerOverlay = "app:WindowsPowerMode";
	/// <summary>Windows 电源模式写入代际号：只有最新一次请求允许落盘，晚到的旧请求丢弃。</summary>
	private int _overlayGeneration;

	private const string SelfKeyCpuBoost = "app:CpuBoost";

	private const string SelfKeyPowerPlan = "app:PowerPlanGuid";

	private const string SelfKeyFanBoost = "app:FanBoost";


	/// <summary>(c) 宽限期：刚由本进程下发的字段在这之内不判"外部改变/漂移"（驱动与固件回读实测滞后 2~4s）。</summary>
	internal static int SelfIssueGraceMs { get; set; } = 6000;

	/// <summary>(c) 冷却：同一档位这么多毫秒内最多重应用一次（去抖，避免一串状态刷新各写一遍硬件）。</summary>
	internal static int ReconcileCooldownMs { get; set; } = 15000;

	private sealed record SelfIssuedWrite(string Value, long Ticks);

	public static PerfModeService? Instance { get; private set; }

	// （开机档位重放）重放落地前，固件回读/启动对账都不得覆盖档位记忆，
	// 否则开机第一帧快照就会把"上次选狂暴"改回固件默认档，重放也就失去依据。
	// 时间兜底 60s：重放没跑（没有服务实例/后端未就绪）时不能永久锁住对账。
	private long _bootIntentGuardUntilTick = Environment.TickCount64 + 60000;

	private bool BootIntentGuardActive => Environment.TickCount64 < Interlocked.Read(ref _bootIntentGuardUntilTick);

	internal void EndBootIntentGuard(string why)
	{
		if (Interlocked.Exchange(ref _bootIntentGuardUntilTick, 0L) != 0L)
		{
			Logger.WriteLine("[perfmode] 档位记忆保护解除（" + why + "）");
		}
	}

	public IReadOnlyList<PerfModeDefinition> Modes => _modes ?? (_modes = PerfModeStore.Load());

	/// <summary>丢弃缓存、从存储重新读取全部档位（用于切档后强制刷新界面）。</summary>
	public void ReloadModesFromStore()
	{
		_modes = PerfModeStore.Load();
	}

	public string ActiveModeId => PerfModeStore.ActiveModeId;

	public string? PendingModeId => Volatile.Read(in _pendingModeId);

	public string DisplayedModeId => PendingModeId ?? ActiveModeId;

	/// <summary>等待当前模式激活/编辑结束，避免切换后立刻点应用时 UpdateAsync 直接返回空结果。</summary>
	internal async Task<bool> WaitForActivationIdleAsync(TimeSpan timeout)
	{
		DateTime deadline = DateTime.UtcNow + timeout;
		while (PendingModeId != null || Volatile.Read(in _activating) > 0)
		{
			if (DateTime.UtcNow >= deadline)
			{
				return false;
			}
			await Task.Delay(40).ConfigureAwait(continueOnCapturedContext: false);
		}
		return true;
	}

	public void NotifyExternalSwitch(string modeId, bool applyBoundGpuVfCurve = true)
	{
		_hw?.SetSoftwareCustomModeActive(modeId.StartsWith("custom", StringComparison.OrdinalIgnoreCase));
		if (string.Equals(ActiveModeId, modeId, StringComparison.Ordinal))
		{
			return;
		}
		PerfModeStore.ActiveModeId = modeId;
		ApplyBoundPowerPlanForMode(modeId, "external switch");
		if (applyBoundGpuVfCurve && (_bootReplayConcluded || !BootIntentGuardActive))
		{
			QueueBoundGpuVfCurveApply(modeId, "external switch");
		}
		RaiseActiveChanged();
	}

	/// <summary>用户主动选定内置档：当前档与开机意图一起记，重启按这次选择恢复。</summary>
	public void RememberIntent(string modeId)
	{
		if (string.IsNullOrEmpty(modeId) || (object)Find(modeId) == null)
		{
			return;
		}
		PerfModeStore.SetActiveFor(PowerSourceKey(), modeId);
		PerfModeStore.BootIntentId = modeId;
	}

	public PerfModeDefinition? Active => Find(ActiveModeId);

	public PerfModeDefinition LastCustom
	{
		get
		{
			PerfModeDefinition perfModeDefinition = Find(PerfModeStore.LastCustomId);
			if ((object)perfModeDefinition == null || !perfModeDefinition.IsCustom)
			{
				return Modes.First((PerfModeDefinition m) => m.IsCustom);
			}
			return perfModeDefinition;
		}
	}

	public static int SlotCount => FirmwareSlotPlanner.SlotCountFor(ReadCustomizeTarget());

	internal static int[] GuardCheckDelaysMs { get; set; } = new int[4] { 1500, 3000, 6000, 10000 };

	public event Action? ModesChanged;

	public event Action? ActiveChanged;

	public event Action<PerfApplyOutcome>? Applied;

	private PerfModeService(MechrevoHw hw, IPerfModeBackend backend)
	{
		_hw = hw;
		_backend = backend;
		// (b)：懒验证 —— 探测函数走"驱动/NVAPI 回读（GPU 超频）→ GCU 页面状态回读"两级；
		// 升级后重抛 Applied（界面刷新）；GPU 超频确认后回调 MechrevoHw 丢掉滞后的提升助手快照。
		_lazyVerifier = new PerfLazyVerifier(ProbeStepAsync, RaiseApplied, OnGpuOverclockReadbackConfirmed);
		// (b)："下一次 GCU 状态刷新（或下一次读回）"的入口：GCU 每次刷页面状态（含 HWOC 的 Support/Enable/偏移）都会触发。
		//  这里只把待办标成"到期立刻读"，读硬件在懒验证的后台循环里做（事件处理器里不做慢活）。
		hw.CustomModeChanged += OnHwCustomModeChanged;
		hw.ModeChanged += OnSharedFirmwareModeChanged;
		// 强冷只留快捷开关：一次性清掉旧版本留下的强冷配置键。
		PerfModeStore.CleanupLegacyFanBoostKeys();
	}

	private void OnHwCustomModeChanged()
	{
		_lazyVerifier.ProbeNow();
	}

	private Task<bool?> ProbeStepAsync(PerfApplyStep step)
	{
		MechrevoHw hw = _hw;
		// ① GPU 超频相关步骤优先走驱动/NVAPI 回读 —— 就是 (a) 里那串多拍重读。
		//    用三值判据（读得到=true/false，读不到=null），这样"读得到却一直对不上"到期限才如实标「可能没生效」。
		if (hw != null && PerfLazyVerifier.IsGpuOverclockStep(step) && hw.DirectGpuOverclockBackendPresent)
		{
			bool? verdict = (step.Kind == PerfApplyStepKind.ApplyGpuOverclock)
				? hw.DriverGpuOverclockOffsetsVerdict(step.GpuOffsets?.Core ?? 0, step.GpuOffsets?.Memory ?? 0)
				: hw.DriverGpuOverclockFieldVerdict(step.WireKey, step.Number);
			if (verdict.HasValue)
			{
				return Task.FromResult(verdict);
			}
		}
		// ② 其余（以及驱动后端缺失时）走 GCU 页面状态回读：与 reconcile 同一份快照，判据完全一致。
		if (hw == null || !hw.IsConnected)
		{
			return Task.FromResult<bool?>(null);
		}
		return Task.FromResult(PerfLazyVerifier.CompareLive(SnapshotLive(includeFanCurves: false), step));
	}

	private void OnGpuOverclockReadbackConfirmed()
	{
		MechrevoHw hw = _hw;
		if (hw != null)
		{
			hw.NotifyGpuOverclockReadbackConfirmed();
		}
	}

	/// <summary>
	/// (b)(c)所有下发都从这里走 —— 除了照旧调 PerfModeRunner，额外做两件事：
	/// ① 记下"本进程刚下发的字段/值"（= 抑制 reconcile/guard 把自己的写入误判成"外部改变"，见 WasSelfIssuedRecently）；
	/// ② 把结果里"已下发·待确认(Sent)"的步骤登记给懒验证（多拍重读 + 每次 GCU 状态刷新，读到一致自动升级为已确认）。
	///  _applyInFlight 计数：有下发在飞行中时，reconcile/guard 一律不得并发重应用。
	///  下发链本身（PerfModeApplyPlanner → PerfModeRunner → MechrevoService.SetCustomDetail）一字未改。
	/// </summary>
	private async Task<PerfApplyOutcome> RunStepsAsync(string modeId, IReadOnlyList<PerfApplyStep> steps, CancellationToken ct = default(CancellationToken),
		bool willActivate = false, string? curveProfileId = null)
	{
		if (_backend is PerfModeBackend perfBackend)
		{
			perfBackend.FanCurveTargetModeId = curveProfileId ?? modeId;
			perfBackend.FanCurveTargetWillActivate = willActivate;
		}
		Interlocked.Increment(ref _applyInFlight);
		PerfApplyOutcome perfApplyOutcome;
		try
		{
			perfApplyOutcome = await PerfModeRunner.RunAsync(modeId, steps, _backend, ct).ConfigureAwait(continueOnCapturedContext: false);
			// 但 PL1/PL2/温度墙会走 WMI 23 真下发 ⇒ 标记 LocalApply，让 ModeSwitched 按"字段全成功"判定
			if (_hw != null && (_hw.UsesBaolongda || _hw.SmuCustomApu || _hw.IsTongfang1020EcLocal
				|| _hw.IsEmdoorEwmiMachine || _hw.UsesWujie16ProWmi))
			{
				perfApplyOutcome = perfApplyOutcome with { LocalApply = true };
			}
		}
		finally
		{
			Interlocked.Decrement(ref _applyInFlight);
		}
		RecordSelfIssued(perfApplyOutcome);
		MechrevoHw hw = _hw;
		_lazyVerifier.Register(perfApplyOutcome, hw != null && hw.DirectGpuOverclockBackendPresent);
		return perfApplyOutcome;
	}

	/// <summary>(c)：把这次下发真正写进去（没被判失败）的字段/值记下来。</summary>
	private void RecordSelfIssued(PerfApplyOutcome outcome)
	{
		if (outcome == null)
		{
			return;
		}
		long now = Environment.TickCount64;
		lock (_selfIssueLock)
		{
			PruneSelfIssued(now);
			foreach (PerfApplyStepOutcome item in outcome.Steps)
			{
				if (item.Result != PerfApplyResult.Failed)
				{
					RecordSelfIssuedLocked(item.Step, now);
				}
			}
		}
	}

	/// <summary>(c)：reconcile 自己补写的单个字段同样算"程序下发"。</summary>
	private void RecordSelfIssued(string key, string value)
	{
		long now = Environment.TickCount64;
		lock (_selfIssueLock)
		{
			PruneSelfIssued(now);
			_selfIssuedWrites[key] = new SelfIssuedWrite(value ?? "", now);
		}
	}

	private void RecordSelfIssuedLocked(PerfApplyStep step, long now)
	{
		switch (step.Kind)
		{
		case PerfApplyStepKind.WriteFirmwareField:
			if (step.WireKey != null)
			{
				_selfIssuedWrites[step.WireKey] = new SelfIssuedWrite(step.Value ?? "", now);
			}
			break;
		case PerfApplyStepKind.ApplyGpuOverclock:
			if (step.GpuOffsets.HasValue)
			{
				_selfIssuedWrites["GpuCoreClockOffsetOC"] = new SelfIssuedWrite(step.GpuOffsets.Value.Core.ToString(CultureInfo.InvariantCulture), now);
				_selfIssuedWrites["GpuMemoryClockOffsetOC"] = new SelfIssuedWrite(step.GpuOffsets.Value.Memory.ToString(CultureInfo.InvariantCulture), now);
			}
			_selfIssuedWrites["OverClockingSwitch"] = new SelfIssuedWrite((step.Number == 1) ? "1" : "0", now);
			break;
		case PerfApplyStepKind.ApplyPowerOverlay:
			_selfIssuedWrites[SelfKeyPowerOverlay] = new SelfIssuedWrite(step.Number.ToString(CultureInfo.InvariantCulture), now);
			break;
		case PerfApplyStepKind.ApplyCpuBoost:
			_selfIssuedWrites[SelfKeyCpuBoost] = new SelfIssuedWrite(step.Number.ToString(CultureInfo.InvariantCulture), now);
			break;
		case PerfApplyStepKind.ApplyPowerPlan:
			_selfIssuedWrites[SelfKeyPowerPlan] = new SelfIssuedWrite(step.Value ?? "", now);
			break;
		case PerfApplyStepKind.ApplyFanBoost:
			_selfIssuedWrites[SelfKeyFanBoost] = new SelfIssuedWrite((step.Number == 1) ? "1" : "0", now);
			break;
		}
	}

	private void PruneSelfIssued(long now)
	{
		if (_selfIssuedWrites.Count < 32)
		{
			return;
		}
		long num = SelfIssueGraceMs * 4;
		foreach (string item in _selfIssuedWrites.Where((KeyValuePair<string, SelfIssuedWrite> kv) => now - kv.Value.Ticks > num).Select((KeyValuePair<string, SelfIssuedWrite> kv) => kv.Key).ToList())
		{
			_selfIssuedWrites.Remove(item);
		}
	}

	/// <summary>(c)：这个字段是不是"本进程刚下发过、且目标值一模一样" —— 是的话本次差异属于自触发，宽限期内不重应用。</summary>
	private bool WasSelfIssuedRecently(string key, string value)
	{
		lock (_selfIssueLock)
		{
			if (!_selfIssuedWrites.TryGetValue(key, out SelfIssuedWrite selfIssuedWrite))
			{
				return false;
			}
			if (Environment.TickCount64 - selfIssuedWrite.Ticks > SelfIssueGraceMs)
			{
				return false;
			}
			return string.Equals(selfIssuedWrite.Value, value ?? "", StringComparison.Ordinal);
		}
	}

	private bool ApplyInFlight => Volatile.Read(in _applyInFlight) > 0;

	/// <summary>确保服务实例存在：上层只给硬件对象，不用自己组装服务（EC 直连/GCU 都适用）。</summary>
	public static PerfModeService EnsureCreated(MechrevoHw hw)
	{
		ArgumentNullException.ThrowIfNull(hw, "hw");
		return Instance ?? Create(new MechrevoService(hw), hw);
	}
	public static PerfModeService Create(MechrevoService service, MechrevoHw hw)
	{
		ArgumentNullException.ThrowIfNull(service, "service");
		ArgumentNullException.ThrowIfNull(hw, "hw");
		PerfModeStore.MigrateLegacy();
		EnsureWujie16ProFirstInstallDefault(hw);
		PerfModeService perfModeService = new PerfModeService(hw, new PerfModeBackend(service, hw));
		Instance = perfModeService;
		// 上次异常退出可能把 NVAPI P0 偏移留在驱动里；启动时清一次，失败保留标志供下次重试。
		(perfModeService._backend as PerfModeBackend)?.TryClearNvapiResidue("启动对账");
		// （修 B1「旧键 split-brain」）：托盘切自定义档（SettingsForm）与电源变化重应用
		// （ModeControl.ReapplyCustomProfileAsync）都走 WinPowerPlan.ApplyProfile(固件档位号)，而旧实现
		// 读的是已废弃的旧键 customN_plan / customN_boost（从不清除，还会被「当前活动方案」自动播种），
		// 会用过期方案覆盖新引擎刚设好的电源计划。这里把那条路径接到新引擎：按固件槽位归属反查
		// 自定义档（与 NotifyTrayCustomProfile 同一判据），只下发该档已保存的方案 / 睿频，只读不写。
		WinPowerPlan.ApplyProfileOverride = ApplySlotPowerProfile;
		return perfModeService;
	}

	/// <summary>
	/// 无界 16 Pro 没有固件档位回读，首次安装先落一份软件默认档位（平衡）；
	/// 启动重放随后按这份记忆向 OEM WMI 下发。
	/// </summary>
	private static void EnsureWujie16ProFirstInstallDefault(MechrevoHw hw)
	{
		if (!hw.UsesWujie16ProWmi || PerfModeStore.HasStoredActive)
		{
			return;
		}
		string balanced = PerfModeDefinition.BuiltInId(PerfModeKind.Balanced);
		string? bootIntent = PerfModeStore.BootIntentId;
		bool hasValidIntent = !string.IsNullOrEmpty(bootIntent)
			&& PerfModeStore.Load().Any(mode => string.Equals(mode.Id, bootIntent, StringComparison.Ordinal));
		string initial = hasValidIntent ? bootIntent! : balanced;
		PerfModeStore.ActiveModeId = initial;
		PerfModeStore.SetActiveFor(PowerSourceKey(), initial);
		if (!hasValidIntent)
		{
			PerfModeStore.BootIntentId = initial;
		}
		Logger.WriteLine("[perfmode] 无界 16 Pro 首次安装默认档位=" + initial + "（已记录，等待启动下发）");
	}

	/// <summary>自定义档不再管理 Windows 电源设置，固件槽位切换不改动电源方案与睿频。</summary>
	private static bool ApplySlotPowerProfile(int slotIndex)
	{
		Logger.WriteLine($"WinPowerPlan ApplyProfile({slotIndex}): 电源设置已移至极客调教·电源计划调节，未改动 Windows 电源设置");
		return true;
	}

	public PerfModeDefinition? Find(string? id)
	{
		if (id != null)
		{
			return Modes.FirstOrDefault((PerfModeDefinition m) => string.Equals(m.Id, id, StringComparison.Ordinal));
		}
		return null;
	}

	private static int ReadCustomizeTarget()
	{
		try
		{
			using RegistryKey registryKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
			using RegistryKey registryKey2 = registryKey.OpenSubKey("SOFTWARE\\OEM\\GamingCenter2");
			return (!(registryKey2?.GetValue("CustomizeTarget") is int num)) ? 1 : num;
		}
		catch
		{
			return 1;
		}
	}

	public static bool TurboAutoOcEnabled()
	{
		PerfModeSettings perfModeSettings = PerfModeStore.LoadSettings(PerfModeDefinition.BuiltInId(PerfModeKind.Turbo));
		if (!perfModeSettings.GpuOverclockOn.HasValue && !perfModeSettings.GpuCoreOffset.HasValue)
		{
			return !perfModeSettings.GpuMemoryOffset.HasValue;
		}
		return false;
	}

	private void Invalidate()
	{
		_modes = null;
		try
		{
			ModesChanged?.Invoke();
		}
		catch (Exception ex)
		{
			Logger.WriteLine("PerfModes ModesChanged handler failed: " + ex.Message);
		}
	}

	private void RaiseActiveChanged()
	{
		try
		{
			ActiveChanged?.Invoke();
		}
		catch (Exception ex)
		{
			Logger.WriteLine("PerfModes ActiveChanged handler failed: " + ex.Message);
		}
	}

	private void RaiseApplied(PerfApplyOutcome outcome)
	{
		try
		{
			Applied?.Invoke(outcome);
		}
		catch (Exception ex)
		{
			Logger.WriteLine("PerfModes Applied handler failed: " + ex.Message);
		}
	}

	private PerfModeCapabilities Capabilities()
	{
		return PerfModeBackend.CapabilitiesFrom(_hw);
	}

	private static int PowerSourceKey()
	{
		return (int)SystemInformation.PowerStatus.PowerLineStatus;
	}

	public async Task<PerfApplyOutcome?> ActivateAsync(string modeId, string reason, bool forceParameters = false)
	{
		// 只有“用户/面板发起的下发”才记时刻；启动重放本身不记（否则会把自己挡掉）。
		if (string.IsNullOrEmpty(reason) || reason.IndexOf("replay", StringComparison.OrdinalIgnoreCase) < 0)
		{
			Interlocked.Exchange(ref _lastApplyTick, Environment.TickCount64);
		}
		//  （「高性能电源」彻底解耦 GCU）：切档时由 LM 自己同步 Windows「电源模式」
		//   （设置 → 系统 → 电源 → 电源模式：最佳性能 / 平衡 / 最佳能效）
		//    纯 Windows API（powrprof `PowerSetActiveOverlayScheme`）⇒ 不依赖 GCU、不按能力位、不写 EC
		//     所有机型都由这里设置 Windows 电源模式，GCU 机型不再等待厂商链路。
		if (!SharedModeProfilesAvailable)
		{
			ApplyWindowsPowerOverlay(modeId);
		}
		return await ActivateIfCurrentAsync(modeId, reason, forceParameters, null).ConfigureAwait(continueOnCapturedContext: false);
	}

	internal bool SharedModeProfilesAvailable => _hw.SupportsSharedModeProfiles;

	internal static bool SharedModeProfilesAvailableFor(MechrevoHw? hw) => hw?.SupportsSharedModeProfiles == true;

	private PerfModeDefinition? SharedProfileFor(int visualMode)
	{
		if (!SharedModeProfilesAvailable || !ModeProfileConfig.IsBindable(visualMode))
		{
			return null;
		}
		string? id = ModeProfileConfig.GetSharedCustomModeId(visualMode);
		if (id == null || !PerfModeCollection.TryParseCustomOrdinal(id, out int ordinal)
			|| !PerfModeStore.LoadCustomOrdinals().Contains(ordinal))
		{
			return null;
		}
		return new PerfModeDefinition(id, PerfModeKind.Custom, null, PerfModeStore.LoadSettings(id));
	}

	internal bool UsesSharedGpuOverclock(int visualMode) => SharedProfileFor(visualMode)?.Settings is { } settings
		&& (settings.GpuOverclockOn.HasValue || settings.GpuCoreOffset.HasValue || settings.GpuMemoryOffset.HasValue);

	internal static string SharedBuiltInId(int visualMode) => PerfModeDefinition.BuiltInId(ModeProfileConfig.BuiltInKind(visualMode));

	internal async Task<string> GetSharedProfileSelectionAsync(int visualMode)
	{
		await _gate.WaitAsync().ConfigureAwait(false);
		try
		{
			if (SharedModeProfilesAvailable && ModeProfileConfig.IsBindable(visualMode))
			{
				ModeProfileConfig.MigrateSelectedProfile(visualMode);
			}
			return SharedProfileFor(visualMode)?.Id ?? SharedBuiltInId(visualMode);
		}
		finally
		{
			_gate.Release();
		}
	}

	internal PerfModeSettings GetSharedBuiltInDefaults(int visualMode) =>
		VendorModeDefaults.ComposeProfile(ModeProfileConfig.BuiltInKind(visualMode), _hw, 0);

	internal Task<bool> SwitchTurboSubModeAsync(bool silent) =>
		_backend.SwitchTurboSubModeAsync(silent, CancellationToken.None);

	internal async Task<MechrevoService.ModeSwitchResult> SwitchSharedBuiltInAsync(int visualMode, bool? silentTurbo = null)
	{
		PerfModeKind kind = visualMode == 1 && (silentTurbo ?? MechrevoService.IsSilentTurboActive)
			? PerfModeKind.SilentTurbo : ModeProfileConfig.BuiltInKind(visualMode);
		var outcome = await ActivateAsync(PerfModeDefinition.BuiltInId(kind), "built-in mode").ConfigureAwait(false);
		if (outcome?.ModeSwitched == true && outcome.AnyFailed)
		{
			Logger.WriteLine("[perf-profile] 档位已切换，部分配置未应用：" + outcome.Describe());
		}
		return outcome == null ? MechrevoService.ModeSwitchResult.Superseded
			: outcome.ModeSwitched ? MechrevoService.ModeSwitchResult.Ok : MechrevoService.ModeSwitchResult.Failed;
	}

	internal enum SharedProfileSaveResult { Saved, Applied, ApplyFailed }

	/// <summary>
	/// 共享配置恢复默认：内置档配置解除绑定，用户新增配置重置参数并保留现有绑定。
	/// </summary>
	internal async Task<bool> ResetSharedProfileAsync(int visualMode, string? customId)
	{
		if (!SharedModeProfilesAvailable || !ModeProfileConfig.IsBindable(visualMode))
		{
			return false;
		}
		await _gate.WaitAsync().ConfigureAwait(false);
		try
		{
			if (customId != null)
			{
				if (!PerfModeStore.Load().Any(mode => mode.IsCustom && mode.Id == customId))
				{
					return false;
				}
				PerfModeStore.ResetSettings(customId);
			}
			else
			{
				ModeProfileConfig.SetSharedCustomModeId(visualMode, null);
			}
		}
		finally
		{
			_gate.Release();
		}
		Invalidate();
		return true;
	}

	internal async Task<SharedProfileSaveResult> SaveSharedProfileAsync(int visualMode, string? customId, PerfModeSettings? settings)
	{
		int request;
		string? activeId;
		await _gate.WaitAsync().ConfigureAwait(false);
		try
		{
			if (customId != null)
			{
				if (settings == null || !PerfModeStore.Load().Any(mode => mode.IsCustom && mode.Id == customId))
				{
					return SharedProfileSaveResult.ApplyFailed;
				}
				PerfModeStore.SaveSettings(customId, settings);
				_modes = null;
			}
			ModeProfileConfig.SetSharedCustomModeId(visualMode, customId);
			request = Volatile.Read(in _requestSeq);
			activeId = PendingModeId == null && SharedModeProfilesAvailable ? ResolveCurrentModeId(_hw) : null;
			if (activeId == null || Find(activeId) is not { IsCustom: false } active)
			{
				return SharedProfileSaveResult.Saved;
			}
			if (PerfModeMapping.ToServiceMode(active.Kind) != visualMode)
			{
				return SharedProfileSaveResult.Saved;
			}
		}
		finally
		{
			_gate.Release();
		}
		var outcome = await ActivateIfCurrentAsync(activeId, "shared profile edited", forceParameters: true, request).ConfigureAwait(false);
		return outcome == null ? SharedProfileSaveResult.Saved
			: outcome.ModeSwitched && !outcome.AnyFailed ? SharedProfileSaveResult.Applied : SharedProfileSaveResult.ApplyFailed;
	}

	internal async Task<bool> RemoveSharedProfileAsync(string modeId)
	{
		int request;
		string? restoreId = null;
		await _gate.WaitAsync().ConfigureAwait(false);
		try
		{
			request = Volatile.Read(in _requestSeq);
			if (PendingModeId == null && SharedModeProfilesAvailable
				&& ResolveCurrentModeId(_hw) is { } id && Find(id) is { IsCustom: false } active
				&& SharedProfileFor(PerfModeMapping.ToServiceMode(active.Kind))?.Id == modeId)
			{
				restoreId = id;
			}
			if (!RemoveCustom(modeId)) return false;
		}
		finally
		{
			_gate.Release();
		}
		if (restoreId != null)
		{
			await ActivateIfCurrentAsync(restoreId, "shared profile removed", forceParameters: true, request).ConfigureAwait(false);
		}
		return true;
	}

	private void OnSharedFirmwareModeChanged(int operatingMode)
	{
		if (!_bootReplayConcluded || !SharedModeProfilesAvailable || Volatile.Read(in _activating) > 0 || operatingMode is < 0 or > 2)
		{
			return;
		}
		int request = Volatile.Read(in _requestSeq);
		_ = ApplyObservedSharedModeAsync(operatingMode, request);
	}

	private async Task ApplyObservedSharedModeAsync(int operatingMode, int request)
	{
		try
		{
			await Task.Delay(300).ConfigureAwait(false);
			if (!ReferenceEquals(Instance, this) || !SharedModeProfilesAvailable || PendingModeId != null
				|| _hw.OperatingMode != operatingMode || ResolveCurrentModeId(_hw) is not { } id
				|| Find(id) is not { IsCustom: false } mode)
			{
				return;
			}
			int visualMode = PerfModeMapping.ToServiceMode(mode.Kind);
			if (SharedProfileFor(visualMode) != null || ModeProfileConfig.PendingLegacyProfile(visualMode) != null
				|| Active is { IsCustom: false } previous && SharedProfileFor(PerfModeMapping.ToServiceMode(previous.Kind)) != null)
			{
				await ActivateIfCurrentAsync(id, "shared profile after hardware mode change", forceParameters: false, request).ConfigureAwait(false);
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[perf-profile] 硬件切档后应用共享配置失败：" + ex.Message);
		}
	}
	// <para>默认映射：安静 ⇒ 2、平衡 ⇒ 0、狂暴/静音狂暴 ⇒ 1。</para>
	public bool ApuAntiDegradeEnabled
	{
		get
		{
			// AC / DC 两套都是 5（高效、积极且有保障）才算开
			PowerNative.GetCPUBoostBoth(out int ac, out int dc);
			return ac == 5 && dc == 5;
		}
		set
		{
			if (value)
			{
				PowerNative.GetCPUBoostBoth(out int prevAc, out int prevDc);
				if (prevAc != 5 || prevDc != 5)
				{
					AppConfig.Set("apuboost_prev", prevAc);
					AppConfig.Set("apuboost_prev_dc", prevDc);
					PowerNative.SetCPUBoost(5);
					Logger.WriteLine($"[power] APU 防缩缸：开 ⇒ 处理器性能提升模式 5（高效、积极且有保障）· 原值 AC={prevAc}/DC={prevDc} 已记");
				}
				AppConfig.Set("apuboost", 1);
				return;
			}
			int restoreAc = AppConfig.Get("apuboost_prev", 1);
			int restoreDc = AppConfig.Get("apuboost_prev_dc", restoreAc);
			PowerNative.SetCPUBoost(restoreAc);
			if (restoreDc != restoreAc)
			{
				PowerNative.SetCPUBoostDc(restoreDc);
			}
			AppConfig.Set("apuboost", 0);
			Logger.WriteLine($"[power] APU 防缩缸：关 ⇒ 还原处理器性能提升模式 AC={restoreAc}/DC={restoreDc}");
		}
	}

	/// <summary>纯 Windows 电源策略入口：不依赖 GCU/PerfModeService 实例。</summary>
	public static bool ApuAntiDegradeStaticEnabled
	{
		get
		{
			PowerNative.GetCPUBoostBoth(out int ac, out int dc);
			return ac == 5 && dc == 5;
		}
	}

	/// <summary>纯 Windows 电源策略入口：APU 防缩缸开关（不依赖 GCU 连接）。</summary>
	public static bool SetApuAntiDegradeStatic(bool enable)
	{
		try
		{
			if (enable)
			{
				PowerNative.GetCPUBoostBoth(out int prevAc, out int prevDc);
				if (prevAc != 5 || prevDc != 5)
				{
					AppConfig.Set("apuboost_prev", prevAc);
					AppConfig.Set("apuboost_prev_dc", prevDc);
					PowerNative.SetCPUBoost(5);
				}
				AppConfig.Set("apuboost", 1);
				return true;
			}
			int restoreAc = AppConfig.Get("apuboost_prev", 1);
			int restoreDc = AppConfig.Get("apuboost_prev_dc", restoreAc);
			PowerNative.SetCPUBoost(restoreAc);
			if (restoreDc != restoreAc)
			{
				PowerNative.SetCPUBoostDc(restoreDc);
			}
			AppConfig.Set("apuboost", 0);
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteError("[power] APU 防缩缸设置失败：" + ex.Message);
			return false;
		}
	}

	/// <summary>纯 Windows 电源模式联动入口；实例不存在时直接走 PowerNative。</summary>
	public static void SetWindowsPowerOverlayEnabledStatic(bool enable)
	{
		AppConfig.Set("bd_power_overlay", enable ? 1 : 0);
		if (Instance != null)
		{
			Instance.WindowsPowerOverlayEnabled = enable;
			return;
		}
		try
		{
			// 打开就把当前档位的电源模式落一次；关闭只停止接管，不改当前状态。
			if (enable)
			{
				PowerNative.SetPowerMode(1);
			}
		}
		catch (Exception ex)
		{
			Logger.WriteError("[power] 高性能电源联动设置失败：" + ex.Message);
		}
	}

	/// <summary>启动时按用户保存的意图恢复「APU 防缩缸」；不强制关闭（避免覆盖其它来源的设置）。</summary>
	internal void ApplyApuAntiDegradeOnStartup()
	{
		if (AppConfig.Get("apuboost", 0) == 0)
		{
			return;
		}
		PowerNative.GetCPUBoostBoth(out int ac, out int dc);
		if (ac == 5 && dc == 5)
		{
			return;
		}
		try
		{
			AppConfig.Set("apuboost_prev", ac);
			AppConfig.Set("apuboost_prev_dc", dc);
			PowerNative.SetCPUBoost(5);
			Logger.WriteError($"[power] 启动恢复 APU 防缩缸：处理器性能提升模式 AC={ac}/DC={dc} → 5");
		}
		catch (Exception ex)
		{
			Logger.WriteError("[power] 启动恢复 APU 防缩缸失败：" + ex.Message);
		}
	}

	public bool WindowsPowerOverlayEnabled
	{
		get
		{
			return AppConfig.Get("bd_power_overlay", 1) != 0;
		}
		set
		{
			AppConfig.Set("bd_power_overlay", value ? 1 : 0);
			Logger.WriteLine($"[power] 高性能电源联动 ⇒ {(value ? "开" : "关")}");
			if (value)
			{
				//  后台执行（回读+重试会 sleep，不能卡 UI 线程）
				_ = Task.Run(() => ApplyWindowsPowerOverlay(Active?.Id ?? string.Empty));
			}
			else
			{
				// 关闭联动只表示"不再由本程序管电源模式"，保持当前档位对应的状态，不主动改。
				Logger.WriteLine("[power] 已关闭联动 ⇒ 不再改动 Windows 电源模式（保持当前）");
			}
		}
	}
	// <para>映射：2=静音 ⇒ 最佳能效 · 0=平衡 ⇒ 平衡 · 1=狂暴/静音狂暴 ⇒ 最佳性能</para>
	/// <summary>按“当前已激活档位”的默认映射应用 Windows 电源模式。</summary>
	public void ApplyWindowsPowerOverlayForActiveMode()
	{
		if (Active == null)
		{
			return;
		}
		ApplyWindowsPowerOverlay(Active.Id);
	}

	public void ApplyWindowsPowerOverlayForUiMode(int mode, bool silentTurbo)
	{
		if (!WindowsPowerOverlayEnabled)
		{
			return;
		}
		int overlay = mode switch
		{
			2 => 2,
			0 => 0,
			1 => 1,
			// 极致狂暴与狂暴共用「高性能电源」这一档；是否真的改电源模式由上面的
			// bd_power_overlay（设置里的高性能电源联动）决定，关掉联动就不动。
			5 => 1,
			_ => -1
		};
		if (overlay < 0)
		{
			return;
		}
		//  后台执行：里面有"回读 + 重试（最多 ~1.4 s）"，不能卡 UI 线程
		// 同时也领一个代际号：晚到的旧请求一律丢弃，避免把新档/恢复后的值写回去。
		int generation = Interlocked.Increment(ref _overlayGeneration);
		_ = Task.Run(() => ApplyWindowsPowerOverlayValue(overlay, generation));
	}

	private void ApplyBoundPowerPlanForMode(string modeId, string reason)
	{
		if (string.IsNullOrEmpty(modeId))
		{
			return;
		}
		string? guid = PerfModeStore.GetBoundPowerPlan(modeId);
		if (string.IsNullOrEmpty(guid))
		{
			return;
		}
		try
		{
			bool applied = _backend.SetPowerPlan(guid);
			Logger.WriteLine("[perfmode] 电源计划绑定：" + modeId + " → " + guid
				+ (applied ? " · 已切换" : " · 切换失败") + "（" + reason + "）");
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[perfmode] 电源计划绑定应用异常：" + modeId + " · " + ex.Message);
		}
	}

	private static bool ShouldAutoApplyBoundCurve(string? reason)
	{
		if (string.IsNullOrEmpty(reason)) return true;
		return reason.IndexOf("replay", StringComparison.OrdinalIgnoreCase) < 0
			&& reason.IndexOf("startup", StringComparison.OrdinalIgnoreCase) < 0
			&& reason.IndexOf("启动", StringComparison.Ordinal) < 0;
	}

	private void QueueBoundGpuVfCurveApply(string modeId, string reason)
	{
		if (!ShouldAutoApplyBoundCurve(reason)) return;
		_ = ApplyBoundGpuVfCurveAsync(modeId, reason);
	}

	private async Task ApplyBoundGpuVfCurveAsync(string modeId, string reason)
	{
		if (!ShouldAutoApplyBoundCurve(reason)) return;
		int seq = Interlocked.Increment(ref _boundCurveApplySeq);
		await _boundCurveGate.WaitAsync().ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			if (seq != Volatile.Read(ref _boundCurveApplySeq)
				|| !string.Equals(ActiveModeId, modeId, StringComparison.Ordinal))
			{
				return;
			}
			// 性能档位切换后按绑定槽位保存的类型二选一下发，核心偏移与曲线互斥、只会走一条：
			// · 核心偏移激活时保存的是偏移槽位 ⇒ 只下发核心偏移和显存偏移，不应用曲线；
			// · 曲线激活时保存的是曲线槽位 ⇒ 只应用曲线（不碰核心偏移），槽位记录的显存偏移一并下发。
			if (!GpuVfCurveBindings.TryGetBoundSlot(modeId, out GpuVfCurveSlot slot))
			{
				Logger.WriteLine("[gpu-tuning] 性能档位联动：" + modeId + " 未绑定槽位 ⇒ 跳过");
				return;
			}
			if (slot.IsOffset)
			{
				int core = slot.CoreOffsetMhz;
				int memory = slot.MemoryOffsetMhz;
				GpuTuningConfig.SaveOffsets(core, memory, core != 0 || memory != 0);
				if (NvapiVfCurve.IsCurveActive
					&& !await Task.Run(() => NvapiVfCurve.Reset(out _, clearStartupSettings: false)).ConfigureAwait(continueOnCapturedContext: false))
				{
					Logger.WriteError("[gpu-tuning] 性能档位联动：" + modeId + " · 槽位=" + slot.Name + " · 无法关闭当前曲线，偏移未应用");
					return;
				}
				bool applied = await _backend.ApplyGpuOverclockAsync(true, core, memory, CancellationToken.None)
					.ConfigureAwait(continueOnCapturedContext: false);
				string offsetMessage = "[gpu-tuning] 性能档位联动：" + modeId + " · 槽位=" + slot.Name
					+ " · 核心偏移=" + core + "MHz · 显存偏移=" + memory + "MHz"
					+ " · " + (applied ? "已应用" : "未应用");
				if (applied) Logger.WriteLine(offsetMessage);
				else Logger.WriteError(offsetMessage);
				return;
			}
			GpuTuningConfig.SaveCurveMemory(slot.MemoryOffsetMhz);
			(bool ok, string detail) = await Task.Run(() =>
			{
				bool applied = NvapiVfCurve.ApplyPoints(slot.Points, slot.FullRange, out _, out string applyDetail);
				return (applied, applyDetail);
			}).ConfigureAwait(continueOnCapturedContext: false);
			string message = "[gpu-vf] 性能档位联动：" + modeId + " · 槽位=" + slot.Name
				+ " · " + (ok ? "已应用" : "未应用") + " · " + detail;
			if (ok) Logger.WriteLine(message);
			else if (GpuTuningConfig.CoreOcActive)
				Logger.WriteError(message + "（该槽位保存的是曲线，核心偏移启用时不会应用；如需切档下发偏移，请在核心偏移激活时重新保存槽位）");
			else Logger.WriteError(message);
			int memoryOffset = slot.MemoryOffsetMhz;
			if (ok && memoryOffset != 0)
			{
				bool memoryApplied = await _backend.ApplyGpuOverclockAsync(true, 0, memoryOffset, CancellationToken.None)
					.ConfigureAwait(continueOnCapturedContext: false);
				string memoryMessage = "[gpu-tuning] 性能档位联动显存偏移：" + modeId + " · " + memoryOffset + "MHz"
					+ " · " + (memoryApplied ? "已应用" : "未应用");
				if (memoryApplied) Logger.WriteLine(memoryMessage);
				else Logger.WriteError(memoryMessage);
			}
		}
		catch (Exception ex)
		{
			Logger.WriteError("[gpu-vf] 性能档位联动失败：" + modeId + " · " + ex.Message);
		}
		finally
		{
			_boundCurveGate.Release();
		}
	}

	/// <summary>极客调教显卡页单独下发核心/显存偏移，不写入任何性能档配置。</summary>
	public async Task<bool> ApplyGpuTuningOffsetsAsync(bool on, int core, int memory, CancellationToken ct = default)
	{
		await _gate.WaitAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			return await _backend.ApplyGpuOverclockAsync(on, core, memory, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		finally
		{
			_gate.Release();
		}
	}

	private static PerfApplyStep? BoundPowerPlanStep(string modeId)
	{
		string? guid = PerfModeStore.GetBoundPowerPlan(modeId);
		if (string.IsNullOrEmpty(guid))
		{
			return null;
		}
		return new PerfApplyStep(PerfApplyStepKind.ApplyPowerPlan, null, guid, 0,
			IsCpuCurve: false, null, PerfApplyVerify.PowerPlan);
	}

	/// <summary> 把 Windows 电源模式设成给定 overlay（0=平衡 / 1=最佳性能 / 2=最佳能效），失败只记日志。</summary>
	private void ApplyWindowsPowerOverlayValue(int overlay, int generation)
	{
		if (generation != Volatile.Read(ref _overlayGeneration))
		{
			Logger.WriteLine("[power] Windows 电源模式写入过期（overlay=" + overlay + "）⇒ 丢弃");
			return;
		}
		// （判据：「代码顺序 —— 直接跟着 GCU 发命令同时，不要等回读」）
		string name = (overlay == 1) ? "最佳性能" : ((overlay == 2) ? "最佳能效" : "平衡");
		try
		{
			PowerNative.SetPowerMode(overlay);
			Logger.WriteLine($"[power] Windows 电源模式 → {name}（overlay={overlay} · 与切档同时下发 · 不等回读 · 纯 Windows API）");
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[power] Windows 电源模式设置失败（已吞掉）：" + ex.Message);
		}
	}

	private void ApplyWindowsPowerOverlay(string modeId)
	{
		PerfModeDefinition mode = Find(modeId);
		if ((object)mode == null)
		{
			return;
		}
		// 0.293.5.1 基线：“高性能电源”总开关关闭时，任何档位都不下发 Windows 电源模式。
		if (AppConfig.Get("bd_power_overlay", 1) == 0)
		{
			return;
		}
		// 电源模式由「极客调教 → 电源计划调节」控制，这里只保留按档位的默认映射。
		int overlay = mode.Kind switch
		{
			PerfModeKind.Silent => 2,
			PerfModeKind.Balanced => 0,
			PerfModeKind.Turbo => 1,
			PerfModeKind.SilentTurbo => 1,
			_ => -1
		};
		if (overlay < 0 || overlay > 2)
		{
			return;
		}
		// 同步路径是最新的权威值 ⇒ 领新代际，作废所有还在飞的异步写入。
		Interlocked.Increment(ref _overlayGeneration);
		try
		{
			string name = (overlay == 1) ? "最佳性能" : ((overlay == 2) ? "最佳能效" : "平衡");
			PowerNative.SetPowerMode(overlay);
			Logger.WriteLine($"[power] Windows 电源模式 → {name}（overlay={overlay} · 纯 Windows API，不依赖 GCU/能力位）");
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[power] Windows 电源模式设置失败（已吞掉）：" + ex.Message);
		}
	}

	private async Task<PerfApplyOutcome?> ActivateIfCurrentAsync(string modeId, string reason, bool forceParameters, int? expectedRequest)
	{
		int request;
		CancellationTokenSource requestCts;
		CancellationTokenSource activationCts;
		CancellationTokenSource editCts;
		lock (_requestLock)
		{
			if (expectedRequest.HasValue)
			{
				int valueOrDefault = expectedRequest.GetValueOrDefault();
				if (valueOrDefault != _requestSeq)
				{
					return null;
				}
			}
			request = Interlocked.Increment(ref _requestSeq);
			requestCts = new CancellationTokenSource();
			activationCts = _activationCts;
			editCts = _editCts;
			_activationCts = requestCts;
			Volatile.Write(ref _pendingModeId, modeId);
		}
		try
		{
			activationCts?.Cancel();
		}
		catch (ObjectDisposedException)
		{
		}
		try
		{
			editCts?.Cancel();
		}
		catch (ObjectDisposedException)
		{
		}
		RaiseActiveChanged();
		bool locked = false;
		Stopwatch elapsed = Stopwatch.StartNew();
		try
		{
			await _gate.WaitAsync(requestCts.Token).ConfigureAwait(continueOnCapturedContext: false);
			locked = true;
			Interlocked.Increment(ref _activating);
			Interlocked.Increment(ref _guardSeq);
			if (request != Volatile.Read(in _requestSeq))
			{
				return null;
			}
			Logger.WriteLine($"PerfModes: {modeId} gate acquired after {elapsed.ElapsedMilliseconds}ms");
			return await ActivateLockedAsync(modeId, reason, forceParameters, requestCts.Token).ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (OperationCanceledException) when (requestCts.IsCancellationRequested)
		{
			Logger.WriteLine($"PerfModes: {modeId} superseded after {elapsed.ElapsedMilliseconds}ms");
			return null;
		}
		finally
		{
			if (locked)
			{
				Interlocked.Decrement(ref _activating);
				_gate.Release();
			}
			lock (_requestLock)
			{
				if (_activationCts == requestCts)
				{
					_activationCts = null;
					Volatile.Write(ref _pendingModeId, null);
				}
			}
			requestCts.Dispose();
			RaiseActiveChanged();
		}
	}

	/// <summary>
	/// EC 直连下的显卡超频与功耗下发：超频走 NVAPI P0 直写，基础功耗/动态加速走本地 EC（一次写全、带回读）。
	/// </summary>
	private async Task<PerfApplyStepOutcome?> ApplyEcLocalGpuAsync(PerfModeDefinition mode, CancellationToken ct)
	{
		var settings = mode.Settings;
		bool applyOverclock = !MROToolkit.Gpu.GpuTuningConfig.TuningActive
			&& (settings.GpuOverclockOn.HasValue
			|| settings.GpuCoreOffset.HasValue
			|| settings.GpuMemoryOffset.HasValue);
		bool applyPower = !EcGpuPower.UsesLinkedPower(_hw)
			&& (settings.GpuTgp.HasValue || settings.GpuDynamicBoost.HasValue || settings.GpuDynamicBoostOn.HasValue);
		var powerStep = new PerfApplyStep(PerfApplyStepKind.WriteFirmwareField, "GpuConfigurableTGPTarget",
			settings.GpuTgp?.ToString(), Verify: PerfApplyVerify.GpuPowerLimit);
		try
		{
			bool ocOn = applyOverclock && settings.GpuOverclockOn == true;
			int core = ocOn ? settings.GpuCoreOffset.GetValueOrDefault() : 0;
			int memory = ocOn ? settings.GpuMemoryOffset.GetValueOrDefault() : 0;
			bool ocOk = !applyOverclock
				|| await _backend.ApplyGpuOverclockAsync(ocOn, core, memory, ct).ConfigureAwait(continueOnCapturedContext: false);
			bool powerOk = true;
			string powerDetail = "未配置";
			if (applyPower)
			{
				ct.ThrowIfCancellationRequested();
				int tgp = settings.GpuTgp.GetValueOrDefault();
				int db = settings.GpuDynamicBoost.GetValueOrDefault();
				bool dbOn = settings.GpuDynamicBoostOn == true;
				if (EcGpuPower.UsesSmartApcPower(_hw))
				{
					if (!EcGpuPower.TryGetCapabilities(_hw, out var caps, out powerDetail))
						return new PerfApplyStepOutcome(powerStep, PerfApplyResult.Failed, powerDetail);
					tgp = settings.GpuTgp ?? caps.BaseMaxWatts;
					db = settings.GpuDynamicBoost ?? caps.DbMaxWatts;
					dbOn = settings.GpuDynamicBoostOn ?? (caps.DbMaxWatts > 0);
				}
				powerOk = EcGpuPower.TryApply(_hw, tgp, db, dbOn, out powerDetail);
			}
			Logger.WriteError("[perfmode] EC 直连本地应用：" + mode.Id + " 显卡超频=" + ocOk
				+ "（core=" + core + " mem=" + memory + "MHz）· 显卡功耗/动态加速=" + powerOk + " · " + powerDetail);
			return applyPower ? new PerfApplyStepOutcome(powerStep, powerOk ? PerfApplyResult.Confirmed : PerfApplyResult.Failed, powerDetail) : null;
		}
		catch (OperationCanceledException) { throw; }
		catch (Exception ex)
		{
			Logger.WriteLine("[perfmode] EC 直连本地显卡应用异常：" + ex.Message);
			return applyPower ? new PerfApplyStepOutcome(powerStep, PerfApplyResult.Failed, ex.Message) : null;
		}
	}
	private async Task<PerfApplyOutcome?> ActivateLockedAsync(string modeId, string reason, bool forceParameters, CancellationToken ct)
	{
		PerfModeDefinition mode = Find(modeId);
		if ((object)mode == null)
		{
			Logger.WriteLine("PerfModes: activate(" + modeId + ") ignored, mode does not exist");
			return null;
		}
		// 可见性：每次切档入口都留一行（按 模式×当前档 去重），用来确认按钮点击有没有真的进到下发链。
		string switchEntry = "[perfmode] 切档入口：" + mode.Id + "（" + reason + "）· 当前档="
			+ (PerfModeStore.ActiveModeId ?? "");
		if (Logger.TryMarkChanged("perfmode-entry:" + mode.Id + ":" + PerfModeStore.ActiveModeId, switchEntry))
		{
			Logger.WriteError(switchEntry);
		}
		// Intel 星耀 PTL 的自定义 PL1/PL2 已通过当前设备 MSR 验证，允许继续走自定义应用。
		PerfModeSettings expectedSettings = mode.Settings;
		MechrevoHw hw = _hw;
		// EC 直连（GCU 不可用、走本地 ACPI/EC）：档位与本地参数仍可应用，不按"GCU 未连接"拒绝。
		// SMU 机型（无界/星耀 APU）不算 EC 直连应用：它们的自定义只走 SMU，不碰 EC 档位/门控。
		bool ecLocalOnly = MROToolkit.Hardware.TongfangControlModeService.IsEcMode && (hw == null || !hw.IsGcuConnected)
			&& hw != null && !hw.IsLocalCustomMode;
		// （无界 APU）：无 GCU 也可走当前设备 SMU 应用/启动恢复 ⇒ 连接判据放宽（其它机型不变）
		bool ip3SmuUnavailable = hw?.IsIp3Mold == true && mode.IsCustom && !hw.Ip3AmdSmuApu;
		if (ip3SmuUnavailable || hw == null || (!hw.IsConnected && !hw.SmuCustomApu && !ecLocalOnly))
		{
			Logger.WriteLine("PerfModes: activate(" + modeId + ") refused, GCU not connected");
			//  （宝龙达 · 诚实性）：失败原因【按后端如实写】 ——
			//    原来恒写「GCU 未连接」，但宝龙达机型本来就没有 GCU（ 而 `IsConnected` 的判据是
			//      `UsesBuiltInModes || IsGcuConnected` ⇒ 语义是"后端在不在"、不是"有没有跟 GCU 说过话" ）
			//      ⇒ 在宝龙达上这句是【误导】。
			//    非宝龙达（ 含 `hw == null` 这种判不出来的情形 ）⇒ 字符串逐字不变。
			string refusalDetail = ip3SmuUnavailable ? "IP3 的 SMU 自定义通道未就绪"
				: ((hw != null && hw.UsesBaolongda) ? "本机为非 GCU 后端（宝龙达），该步骤不适用"
					: ((hw != null && hw.IsEmdoorEwmiMachine) ? "亿道 EWMI 通道未就绪" : "GCU 未连接"));
			PerfApplyOutcome perfApplyOutcome = new PerfApplyOutcome(modeId, new PerfApplyStepOutcome[1]
			{
				new PerfApplyStepOutcome(SwitchStepFor(mode, 0), PerfApplyResult.Failed, refusalDetail)
			});
			RaiseApplied(perfApplyOutcome);
			return perfApplyOutcome;
		}
		// （当前设备定稿）：无界 + 当前自定义档 ⇒ 明确记录"跳过性能档位下发"（来源=应用/对账）
		if (hw.SmuCustomApu && mode.IsCustom)
		{
			string suppressLog = "[perfmode] 无界 APU：当前为自定义档 ⇒ 跳过性能档位下发（来源=应用/对账）";
			if (Logger.TryMarkChanged("wujie-skip-mode-dispatch-activate", suppressLog))
			{
				Logger.WriteError(suppressLog);
			}
		}		PerfModeCapabilities caps = Capabilities();
		PerfModeDefinition? shared = null;
		if (!mode.IsCustom && SharedModeProfilesAvailable)
		{
			int visualMode = PerfModeMapping.ToServiceMode(mode.Kind);
			ModeProfileConfig.MigrateSelectedProfile(visualMode);
			shared = SharedProfileFor(visualMode);
		}
		IReadOnlyList<FirmwareSlotState> slots = PerfModeStore.LoadSlots(SlotCount);
		FirmwareSlotPlan plan = null;
		bool localSoftwareProfile = mode.IsCustom && (hw.IsTongfang1020EcLocal || hw.IsEmdoorEwmiMachine
			|| hw.UsesWujie16ProWmi);
		// 内置档默认走内置档；只有 30 系「模式 × 配置」重放仍按固件槽下发（显式覆盖）。
		bool firmwareSlotRoute = mode.Route == PerfModeRoute.FirmwareSlot;
		if (firmwareSlotRoute && !ecLocalOnly)
		{
			string activeModeId = ActiveModeId;
			plan = FirmwareSlotPlanner.Plan(mode.Id, mode.Settings.FirmwareSignature(), slots, activeModeId);
			if (localSoftwareProfile && !plan.NeedsParameterWrite)
			{
				plan = plan with
				{
					NeedsParameterWrite = true,
					Reason = "local software profile"
				};
			}
			if (forceParameters && !plan.NeedsParameterWrite)
			{
				plan = plan with
				{
					NeedsParameterWrite = true,
					Reason = "forced rewrite"
				};
			}
		}
		// 纯当前设备 SMU 路径：规划器不生成任何 TongfangGCU/固件档步骤；这里落一行去重日志（默认可见）
		if (caps.WujieSmuLocalOnly && mode.IsCustom)
		{
			string wujieLog = "[perfmode] 无界 APU：应用自定义 ⇒ 跳过 GCU 性能模式下发（仅本机 SMU：PL1="
				+ mode.Settings.Pl1.GetValueOrDefault() + "W/PL2=" + mode.Settings.Pl2.GetValueOrDefault()
				+ "W/tctl=" + mode.Settings.TccTarget.GetValueOrDefault() + "℃）";
			if (Logger.TryMarkChanged("wujie-smu-local-apply", wujieLog))
			{
				Logger.WriteError(wujieLog);
			}
		}
		PerfModeRoute? routeOverride = ecLocalOnly ? PerfModeRoute.BuiltIn
			: ((firmwareSlotRoute && mode.Route != PerfModeRoute.FirmwareSlot) ? PerfModeRoute.FirmwareSlot : (PerfModeRoute?)null);
		IReadOnlyList<PerfApplyStep> readOnlyList = shared == null
			? PerfModeApplyPlanner.Build(mode, plan, caps, includeSwitch: true, routeOverride: routeOverride)
			: PerfModeApplyPlanner.BuildSharedBuiltIn(mode with { Settings = shared.Settings }, caps);
		// EC 直连：没有 GCU 固件通道 ⇒ 字段步不下发，记 Stale（不算失败，界面提示"可能没生效"）。
		List<PerfApplyStepOutcome> ecSkippedSteps = new List<PerfApplyStepOutcome>();
		bool ecCustomApplied = false;
		bool ecCustomPowerConfigured = false;
		bool ecCustomStateApplied = false;
		string ecCustomDetail = "";
		if (ecLocalOnly)
		{
			List<PerfApplyStep> kept = new List<PerfApplyStep>();
			// EC 自定义档通过同一入口进入自定义状态，并尽量一次写入功耗参数。
			if (mode.IsCustom && hw != null)
			{
				ecCustomPowerConfigured = mode.Settings.Pl1.GetValueOrDefault() > 0
					&& mode.Settings.Pl2.GetValueOrDefault() > 0
					&& mode.Settings.Pl4.GetValueOrDefault() > 0;
				if (ecCustomPowerConfigured)
				{
					int? tccTarget = mode.Settings.TccOn == true ? mode.Settings.TccTarget : null;
					ecCustomApplied = MROToolkit.Hardware.NucPerformanceMode.TryApplyCustom(
						mode.Settings.Pl1, mode.Settings.Pl2, mode.Settings.Pl4, tccTarget, out ecCustomDetail,
						applyModeState: true);
					ecCustomStateApplied = ecCustomApplied;
					if (ecCustomApplied)
					{
						_ecCustomPowerIssuedThisSession = true;
					}
					Logger.WriteLineIfChanged("ec-direct-custom-power",
						"[perfmode] EC 直连自定义状态与功耗墙：" + (ecCustomApplied ? "已应用" : "未应用")
						+ " · " + ecCustomDetail);
				}
				else
				{
					ecCustomApplied = MROToolkit.Hardware.TongfangEcControl.TryApplyMode(
						3, out ecCustomDetail, includeVendorLighting: false, assumeFirmwareCustomSlot: true);
					ecCustomStateApplied = ecCustomApplied;
					Logger.WriteLineIfChanged("ec-direct-custom-power",
						"[perfmode] EC 直连自定义状态：" + (ecCustomApplied ? "已应用" : "未应用")
						+ " · 未配置完整功耗墙 · " + ecCustomDetail);
				}
			}
			foreach (PerfApplyStep step in readOnlyList)
			{
				if (mode.IsCustom && step.Kind == PerfApplyStepKind.SwitchBuiltIn)
				{
					if (!ecCustomApplied)
					{
						ecSkippedSteps.Add(new PerfApplyStepOutcome(
							step, PerfApplyResult.Failed, "自定义状态未写入：" + ecCustomDetail));
					}
					continue;
				}
				if (step.Kind == PerfApplyStepKind.WriteFirmwareField)
				{
					if (mode.IsCustom && !caps.UsesLinkedGpuPower && step.WireKey is "GpuConfigurableTGPTarget" or "GpuDynamicBoost" or "GpuDynamicBoostSwitch")
						continue;
					PerfApplyResult skippedResult = mode.IsCustom && !ecCustomPowerConfigured
						? PerfApplyResult.Stale
						: ecCustomApplied ? PerfApplyResult.Confirmed : PerfApplyResult.Failed;
					string skippedDetail = mode.IsCustom && !ecCustomPowerConfigured
						? "未配置完整功耗墙，仅进入自定义状态"
						: ecCustomApplied ? "已随自定义档一次写入" : "自定义档应用未完成：" + ecCustomDetail;
					ecSkippedSteps.Add(new PerfApplyStepOutcome(step,
						skippedResult, skippedDetail));
					continue;
				}
				kept.Add(step);
			}
			readOnlyList = kept;
			Logger.WriteLine("[perfmode] EC 直连应用：" + mode.Id + " ⇒ 档位走本地 EC，跳过固件字段 " + ecSkippedSteps.Count + " 项");
		}
		if (BoundPowerPlanStep(mode.Id) is { } boundPowerPlanStep)
		{
			readOnlyList = readOnlyList.Append(boundPowerPlanStep).ToArray();
		}
		// （当前设备：「显卡超频设置了但频率没变化」· 可观测性①）
		LogGpuOverclockPlan(mode, plan, caps, readOnlyList);
		LogFanPlan(mode, plan, caps, readOnlyList);
		bool fanCurveStepGenerated = readOnlyList.Any((PerfApplyStep s) => s.Kind == PerfApplyStepKind.WriteFanCurve);
		Logger.WriteLine($"PerfModes: activate {mode.Id} ({reason}) route={mode.Route} slot={plan?.SlotIndex.ToString() ?? "-"} write={plan?.NeedsParameterWrite.ToString() ?? "-"} steps={readOnlyList.Count}");
		// （当前设备）：无界目标功耗 ≥ 60W 时，先切狂暴模式再下发 SMU（已在狂暴不重复发）。
		if (caps.WujieSmuLocalOnly && mode.IsCustom)
		{
			int wujieTargetMax = Math.Max(mode.Settings.Pl1.GetValueOrDefault(), mode.Settings.Pl2.GetValueOrDefault());
			if (wujieTargetMax >= 60)
			{
				try
				{
					await _backend.EnsureWujieHighPowerModeAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				catch (Exception exTurbo)
				{
					Logger.WriteError("[perfmode] 无界：切狂暴模式异常（继续下发 SMU）：" + exTurbo.Message);
				}
			}
		}
		Stopwatch elapsed = Stopwatch.StartNew();
		PerfApplyOutcome outcome;
		BaolongdaFanCurveSettings? curveBefore = null;
		bool curveFileExisted = false;
		if (hw.UsesBaolongda && mode.IsCustom)
		{
			curveBefore = hw.LoadBaolongdaFanCurve(mode.Id);
			curveFileExisted = BaolongdaFanCurveStore.ExistsForMode(mode.Id);
		}
		try
		{
			outcome = await RunStepsAsync(mode.Id, readOnlyList, ct, willActivate: true, curveProfileId: shared?.Id)
				.ConfigureAwait(false);
			ct.ThrowIfCancellationRequested();
			if (ecCustomStateApplied)
			{
				ModeControl.SyncExternalModeStatic((int)ConsoleOperatingMode.Customize);
				hw.NoteEcOperatingMode((int)PowerModeMapping.FromVisualMode(3));
				outcome = outcome with { LocalApply = true };
			}
			if (ecSkippedSteps.Count > 0 && outcome != null)
			{
				outcome = outcome with { Steps = outcome.Steps.Concat(ecSkippedSteps).ToArray() };
			}
            if (ecLocalOnly && mode.IsCustom && !ecCustomStateApplied && ecCustomDetail.Length > 0)
            {
                Logger.WriteError("[perfmode] EC 自定义状态未写入 ⇒ 跳过风扇与显卡后续下发 · " + ecCustomDetail);
            }
            if (ecLocalOnly && mode.IsCustom && outcome.ModeSwitched
                && MROToolkit.Hardware.FanCurve.FanCurveBackendFactory.Resolve(hw) is
                    MROToolkit.Hardware.FanCurve.FanCurveBackendKind.Ec or MROToolkit.Hardware.FanCurve.FanCurveBackendKind.NucUmi
                && !MROToolkit.Hardware.EcFanFivePoint.InUse)
            {
                MROToolkit.SavedCurveOutcome curve = MROToolkit.EcFanCurveAutoApply.ApplySavedCurve(mode);
                if (curve != MROToolkit.SavedCurveOutcome.Skipped)
                {
                    outcome = outcome with { Steps = outcome.Steps.Append(new PerfApplyStepOutcome(
                        new PerfApplyStep(PerfApplyStepKind.WriteFanCurve, IsCpuCurve: true),
                        curve == MROToolkit.SavedCurveOutcome.Applied ? PerfApplyResult.Confirmed : PerfApplyResult.Failed,
                        curve == MROToolkit.SavedCurveOutcome.Applied ? "已恢复保存的风扇曲线" : "风扇曲线恢复未确认")).ToArray() };
                }
            }
            if (ecLocalOnly && mode.IsCustom && (!ecCustomPowerConfigured || ecCustomStateApplied))
			{
				// EC 直连：显卡超频与功耗由当前设备通道下发。
				bool hasLocalGpuSettings = mode.Settings.GpuOverclockOn.HasValue
					|| mode.Settings.GpuCoreOffset.HasValue
					|| mode.Settings.GpuMemoryOffset.HasValue
					|| mode.Settings.GpuTgp.HasValue
					|| mode.Settings.GpuDynamicBoost.HasValue
					|| mode.Settings.GpuDynamicBoostOn.HasValue;
				if (hasLocalGpuSettings && (!caps.UsesLinkedGpuPower || outcome.ModeSwitched))
				{
					var gpuResult = await ApplyEcLocalGpuAsync(mode, ct).ConfigureAwait(false);
					if (gpuResult != null)
						outcome = outcome with { Steps = outcome.Steps.Append(gpuResult).ToArray() };
				}
				if (outcome.ModeSwitched && caps.UsesLinkedGpuPower
					&& PerfModeApplyPlanner.LinkedGpuPowerStep(mode.Settings) is { } powerStep)
				{
					var powerOutcome = await RunStepsAsync(mode.Id, new[] { powerStep }, ct).ConfigureAwait(false);
					outcome = outcome with { Steps = outcome.Steps.Concat(powerOutcome.Steps).ToArray() };
				}
			}
			if (ecLocalOnly && outcome != null)
			{
				// EC 直连：显卡超频/显卡功耗这两步依赖 GCU 侧通道，当前设备写不进去时不报"失败"，
				// 改记"未生效"（Stale），避免把一次成功的档位切换整单判失败。
				List<PerfApplyStepOutcome> adjusted = new List<PerfApplyStepOutcome>(outcome.Steps.Count);
				bool downgraded = false;
				foreach (PerfApplyStepOutcome item in outcome.Steps)
				{
					if (item.Result == PerfApplyResult.Failed
						&& (item.Step.Kind == PerfApplyStepKind.ApplyGpuOverclock || item.Step.Kind == PerfApplyStepKind.ApplyGpuPowerLimit))
					{
						adjusted.Add(new PerfApplyStepOutcome(item.Step, PerfApplyResult.Stale,
							"EC 直连：该步骤本机无写入通道，未生效"));
						downgraded = true;
						continue;
					}
					adjusted.Add(item);
				}
				if (downgraded)
				{
					outcome = outcome with { Steps = adjusted.ToArray() };
					Logger.WriteLine("[perfmode] EC 直连：" + mode.Id + " 显卡超频/功耗步记为未生效（不算失败）");
				}
			}
		}
		catch (OperationCanceledException)
		{
			if (!localSoftwareProfile && (object)plan != null && plan.NeedsParameterWrite)
			{
				PerfModeStore.SaveSlots(slots.Select((FirmwareSlotState s) => (s.Index != plan.SlotIndex) ? s : s with
				{
					Signature = null
				}).ToArray());
			}
			RollbackBaolongdaCurveAfterFailedActivation(mode, hw, curveBefore, curveFileExisted, fanCurveStepGenerated, "激活取消");
			throw;
		}
		Logger.WriteLine("PerfModes: " + mode.Id + " -> " + outcome.Describe());
		Logger.WriteLine($"PerfModes: {mode.Id} apply elapsed={elapsed.ElapsedMilliseconds}ms");
		if (!outcome.ModeSwitched)
		{
			// （「切自定义档被弹回静音/平衡」取证）：这次激活没能切档（档位步被判失败 / 回读对不上 /
			// 或本来就在该档）⇒ ActiveModeId 与固件槽位都不更新。档位意图已由
			// MechrevoService.SwitchCustomProfile 在请求时写进 performance_<电源来源>，所以此后的自动重应用
			// 会重试自定义档，不会再拿老键里的内置档（静音/平衡）把它顶掉。
			Logger.WriteLine($"PerfModes: {mode.Id} 未切换成功（reason={reason} route={mode.Route}）→ 档位记忆仍按用户选择记为 {mode.Id}，等下一次重试。失败/未确认项：{outcome.Describe()}");
			// 激活失败时回滚“稍后接管”写入的曲线存档，避免留下 enabled=true 但没人接管的状态。
			RollbackBaolongdaCurveAfterFailedActivation(mode, hw, curveBefore, curveFileExisted, fanCurveStepGenerated, "激活失败");
		}
		// （当前设备：Wujie 规划器误生成固件字段步/ActiveModeId 回退）：当前设备 SMU 应用成功的判据日志
		if (caps.WujieSmuLocalOnly && mode.IsCustom)
		{
			string wujieApplyLog = "[perfmode] 无界 APU 本机应用：步骤=SMU(stapm/slow/fast/tctl) · 无固件字段步 · ModeSwitched=" + outcome.ModeSwitched;
			if (Logger.TryMarkChanged("wujie-local-apply-result", wujieApplyLog))
			{
				Logger.WriteError(wujieApplyLog);
			}
		}
		// 意图与当前档分开记：切档无论是否确认成功都记成意图（重启按它重放），
		// 但「当前档」只在固件确认切换后才改，避免回读失败时界面写着已切过去。
		bool modeMemoryFollow = !string.Equals(ActiveModeId, mode.Id, StringComparison.Ordinal);
		PerfModeStore.SetActiveFor(PowerSourceKey(), mode.Id);
		PerfModeStore.BootIntentId = mode.Id;
		if (mode.IsCustom)
		{
			PerfModeStore.LastCustomId = mode.Id;
		}
		if (outcome.ModeSwitched)
		{
			 hw.SetSoftwareCustomModeActive(mode.IsCustom);
			if (hw.IsIp3Mold)
				hw.SetIp3SoftwareCustomActive(mode.IsCustom);
			if (hw.IsEmdoorEwmiMachine)
				hw.SetEmdoorSoftwareCustomActive(mode.IsCustom);
			if (hw.UsesWujie16ProWmi)
				hw.SetWujie16ProSoftwareCustomActive(mode.IsCustom);
			PerfModeStore.ActiveModeId = mode.Id;
			if (modeMemoryFollow)
			{
				RaiseActiveChanged();
			}
			// 收尾按最终档位再写一次 Windows 电源模式（幂等）：切档早期的写入可能被
			// 恢复步或过期的异步写入盖掉，这里保证最终值只由当前档决定。
			ApplyWindowsPowerOverlay(mode.Id);
		}
		else if (modeMemoryFollow)
		{
			Logger.WriteLine("PerfModes: activate(" + mode.Id + ") 未确认切换 ⇒ 当前档仍为 " + ActiveModeId + " · 意图已记为 " + mode.Id);
		}
		if (outcome.ModeSwitched)
		{
			if (!localSoftwareProfile && (object)plan != null)
			{
				slots = FirmwareSlotPlanner.Assign(slots, plan.SlotIndex, mode.Id, outcome.FirmwareParametersIssued ? mode.Settings.FirmwareSignature() : null, PerfModeStore.NowStamp());
				PerfModeStore.SaveSlots(slots);
			}
			// 用户主动切档 ⇒ 记忆就是这次选择，开机保护到此结束。
			if (reason is not ("boot replay" or "启动档位对账")) EndBootIntentGuard("切档：" + mode.Id);
			// 切到内置档/未配曲线的自定义档时，主动交回固件，避免上一档的软件曲线继续接管风扇。
			if (_hw != null && _hw.UsesBaolongda)
			{
				bool hasCurve = mode.IsCustom
					&& mode.Settings.FanCurveOn != false
					&& (mode.Settings.CpuFanDuty != null
						|| mode.Settings.GpuFanDuty != null
						|| _hw.LoadBaolongdaFanCurve(mode.Id).Enabled);
				if (!hasCurve)
				{
					_hw.RestoreBaolongdaFanFirmwareControl();
				}
				else
				{
					_hw.EngageBaolongdaFanCurve(mode.Id);
				}
			}
			if (!localSoftwareProfile && (object)plan != null)
			{
				await CaptureSlotAsync(mode, plan.SlotIndex, ct).ConfigureAwait(continueOnCapturedContext: false);
				await PushSlotNameAsync(mode.Id, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			StartGuard(mode.Id);
			if (mode.IsCustom)
			{
				_ = ReconcileCustomAsync(mode, expectedSettings);
			}
		}
		if (outcome.ModeSwitched && ShouldAutoApplyBoundCurve(reason))
		{
			await ApplyBoundGpuVfCurveAsync(mode.Id, reason).ConfigureAwait(continueOnCapturedContext: false);
		}
		RaiseApplied(outcome);
		return outcome;
	}

	/// <summary>
	/// (c)reconcile 重应用循环收敛。触发源：切到自定义档成功之后 1 秒
	/// （<see cref="ActivateLockedAsync"/> 末尾）比一次 GCU 实时快照 vs 该档已保存值，有差异就补写。
	/// 收敛后的判据（四条措施）：
	/// ① <b>diff-based</b>：只补写真正有差异的字段（原来就是逐字段 diff，保持）；
	/// ② <b>抑制自触发</b>：刚由本进程下发、且目标值一模一样的字段在宽限期（<see cref="SelfIssueGraceMs"/>）内
	///    不判"外部改变"，本次不下发 —— 这就是"自己改的配置被自己判为外部变化"的根治；
	/// ③ <b>冷却/去抖 + 不并发</b>：同一档位 <see cref="ReconcileCooldownMs"/> 内最多重应用一次；有下发在飞行中（ApplyInFlight）时不重应用；
	/// ④ <b>保留真实重应用</b>：被跳过的差异会在宽限期后复核一次（ScheduleReconcileRecheck），
	///    那时若回读仍对不上（真被固件钳制/丢弃）照样补写；真正的外部改变（值与程序下发的不一样、或早于宽限期）不受影响。
	/// 日志判据：每次都能看出"这次没有重应用"或"只重应用了 X 个字段"。
	/// </summary>
	private async Task ReconcileCustomAsync(PerfModeDefinition mode, PerfModeSettings expected, bool recheck = false)
	{
		try
		{
			if (!recheck)
			{
				await Task.Delay(1000).ConfigureAwait(continueOnCapturedContext: false);
			}
			MechrevoHw hw = _hw;
			if (hw == null || !hw.IsConnected || hw.OperatingMode != 3 || !string.Equals(ActiveModeId, mode.Id, StringComparison.Ordinal))
			{
				return;
			}
			// (c)③ 冷却 + 不并发：同档位 15s 内最多重应用一次；有下发在飞行中直接放弃本次。
			long tickCount = Environment.TickCount64;
			if (ApplyInFlight)
			{
				Logger.WriteLine("PerfModes: reconcile 有下发在飞行中，本次不重应用（recheck=" + recheck + "）");
				return;
			}
			if (!recheck && tickCount - Volatile.Read(in _lastReconcileTicks) < ReconcileCooldownMs)
			{
				Logger.WriteLine($"PerfModes: reconcile 冷却中（距上次重应用 <{ReconcileCooldownMs}ms），本次不重应用");
				return;
			}
			PerfLiveSnapshot live = SnapshotLive(includeFanCurves: false);
			Dictionary<string, string> diffs = new Dictionary<string, string>();
			void Check(string wireKey, int? expectedValue, int? actual)
			{
				if (expectedValue.HasValue && actual.HasValue && actual.GetValueOrDefault() != expectedValue.GetValueOrDefault())
				{
					diffs[wireKey] = expectedValue.GetValueOrDefault().ToString(CultureInfo.InvariantCulture);
				}
			}
			void CheckSwitch(string wireKey, bool? expectedValue, bool? actual)
			{
				if (expectedValue.HasValue && actual.HasValue && actual.GetValueOrDefault() != expectedValue.GetValueOrDefault())
				{
					diffs[wireKey] = (expectedValue.GetValueOrDefault() ? 1 : 0).ToString(CultureInfo.InvariantCulture);
				}
			}
			CheckSwitch("CpuTccOffsetSwitch", expected.TccOn, live.TccOn);

			CheckSwitch("FanSwitchSpeedEnabled", expected.FanSwitchSpeedOn, live.FanSwitchSpeedOn);
			Check("PL1", expected.Pl1, live.Pl1);
			Check("PL2", expected.Pl2, live.Pl2);
			Check("PL4", expected.Pl4, live.Pl4);
			if (!(hw.UsesWujie16ProWmi && expected.TccOn == false))
			{
				Check("CpuTccOffset", expected.TccTarget, live.TccTarget);
			}
			// 超频单字段也可能重置显卡功耗，联动配置统一由组合下发流程处理。
			if (!EcGpuPower.UsesLinkedPower(hw))
			{
				CheckSwitch("GpuDynamicBoostSwitch", expected.GpuDynamicBoostOn, live.GpuDynamicBoostOn);
				CheckSwitch("OverClockingSwitch", expected.GpuOverclockOn, live.GpuOverclockOn);
				Check("GpuConfigurableTGPTarget", expected.GpuTgp, live.GpuTgp);
				Check("GpuDynamicBoost", expected.GpuDynamicBoost, live.GpuDynamicBoost);
				Check("GpuCoreClockOffsetOC", expected.GpuCoreOffset, live.GpuCoreOffset);
				Check("GpuMemoryClockOffsetOC", expected.GpuMemoryOffset, live.GpuMemoryOffset);
			}
			Check("FanSwitchSpeed", expected.FanSwitchSpeedMs, live.FanSwitchSpeedMs);
			if (diffs.Count == 0)
			{
				Logger.WriteLine("PerfModes: reconcile 检查：无差异，本次不重应用（0 个字段需要下发）");
				return;
			}
			// (c)① 只重应用真正有差异的字段；(c)② 其中"刚由本进程下发过、值还一样"的算自触发，跳过。
			Dictionary<string, string> toApply = new Dictionary<string, string>();
			List<string> list = new List<string>();
			foreach (KeyValuePair<string, string> diff in diffs)
			{
				if (WasSelfIssuedRecently(diff.Key, diff.Value))
				{
					list.Add(diff.Key);
				}
				else
				{
					toApply[diff.Key] = diff.Value;
				}
			}
			Logger.WriteLine($"PerfModes: reconcile 检查：差异={diffs.Count}，自触发跳过={list.Count}，待重应用={toApply.Count}" + ((list.Count == 0) ? "" : ("（跳过: " + string.Join(", ", list) + "，等驱动/固件回读跟上）")));
			if (toApply.Count == 0)
			{
				Logger.WriteLine("PerfModes: reconcile 本次不重应用（差异全部是本进程刚下发的字段，等回读）");
				ScheduleReconcileRecheck(mode, expected);
				return;
			}
			Interlocked.Exchange(ref _lastReconcileTicks, Environment.TickCount64);
			Logger.WriteLine("PerfModes: reconcile 只重应用 " + toApply.Count + " 个字段: " + string.Join(", ", toApply.Select((KeyValuePair<string, string> kv) => kv.Key + "=" + kv.Value)));
			foreach (KeyValuePair<string, string> kv in toApply)
			{
				if (!string.Equals(ActiveModeId, mode.Id, StringComparison.Ordinal) || _hw == null || !_hw.IsConnected || _hw.OperatingMode != 3)
				{
					return;
				}
				try
				{
					if (await _backend.WriteDetailFieldAsync(kv.Key, kv.Value, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false))
					{
						// (c)②：这次补写同样登记为"程序下发"，免得下一次 reconcile/guard 又把它自己判成外部改变。
						RecordSelfIssued(kv.Key, kv.Value);
					}
					await Task.Delay(PerfModeApplyPlanner.FieldDelayMs).ConfigureAwait(continueOnCapturedContext: false);
				}
				catch (Exception ex)
				{
					Logger.WriteLine("PerfModes: reconcile field " + kv.Key + " failed: " + ex.Message);
				}
			}
			ModeSettings.Save(mode.Id, expected);
			Invalidate();
			Logger.WriteLine("PerfModes: reconcile 完成, 已同步本地配置");
		}
		catch (Exception ex)
		{
			Logger.WriteLine("PerfModes: reconcile failed: " + ex.Message);
		}
	}

	/// <summary>
	/// (c)④ 保留真实重应用：当一次 reconcile 的差异全部是本进程刚下发的字段（自触发）时，不在宽限期内写硬件，
	/// 而是在宽限期后再复核一次 —— 若那时回读仍未跟上（真的被固件钳制/丢弃），照样补写。
	/// 只安排一次，避免形成新的循环。
	/// </summary>
	private void ScheduleReconcileRecheck(PerfModeDefinition mode, PerfModeSettings expected)
	{
		if (Interlocked.CompareExchange(ref _reconcileRetryScheduled, 1, 0) != 0)
		{
			return;
		}
		Task.Run(async () =>
		{
			try
			{
				await Task.Delay(SelfIssueGraceMs + 500).ConfigureAwait(continueOnCapturedContext: false);
				await ReconcileCustomAsync(mode, expected, recheck: true).ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (Exception ex)
			{
				Logger.WriteLine("PerfModes: reconcile recheck failed: " + ex.Message);
			}
			finally
			{
				Interlocked.Exchange(ref _reconcileRetryScheduled, 0);
			}
		});
	}

	public async Task<bool> PushSlotNameAsync(string modeId, CancellationToken ct = default(CancellationToken))
	{
		PerfModeDefinition perfModeDefinition = Find(modeId);
		if ((object)perfModeDefinition == null || perfModeDefinition.Route != PerfModeRoute.FirmwareSlot)
		{
			return false;
		}
		if (!string.Equals(ActiveModeId, perfModeDefinition.Id, StringComparison.Ordinal))
		{
			return false;
		}
		MechrevoHw hw = _hw;
		if (hw == null || !hw.IsConnected || _hw.OperatingMode != 3)
		{
			return false;
		}
		string text = PerfModeText.Name(perfModeDefinition);
		if (text.Length > 12)
		{
			text = text.Substring(0, 12);
		}
		if (string.Equals(_hw.ProfileName, text, StringComparison.Ordinal))
		{
			return true;
		}
		try
		{
			return await _backend.SetSlotNameAsync(text, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex2)
		{
			Logger.WriteLine("PerfModes: slot name push failed: " + ex2.Message);
			return false;
		}
	}
	// 规划结果一行日志（默认级别可见、去重）：[gpu-oc] 规划：supports=… · enabled=… · core=… mem=… ⇒ 生成步骤=是/否（原因=…）
	private static void LogGpuOverclockPlan(PerfModeDefinition mode, FirmwareSlotPlan plan, PerfModeCapabilities caps, IReadOnlyList<PerfApplyStep> steps)
	{
		PerfModeSettings settings = mode.Settings;
		if (!caps.SupportsDirectGpuOverclock && !settings.GpuOverclockOn.HasValue && !settings.GpuCoreOffset.HasValue && !settings.GpuMemoryOffset.HasValue)
		{
			return;
		}
		bool generated = steps.Any((PerfApplyStep s) => s.Kind == PerfApplyStepKind.ApplyGpuOverclock);
		string reason;
		if (generated)
		{
			reason = "生成";
		}
		else if (!caps.SupportsGpuOverclock)
		{
			reason = "后端不支持显卡超频";
		}
		else if (mode.Route != PerfModeRoute.FirmwareSlot)
		{
			reason = "路由不是 FirmwareSlot（route=" + mode.Route + "）";
		}
		else if (plan == null)
		{
			reason = "无槽位计划（slotPlan=null）";
		}
		else if (!plan.NeedsParameterWrite)
		{
			reason = "本次不需要写参数（NeedsParameterWrite=false）";
		}
		else
		{
			reason = "该档没有 GPU 超频字段（开关/偏移都未设置）";
		}
		string enabledText = settings.GpuOverclockOn.HasValue ? (settings.GpuOverclockOn.Value ? "true" : "false") : "-";
		string coreText = settings.GpuCoreOffset.HasValue ? settings.GpuCoreOffset.Value.ToString(CultureInfo.InvariantCulture) : "-";
		string memText = settings.GpuMemoryOffset.HasValue ? settings.GpuMemoryOffset.Value.ToString(CultureInfo.InvariantCulture) : "-";
		string writeText = (plan == null) ? "-" : plan.NeedsParameterWrite.ToString();
		string message = "[gpu-oc] 规划：supports=" + caps.SupportsDirectGpuOverclock + " · enabled=" + enabledText + " · core=" + coreText + " · mem=" + memText
			+ " ⇒ 生成步骤=" + (generated ? "是" : "否") + "（原因=" + reason + " · mode=" + mode.Id + " · route=" + mode.Route + " · write=" + writeText + "）";
		if (Logger.TryMarkChanged("gpu-oc-plan", message))
		{
			Logger.WriteError(message);
		}
	}

	private void RollbackBaolongdaCurveAfterFailedActivation(
		PerfModeDefinition mode,
		MechrevoHw hw,
		BaolongdaFanCurveSettings? curveBefore,
		bool curveFileExisted,
		bool fanCurveStepGenerated,
		string reason)
	{
		if (MechrevoHw.FanBoostActive)
		{
			Logger.WriteLine("[fan] " + reason + "：强冷进行中 ⇒ 跳过曲线回滚，保留强冷快照（档位=" + mode.Id + "）");
			return;
		}
		if (!fanCurveStepGenerated)
		{
			Logger.WriteLine("[fan] " + reason + "：本次没有生成曲线步，曲线存档保持不变（档位=" + mode.Id + "）");
			return;
		}
		if (curveBefore == null)
		{
			return;
		}
		bool isActive = string.Equals(ActiveModeId, mode.Id, StringComparison.Ordinal);
		if (curveBefore.IsUnreadableArchive)
		{
			Logger.WriteLine("[fan] " + reason + " ⇒ 原曲线存档读不懂，保持原样不回滚（档位=" + mode.Id + "）");
			if (isActive)
			{
				hw.RestoreBaolongdaFanFirmwareControl();
			}
			return;
		}
		bool rollbackWritten = curveFileExisted
			? hw.SaveBaolongdaFanCurveOnly(mode.Id, curveBefore)
			: BaolongdaFanCurveStore.DeleteForMode(mode.Id);
		if (rollbackWritten)
		{
			Logger.WriteLine("[fan] " + reason + " ⇒ 曲线存档已回滚（档位=" + mode.Id
				+ " · 原文件存在=" + curveFileExisted + "）");
		}
		else
		{
			Logger.WriteError("[fan] " + reason + " ⇒ 曲线存档回滚失败（档位=" + mode.Id
				+ " · 原文件存在=" + curveFileExisted + "）"
				+ (isActive ? "⇒ 尝试交回固件" : "⇒ 非活动档，不动当前接管"));
		}
		if (!isActive)
		{
			return;
		}
		if (rollbackWritten && curveFileExisted && curveBefore.Enabled)
		{
			hw.EngageBaolongdaFanCurve(mode.Id);
		}
		else
		{
			hw.RestoreBaolongdaFanFirmwareControl();
		}
	}

	private static void LogFanPlan(PerfModeDefinition mode, FirmwareSlotPlan? plan, PerfModeCapabilities caps, IReadOnlyList<PerfApplyStep> steps)
	{
		PerfModeSettings settings = mode.Settings;
		bool hasFanStep = steps.Any((PerfApplyStep s) => s.Kind == PerfApplyStepKind.WriteFanCurve);
		bool wantsFan = settings.FanCurveOn == false
			|| settings.CpuFanDuty != null || settings.GpuFanDuty != null;
		if (!hasFanStep && wantsFan)
		{
			string reason = settings.FanCurveOn == false
				? "FanCurveOn=false"
				: (plan != null && !plan.NeedsParameterWrite
					? "本次不需要写参数"
					: (caps.WujieSmuLocalOnly
						? "该机型不走固件曲线"
						: (!caps.SupportsFanCurve ? "后端不支持" : "没有可写的 16 点曲线")));
			string message = "[fan-plan] 曲线未生成：原因=" + reason + " · mode=" + mode.Id;
			if (Logger.TryMarkChanged("fan-plan-" + mode.Id, message))
			{
				Logger.WriteError(message);
			}
		}
	}

	private static PerfApplyStep SwitchStepFor(PerfModeDefinition mode, int slot)
	{
		if (mode.Route != PerfModeRoute.FirmwareSlot)
		{
			return new PerfApplyStep(PerfApplyStepKind.SwitchBuiltIn, null, null, (int)mode.Kind, IsCpuCurve: false, null, PerfApplyVerify.ModeReadback);
		}
		return new PerfApplyStep(PerfApplyStepKind.SwitchFirmwareSlot, null, null, slot, IsCpuCurve: false, null, PerfApplyVerify.ModeReadback);
	}

	private async Task CaptureSlotAsync(PerfModeDefinition mode, int slot, CancellationToken ct = default(CancellationToken))
	{
		string expectedTable;
		try
		{
			if (!PerfModeResolver.IsFirmwareOn(mode, PerfModeStore.LoadSlots(SlotCount), _hw.OperatingMode, _hw.CustomProfileIndex, silentTurbo: false, turboSubModeSupported: false))
			{
				return;
			}
			expectedTable = "M4T" + (slot + 1).ToString(CultureInfo.InvariantCulture);
			PerfModeSettings current = PerfModeStore.LoadSettings(mode.Id);
			if (!TableIsThisSlot() && _hw.FanCurveSeen && (current.CpuFanDuty == null || current.GpuFanDuty == null))
			{
				await _hw.WaitForStateAsync(TableIsThisSlot, TimeSpan.FromMilliseconds(1500L), ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			ct.ThrowIfCancellationRequested();
			bool includeFanCurves = TableIsThisSlot();
			PerfModeSettings perfModeSettings = SnapshotLive(includeFanCurves).FillNulls(current);
			if (!(perfModeSettings.FirmwareSignature() == current.FirmwareSignature()))
			{
				ModeSettings.Save(mode.Id, perfModeSettings);
				IReadOnlyList<FirmwareSlotState> slotStates = PerfModeStore.LoadSlots(SlotCount);
				PerfModeStore.SaveSlots(FirmwareSlotPlanner.Assign(slotStates, slot, mode.Id, slotStates.Any((FirmwareSlotState s) => s.Index == slot && s.OwnerModeId == mode.Id && s.Signature == current.FirmwareSignature()) ? perfModeSettings.FirmwareSignature() : null, PerfModeStore.NowStamp()));
				Logger.WriteLine($"PerfModes: captured slot {slot} parameters into {mode.Id}");
				Invalidate();
			}
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex2)
		{
			Logger.WriteLine("PerfModes: slot capture failed: " + ex2.Message);
		}
		bool TableIsThisSlot()
		{
			return string.Equals(_hw.CurveName, expectedTable, StringComparison.OrdinalIgnoreCase);
		}
	}

	internal PerfLiveSnapshot SnapshotLive(bool includeFanCurves)
	{
		return SnapshotLive(_hw, includeFanCurves);
	}

	internal static PerfLiveSnapshot SnapshotLive(MechrevoHw hw, bool includeFanCurves)
	{
		return new PerfLiveSnapshot((hw.Pl1Adjustable && hw.Pl1 > 0) ? new int?(hw.Pl1) : ((int?)null), (hw.Pl2Adjustable && hw.Pl2 > 0) ? new int?(hw.Pl2) : ((int?)null), (hw.Pl4Adjustable && hw.Pl4 > 0) ? new int?(hw.Pl4) : ((int?)null), hw.TccAdjustable ? new bool?(hw.TccSwitch) : ((bool?)null), (hw.TccAdjustable && hw.TccTarget > 0) ? new int?(hw.TccTarget) : ((int?)null), (hw.GpuTgpAdjustable && hw.GpuTgp > 0) ? new int?(hw.GpuTgp) : ((int?)null), hw.GpuDynamicBoostAdjustable ? new bool?(hw.GpuDbSwitch) : ((bool?)null), (hw.GpuDynamicBoostAdjustable && hw.GpuDb >= 0) ? new int?(hw.GpuDb) : ((int?)null), hw.SupportsFanSwitchSpeed ? new bool?(hw.FanSwitchSpeedEnabled) : ((bool?)null), (hw.SupportsFanSwitchSpeed && hw.FanSwitchSpeed > 0) ? new int?(hw.FanSwitchSpeed) : ((int?)null), (includeFanCurves && hw.FanCurveSeen) ? Duty(hw.CpuCurveDuty) : null, (includeFanCurves && hw.FanCurveSeen) ? Duty(hw.GpuCurveDuty) : null, hw.SupportsGpuOverclock ? new bool?(hw.GpuOverclockEnabled) : ((bool?)null), hw.SupportsGpuOverclock ? new int?(hw.EffectiveGpuCoreClockOffset) : ((int?)null), hw.SupportsGpuOverclock ? new int?(hw.EffectiveGpuMemoryClockOffset) : ((int?)null));
		static int[]? Duty(byte[] raw)
		{
			if (raw == null || raw.Length != 16 || !raw.Any((byte b) => b > 0))
			{
				return null;
			}
			return raw.Select((byte b) => Math.Clamp((int)b, 0, 100)).ToArray();
		}
	}

	public async Task<PerfApplyOutcome?> UpdateAsync(string modeId, Func<PerfModeSettings, PerfModeSettings> edit, string reason, bool applyHardware = true)
	{
		ArgumentNullException.ThrowIfNull(edit, "edit");
		int request = Volatile.Read(in _requestSeq);
		(PerfApplyOutcome, bool) tuple = await UpdateCoreAsync(modeId, edit, reason, applyHardware, request).ConfigureAwait(continueOnCapturedContext: false);
		var (perfApplyOutcome, _) = tuple;
		return (!tuple.Item2) ? perfApplyOutcome : (await ActivateIfCurrentAsync(modeId, "route changed by edit", forceParameters: true, request).ConfigureAwait(continueOnCapturedContext: false));
	}

	// （当前设备：无界 APU 点自定义后模式仍显示「平衡」）
	internal void ActivateLocalProfile(string modeId)
	{
		if (_hw?.IsIp3Mold == true && !_hw.Ip3SoftwareCustomActive)
			return;

		PerfModeDefinition mode = Find(modeId);
		if ((object)mode == null || !mode.IsCustom)
		{
			return;
		}
		string previousActive = PerfModeStore.ActiveModeId;
		PerfModeStore.ActiveModeId = mode.Id;
		PerfModeStore.SetActiveFor(PowerSourceKey(), mode.Id);
		PerfModeStore.BootIntentId = mode.Id;
		_hw.SetSoftwareCustomModeActive(true);
		// 用户主动切档 ⇒ 记忆就是这次选择，开机保护到此结束。
		EndBootIntentGuard("切档：" + mode.Id);
		PerfModeStore.LastCustomId = mode.Id;
		ApplyBoundPowerPlanForMode(mode.Id, "local profile");
		QueueBoundGpuVfCurveApply(mode.Id, "local profile");
		string backendName = _hw == null
			? "未知后端"
			: _hw.SmuCustomApu
				? (_hw.IsIp3Mold ? "IP3 SMU" : (_hw.WujieSmuApu ? "无界 APU" : (_hw.T14AmdSmuApu ? "T14 模具" : "星耀 AMD")))
				: (_hw.UsesBaolongda ? "宝龙达" : "同方 GCU");
		string activateLog = "[perfmode] " + backendName + "：选自定义档 ⇒ 本机配置激活（ActiveModeId=" + previousActive + " → " + mode.Id + "（已落盘 perf_active）· 不发固件档命令）";
		if (Logger.TryMarkChanged("wujie-local-profile-active", activateLog))
		{
			Logger.WriteError(activateLog);
		}
		RaiseActiveChanged();
	}
	// <summary> （启动预热顺序）：④ 模式对账（串行 await；Wujie 已有“不被固件覆盖”门控）</summary>
	internal Task ReconcileForStartupAsync()
	{
		return ReconcileAsync("startup warmup");
	}

	// （开机档位重放）：部分同方机型重启后固件会回到默认档 ⇒ 记住用户最后选的档位，开机对不上就补发一次。
	// 幂等：固件已在该档 ⇒ 不下发；失败只补发一次，不做无界重试。
	internal async Task ReplayBootIntentOnStartupAsync()
	{
		try
		{
			await ReplayBootIntentOnStartupCoreAsync().ConfigureAwait(false);
		}
		finally
		{
			// 只有拿到结论（切了/已一致/无意图）才解除档位保护；后端没就绪或下发失败时保留，
			// 避免随后的启动对账按固件默认档改写档位记忆。
			if (_bootReplayConcluded)
			{
				EndBootIntentGuard("开机重放已结束");
			}
			else
			{
				Logger.WriteLine("[perfmode] 开机重放：本次没有结论 ⇒ 保留档位保护（等下次启动或用户切档）");
			}
		}
	}

	private async Task ReplayBootIntentOnStartupCoreAsync()
	{
		// 薄重放：取意图 → 问一次当前档 → 不一致就按意图下发一次。
		// 参数要不要写、写没写进去，全部交给下发链（Confirmed/Sent/Stale），这里不按后端复判、不碰硬件。
		MechrevoHw hw = _hw;
		if (hw == null)
		{
			return;
		}
        int startupRequest = Volatile.Read(ref _requestSeq);
        long startupApply = Interlocked.Read(ref _lastApplyTick);
        string bootIntentId = PerfModeStore.BootIntentId;
        if (hw.SupportsGcuControlMode && !MROToolkit.Hardware.TongfangControlModeService.IsEcMode
            && !await WaitForGcuStartupReadyAsync(hw, startupRequest, startupApply, bootIntentId).ConfigureAwait(false))
        {
            return;
        }
        if (startupRequest != Volatile.Read(ref _requestSeq)
            || startupApply != Interlocked.Read(ref _lastApplyTick)
            || !string.Equals(bootIntentId, PerfModeStore.BootIntentId, StringComparison.Ordinal))
        {
            _bootReplayConcluded = true;
            return;
        }
		if (!hw.IsConnected && !hw.IsGcuConnected && !MROToolkit.Hardware.TongfangControlModeService.IsEcMode && !hw.SmuCustomApu)
		{
			Logger.WriteLine("[perfmode] 开机重放：后端未就绪 ⇒ 跳过（固件回读=" + hw.OperatingMode + "）");
			return;
		}
		_bootReplayConcluded = false;
		// 意图来源分开记：boot-intent=上次切档落盘的意图；没有意图时才退回当前档记忆。
		string intentId = string.IsNullOrEmpty(bootIntentId) ? PerfModeStore.ActiveModeId : bootIntentId;
		string intentSource = string.IsNullOrEmpty(bootIntentId) ? "active" : "boot-intent";
		PerfModeDefinition mode = string.IsNullOrEmpty(intentId) ? null : Find(intentId);
		if (mode?.Kind == PerfModeKind.Silent && PerfModeCapabilities.UsesTwoVisualModes(hw))
		{
			mode = Find(PerfModeDefinition.BuiltInId(PerfModeKind.Balanced));
		}
		if (mode == null)
		{
			Logger.WriteLine("[perfmode] 开机重放：没有可用的档位意图 ⇒ 跳过");
			_bootReplayConcluded = true;
			return;
		}
		if (hw.IsIp3Mold && (mode.IsCustom ? !hw.Ip3AmdSmuApu : !hw.Ip3CanSetMode || hw.OperatingMode < 0))
		{
			Logger.WriteLine("[ip3] 启动时目标档的控制通道未就绪，跳过自动恢复");
			_bootReplayConcluded = true;
			return;
		}
		bool gcu = hw.IsGcuConnected;
		if (gcu && (hw.OperatingMode < 0 || hw.FanStatusVersion == 0))
		{
			await ReadGcuBootModeAsync(hw, waitForInitialMode: true).ConfigureAwait(false);
			if (!hw.IsGcuConnected || startupRequest != Volatile.Read(ref _requestSeq)
				|| startupApply != Interlocked.Read(ref _lastApplyTick)
				|| !string.Equals(bootIntentId, PerfModeStore.BootIntentId, StringComparison.Ordinal))
				return;
		}
		string currentId = ResolveCurrentModeId(hw) ?? "";
		// 「已在目标档」只说明档位一致，不说明参数还在：内置档参数由固件自己管，可以跳；
		// 自定义档的参数在固件槽里重启即丢（槽里可能还留着上次的签名），必须走一次下发补齐。
		int visualMode = PerfModeMapping.ToServiceMode(mode.Kind);
		bool replayShared = SharedModeProfilesAvailable && ModeProfileConfig.IsBindable(visualMode)
			&& (SharedProfileFor(visualMode) != null || ModeProfileConfig.PendingLegacyProfile(visualMode) != null);
		if (!mode.IsCustom && !replayShared && string.Equals(currentId, mode.Id, StringComparison.Ordinal))
		{
			_bootReplayConcluded = true;
			Logger.WriteLine("[perfmode] 开机重放：意图=" + mode.Id + "（来源=" + intentSource + "） · 当前=" + currentId + " ⇒ 已在目标档，不重发");
			if (!string.Equals(ActiveModeId, mode.Id, StringComparison.Ordinal))
			{
				NotifyExternalSwitch(mode.Id, applyBoundGpuVfCurve: false);
			}
			if (gcu) await ReconcileBootModeAfterStartupAsync(mode, hw).ConfigureAwait(false);
			return;
		}
		long lastApply = Interlocked.Read(ref _lastApplyTick);
		if (lastApply != 0 && Environment.TickCount64 - lastApply < 10000)
		{
			Logger.WriteLine("[perfmode] 开机重放：最近 10 秒内已有下发（用户/面板在操作）⇒ 跳过，避免并发覆盖");
			_bootReplayConcluded = true;
			return;
		}
		// 自定义档的固件槽参数重启即丢 ⇒ 强制重写一次；内置档只发档位命令，参数交固件。
		bool force = mode.IsCustom;
		Logger.WriteLine("[perfmode] 开机重放：意图=" + mode.Id + "（来源=" + intentSource + "） · 当前=" + currentId + " ⇒ 按意图下发");
		PerfApplyOutcome outcome = await ActivateIfCurrentAsync(mode.Id, "boot replay", force, startupRequest).ConfigureAwait(false);
		bool ok = outcome is { ModeSwitched: true, AnyFailed: false };
		bool userTookOver = false;
		if (!ok)
		{
			await Task.Delay(gcu ? 2500 : 1000).ConfigureAwait(false);
			// 等待期间用户可能已经点了别的档（下发被取消 / 意图被改写）⇒ 不再补发旧意图，
			// 否则会用旧档盖掉用户刚点的档，还会把旧意图重新写回记忆。
			string intentNow = PerfModeStore.BootIntentId;
			userTookOver = Interlocked.Read(ref _lastApplyTick) != startupApply
				|| Volatile.Read(ref _requestSeq) != startupRequest + 1
				|| (!string.Equals(intentNow, bootIntentId, StringComparison.Ordinal)
					&& !string.Equals(intentNow, mode.Id, StringComparison.Ordinal));
			if (userTookOver)
			{
				Logger.WriteLine("[perfmode] 开机重放：补发前发现意图已变为 " + intentNow + " ⇒ 放弃补发");
			}
			else
			{
				outcome = await ActivateIfCurrentAsync(mode.Id, "boot replay", force, startupRequest + 1).ConfigureAwait(false);
				ok = outcome is { ModeSwitched: true, AnyFailed: false };
			}
		}
		// 用户接管也算有了结论：保护该解除，别让后续对账再按固件默认档改写。
		_bootReplayConcluded = ok || userTookOver;
		if (userTookOver) return;
		string replayResult = ok
			? (outcome!.Steps.Count == 0 ? "已选择本机档位，无参数步骤" : "已处理档位恢复")
			: "档位恢复未完成";
		string replayLog = $"[perfmode] 开机重放：{replayResult}（意图={mode.Id}）· {outcome?.Describe() ?? "无下发结果"}";
		if (ok) Logger.WriteLine(replayLog);
		else Logger.WriteError(replayLog);
		bool bootRoutingReady = MROToolkit.Hardware.TongfangControlModeService.IsEcMode || hw.IsGcuConnected;
		// SMU 自定义档由软件管理，固件回报的是当前底档。
		if (ok && bootRoutingReady && !(mode.IsCustom && hw.SmuCustomApu))
		{
			if (gcu) await ReconcileBootModeAfterStartupAsync(mode, hw).ConfigureAwait(false);
			else _ = ReconcileBootModeAfterStartupAsync(mode, hw);
		}
	}

    private async Task<bool> WaitForGcuStartupReadyAsync(MechrevoHw hw, int request, long lastApply, string intent)
    {
        long deadline = Environment.TickCount64 + 60000;
        Interlocked.Exchange(ref _bootIntentGuardUntilTick, deadline + 30000);
        Logger.WriteLine("[perfmode] GCU 启动恢复在后台等待档位状态和风扇表就绪");
        while (Environment.TickCount64 < deadline)
        {
            if (request != Volatile.Read(ref _requestSeq) || lastApply != Interlocked.Read(ref _lastApplyTick)
                || !string.Equals(intent, PerfModeStore.BootIntentId, StringComparison.Ordinal))
            {
                _bootReplayConcluded = true;
                Logger.WriteLine("[perfmode] GCU 启动等待结束：已有新的档位操作，放弃旧启动重放");
                return false;
            }
            if (!ReferenceEquals(Instance, this) || MROToolkit.Hardware.TongfangControlModeService.IsEcMode)
            {
                Logger.WriteLine("[perfmode] GCU 启动等待结束：控制模式已改变");
                return false;
            }
            if (hw.IsGcuConnected)
            {
                try
                {
                int epoch = hw.GcuConnectionEpoch;
                long status = hw.FanStatusVersion;
                long table = hw.FanTableVersion;
                await hw.Publish("Fan/Control", new Dictionary<string, object> { ["Action"] = "GETSTATUS" }).ConfigureAwait(false);
                await hw.Publish("Fan/Control", new Dictionary<string, object> { ["Action"] = "GET_FAN_SPEED_CURVE_SETTING" }).ConfigureAwait(false);
                await hw.WaitForStateAsync(() => hw.GcuConnectionEpoch != epoch
                    || hw.FanStatusVersion > status && hw.FanTableVersion > table,
                    TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                if (hw.IsGcuConnected && hw.GcuConnectionEpoch == epoch
                    && hw.OperatingMode is >= 0 and <= 3 && hw.FanStatusVersion > status && hw.FanTableVersion > table
                    && hw.CurveName.Length > 0 && (hw.TableName.Length == 0 || hw.TableName == hw.CurveName)
                    && request == Volatile.Read(ref _requestSeq) && lastApply == Interlocked.Read(ref _lastApplyTick)
                    && string.Equals(intent, PerfModeStore.BootIntentId, StringComparison.Ordinal))
                {
                    Logger.WriteLine($"[perfmode] GCU 启动状态已就绪 epoch={epoch} mode={hw.OperatingMode} table={hw.CurveName}");
                    return true;
                }
                }
                catch (Exception ex)
                {
                    Logger.WriteErrorIfChanged("gcu-startup-wait-" + ex.GetType().Name,
                        "[perfmode] GCU 启动状态请求暂未成功，继续等待：" + ex.GetType().Name);
                }
            }
            await Task.Delay(1000).ConfigureAwait(false);
        }
        Logger.WriteError("[perfmode] GCU 启动等待超时：未执行启动重放，保留档位配置");
        return false;
    }

	/// <summary>
	/// 开机重放落地后再对一次账：固件可能在档位写完之后自己把回读值锁存成别的档
	/// （退出自定义后自定义门控常被重新锁存，回读就成了自定义档）。
	/// 此时按「软件记忆为准」把记忆档再下发一次，走同一条切档链路；
	/// 用户自己在这期间切了档就不覆盖。只补一次，不做循环重试。
	/// </summary>
	private static async Task<bool> ReadGcuBootModeAsync(MechrevoHw hw, bool waitForInitialMode = false)
	{
		int attempts = waitForInitialMode ? 3 : 1;
		for (int attempt = 0; attempt < attempts && hw.IsGcuConnected; attempt++)
		{
			long version = hw.FanStatusVersion;
			await hw.Publish("Fan/Control", new Dictionary<string, object> { ["Action"] = "GETSTATUS" }).ConfigureAwait(false);
			if (await hw.WaitForStateAsync(() => hw.FanStatusVersion > version && hw.OperatingMode is >= 0 and <= 3,
				TimeSpan.FromSeconds(2)).ConfigureAwait(false)) return true;
		}
		return false;
	}

	private async Task ReconcileBootModeAfterStartupAsync(PerfModeDefinition mode, MechrevoHw hw)
	{
		try
		{
			int request = Volatile.Read(ref _requestSeq);
			long lastApply = Interlocked.Read(ref _lastApplyTick);
			string? expectedIntent = PerfModeStore.BootIntentId;
			await Task.Delay(3000).ConfigureAwait(false);
			string intentNow = PerfModeStore.BootIntentId;
			if (!string.IsNullOrEmpty(intentNow) && !string.Equals(intentNow, mode.Id, StringComparison.Ordinal))
			{
				Logger.WriteLine("[perfmode] 启动档位对账：意图已变为 " + intentNow + " ⇒ 不覆盖");
				return;
			}
			bool ecRoute = MROToolkit.Hardware.TongfangControlModeService.IsEcMode && !hw.IsGcuConnected;
			if (!ecRoute && !await ReadGcuBootModeAsync(hw).ConfigureAwait(false))
			{
				Logger.WriteLine("[perfmode] 启动档位对账：GCU 档位读不到 ⇒ 跳过");
				return;
			}
			string route = ecRoute ? "EC 直连" : "GCU";
			// 连着两次回读都对不上才算：开机瞬间 EC 字节 / GCU 状态包都可能还没刷新。
			string currentId = ResolveCurrentModeId(hw) ?? "";
			if (string.Equals(currentId, mode.Id, StringComparison.Ordinal))
			{
				return;
			}
			if (ecRoute) await Task.Delay(800).ConfigureAwait(false);
			else if (!await ReadGcuBootModeAsync(hw).ConfigureAwait(false)) return;
			if (!string.Equals(expectedIntent, PerfModeStore.BootIntentId, StringComparison.Ordinal)
				|| lastApply != Interlocked.Read(ref _lastApplyTick)) return;
			string confirmId = ResolveCurrentModeId(hw) ?? "";
			if (string.Equals(confirmId, mode.Id, StringComparison.Ordinal))
			{
				Logger.WriteLine("[perfmode] 启动档位对账：复查已一致（" + confirmId + "，路由=" + route + "）⇒ 不重放");
				return;
			}
			Logger.WriteLine("[perfmode] 启动档位对账：回读=" + confirmId + " 记忆=" + mode.Id + "（路由=" + route + "）⇒ 按记忆重放");
			PerfApplyOutcome? outcome = await ActivateIfCurrentAsync(mode.Id, "启动档位对账", forceParameters: mode.IsCustom, request).ConfigureAwait(false);
			string afterId = ResolveCurrentModeId(hw) ?? "";
			bool replayed = outcome is { ModeSwitched: true, AnyFailed: false } && outcome.Steps.Count > 0;
			Logger.WriteLine($"[perfmode] 启动档位对账：重放={replayed} · 回读={afterId}（路由={route}）· {outcome?.Describe() ?? "无下发结果"}");
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[perfmode] 启动档位对账失败（不影响档位）：" + ex.Message);
		}
	}

	private string? ResolveCurrentModeId(MechrevoHw hw)
	{
		if (hw.IsSoftwareCustomModeActive)
		{
			PerfModeDefinition active = Find(ActiveModeId);
			if ((object)active != null && active.IsCustom)
			{
				return active.Id;
			}
		}
		IReadOnlyList<FirmwareSlotState> slots = PerfModeStore.LoadSlots(SlotCount);
		PerfModeResolution resolution = PerfModeResolver.Resolve(Modes, slots, hw.OperatingMode, hw.CustomProfileIndex, MechrevoService.IsSilentTurboActive, PerfModeStore.LastCustomId);
		return resolution?.ModeId;
	}
	/// <summary> 幂等判据（宝龙达）：配置里设过的项与当前 WMI 当前设备值一致（±2W / ±1℃）⇒ 无需重写 </summary>
	private static bool BaolongdaLocalValuesMatch(PerfModeSettings settings, MechrevoHw hw)
	{
		int curPl1 = hw.Pl1;
		int curPl2 = hw.Pl2;
		int curTctl = hw.TccTarget;
		if (settings.Pl1.HasValue && (curPl1 <= 0 || Math.Abs(settings.Pl1.Value - curPl1) > 2))
		{
			return false;
		}
		if (settings.Pl2.HasValue && (curPl2 <= 0 || Math.Abs(settings.Pl2.Value - curPl2) > 2))
		{
			return false;
		}
		if (settings.TccTarget.HasValue && (curTctl <= 0 || Math.Abs(settings.TccTarget.Value - curTctl) > 1))
		{
			return false;
		}
		return true;
	}
	/// <summary> 只读：SMU 当前 PL1(slow)/PL2(fast)/tctl（读不到返回 false；不写任何东西）</summary>
	private static bool TryReadWujieSmuCurrent(out int pl1, out int pl2, out int tctl)
	{
		pl1 = (pl2 = (tctl = -1));
		try
		{
			PawnIO.RyzenSmuService smu = ModeControl.SharedSmu;
			if (smu == null)
			{
				return false;
			}
			PawnIO.PowerLimits limits = smu.GetPowerLimits();
			if (limits == null)
			{
				return false;
			}
			pl1 = (int)Math.Round((double)limits.Slow);
			pl2 = (int)Math.Round((double)limits.Fast);
			tctl = (int)Math.Round((double)limits.TctlTemp);
			return pl1 > 0 && pl2 > 0;
		}
		catch
		{
			return false;
		}
	}

	/// <summary> 幂等判据：配置里设过的项与当前 SMU 值一致（±2W / ±1℃）⇒ 无需重写 </summary>
	private static bool WujieSmuValuesMatch(PerfModeSettings settings, int curPl1, int curPl2, int curTctl)
	{
		if (settings.Pl1.HasValue && Math.Abs(settings.Pl1.Value - curPl1) > 2)
		{
			return false;
		}
		if (settings.Pl2.HasValue && Math.Abs(settings.Pl2.Value - curPl2) > 2)
		{
			return false;
		}
		if (settings.TccTarget.HasValue && Math.Abs(settings.TccTarget.Value - curTctl) > 1)
		{
			return false;
		}
		return true;
	}
	internal void CancelPendingApply()
	{
		CancellationTokenSource activationCts;
		CancellationTokenSource editCts;
		lock (_requestLock)
		{
			Interlocked.Increment(ref _requestSeq);
			Interlocked.Increment(ref _guardSeq);
			activationCts = _activationCts;
			editCts = _editCts;
		}
		try
		{
			activationCts?.Cancel();
		}
		catch (ObjectDisposedException)
		{
		}
		try
		{
			editCts?.Cancel();
		}
		catch (ObjectDisposedException)
		{
		}
	}

	private async Task<(PerfApplyOutcome? Outcome, bool NeedsActivation)> UpdateCoreAsync(string modeId, Func<PerfModeSettings, PerfModeSettings> edit, string reason, bool applyHardware, int request)
	{
		using CancellationTokenSource editCts = new CancellationTokenSource();
		await _gate.WaitAsync().ConfigureAwait(continueOnCapturedContext: false);
		Interlocked.Increment(ref _activating);
		Interlocked.Increment(ref _guardSeq);
		try
		{
			PerfModeDefinition mode = Find(modeId);
			if ((object)mode == null)
			{
				return (Outcome: null, NeedsActivation: false);
			}
			PerfModeSettings settings = mode.Settings;
			PerfModeSettings after = edit(settings);
			if (after == settings)
			{
				return (Outcome: null, NeedsActivation: false);
			}
			if (!mode.IsCustom && !settings.NeedsFirmwareSlot && after.NeedsFirmwareSlot)
			{
				PerfModeSettings vendorSeed = VendorModeDefaults.Seed(mode.Kind, _hw);
				PerfLiveSnapshot live = (string.Equals(ActiveModeId, mode.Id, StringComparison.Ordinal) ? SnapshotLive(includeFanCurves: false) : null);
				after = PerfModeResolver.Materialize(after, vendorSeed, live);
				Logger.WriteLine("PerfModes: " + mode.Id + " now runs on a firmware slot (seeded from vendor defaults)");
			}
			ModeSettings.Save(mode.Id, after);
			Invalidate();
			PerfModeDefinition perfModeDefinition = mode.With(after);
			lock (_requestLock)
			{
				if (!applyHardware || request != _requestSeq || PendingModeId != null)
				{
					return (Outcome: null, NeedsActivation: false);
				}
				_editCts = editCts;
			}
			// 而这里原来只在 ActiveModeId == mode.Id 时才走硬件下发 ⇒
			bool isActiveMode = string.Equals(ActiveModeId, mode.Id, StringComparison.Ordinal);
			bool localCustomApply = PerfApplyGate.ShouldApplyLocalCustom(_hw != null && _hw.UsesBaolongda, mode.IsCustom, isActiveMode, _hw != null && _hw.SmuCustomApu);
			if (localCustomApply)
			{
				MechrevoHw hw = _hw;
				if (hw != null && hw.IsConnected)
				{
					IReadOnlyList<FirmwareSlotState> slots = PerfModeStore.LoadSlots(SlotCount);
					bool flag = PerfModeResolver.IsFirmwareOn(mode, slots, _hw.OperatingMode, _hw.CustomProfileIndex, MechrevoService.IsSilentTurboActive, _hw.Capabilities.SilentTurboAvailability == FeatureAvailability.Supported);
					if (perfModeDefinition.Route != mode.Route || !flag)
					{
						return (Outcome: null, NeedsActivation: true);
					}
					PerfModeSettings settings2 = PerfModeResolver.Delta(settings, after);
					FirmwareSlotPlan plan = null;
					if (perfModeDefinition.Route == PerfModeRoute.FirmwareSlot)
					{
						FirmwareSlotState firmwareSlotState = slots.FirstOrDefault((FirmwareSlotState s) => string.Equals(s.OwnerModeId, mode.Id, StringComparison.Ordinal));
						if ((object)firmwareSlotState == null)
						{
							return (Outcome: null, NeedsActivation: true);
						}
						if (firmwareSlotState.Signature != settings.FirmwareSignature())
						{
							settings2 = after;
						}
						plan = new FirmwareSlotPlan(firmwareSlotState.Index, NeedsParameterWrite: true, "edit");
					}
					var caps = Capabilities();
					if (caps.UsesLinkedGpuPower && (settings2.GpuTgp.HasValue
						|| settings2.GpuDynamicBoost.HasValue || settings2.GpuDynamicBoostOn.HasValue
						|| settings2.GpuOverclockOn.HasValue || settings2.GpuCoreOffset.HasValue || settings2.GpuMemoryOffset.HasValue))
					{
						settings2 = settings2 with
						{
							GpuTgp = after.GpuTgp,
							GpuDynamicBoostOn = after.GpuDynamicBoostOn,
							GpuDynamicBoost = after.GpuDynamicBoost
						};
					}
					IReadOnlyList<PerfApplyStep> steps = PerfModeApplyPlanner.Build(perfModeDefinition with
					{
						Settings = settings2
					}, plan, caps, includeSwitch: false, perfModeDefinition.Route);
					// （当前设备：「显卡超频设置了但频率没变化」· 可观测性①）：编辑路径同样落规划结果
					LogGpuOverclockPlan(perfModeDefinition with
					{
						Settings = settings2
					}, plan, Capabilities(), steps);
					LogFanPlan(perfModeDefinition with
					{
						Settings = settings2
					}, plan, Capabilities(), steps);
					PerfApplyOutcome perfApplyOutcome;
					try
					{
						perfApplyOutcome = await RunStepsAsync(mode.Id, steps, editCts.Token).ConfigureAwait(continueOnCapturedContext: false);
					}
					catch (OperationCanceledException) when (editCts.IsCancellationRequested)
					{
						if ((object)plan != null)
						{
							PerfModeStore.SaveSlots(slots.Select((FirmwareSlotState s) => (s.Index != plan.SlotIndex) ? s : s with
							{
								Signature = null
							}).ToArray());
						}
						return (Outcome: null, NeedsActivation: false);
					}
					Logger.WriteLine($"PerfModes: edit {mode.Id} ({reason}) -> {perfApplyOutcome.Describe()}");
					if ((object)plan != null)
					{
						PerfModeStore.SaveSlots(FirmwareSlotPlanner.Assign(slots, plan.SlotIndex, mode.Id, perfApplyOutcome.FirmwareParametersIssued ? after.FirmwareSignature() : null, PerfModeStore.NowStamp()));
					}
					StartGuard(mode.Id);
					RaiseApplied(perfApplyOutcome);
					return (Outcome: perfApplyOutcome, NeedsActivation: false);
				}
			}
			return (Outcome: null, NeedsActivation: false);
		}
		finally
		{
			lock (_requestLock)
			{
				if (_editCts == editCts)
				{
					_editCts = null;
				}
			}
			Interlocked.Decrement(ref _activating);
			_gate.Release();
		}
	}

	public async Task<PerfApplyOutcome?> EnsureFirmwareSlotAsync(string modeId)
	{
		PerfModeDefinition perfModeDefinition = Find(modeId);
		if ((object)perfModeDefinition == null || perfModeDefinition.Route == PerfModeRoute.FirmwareSlot)
		{
			return null;
		}
		PerfModeSettings seed = VendorModeDefaults.Seed(perfModeDefinition.Kind, _hw);
		PerfLiveSnapshot live = (string.Equals(ActiveModeId, perfModeDefinition.Id, StringComparison.Ordinal) ? SnapshotLive(includeFanCurves: true) : null);
		return await UpdateAsync(modeId, (PerfModeSettings s) => PerfModeResolver.Materialize(s, seed, live), "fan curve editing").ConfigureAwait(continueOnCapturedContext: false);
	}

	public void RecordFanCurves(int[]? cpuDuty, int[]? gpuDuty)
	{
		RecordFanCurves(null, cpuDuty, gpuDuty);
	}

	/// <summary>
	/// （反馈 ②「自定义模式风扇表不能保存」）：
	/// 原实现把风扇曲线记进 <see cref="Active" />（当时恰好活动的那个档位），且在
	/// 「找不到档位 / 该档不是固件槽档」时无声 return（一个字都不写、也不留日志）。
	/// 风扇曲线窗口（<c>FanCurveForm.FlushPendingAsync</c>）那边是「写 EC + 700ms 回读比对一致」
	/// 就报「已保存」的，配置侧却可能什么都没有 ⇒ 之后任何一次切档/应用（forceParameters=true）
	/// 都会用旧曲线全量重写 EC，用户看到的就是"风扇表保存不了"。
	/// 现在：① 支持显式目标档位（从自定义模式打开时传编辑中的那个档，不再赌"活动档=编辑档"）；
	/// ② 找不到档位或不是固件槽档时，留一行日志说明，不再静默。
	///  落盘键名/写入点一个字没改：仍是 <c>perf_&lt;档位id&gt;_fancpu</c> / <c>_fangpu</c>（PerfModeStore.SaveSettings）。
	/// </summary>
	/// <summary>风扇曲线下发开关（perf_&lt;档&gt;_fanon）：关闭后只保存曲线、不随档位下发。</summary>
	public void RecordFanCurveEnabled(string targetModeId, bool enabled)
	{
		PerfModeDefinition mode = (string.IsNullOrWhiteSpace(targetModeId) ? Active : Find(targetModeId));
		if (mode == null)
		{
			return;
		}
		PerfModeSettings settings = PerfModeStore.LoadSettings(mode.Id) with { FanCurveOn = enabled };
		ModeSettings.Save(mode.Id, settings);
		// 只有关闭“当前活动档”的开关才停闭环；非活动档只改保存标志，不能影响正在跑的曲线。
		if (!enabled && _hw != null && _hw.UsesBaolongda
			&& string.Equals(mode.Id, ActiveModeId, StringComparison.Ordinal))
		{
			BaolongdaFanCurveSettings curve = _hw.LoadBaolongdaFanCurve(mode.Id);
			if (curve != null && curve.Enabled)
			{
				_hw.SaveBaolongdaFanCurve(mode.Id, curve.WithEnabled(false));
			}
		}
		Invalidate();
		Logger.WriteLine("[fan] 曲线下发开关：" + (enabled ? "开" : "关") + "（档位=" + mode.Id + "）");
	}

	public void RecordFanCurves(string targetModeId, int[] cpuDuty, int[] gpuDuty)
	{
		PerfModeDefinition mode = (string.IsNullOrWhiteSpace(targetModeId) ? Active : Find(targetModeId));
		if ((object)mode == null)
		{
			Logger.WriteLine($"[fan] RecordFanCurves 跳过：目标档位={targetModeId ?? "(未指定，用当前活动档)"} 找不到 ⇒ 这条曲线只写了 EC、没有写进配置");
			return;
		}
		if (mode.Route != PerfModeRoute.FirmwareSlot)
		{
			// 当前设备接管的自定义档（无界/星耀 AMD/宝龙达）在固件里没有槽位，但曲线本来就是当前设备下发的 ——
			// 必须照样写进配置，否则重启后开机自动曲线只会读到"没有保存过 CPU 曲线点位"直接跳过。
			// 只放开 SMU 当前设备自定义档（无界 / 星耀 AMD）：它们的曲线本来就只能当前设备下发，
			// 固件永远没有槽位；宝龙达/同方 GCU 的自定义档另有各自的曲线保存通道，保持原判据。
			bool localCustom = mode.IsCustom && _hw != null && _hw.SmuCustomApu;
			if (!localCustom)
			{
				Logger.WriteLine($"[fan] RecordFanCurves 跳过：档位 {mode.Id} 的 route={mode.Route}（不是固件槽档）⇒ 这条曲线只写了 EC、没有写进配置；要保存曲线请先让该档固定到固件槽");
				return;
			}
			Logger.WriteLine($"[fan] RecordFanCurves 档位 {mode.Id}（route={mode.Route} · 本机接管的自定义档）⇒ 曲线照常落盘");
		}
		bool flag = cpuDuty != null && cpuDuty.Length == 16;
		bool flag2 = gpuDuty != null && gpuDuty.Length == 16;
		PerfModeSettings perfModeSettings = mode.Settings with
		{
			CpuFanDuty = (flag ? cpuDuty.ToArray() : mode.Settings.CpuFanDuty),
			GpuFanDuty = (flag2 ? gpuDuty.ToArray() : mode.Settings.GpuFanDuty)
		};
		if (!(perfModeSettings.FirmwareSignature() == mode.Settings.FirmwareSignature()))
		{
			try
			{
				// （75:00）：曲线窗口保存成功（写 EC + 700ms 回读比对通过）后会调到这里。
				// 只记「这一侧真正被记下的值」，null 一侧写 (保留原值) —— 免得把「没发的那一侧」误读成刚写的。
				string text = flag ? string.Join(",", cpuDuty) : "(保留原值)";
				string text2 = flag2 ? string.Join(",", gpuDuty) : "(保留原值)";
				Logger.WriteLine($"[fan] RecordFanCurves cpu={text} gpu={text2} → perf_{mode.Id}_fancpu/perf_{mode.Id}_fangpu 已写");
			}
			catch (Exception ex)
			{
				Logger.WriteLine("[fan] RecordFanCurves 日志写入失败: " + ex.Message);
			}
			ModeSettings.Save(mode.Id, perfModeSettings);
			IReadOnlyList<FirmwareSlotState> readOnlyList = PerfModeStore.LoadSlots(SlotCount);
			FirmwareSlotState firmwareSlotState = readOnlyList.FirstOrDefault((FirmwareSlotState x) => string.Equals(x.OwnerModeId, mode.Id, StringComparison.Ordinal));
			if ((object)firmwareSlotState != null)
			{
				PerfModeStore.SaveSlots(FirmwareSlotPlanner.Assign(readOnlyList, firmwareSlotState.Index, mode.Id, perfModeSettings.FirmwareSignature(), PerfModeStore.NowStamp()));
			}
			Invalidate();
		}
	}

	public int? SlotOf(string modeId)
	{
		return PerfModeStore.LoadSlots(SlotCount).FirstOrDefault((FirmwareSlotState s) => string.Equals(s.OwnerModeId, modeId, StringComparison.Ordinal))?.Index;
	}

	public async Task<bool> ResetAsync(string modeId)
	{
		PerfModeDefinition mode = Find(modeId);
		if ((object)mode == null)
		{
			return false;
		}
		bool active = string.Equals(ActiveModeId, mode.Id, StringComparison.Ordinal);
		await _gate.WaitAsync().ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			PerfModeStore.ResetSettings(mode.Id);
			if (!mode.IsCustom)
			{
				PerfModeStore.SaveSlots(FirmwareSlotPlanner.Release(PerfModeStore.LoadSlots(SlotCount), mode.Id));
			}
			Invalidate();
		}
		finally
		{
			_gate.Release();
		}
		if (active)
		{
			MechrevoHw hw = _hw;
			if (hw != null && hw.IsConnected)
			{
				// ① 界面把「恢复出厂」显示成失败；② 硬件侧一个字节都没动（PL/温度墙/GPU 超频/NVML 功耗上限）
				if (mode.IsCustom && hw.UsesBaolongda)
				{
					return ResetBaolongdaCustomLocally(hw);
				}
				if (mode.IsCustom && hw.SmuCustomApu)
				{
					return ResetWujieCustomLocally(hw);
				}
				if (!mode.IsCustom)
				{
					PerfApplyOutcome perfApplyOutcome = await ActivateAsync(mode.Id, "reset").ConfigureAwait(continueOnCapturedContext: false);
					if ((object)perfApplyOutcome == null || !perfApplyOutcome.ModeSwitched)
					{
						return false;
					}
					return await RestoreVendorProfileAsync().ConfigureAwait(continueOnCapturedContext: false);
				}
				bool restored = await RestoreVendorProfileAsync().ConfigureAwait(continueOnCapturedContext: false);
				if (restored && !hw.UsesBaolongda && _backend is PerfModeBackend resetBackend)
				{
					resetBackend.TryClearNvapiResidue("恢复出厂");
				}
				FirmwareSlotState firmwareSlotState = PerfModeStore.LoadSlots(SlotCount).FirstOrDefault((FirmwareSlotState s) => string.Equals(s.OwnerModeId, mode.Id, StringComparison.Ordinal));
				if (restored && (object)firmwareSlotState != null)
				{
					await CaptureSlotAsync(mode.With(PerfModeSettings.Default), firmwareSlotState.Index).ConfigureAwait(continueOnCapturedContext: false);
				}
				return restored;
			}
		}
		return true;
	}
	// （当前设备：「恢复出厂设置」不生效 · 30/40 系宝龙达）
	private bool ResetBaolongdaCustomLocally(MechrevoHw hw)
	{
		bool is30 = hw.IsBaolongda30Series || MROToolkit.Hardware.CustomModeRoute.DeclaredSmu;
		bool powerLimitReleased = false;
		bool powerLimitConfirmed = false;
		if (!is30)
		{
			// 40 系：功能号 23 单字节 0 = 关闭自定义 ⇒ 固件恢复默认功耗墙（协议未改）
			powerLimitReleased = hw.TryApplyCpuPowerLimitViaBackend(enable: false, 0, 0, 0, out powerLimitConfirmed);
		}
		//  40 系：回读确认关闭成功才算功耗墙恢复（写不进去/固件不认 ⇒ 如实 false）；
		//   30 系：当前设备配置清空即算恢复（SMU 侧无恢复命令，日志如实说明）
		bool powerLimitResetOk = is30 || (powerLimitReleased && powerLimitConfirmed);
		//  只有权限恢复成功才清本地记忆；失败则保留（界面继续显示硬件真实值，不假装"未设置"）
		if (powerLimitResetOk)
		{
			hw.ClearBaolongdaPowerLimitMemory();
		}
		// ④ GPU 超频：P0 0/0 + 清直写记录 / gpu_oc
		bool gpuOcExpected = hw.SupportsGpuOverclock;
		bool gpuOcReset = NvapiPStates.TrySetP0Offsets(0, 0, out int appliedCore, out int appliedMem);
		// 直写记录（direct_gpu_oc_*）也要清：否则下次切到该自定义档时
		// `RestoreDirectGpuOverclockProfile` 会把刚才的偏移又推回去（ 重置等于白做）
		hw.SelectGcuGpuOverclockBackend();
		AppConfig.Set("gpu_oc", 0);
		AppConfig.Flush();
		MechrevoService.GpuOverclockEnabled = false;
		if (gpuOcExpected && (!gpuOcReset || appliedCore != 0 || appliedMem != 0))
		{
			Logger.WriteError($"[reset] ⚠️ GPU 偏移恢复默认**未确认**：写成功={gpuOcReset} · 驱动回读 core={appliedCore} mem={appliedMem} MHz"
				+ "（如实记录，⛔ 不假装已恢复）");
		}
		// ⑤ 显卡功耗上限：写回驱动默认值（读不到默认值 ⇒ 不动，如实记日志）
		string powerDefaultText = "默认值读不到（未改）";
		if (NvmlHelper.TryGetDefaultPowerLimitWatts(out int defaultW) && NvmlHelper.TrySetPowerLimitWatts(defaultW, out int appliedW))
		{
			powerDefaultText = appliedW + "W";
		}
		//  后端恢复明细（ 要求的那一行 `[reset] 自定义档已恢复默认 ⇒ …` 由 CustomModeForm 统一落盘）
		Logger.WriteError($"[reset] 后端恢复明细：功耗墙={(powerLimitResetOk
				? (is30 ? "本机配置已清（SMU 运行时值需重启才回固件默认）" : "WMI 23 已关闭自定义（回读确认）")
				: "⚠️ 未确认（保留硬件当前值，界面不冒充已重置）")}"
			+ $" · GPU 超频=关（NVAPI P0 0/0 写成功={gpuOcReset}）"
			+ $" · 显卡功耗上限={powerDefaultText}"
			+ (is30
				? " · ⚠️ 30 系 SMU 无「恢复默认」命令 ⇒ 本次开机内 SMU 功耗墙保持当前值（本机配置已清；重启后回固件默认）"
				: $" · WMI 23 关闭自定义 写成功={powerLimitReleased} · 回读确认={powerLimitConfirmed}"));
		return powerLimitResetOk;
	}
	/// <summary>无界 APU 自定义档恢复：清本地档位配置 + GPU 超频归零；SMU 功耗墙无恢复命令，重启后回固件默认。</summary>
	private bool ResetWujieCustomLocally(MechrevoHw hw)
	{
		bool gpuOcReset = NvapiPStates.TrySetP0Offsets(0, 0, out int appliedCore, out int appliedMem);
		hw.SelectGcuGpuOverclockBackend();
		AppConfig.Set("gpu_oc", 0);
		AppConfig.Flush();
		MechrevoService.GpuOverclockEnabled = false;
		Logger.WriteError($"[reset] 无界 APU 自定义档：本地配置已清 · GPU 超频=关（写成功={gpuOcReset} · 回读 core={appliedCore} mem={appliedMem} MHz）"
			+ " · SMU 功耗墙为运行时状态、无「恢复默认」命令 ⇒ 重启后回固件默认");
		return true;
	}

	// （当前设备：「恢复出厂设置」风扇转速/曲线表没恢复 · 强冷也要复位）
	/// <returns>交回固件是否逐项确认（强冷已关 / 闭环已停 / EC 交回 / 目标归零 / 接管位已清 / 曲线已重置）。</returns>
	internal bool ResetBaolongdaFanToFirmwareDefault()
	{
		MechrevoHw hw = _hw;
		if (hw == null || !hw.UsesBaolongda)
		{
			return false;
		}
		//  ① 强冷复位：开着 ⇒ 先走关闭流程（恢复快照 / FanBoostActive=false / 清临时状态）
		bool boostWasActive = MechrevoHw.FanBoostActive;
		bool boostConfirmed = false;
		bool boostOk = true;
		if (boostWasActive)
		{
			boostOk = hw.TrySetFanBoostViaBackend(false, out boostConfirmed);
		}
		// 不能只看 FanBoostActive：关闭流程即使交回失败也会把它置 false；必须用调用返回值/确认结果。
		bool boostClosed = !boostWasActive || (boostOk && boostConfirmed);
		//  ② 曲线表回默认（按当前设备代际满转；默认 Enabled=false ⇒ 闭环停用）
		//    满转基准：40 系 6000 / 30 系 4900（ `BaolongdaFanCurveSettings.FullRpm40Series/FullRpm30Series`
		//      —— 与曲线默认值同一套现有常量；不临时改基准、不拿 `FanRpmMaxForPercent`（30 系那只是÷35 的显示分母）
		int fullRpm = (hw.DgpuGeneration == DgpuGenerationKind.Gen30)
			? BaolongdaFanCurveSettings.FullRpm30Series
			: BaolongdaFanCurveSettings.FullRpm40Series;
		BaolongdaFanCurveSettings defaults = BaolongdaFanCurveSettings.CreateDefault(fullRpm);
		bool curveSaved = hw.SaveBaolongdaFanCurve(defaults);
		BaolongdaFanCurveSettings curveNow = hw.LoadBaolongdaFanCurve();
		bool curveDisabled = curveNow != null && !curveNow.Enabled;
		//  ③ EC 交回固件（目标 0 + 清 0x02|0x08，写后回读）
		//    闸门未放开也照做：当前设备明确要求「清掉可能残留的接管位」
		bool released = FanWriter.TryReleaseToFirmware(out string releaseDetail);
		//  ④ 再读一次 EC（0xC83C/0xC83D/0xB20）：证明真的回默认
		int fan1 = -1;
		int fan2 = -1;
		int mask = -1;
		string readVia;
		bool acpi1 = EcPortIo.TryReadByteStable(EcPortIo.AcpiFan1TargetAddress, out fan1, out _);
		bool acpi2 = EcPortIo.TryReadByteStable(EcPortIo.AcpiFan2TargetAddress, out fan2, out _);
		bool acpi3 = EcPortIo.TryReadByteStable(EcPortIo.AcpiFanManualMaskAddress, out mask, out _);
		if (acpi1 && acpi2 && acpi3)
		{
			readVia = "ACPI-EC";
		}
		else
		{
			//  ACPI 有任一读不到 ⇒ 用 LPC 通道补读（同一批地址；两通道都只读）
			if (!acpi1 && EcLpcIo.TryReadByteStable(EcLpcIo.Fan1TargetAddress, out int l1, out _))
			{
				fan1 = l1;
			}
			if (!acpi2 && EcLpcIo.TryReadByteStable(EcLpcIo.Fan2TargetAddress, out int l2, out _))
			{
				fan2 = l2;
			}
			if (!acpi3 && EcLpcIo.TryReadByteStable(EcLpcIo.FanManualMaskAddress, out int l3, out _))
			{
				mask = l3;
			}
			readVia = "ACPI-EC/LPC";
		}
		bool targetsZero = fan1 == 0 && fan2 == 0;
		bool maskClean = mask >= 0 && (mask & 0x0A) == 0;
		//  ⑤ 日志（默认级别可见）
		Logger.WriteError($"[reset] 风扇：已交回固件（目标=0 · 掩码清位 ok={released && maskClean} · 通道={FanWriter.ChannelName(FanWriter.PreferredChannel)}）"
			+ $" · 曲线表已重置为默认（满转={defaults.MaxRpm} RPM · 16 点 · 保存 ok={curveSaved}）· 闭环已停用（enabled={(curveNow != null ? curveNow.Enabled : false)}，应 false）");
		Logger.WriteError($"[reset] 强冷：已关闭并交回固件（FanBoostActive={(MechrevoHw.FanBoostActive ? "true" : "false")} · 掩码={(mask < 0 ? "读不到" : "0x" + mask.ToString("X2"))} 回读 ok={maskClean}）"
			+ (boostWasActive ? $" · 原状态=开 ⇒ 已走关闭流程（写成功={boostOk} · 快照恢复={boostConfirmed}）" : " · 原状态=关（无需关闭流程）"));
		Logger.WriteError($"[reset] 风扇 EC 回读（{readVia}）：0xC83C={(fan1 < 0 ? "读不到" : fan1.ToString())} · 0xC83D={(fan2 < 0 ? "读不到" : fan2.ToString())}"
			+ $" · 0xB20={(mask < 0 ? "读不到" : "0x" + mask.ToString("X2"))} ⇒ 目标归零={targetsZero} · 接管位(0x02|0x08)已清={maskClean}"
			+ $" · 诊断标记 FanCurveVerified={hw.FanCurveVerified}（仅诊断；UI/写入已直接开放）"
			+ (string.IsNullOrEmpty(releaseDetail) ? "" : " · " + releaseDetail));
		bool allConfirmed = boostClosed && curveDisabled && released && targetsZero && maskClean && curveSaved;
		if (!allConfirmed)
		{
			Logger.WriteError("[reset] ⚠️ 风扇恢复默认**未全部确认**（如实记录，⛔ 不假装成功）："
				+ $"强冷已关={boostClosed} · 闭环已停={curveDisabled} · EC交回={released} · 目标归零={targetsZero} · 接管位已清={maskClean} · 曲线已重置={curveSaved}");
		}
		return allConfirmed;
	}

	private async Task<bool> RestoreVendorProfileAsync()
	{
		try
		{
			long statusBefore = _hw.FanStatusVersion;
			long tableBefore = _hw.FanTableVersion;
			await _hw.Publish("Fan/Control", new Dictionary<string, object> { ["Action"] = "RESTORE_OPERATING_MODE_DETAIL" }).ConfigureAwait(continueOnCapturedContext: false);
			await _hw.Publish("Fan/Control", new Dictionary<string, object>
			{
				["Action"] = "RESTORE_FAN_SPEED_CURVE_SETTING",
				["Name"] = _hw.TableName
			}).ConfigureAwait(continueOnCapturedContext: false);
			await Task.Delay(300).ConfigureAwait(continueOnCapturedContext: false);
			await _hw.Publish("Fan/Control", new Dictionary<string, object> { ["Action"] = "GETSTATUS" }).ConfigureAwait(continueOnCapturedContext: false);
			await _hw.Publish("Fan/Control", new Dictionary<string, object> { ["Action"] = "GET_FAN_SPEED_CURVE_SETTING" }).ConfigureAwait(continueOnCapturedContext: false);
			return await _hw.WaitForStateAsync(() => _hw.FanStatusVersion > statusBefore && _hw.FanTableVersion > tableBefore, TimeSpan.FromMilliseconds(3000L)).ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (Exception ex)
		{
			Logger.WriteLine("PerfModes: vendor restore failed: " + ex.Message);
			return false;
		}
	}

	public PerfModeDefinition? AddCustom(string? seedFromId)
	{
		PerfModeSettings settings = EffectiveSettings(Find(seedFromId));
		PerfModeDefinition perfModeDefinition = PerfModeStore.AddCustom();
		if ((object)perfModeDefinition == null)
		{
			return null;
		}
		ModeSettings.Save(perfModeDefinition.Id, settings);
		Invalidate();
		return Find(perfModeDefinition.Id);
	}

	private PerfModeSettings EffectiveSettings(PerfModeDefinition? mode)
	{
		if ((object)mode == null)
		{
			return PerfModeSettings.Default;
		}
		bool flag = string.Equals(ActiveModeId, mode.Id, StringComparison.Ordinal) && _hw.IsConnected;
		PerfModeSettings perfModeSettings = mode.Settings;
		if (!mode.IsCustom && mode.Route == PerfModeRoute.BuiltIn)
		{
			perfModeSettings = PerfModeResolver.Materialize(perfModeSettings, VendorModeDefaults.Seed(mode.Kind, _hw), flag ? SnapshotLive(includeFanCurves: false) : null);
		}
		else if (flag)
		{
			perfModeSettings = SnapshotLive(includeFanCurves: true).FillNulls(perfModeSettings);
		}
		return perfModeSettings;
	}

	public bool RemoveCustom(string id)
	{
		bool flag = string.Equals(ActiveModeId, id, StringComparison.Ordinal);
		if (!PerfModeStore.RemoveCustom(id))
		{
			return false;
		}
		// 删除自定义档时同步删掉该档曲线，避免同名重建继承旧曲线。
		if (_hw != null && _hw.UsesBaolongda)
		{
			BaolongdaFanCurveStore.DeleteForMode(id);
		}
		if (string.Equals(PerfModeStore.LastCustomId, id, StringComparison.Ordinal))
		{
			PerfModeStore.LastCustomId = null;
		}
		Invalidate();
		if (flag)
		{
			_ = ActivateBalancedAfterRemovalAsync();
		}
		else
		{
			RaiseActiveChanged();
		}
		return true;
	}

	private async Task ActivateBalancedAfterRemovalAsync()
	{
		try
		{
			await ActivateAsync(PerfModeDefinition.BuiltInId(PerfModeKind.Balanced), "active custom mode removed").ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			Logger.WriteError("[perfmode] 删除自定义档后切换平衡模式异常：" + ex.Message);
		}
	}

	public void Rename(string id, string? name)
	{
		if ((object)Find(id) != null)
		{
			PerfModeStore.SaveName(id, name);
			Invalidate();
		}
	}

	public void OnFirmwareModeChanged()
	{
		if (Volatile.Read(in _activating) > 0)
		{
			return;
		}
		int seq = Interlocked.Increment(ref _reconcileSeq);
		Task.Run(async () =>
		{
			_ = 1;
			try
			{
				await Task.Delay(700).ConfigureAwait(continueOnCapturedContext: false);
				if (seq == Volatile.Read(in _reconcileSeq) && Volatile.Read(in _activating) <= 0)
				{
					await ReconcileAsync("firmware mode changed").ConfigureAwait(continueOnCapturedContext: false);
				}
			}
			catch (Exception ex)
			{
				Logger.WriteLine("PerfModes: reconcile failed: " + ex.Message);
			}
		});
	}

	private async Task ReconcileAsync(string reason)
	{
		PerfModeResolution redirect = null;
		int expectedRequest = Volatile.Read(in _requestSeq);
		await _gate.WaitAsync().ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			if (PendingModeId != null || expectedRequest != Volatile.Read(in _requestSeq))
			{
				return;
			}
			MechrevoHw hw = _hw;
			if (hw == null || (!hw.IsConnected && !hw.SmuCustomApu))
			{
				return;
			}
			// 统一使用硬件层的本地自定义能力和激活状态，避免新增机型时遗漏回读保护。
			if (hw.IsSoftwareCustomModeActive || hw.UsesBaolongda)
			{
				PerfModeDefinition persisted = Find(ActiveModeId);
				if ((object)persisted != null && persisted.IsCustom)
				{
					string backendName = hw.UsesWujie16ProWmi ? "无界 16 Pro"
						: hw.IsEmdoorEwmiMachine ? "亿道 EWMI"
						: hw.SmuCustomApu ? (hw.WujieSmuApu ? "无界 APU" : "星耀 AMD")
						: (hw.UsesBaolongda ? "宝龙达" : "同方 GCU");
					string keepMsg = "[perfmode] " + backendName + "：固件模式回读 ⇒ 保持本机自定义档（ActiveModeId=" + persisted.Id + "，⛔ 不覆盖）";
					if (Logger.TryMarkChanged("wujie-external-mode-change", keepMsg))
					{
						Logger.WriteError(keepMsg);
					}
					return;
				}
			}
			IReadOnlyList<FirmwareSlotState> slots = PerfModeStore.LoadSlots(SlotCount);
			PerfModeResolution perfModeResolution = PerfModeResolver.Resolve(Modes, slots, _hw.OperatingMode, _hw.CustomProfileIndex, MechrevoService.IsSilentTurboActive, PerfModeStore.LastCustomId);
			if ((object)perfModeResolution == null)
			{
				return;
			}
			if (perfModeResolution.Redirect && AllowRedirect())
			{
				Logger.WriteLine($"PerfModes: {reason}: redirect to {perfModeResolution.ModeId} ({perfModeResolution.Reason})");
				redirect = perfModeResolution;
			}
			else
			{
				if (string.Equals(perfModeResolution.ModeId, ActiveModeId, StringComparison.Ordinal))
				{
					return;
				}
				PerfModeDefinition perfModeDefinition = Find(perfModeResolution.ModeId);
				if ((object)perfModeDefinition == null)
				{
					return;
				}
				// EC 直控下固件的自定义位会残留：回读说「自定义」并不代表用户这次选过，
				// 照它写记忆会让界面在切到 EC 之后自己跳到自定义档（风扇 / 功耗其实还是内置档）。
				// 记忆本来就在自定义档时不拦（外部真的换到另一个自定义槽仍跟随），只拦「内置档被残留位拉去自定义」。
				bool memoryIsBuiltIn = ActiveModeId == null || !ActiveModeId.StartsWith("custom", StringComparison.OrdinalIgnoreCase);
				if (perfModeDefinition.IsCustom && memoryIsBuiltIn && MROToolkit.Hardware.TongfangControlModeService.IsEcMode && !_hw.IsGcuConnected)
				{
					Logger.WriteLine("PerfModes: " + reason + "：EC 直控回读为自定义档（自定义位残留）⇒ 不覆盖档位记忆（保留 " + ActiveModeId + "）");
					return;
				}
				if (BootIntentGuardActive)
		{
			// 开机重放还没落地：此刻固件大概率还是默认档，照它写记忆等于把用户选择删掉。
			Logger.WriteLine($"PerfModes: {reason}: 开机档位重放还没结论 ⇒ 不覆盖档位记忆（固件当前={perfModeDefinition.Id}）");
			return;
		}
		Logger.WriteLine($"PerfModes: {reason}: follow {perfModeDefinition.Id} ({perfModeResolution.Reason})");
				PerfModeStore.ActiveModeId = perfModeDefinition.Id;
				PerfModeStore.SetActiveFor(PowerSourceKey(), perfModeDefinition.Id);
				// 运行期固件/按键真的改了档 ⇒ 这就是用户最新选择，意图跟着走；
				// 但启动对账（固件回默认档）不能覆盖意图，否则首启重放就失去依据。
				if (reason == null || reason.IndexOf("startup warmup", StringComparison.OrdinalIgnoreCase) < 0)
				{
					PerfModeStore.BootIntentId = perfModeDefinition.Id;
				}
				if (perfModeDefinition.IsCustom)
				{
					PerfModeStore.LastCustomId = perfModeDefinition.Id;
				}
				hw.SetSoftwareCustomModeActive(perfModeDefinition.IsCustom);
				if (hw.IsEmdoorEwmiMachine)
				{
					hw.SetEmdoorSoftwareCustomActive(perfModeDefinition.IsCustom);
				}
				if (hw.UsesWujie16ProWmi)
				{
					hw.SetWujie16ProSoftwareCustomActive(perfModeDefinition.IsCustom);
				}
				ApplyBoundPowerPlanForMode(perfModeDefinition.Id, "follow");
				QueueBoundGpuVfCurveApply(perfModeDefinition.Id, reason);
				RaiseActiveChanged();
				await ApplyAppSideLockedAsync(perfModeDefinition, "follow").ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		finally
		{
			_gate.Release();
		}
		if ((object)redirect != null && PendingModeId == null)
		{
			await ActivateIfCurrentAsync(redirect.ModeId, "redirect: " + redirect.Reason, forceParameters: false, expectedRequest).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	private bool AllowRedirect()
	{
		long tickCount = Environment.TickCount64;
		lock (_redirectLock)
		{
			while (_recentRedirects.Count > 0 && tickCount - _recentRedirects.Peek() > 10000)
			{
				_recentRedirects.Dequeue();
			}
			if (_recentRedirects.Count >= 2)
			{
				Logger.WriteLine("PerfModes: redirect budget exhausted, following the external change instead");
				return false;
			}
			_recentRedirects.Enqueue(tickCount);
			return true;
		}
	}

	private async Task<PerfApplyOutcome> ApplyAppSideAsync(PerfModeDefinition mode, string reason)
	{
		await _gate.WaitAsync().ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			if (PendingModeId == null && !(ActiveModeId != mode.Id))
			{
				PerfModeDefinition perfModeDefinition = Find(mode.Id);
				if ((object)perfModeDefinition != null)
				{
					return await ApplyAppSideLockedAsync(perfModeDefinition, reason).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
			return new PerfApplyOutcome(mode.Id, Array.Empty<PerfApplyStepOutcome>());
		}
		finally
		{
			_gate.Release();
		}
	}

	private async Task<PerfApplyOutcome> ApplyAppSideLockedAsync(PerfModeDefinition mode, string reason)
	{
		PerfModeSettings settings = mode.IsCustom ? mode.Settings
			: SharedProfileFor(PerfModeMapping.ToServiceMode(mode.Kind))?.Settings ?? mode.Settings;
		PerfModeSettings settings2 = new PerfModeSettings
		{
			FanBoost = settings.FanBoost
		};
		IReadOnlyList<PerfApplyStep> steps = PerfModeApplyPlanner.Build(mode with
		{
			Settings = settings2
		}, new FirmwareSlotPlan(0, NeedsParameterWrite: false, reason), Capabilities(), includeSwitch: false, PerfModeRoute.FirmwareSlot);
		PerfApplyOutcome perfApplyOutcome = await RunStepsAsync(mode.Id, steps).ConfigureAwait(continueOnCapturedContext: false);
		if (steps.Count > 0)
		{
			Logger.WriteLine($"PerfModes: app-side {mode.Id} ({reason}) -> {perfApplyOutcome.Describe()}");
		}
		StartGuard(mode.Id);
		RaiseApplied(perfApplyOutcome);
		return perfApplyOutcome;
	}

	public async Task ReplayAsync(string reason, bool powerSourceChanged, bool appSideOnly)
	{
		MechrevoHw hw = _hw;
		if (hw == null || !hw.IsConnected)
		{
			return;
		}
		PerfModeDefinition target = null;
		int powerKey = PowerSourceKey();
		if (powerSourceChanged)
		{
			target = Find(PerfModeStore.ActiveFor(powerKey));
			// 软件自定义机型（无界 APU / 亿道 EWMI / 无界 16 Pro）：插拔电源不自动跳到「按电源来源记住的自定义档」，保持当前档
			if (_hw != null && (_hw.SmuCustomApu || _hw.IsEmdoorEwmiMachine || _hw.UsesWujie16ProWmi)
				&& (object)target != null && target.IsCustom
				&& !string.Equals(target.Id, ActiveModeId, StringComparison.Ordinal))
			{
				string customBackend = _hw.UsesWujie16ProWmi ? "无界 16 Pro"
					: (_hw.IsEmdoorEwmiMachine ? "亿道 EWMI" : "无界 APU");
				Logger.WriteLine("[perfmode] " + customBackend + "：电源变化 ⇒ 保持当前档，不自动跳自定义（" + target.Id + "）");
				target = null;
			}
		}
		if ((object)target == null)
		{
			target = (PerfModeStore.HasStoredActive ? Active : null);
		}
		bool onBattery = powerKey == 0;
		if (onBattery)
		{
			PerfModeKind? kind = target?.Kind;
			bool turboLike = false;
			if (kind.HasValue)
			{
				PerfModeKind valueOrDefault = kind.GetValueOrDefault();
				if ((uint)(valueOrDefault - 2) <= 1u)
				{
					turboLike = true;
				}
			}
			onBattery = turboLike || (powerSourceChanged && (object)target == null);
		}
		if (onBattery || target?.Kind == PerfModeKind.Silent)
		{
			if (PerfModeCapabilities.UsesTwoVisualModes(_hw))
				target = Find(PerfModeDefinition.BuiltInId(PerfModeKind.Balanced));
			else if (onBattery)
				target = Find(PerfModeDefinition.BuiltInId(PerfModeKind.Silent));
		}
		if ((object)target == null)
		{
			await ReconcileAsync(reason + " (no stored mode)").ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		IReadOnlyList<FirmwareSlotState> slots = PerfModeStore.LoadSlots(SlotCount);
		bool slotReady = target.Route != PerfModeRoute.FirmwareSlot || slots.Any((FirmwareSlotState s) => s.OwnerModeId == target.Id && s.Signature == target.Settings.FirmwareSignature());
		if (!appSideOnly && !target.IsCustom && SharedProfileFor(PerfModeMapping.ToServiceMode(target.Kind)) != null)
		{
			await ActivateAsync(target.Id, reason).ConfigureAwait(false);
			return;
		}
		if ((slotReady & appSideOnly) && string.Equals(target.Id, ActiveModeId, StringComparison.Ordinal))
		{
			await ApplyAppSideAsync(target, reason).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		bool firmwareOn = PerfModeResolver.IsFirmwareOn(target, slots, _hw.OperatingMode, _hw.CustomProfileIndex, MechrevoService.IsSilentTurboActive, _hw.Capabilities.SilentTurboAvailability == FeatureAvailability.Supported);
		if (!(slotReady & firmwareOn) || !string.Equals(target.Id, ActiveModeId, StringComparison.Ordinal))
		{
			await ActivateAsync(target.Id, reason).ConfigureAwait(continueOnCapturedContext: false);
		}
		else
		{
			await ApplyAppSideAsync(target, reason).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	private void StartGuard(string modeId)
	{
		int request = Interlocked.Increment(ref _guardSeq);
		if (Program.UiAuditMode)
		{
			return;
		}
		PerfModeDefinition perfModeDefinition = Find(modeId);
		if (perfModeDefinition == null)
		{
			return;
		}
		PerfModeSettings initialSettings = perfModeDefinition.IsCustom ? perfModeDefinition.Settings
			: SharedProfileFor(PerfModeMapping.ToServiceMode(perfModeDefinition.Kind))?.Settings ?? perfModeDefinition.Settings;
		if (!initialSettings.HasAppSideOverride && !initialSettings.FanBoost.HasValue)
		{
			return;
		}
		Task.Run(async () =>
		{
			_ = 1;
			try
			{
				int elapsed = 0;
				int[] guardCheckDelaysMs = GuardCheckDelaysMs;
				foreach (int at in guardCheckDelaysMs)
				{
					await Task.Delay(Math.Max(0, at - elapsed)).ConfigureAwait(continueOnCapturedContext: false);
					elapsed = at;
					await _gate.WaitAsync().ConfigureAwait(continueOnCapturedContext: false);
					try
					{
						if (request != Volatile.Read(in _guardSeq) || Volatile.Read(in _activating) > 0 || PendingModeId != null || !string.Equals(ActiveModeId, modeId, StringComparison.Ordinal))
						{
							break;
						}
						// (c)③：有下发在飞行中时不得并发重应用。
						if (ApplyInFlight)
						{
							Logger.WriteLine("PerfModes: guard 有下发在飞行中，本次不并发重应用");
							break;
						}
						PerfModeDefinition perfModeDefinition2 = Find(modeId);
						if ((object)perfModeDefinition2 == null)
						{
							break;
						}
						PerfModeSettings settings = perfModeDefinition2.IsCustom ? perfModeDefinition2.Settings
							: SharedProfileFor(PerfModeMapping.ToServiceMode(perfModeDefinition2.Kind))?.Settings ?? perfModeDefinition2.Settings;
						PerfModeSettings perfModeSettings = ProbeDrift(settings, out List<string> driftedKeys);
						// (c)②抑制自触发 —— 刚由本进程下发、且目标值一模一样的
						// app-side 设置，在宽限期（SelfIssueGraceMs）内不判"外部改变"：否则切档/应用后 1.5s 的那一拍
						// 几乎必然把"自己刚写下去的值"当成外部改变再写一遍（这正是日志里那句 re-applying 的来源之一）。
						List<string> selfIssued = new List<string>();
						foreach (string key in driftedKeys)
						{
							if (WasSelfIssuedRecently(key, DriftValue(key, perfModeSettings)))
							{
								selfIssued.Add(key);
							}
						}
						if (selfIssued.Count != 0)
						{
							perfModeSettings = ClearDrifted(perfModeSettings, selfIssued);
							Logger.WriteLine($"PerfModes: guard 漂移检查：漂移={driftedKeys.Count}，自触发跳过={selfIssued.Count}（{string.Join(", ", selfIssued)}，等回读），待重应用={driftedKeys.Count - selfIssued.Count}");
						}
						if (perfModeSettings.HasAppSideOverride || perfModeSettings.FanBoost.HasValue)
						{
							// (c)①：只重应用真正有差异（且不是自触发）的字段，日志里能直接看出是哪几个。
							string text = string.Join(", ", driftedKeys.Where((string k) => !selfIssued.Contains(k)));
							Logger.WriteLine("PerfModes: " + modeId + " app-side settings changed externally, re-applying（只重应用 " + (driftedKeys.Count - selfIssued.Count) + " 个字段: " + text + "）");
							IReadOnlyList<PerfApplyStep> steps = PerfModeApplyPlanner.Build(perfModeDefinition2 with
							{
								Settings = perfModeSettings
							}, new FirmwareSlotPlan(0, NeedsParameterWrite: false, "guard"), Capabilities(), includeSwitch: false, PerfModeRoute.FirmwareSlot);
							// (b)(c)：走统一入口 —— 记自触发值 + 登记懒验证（guard 只发 app-side，故不会清掉 GPU 超频的待办）。
							if ((await RunStepsAsync(modeId, steps).ConfigureAwait(continueOnCapturedContext: false)).AnyFailed)
							{
								break;
							}
						}
						else if (selfIssued.Count != 0)
						{
							Logger.WriteLine("PerfModes: guard 本次不重应用（漂移项全部是本进程刚下发的，等回读）");
						}
					}
					finally
					{
						_gate.Release();
					}
				}
			}
			catch (Exception ex)
			{
				Logger.WriteLine("PerfModes: guard failed: " + ex.Message);
			}
		});
	}

	/// <summary>
	/// (c)：app-side 设置的漂移检查（逐项独立判定，未漂移的项一律 null ⇒ 规划器不会为它生成步骤，
	/// 所以"只重应用有差异的字段"这条本来就在这里成立）。<paramref name="drifted" /> 把漂移的项名带出去，
	/// 供调用方做"自触发"排除与明确日志。
	/// </summary>
	private PerfModeSettings ProbeDrift(PerfModeSettings s, out List<string> drifted)
	{
		drifted = new List<string>();
		bool? fanBoost = s.FanBoost;
		int num5;
		if (fanBoost.HasValue)
		{
			bool valueOrDefault3 = fanBoost == true;
			MechrevoHw hw = _hw;
			if (hw != null && hw.IsConnected && hw.SupportsFanBoost)
			{
				num5 = ((_hw.FanBoost != valueOrDefault3) ? 1 : 0);
				goto IL_00f5;
			}
		}
		num5 = 0;
		goto IL_00f5;
		IL_00f5:
		bool flag5 = (byte)num5 != 0;
		if (flag5)
		{
			drifted.Add(SelfKeyFanBoost);
		}
		return new PerfModeSettings
		{
			FanBoost = flag5 ? s.FanBoost : null
		};
	}

	/// <summary>(c)：把漂移项的"目标值"取出来（与该档已保存值同源，用来判断这次漂移是不是程序自己刚写下去的那个值）。</summary>
	private static string DriftValue(string key, PerfModeSettings drifted)
	{
		return key switch
		{
			SelfKeyPowerOverlay => drifted.WindowsPowerMode?.ToString(CultureInfo.InvariantCulture) ?? "", 
			SelfKeyCpuBoost => drifted.CpuBoost?.ToString(CultureInfo.InvariantCulture) ?? "", 
			SelfKeyPowerPlan => drifted.PowerPlanGuid ?? "", 
			SelfKeyFanBoost => (drifted.FanBoost == true) ? "1" : "0", 
			_ => "", 
		};
	}

	/// <summary>(c)：把"自触发"的那几项从漂移集合里摘掉，剩下的才允许重应用。</summary>
	private static PerfModeSettings ClearDrifted(PerfModeSettings drifted, List<string> suppressed)
	{
		PerfModeSettings perfModeSettings = drifted;
		foreach (string item in suppressed)
		{
			perfModeSettings = item switch
			{
				SelfKeyPowerOverlay => perfModeSettings with
				{
					WindowsPowerMode = null
				}, 
				SelfKeyCpuBoost => perfModeSettings with
				{
					CpuBoost = null
				}, 
				SelfKeyPowerPlan => perfModeSettings with
				{
					PowerPlanGuid = null
				}, 
				SelfKeyFanBoost => perfModeSettings with
				{
					FanBoost = null
				}, 
				_ => perfModeSettings, 
			};
		}
		return perfModeSettings;
	}
}
