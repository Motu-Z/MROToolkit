using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MQTTnet;
using MQTTnet.Diagnostics.PacketInspection;
using MQTTnet.Formatter;
using MQTTnet.Protocol;
using MROToolkit.Gpu;
using MROToolkit.Gpu.NVidia;
using MROToolkit.Mode;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using MROToolkit.Helpers;

namespace MROToolkit.Hardware;

public class MechrevoHw : IDisposable
{
	private sealed record PendingModeSwitch(int ExpectedOperatingMode, int? ExpectedCustomProfile, long ExpiresAtTick);

	private static readonly bool IsElevatedProcess = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

	public const int GpuCoreOffsetUserLimit = 500;

	public const int TurboGpuCoreOffsetMhz = 105;

	public const int TurboGpuMemoryOffsetMhz = 250;

	private const int GcuFallbackCoreOffsetMinimum = 0;

	private const int GcuFallbackCoreOffsetMaximum = 250;

	private const int GcuFallbackMemoryOffsetMinimum = -1000;

	private const int GcuFallbackMemoryOffsetMaximum = 2000;

	// 于是写进去了也照样报失败/长期停在"已下发·暂时确认不了"。现在这一拍**不再阻塞**：
	// 写调用被接受就立刻返回，多拍重读由上层 PerfModeService 的懒验证（PerfLazyVerifier.ProbeDelaysMs，
	// 同一序列 300ms/2s/4s + 每次 GCU 状态刷新）在后台跑，读到一致再回读升级状态（见 PerfLazyVerifier）。

	private const int GpuOverclockReadbackRecheckMs = 300;

	private const string Host = "127.0.0.1";

	private const int Port = 13688;

	private const string User = "UWPClient_User_4";

	private const string Pwd = "UWPClient_Pwd888881772688_4";

	private const string User3 = "UWPClient_User_3";

	private const string Pwd3 = "UWPClient_Pwd888881772688_3";

	private const string User2 = "UWPClient_User_2";

	private const string Pwd2 = "UWPClient_Pwd888881772688_2";

	private string _clientId;

	private string _clientUser = User;

	private string _clientPwd = Pwd;

	private int _clientIdFallbackCount;

	// 只有连续失败的轮数到阈值（MqttSubscribeRetryPolicy.RoundsBeforeFallback）才回退一档；订阅成功即清零。
	private int _subscribeFailureRounds;

	// ConnectAsync 绝不重复 CONNECT（MQTTnet 对已连接的 client 再 ConnectAsync 会直接抛错，

	private int _subscribeRetryLoop;

	// 循环在跑时 CONNECT 归它独占：别的调用方（重连循环 / 诊断）在 ConnectAsync 里让位 —— 重连循环有自己的
	// 250ms→30s 节奏，两边同时插 CONNECT 只会把「判死→重建→再试 SUBSCRIBE」的 2s→30s 退避压成更密的拆连。
	private int _subscribeRetryReconnecting;

	// 一旦发现世代变了（有人重新 CONNECT）就立刻退出，绝不与 ConnectAsync 抢同一条连接。
	private int _connectEpoch;

	internal const string PrimaryClientId = "UWPClient_4";

	internal const string HelperClientId = "UWPClient_3";

	internal const string SecondaryClientId = "UWPClient_2";

	// 回退只能在白名单放行的 id 之间走，绝不能给 id 拼后缀（拼出来就是非白名单 id，会被直接拒）。
	private static readonly string[] ClientIdFallbackChain = new string[3] { PrimaryClientId, HelperClientId, SecondaryClientId };

	// 回退次数上限：UWPClient_4 -> UWPClient_3 -> UWPClient_2 最多两次，避免无限循环。
	private const int MaxClientIdFallbacks = 2;

	//   ① 会话已经稳定 ≥ ClientIdRecoverStableMs（5 分钟）⇒ 下次真要重连时把 clientId 恢复成**首选 _4**、
	//      回退计数清零（于是再降级又有一整套 MaxClientIdFallbacks 预算）；

	//   ③ 会话就绪时长不够 / 从没就绪过 ⇒ 保持当前 clientId（宁可不恢复，也不拿抖动换"可能更快"）。
	internal const int ClientIdRecoverStableMs = 300000;

	internal const int ClientIdRecoverCooldownMs = 600000;

	// （参数原样透传，连接行为逐字不变），额外留一份 IMqttChannelAdapter 用来补「连接四元组 + 收发字节」。
	private readonly MqttDiagAdapterFactory _diagAdapterFactory = new MqttDiagAdapterFactory();

	private readonly MqttPacketWatch _packetWatch = new MqttPacketWatch();

	private readonly MqttClientFactory _factory;

	private IMqttClient? _client;

	private readonly Func<string, object, Task>? _publishOverride;

	private readonly Func<IGpuOverclockControl?>? _gpuOverclockFactory;

	private readonly IGpuOverclockElevatedApplier? _elevatedGpuOverclockApplier;

	private readonly object _gpuOverclockLock = new object();

	private IGpuOverclockControl? _gpuOverclock;

	private bool? _directGpuOverclockEnabled;

	private int? _elevatedGpuCoreReadback;

	private int? _elevatedGpuMemoryReadback;

	private readonly bool _persistDirectGpuOverclock;

	private readonly Func<bool> _isProcessElevated;

	private volatile bool _disposed;

	private int _disposedFlag;

	private int _bootGcuQuickSwitchSyncRunning;

	private int _bootGcuQuickSwitchesApplied;

	// 后端选择：唯一真源是 MechrevoBackendOrder.Candidates（有序候选表），本处只存**结果**。

	private MechrevoBackendKind _activeBackend;
	private bool _nucLocalReady;
	private bool _xingyaoLocalReady;

	private bool _allowLegacyProbe;

	private bool _legacyProbed;

	//    每个都会多出一条 CS8632 警告（本文件已有 170+ 条同类）。运行时语义完全相同。
	private LegacyMifsWmi _legacyMifs;
	private Ip3Wmi _ip3Wmi;

	private BaolongdaBackend _baolongda;

	private volatile bool _baolongdaFanSeen;

	private int _bdFanFailLogged;

	private Timer _legacyTimer;

	private long _legacySnapshotVersion;

	private readonly object _legacyStateGate = new object();

	private readonly SemaphoreSlim _legacyRefreshGate = new SemaphoreSlim(1, 1);

	private int _reconnecting;

	private long _reconnectStartedTick;

	private int _connectionGeneration;

	// `订阅未就绪(连接仍在)` / `订阅未就绪且连接不可用` / `初始状态未就绪: …`。

	// 这些原因会被拼进"重连中/重连尝试"这类**正常路径**日志里，含关键字就会把 Errors 环形缓冲刷满。
	private string _reconnectReason = "(未标注)";

	// 「clientId 回退可恢复」（见 ClientIdRecoverStableMs）的稳定性判据：会话撑够了才敢回首选 id。
	private long _sessionReadySinceTick;

	private long _lastClientIdRecoverTick;

	private readonly MqttReconnectCoordinator _reconnect = new MqttReconnectCoordinator();

	private volatile bool _subscriptionsReady;

	private long _sessionReadyTick;

	private int _quickDropStreak;

	private long _lastTelemetryTick;

	private readonly SemaphoreSlim _connectLock = new SemaphoreSlim(1, 1);

	private readonly SemaphoreSlim _controlLock = new SemaphoreSlim(1, 1);

	private PendingModeSwitch? _pendingModeSwitch;

	private long _settingStatusVersion;

	private long _colorCalibrationStatusVersion;

	private long _gpuModeStatusVersion;

	private long _gpuSwitchResultVersion;

	private long _fanStatusVersion;

	internal int GcuConnectionEpoch => Volatile.Read(ref _connectEpoch);

	internal sealed record TurboSubModeReport(bool Silent, int ConnectionEpoch);

	private TurboSubModeReport? _turboSubModeReport;

	internal TurboSubModeReport? ReportedTurboSubMode
	{
		get
		{
			TurboSubModeReport? report = Volatile.Read(ref _turboSubModeReport);
			return report?.ConnectionEpoch == Volatile.Read(ref _connectEpoch) ? report : null;
		}
	}

	private int _gcuReportedPl1 = -1;

	private int _gcuReportedPl2 = -1;

	private long _customProfileStatusVersion;

	private long _fanTableVersion;

	private long _keyboardStatusVersion;

	private long _lcStatusVersion;

	private long _lcStatusReceivedAt;

	private long _cpuInfoReceivedAt;

	private long _gpuInfoReceivedAt;

	private long _fanInfoReceivedAt;

	private int _lcConsecutiveMeterFaults;

	internal const int ModeSwitchPendingWindowMs = 8000;

	private readonly Dictionary<string, int> _displayColorParameters = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

	internal static readonly string[] DisplayColorParameterFields = new string[17]
	{
		"GamingBrightness", "GamingRed", "GamingGreen", "GamingBlue", "GamingColorTemp", "GamingContrast", "VideoBrightness", "VideoColorTemp", "ReadBrightness", "ReadBlue",
		"ReadColorTemp", "CutomizedBrightness", "CutomizedRed", "CutomizedGreen", "CutomizedBlue", "CutomizedColorTemp", "CutomizedContrast"
	};

	public const int FanSwitchSpeedStepMs = 100;

	internal const int CustomModeFanTableWaitMs = 4000;

	private static readonly string[] DgpuDirectStatusTokens = new string[8] { "DIRECT_CONNECT_TOGGLE_ON", "DIRECT_CONNECT_TOGGLE_IGPU", "DIRECT_CONNECT_TOGGLE_OFF", "DIRECT_CONNECT_ON", "DIRECT_CONNECTION_ON", "DIRECT_CONNECT_IGPU", "DIRECT_CONNECT_OFF", "DIRECT_CONNECTION_OFF" };

	private static readonly string[] IgpuOnlyStatusTokens = new string[6] { "IGPU_ONLY_CONNECT_RB_ON", "IGPU_ONLY_ON", "IGPU_ONLY_CONNECT_RB_AUTO", "IGPU_ONLY_AUTO", "IGPU_ONLY_CONNECT_RB_OFF", "IGPU_ONLY_OFF" };

	private string[] _lcDeviceMacs = Array.Empty<string>();

	private int[] _hzList = Array.Empty<int>();

	// 用独立锁串行化，避免两次校正互相踩。
	private readonly object _hzCorrectionLock = new object();

	private string _hzScreenDiagKey = "";

	private int _pl4Raw = -1;

	private int _pl4RawMinimum = -1;

	private int _pl4RawMaximum = -1;

	private readonly byte[][] _defaultCpuDuty = new byte[3][];

	private readonly byte[][] _defaultGpuDuty = new byte[3][];

	private readonly byte[][] _defaultCpuUpT = new byte[3][];

	private readonly byte[][] _defaultGpuUpT = new byte[3][];

	private string _lastCurveHash = "";

	internal static readonly string[] SubscribedTopicFilters = new string[14]
	{
		"System/#", "Fan/#", "Setting/#", "Settings/#", "Customize/#", "GPUDevice/#", "BT_LC/#", "Keyboard/#", "HidLightbar/#", "HidLightbar_Logo/#", "HidLightbar_Hinge/#", "HidLightbar_Sync/#",
		"LCHWOC/#", "Display/#"
	};

	internal static readonly string[] StatusLogKeys = new string[10] { "lc-status", "kb-status", "hwoc-status", "fan-table", "display-color", "resolved-caps", "lb-status-HidLightbar/Status", "lb-status-HidLightbar_Logo/Status", "lb-status-HidLightbar_Hinge/Status", "lb-status-HidLightbar_Sync/Status" };

	internal static readonly TimeSpan PublishTimeout = TimeSpan.FromSeconds(5L);

	internal const int LegacyRefreshIntervalMs = 3000;

	public static readonly TimeSpan FanInfoMaximumAge = TimeSpan.FromSeconds(6L);

	private int _turboFanRepair;

	internal static readonly TimeSpan DisposeDrainTimeout = TimeSpan.FromSeconds(2L);

	// 可覆盖，夹在 5~300 秒）。**机制依据**（不是猜）：
	//   ① MQTTnet 的 keepalive 看门狗按「1.5 × keepalive」判死 —— 本文件订阅重试循环的既有注释就是这么记的；

	//      于是「CONNACK 成功 → 还没等到 SUBACK → 判死 → 断开 → 重连」被压成 ~4.5~8s 一轮，

	//    看门狗在判死前会按 keepalive 周期发 PINGREQ（MQTT 保活语义），30s 周期给桥留出回 PINGRESP 的时间。

	//    这一条不影响 45s 遥测过期那条路径（Program.cs 的 TelemetryStaleAfter 只补发全量请求、不拆连）。

	//    而 4.5s 那个窗口对仍在预热的桥来说太短 —— 放宽周期即可，不需要动判死逻辑本身。
	internal static readonly TimeSpan KeepAlivePeriod = TimeSpan.FromSeconds(30L);

	private static TimeSpan ResolveKeepAlivePeriod()
	{
		try
		{
			int seconds = AppConfig.Get("mqtt_keepalive_seconds", (int)KeepAlivePeriod.TotalSeconds);
			return TimeSpan.FromSeconds(Math.Clamp(seconds, 5, 300));
		}
		catch
		{
			return KeepAlivePeriod;
		}
	}

	internal string ClientId => _clientId;

	public int CpuTemp { get; private set; }

	public int GpuTemp { get; private set; }

	public int CpuUsage { get; private set; }

	public int GpuUsage { get; private set; }

	public int CpuFrequency { get; private set; }

	public int GpuCoreFreq { get; private set; }

	public int VramUsedMb { get; private set; }

	public int RamUsage { get; private set; }

	public double RamUsedGb { get; private set; }

	public int CpuFanRpm { get; private set; }

	public int GpuFanRpm { get; private set; }

	public int CpuFanDuty { get; private set; }

	public bool FanZeroIsMeaningful => !UsesBaolongda || _baolongdaFanSeen;

	public bool MidFanSeen => false;

	public int BatteryCycleCount { get; private set; } = -1;

	public bool BatteryAbnormal { get; private set; }

	public string BatteryCapacityText { get; private set; } = "";

	public string NetworkDownload { get; private set; } = "";

	public string NetworkUpload { get; private set; } = "";

	public bool NetworkInfoSeen { get; private set; }

	public bool HardwareInfoSeen { get; private set; }

	public string EcFirmwareVersion { get; private set; } = "";

	public bool FanErrorSeen { get; private set; }

	public bool FanError { get; private set; }

	public int GpuFanDuty { get; private set; }

	public int BatteryPercent { get; private set; }

	public bool IsAC { get; private set; }

	public bool FanBoost { get; private set; }

	public ConcurrentDictionary<string, bool> QuickSwitches { get; } = new ConcurrentDictionary<string, bool>();

	public bool UsbCharger { get; private set; }

	public int DeepSleepTime { get; private set; }

	/// <summary>GCU Setting/Status 的 CloseTimer，单位为秒。保留旧属性名以兼容已有调用。</summary>
	public int CloseTimerMinutes { get; private set; } = -1;

	// （ProfileAvailable=false ⇒ 一大批行被判"不支持"并永久隐藏）。现在支持**预热完成后整体重读一次**
	// （见 ReloadCapabilities）：调用点唯一（SettingsForm 的 GCU 预热软重载），其余读法/语义一字未变。

	private volatile MechrevoDeviceCapabilities _capabilities;

	// ProjectId="MICommonInterface" 的最小能力集（见 ApplyLegacyBackendAsync）。

	public MechrevoDeviceCapabilities Capabilities { get; private set; }

	internal MechrevoBackendKind ActiveBackend => _activeBackend;

	/// <summary>
	/// 后端候选表里「GCU」那一项的哨兵对象：GCU 后端**没有独立连接对象**（它就是本对象自己的 MQTT 客户端），
	/// 所以候选表里用一个非 null 单例表示「轮到 GCU 了 ⇒ 即选中它」。
	/// </summary>
	internal static readonly object GcuBackendMarker = new object();

	internal static bool IsGcuServiceInstalled
	{
		get
		{
			try
			{
				foreach (string name in new string[2] { "GCUBridge", "GCUService" })
				{
					using Microsoft.Win32.RegistryKey registryKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey("SYSTEM\\CurrentControlSet\\Services\\" + name);
					if (registryKey != null)
					{
						return true;
					}
				}
			}
			catch (Exception ex)
			{
				Logger.WriteLine("IsGcuServiceInstalled: 读服务注册表失败（改看 ItemSupport 快照）: " + ex.Message);
			}
			try
			{
				return MechrevoDeviceCapabilities.HasItemSupportContent();
			}
			catch (Exception ex2)
			{
				Logger.WriteLine("IsGcuServiceInstalled: 读 ItemSupport 失败（按未装 GCU 处理）: " + ex2.Message);
				return false;
			}
		}
	}

	public bool ReloadCapabilities()
	{
		long revisionBefore = MechrevoDeviceCapabilities.SnapshotRevision;
		MechrevoDeviceCapabilities fresh = MechrevoDeviceCapabilities.Refresh();
		bool replaced = !ReferenceEquals(fresh, _capabilities);
		_capabilities = fresh;
		return replaced || MechrevoDeviceCapabilities.SnapshotRevision != revisionBefore;
	}

	public bool FanStatusSeen { get; private set; }

	public bool FanCurveSeen { get; private set; }

	public bool SettingStatusSeen { get; private set; }

	public bool GpuDeviceStatusSeen { get; private set; }

	public bool DeviceSwitchStatusSeen { get; private set; }

	public bool LchwocStatusSeen { get; private set; }

	public bool KeyboardStatusSeen { get; private set; }

	public bool LightbarStatusSeen { get; private set; }

	public bool LogoLightStatusSeen { get; private set; }

	public bool? LightbarLogoSupport { get; private set; }

	public bool? LightbarBaseSupport { get; private set; }

	public bool? LightbarNewLogoSupport { get; private set; }

	public bool? LightbarMbLogoSupport { get; private set; }

	public bool HingeLightStatusSeen { get; private set; }

	public string HingeStatusType { get; private set; } = "";

	public bool SyncLightStatusSeen { get; private set; }

	public string SyncStatusType { get; private set; } = "";

	public string LightbarStatusType { get; private set; } = "";

	private readonly ConcurrentDictionary<string, string> _lightbarStatusFingerprint = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

	public bool LightbarStatusFingerprintSeen(string topic)
	{
		return _lightbarStatusFingerprint.ContainsKey(topic);
	}

	/// <summary>取该灯条 Status 主题最近一次的字段指纹；从未收到过返回 null。</summary>
	public string? LightbarStatusFingerprint(string topic)
	{
		return _lightbarStatusFingerprint.TryGetValue(topic, out string? value) ? value : null;
	}

	private int _lightbarStatusDivergedEver;

	public bool LightbarStatusDivergedEver => Volatile.Read(ref _lightbarStatusDivergedEver) != 0;

	private void NoteLightbarStatusDivergence(string topic)
	{
		string other = string.Equals(topic, "HidLightbar_Logo/Status", StringComparison.OrdinalIgnoreCase) ? "HidLightbar/Status" : "HidLightbar_Logo/Status";
		string? mine = LightbarStatusFingerprint(topic);
		string? theirs = LightbarStatusFingerprint(other);
		if (mine == null || theirs == null || string.Equals(mine, theirs, StringComparison.Ordinal))
		{
			return;
		}
		if (Interlocked.Exchange(ref _lightbarStatusDivergedEver, 1) == 0)
		{
			Logger.WriteInfo($"[lightmerge] 灯带/Logo 两主题指纹出现过分歧（{topic} vs {other}）=> 记为「独立设备」证据，额外汇不再自动合并");
		}
	}

	/// <summary>把最近一次报文的关键字段拼成指纹（缺失字段取 "-"，与 LB 日志同一判据）。</summary>
	private static string LightbarFingerprint(JObject o)
	{
		return "type=" + LightbarRawField(o, "type")
			+ "|powerStatus=" + LightbarRawField(o, "powerStatus")
			+ "|power=" + LightbarRawField(o, "power")
			+ "|light=" + LightbarRawField(o, "light")
			+ "|brightNess=" + LightbarRawField(o, "brightNess");
	}

	public string? BiosProjectId { get; private set; }

	public bool? LightbarHingeSupport { get; private set; }

	public string DisplayColorMode { get; private set; } = "";

	public bool? DisplayFeatureOn { get; private set; }

	public bool? DisplayEffectOn { get; private set; }

	public string DisplayEffectMode { get; private set; } = "";

	public Dictionary<string, DisplayEffectProfile> DisplayEffectProfiles { get; } = new(StringComparer.OrdinalIgnoreCase);

	public string NvControlPanelPreference { get; private set; } = "";

	public IReadOnlyDictionary<string, int> DisplayColorParameters => _displayColorParameters;

	public bool LcStatusSeen { get; private set; }

	public bool ScreenBrightnessSeen { get; private set; }

	public bool TouchpadSeen { get; private set; }

	public bool WifiSeen { get; private set; }

	public bool BluetoothSeen { get; private set; }

	public bool WebcamSeen { get; private set; }

	public bool UsbChargerSeen { get; private set; }

	public bool FanBoostSeen { get; private set; }

	public bool DeepSleepSeen { get; private set; }

	public bool CopilotSeen { get; private set; }

	public bool AcRecoverySeen { get; private set; }

	public bool HighPerformanceSeen { get; private set; }

	public bool WinKeySeen { get; private set; }

	public bool FnKeySeen { get; private set; }

	public bool OsdSeen { get; private set; }

	public bool NumpadSeen { get; private set; }

	public bool TouchpadToggleSeen { get; private set; }

	public bool SingleColorKbSeen { get; private set; }

	public bool UniOmniSeen { get; private set; }

	public bool PowerLightSeen { get; private set; }

	public int PowerLightBrightness { get; private set; } = -1;

	public bool GameWhitelistSeen { get; private set; }

	public bool BatteryLogoSeen { get; private set; }

	public bool CpuAdvancedPerformanceSeen { get; private set; }

	public bool? OverclockMenuSupport { get; private set; }

	public bool? WhisperModeSupport { get; private set; }

	public bool WhisperMode { get; private set; }

	public bool WhisperModeSeen { get; private set; }

	public int WhisperModeLevel { get; private set; } = -1;

	public bool FanRespectiveSeen { get; private set; }

	public bool ColorCalibrationSeen { get; private set; }

	public bool ColorCalibrationSwitchSeen { get; private set; }

	public bool ColorCalibrationModeSeen { get; private set; }

	public bool TccStatusSeen { get; private set; }

	public bool? DgpuDirectStatusSupport { get; private set; }

	internal string? GcuDgpuDirectSupportRaw { get; private set; }

	public bool? IgpuOnlyStatusSupport { get; private set; }

	public bool? IgpuSwitchBlocked { get; private set; }

	internal void SetAcpiIgpuOnlyState(bool on) => _igpuOnlySaveMode = on ? 0 : 1;

	private int _igpuOnlySaveMode = 1;
	public int IgpuOnlySaveMode
	{
		get
		{
			// EC 模式没有 GCU 状态包：直接读 ACPI 热切状态位。
			if (!IsGcuConnected && AcpiGpuHotSwitch.IsSupported
				&& AcpiGpuHotSwitch.TryGetState(out bool acpiActive, out _))
			{
				return acpiActive ? 0 : 1;
			}
			return _igpuOnlySaveMode;
		}
		private set => _igpuOnlySaveMode = value;
	}

	public bool? LchwocSupportReported { get; private set; }

	public int GpuSwitchResult { get; private set; } = -1;

	public bool GpuSwitchResultReported { get; private set; }

	public long GpuSwitchResultVersion => Interlocked.Read(in _gpuSwitchResultVersion);

	internal int ConnectionGeneration => Volatile.Read(in _connectionGeneration);

	internal bool IsReconnecting => Volatile.Read(in _reconnecting) != 0;

	internal long ReconnectAgeMs
	{
		get
		{
			long num = Volatile.Read(in _reconnectStartedTick);
			if (num == 0L)
			{
				return 0L;
			}
			return Environment.TickCount64 - num;
		}
	}

	public bool SupportsDgpuDirect => DgpuDirectStatusSupport
		?? (Capabilities.DgpuDirect || (!IsGcuConnected && UefiGpuMux.HasMuxVariable));

	public bool SupportsIgpuOnly => Capabilities.IgpuOnly;

	public bool HasReliableIgpuOnlyCapability => SupportsIgpuOnly && DgpuGeneration != DgpuGenerationKind.Gen40;

	public bool IgpuOnlyUiIsGuess
	{
		get
		{
			if (DgpuGeneration == DgpuGenerationKind.Gen30 || IgpuOnlyHardwareVerdict.HasValue)
			{
				return false;
			}
			if (!IgpuOnlyAttempt.AnswerIsUncertain || IgpuOnlyAttempt.HasVerdict)
			{
				return false;
			}

			return CanOfferIgpuOnly;
		}
	}

	public bool SupportsGpuHotSwap => Capabilities.GpuHotSwap
		|| (DgpuGeneration == DgpuGenerationKind.Gen50 && IgpuOnlyStatusSupport == true)
		|| AcpiGpuHotSwitch.CanUseLocalSilence;

	private bool ThreeModeCapability => SupportsIgpuOnly;

	public DgpuGenerationKind DgpuGeneration => GpuGenerationProvider.Current().Generation;

	private bool? _dgpuEverPresent;

	public bool DgpuEverPresent
	{
		get
		{
			if (_dgpuEverPresent.HasValue)
			{
				return _dgpuEverPresent.Value;
			}
			bool present;
			if (DgpuGeneration != DgpuGenerationKind.NoDgpu)
			{
				present = true;
				if (MROToolkit.AppConfig.Get("dgpu_ever_present", 0) == 0)
				{
					MROToolkit.AppConfig.Set("dgpu_ever_present", 1);
					Logger.WriteLine("[gpu] 首次识别到独立显卡 ⇒ 记为有独显机型（核显模式下也不再当作核显本）");
				}
			}
			else
			{
				present = MROToolkit.AppConfig.Get("dgpu_ever_present", 0) != 0;
			}
			_dgpuEverPresent = present;
			return present;
		}
	}

	public bool? IgpuOnlyHardwareVerdict
	{
		get
		{
			if (!Capabilities.ProfileAvailable)
			{
				return null;
			}
			return SupportsIgpuOnly;
		}
	}

	public bool CanOfferIgpuOnly
	{
		get
		{

			// 但是希望后续还是可以手动开如果判断出错的话」。逐层语义：

			//   L3 auto：硬件权威 IgpuOnlyHardwareVerdict —— true ⇒ 显示（含 40 系）；
			//      false ⇒ **直接隐藏**（不再落到 L5 的 ask 兜底，否则"支持切换 && 支持独显直连"
			//      会把能力位明确说不支持的机器又放行 —— 极光Pro 那类"该隐藏却仍显示"）
			//   L4 auto 且读不到硬件结论（null）：D-1「试过就记住」

			if (CpuVendor.LacksIgpuSilicon)
			{
				Logger.WriteLineIfChanged("igpu-no-silicon", "IgpuOnly hard-disabled: CPU has no physical iGPU silicon (7435H/7235H/Core-F)");
				return false;
			}
			if (DgpuGeneration == DgpuGenerationKind.Gen30)
			{
				return false;
			}

			string igpuOnlyUi = IgpuOnlyUiMode.Current();
			if (string.Equals(igpuOnlyUi, IgpuOnlyUiMode.Hide, StringComparison.OrdinalIgnoreCase))
			{

				return false;
			}
			if (string.Equals(igpuOnlyUi, IgpuOnlyUiMode.Show, StringComparison.OrdinalIgnoreCase))
			{

				// 避免在无独显机型上凭一个回答造出显卡面板/托盘项。
				return DgpuGeneration != DgpuGenerationKind.NoDgpu;
			}

			// 这个结论压过能力位和"有没有独显"的推断（dGPU 会被停用或摘出设备树，注册表残留还会凭空造出一张卡）。
			if (UefiGpuMux.HasMuxVariable)
			{
				Logger.WriteLineIfChanged("igpu-mux-nvram", "IgpuOnly offered: firmware exposes display-mode NVRAM (NVRAM outranks dGPU presence)");
				return IsGpuActionAllowedByGeneration("DGPU_DIRECT_CONNECT_TOGGLE_IGPU");
			}
			if (UefiGpuMux.IsLegacyOrUnknownMux)
			{
				Logger.WriteLineIfChanged("igpu-mux-legacy", "IgpuOnly hidden by default: no modern OemDisplayMode NVRAM (Legacy Dual-Mode / unknown chassis)");
				return false;
			}

			if (CpuVendor.AmdDefaultsTwoGpuModes && DgpuGeneration != DgpuGenerationKind.Gen50)
			{
				Logger.WriteLineIfChanged("igpu-two-mode-default", "IgpuOnly hidden by default: AMD 6000/7x3x/7x4x family defaults to hybrid + dGPU only; user can force-show via igpu_only_ui=show");
				return false;
			}

			// L3：auto —— 硬件能力位一票定音。
			bool? hardwareVerdict = IgpuOnlyHardwareVerdict;
			if (hardwareVerdict == true)
			{

				// IGPU_ONLY_CONNECT_RB_* 属【核显省电】（另一功能，见 §9.6 / SettingsForm._igpuSavingRow）。

				// 且该动作在 50 系动作表内 ⇒ 恒为 true），只是 40 系现在也走这里。
				return IsGpuActionAllowedByGeneration("DGPU_DIRECT_CONNECT_TOGGLE_IGPU");
			}
			if (hardwareVerdict == false)
			{
				// 能力位明确说不支持 ⇒ 隐藏（不再走 ask 兜底）。
				return false;
			}

			// 时才轮到这条自动结论 —— 一旦他真点过一次核显模式，就以那次重启后的**实际显示路由**为准：
			//   切成功 -> 一直显示；没切成功 -> 不再显示（他仍可在设置里选「强制显示」，那是明确表态）。

			// 不变式：MarkAttempt() 只在 IgpuOnlyUiIsGuess=true（即硬件结论未知 + AnswerIsUncertain）时记录，
			// 而选三态/引导作答都会把 igpu_only_answer 写成 yes/no——所以走到这里时二者不会冲突。
			if (IgpuOnlyAttempt.AnswerIsUncertain && IgpuOnlyAttempt.HasVerdict)
			{
				return IgpuOnlyAttempt.TrySucceeded && DgpuGeneration != DgpuGenerationKind.NoDgpu;
			}

			// iGPUModeOnlySupport 缺失），但确实支持三模 —— 发 IGPU_ONLY_CONNECT_RB_ON 后
			// NVRAM @0x62=2 且 NVIDIA 被屏蔽。
			// 因此按「支持切换 && 支持独显直连」判定（与 0.289.1.0 的修法一致）。

			return CanOfferGpuModeSwitch && SupportsDgpuDirect;
		}
	}

	public bool CanOfferGpuModeSwitch
	{
		get
		{
			if (CpuVendor.LacksIgpuSilicon)
			{
				Logger.WriteLineIfChanged("gpu-switch-no-silicon", "GPU mode switch hidden: CPU has no physical iGPU silicon (7435H/7235H/Core-F)");
				return false;
			}
			bool flag = CanOfferGpuModeSwitchCore(DgpuDirectStatusSupport, SupportsDgpuDirect, SupportsIgpuOnly, DgpuGeneration, ThreeModeCapability);
			if (!flag && DgpuDirectStatusSupport == false)
			{

				// WriteLineIfChanged 保证同一取值只写一次，不会刷屏。
				Logger.WriteLineIfChanged("gpu-row-gcu-gate", $"GPU row hidden: GCU reports DGpuDirect unsupported ({GcuDgpuDirectSupportRaw ?? "false"}) generation={DgpuGeneration}");
			}
			return flag;
		}
	}

	public bool GpuRowHiddenByGcuReports => DgpuDirectStatusSupport == false;

	internal static bool CanOfferGpuModeSwitchCore(bool? gcuDgpuDirectSupport, bool supportsDgpuDirect, bool supportsIgpuOnly, DgpuGenerationKind generation, bool threeModeCapability)
	{

		// 拿不准的取值（null）一律视为"未表态"，走下面的既有判据（静态能力位 / 代际动作矩阵）。
		if (gcuDgpuDirectSupport == false)
		{
			return false;
		}

		// 就有已验证的直连动作可做 —— 30 系已确认的动作词汇只有

		// 不允许仅凭 SupportsIgpuOnly 放开整行（IGPU_ONLY_* 在 30 系是 ProvenAbsent）。
		// 「核显模式」这一个档位的屏蔽仍由 CanOfferIgpuOnly 里的 Gen30 恒隐藏独立负责，本属性不再代管它。
		if (!supportsDgpuDirect && !supportsIgpuOnly)
		{
			return false;
		}
		if (generation == DgpuGenerationKind.Gen30 && !supportsDgpuDirect)
		{
			return false;
		}
		if (!DisplayRoutePolicy.AllowsAction(generation, "DGPU_DIRECT_CONNECT_TOGGLE_ON", threeModeCapability) && !DisplayRoutePolicy.AllowsAction(generation, "DGPU_DIRECT_CONNECT_TOGGLE_OFF", threeModeCapability))
		{
			return DisplayRoutePolicy.AllowsAction(generation, "DGPU_DIRECT_CONNECT_RESTART", threeModeCapability);
		}
		return true;
	}

	public GpuRowLayout GpuRowLayout => GpuRowLayouts.Resolve(false, CanOfferGpuModeSwitch, CanOfferIgpuOnly);

	public bool SupportsKeyboard
	{
		get
		{
			if (IsIp3Mold) return Ip3BacklightAvailable;

			// NUC/UMI 30 系键盘是 HID 单键 RGB；GCU 不回报 KeyboardType，按 HID 能力补入口。
			if (IsNucUmiFamily)
			{
				return true;
			}
			if (!Capabilities.Keyboard)
			{
				return KeyboardStatusSeen;
			}
			return true;
		}
	}

	public bool SupportsLightbar
	{
		get
		{
			return Capabilities.Lightbar || Capabilities.RgbLightbar || LightbarStatusSeen || IsNucUmiFamily;
		}
	}

	public bool SupportsLogoLight
{
    get
    {
        // GCU 的 MBlogoSupport 也是实体 logo 灯证据；耀世等机型只回这个字段，不一定有 Logo/Status。

        // 声明放行只在确实跑 EC 模式时生效：否则声明 ec 但后端给不出 EC 通道，会变成点了没反应的假开关。
        bool ecDeclared = GcuEcExperimental.Enabled
            && string.Equals(DeclarationRuntime.ChannelOf("logoLight"), "ec", StringComparison.Ordinal)
            && EcLogoCapability.Supported;
        return Capabilities.LogoLight || LogoLightStatusSeen || LightbarMbLogoSupport == true
            || IteLightingLocal.LogoChannelOverride == 2
            || ecDeclared;
    }
}

/// <summary>EC 本地的 USB Logo 证据（只读已缓存结果，不触发 HID 枚举；null=尚未采集）。</summary>
internal bool? EcLogoEvidence =>
    IteLightingLocal.TryGetUsbLogoCached(out bool value) ? value : (bool?)null;

    private static bool? _mbaLogoSupport;

    /// <summary>A 面 EC 控制的 Logo（与灯带同一路）能力：只读注册表一次，读不到为 null。</summary>
    internal bool? MbaLogoSupport
    {
        get
        {
            if (_mbaLogoSupport.HasValue)
            {
                return _mbaLogoSupport;
            }
            try
            {
                using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.LocalMachine
                    .OpenSubKey(@"SOFTWARE\OEM\GamingCenter2\Support");
                if (key?.GetValue("MBALogo") is int value)
                {
                    _mbaLogoSupport = value == 1;
                }
            }
            catch
            {
            }
            return _mbaLogoSupport;
        }
    }

/// <summary>ITE 7001 的能力字节（灯带 / 铰链 / Logo 三路）；无该设备时 null。</summary>
internal IteLightingCapability? IteCapability => IteCapabilityProbe.Get(BiosProjectId);

/// <summary>铰链灯：灯条为 Lighbar4 代际 + BIOS 属 IDA/IDB/IDX/IDZ + GCU 上报 HingeSupport。</summary>
public bool SupportsHingeLight => IsLighbar4Lightbar && IsZoneProbedBios && LightbarHingeSupport == true;

/// <summary>同步灯带：灯条为 Lighbar4 代际 + BIOS 为 IDZ + GCU 上报 SyncStatusType。</summary>
public bool SupportsSyncLight => IsLighbar4Lightbar && string.Equals(BiosProjectId, "IDZ", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(SyncStatusType);

private bool IsLighbar4Lightbar => !string.IsNullOrWhiteSpace(LightbarStatusType) && LightbarStatusType.Trim().EndsWith("MEZone_Lighbar4", StringComparison.OrdinalIgnoreCase);

	private bool IsZoneProbedBios
	{
		get
		{
			string? b = BiosProjectId?.Trim();
			return string.Equals(b, "IDA", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(b, "IDB", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(b, "IDX", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(b, "IDY", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(b, "IDZ", StringComparison.OrdinalIgnoreCase);
		}
	}

	public bool SupportsLiquidCooling
	{
		get
		{
			if (!Capabilities.LiquidCooling)
			{
				return LcStatusSeen;
			}
			return true;
		}
	}

	public bool SupportsDisplayRefresh
	{
		get
		{
			if (Capabilities.DisplayRefresh)
			{
				return true;
			}
			if (GpuDeviceStatusSeen && HzList.Count > 0)
			{
				return true;
			}

			return MROToolkit.Display.ScreenNative.GetAvailableRefreshRates(null, allowCurrentDeviceFallback: true).Count > 0;
		}
	}

	public bool SupportsColorCalibration
	{
		get
		{
			if (!Capabilities.ColorCalibration)
			{
				return ColorCalibrationSeen;
			}
			return true;
		}
	}

	public bool SupportsLocalDimming
	{
		get
		{
			// 门控优先：六个后端都已声明这一项（宝龙达/无界/星耀/MIFS 明确不支持），
			// 有声明就按声明；只有该后端尚未给结论（Unknown）才回退下面的旧判据。
			return MROToolkit.Hardware.Architecture.FeatureGate.ResolveSupportOrLegacy(
				MROToolkit.Hardware.Architecture.FeatureId.LocalDimming, this, ResolveLocalDimmingLegacy());
		}
	}

	/// <summary>MiniLED 分区控光的旧判据（后端未声明时用）：EC 本地通道 &gt; GCU 实时上报 &gt; 注册表静态位。</summary>
	private bool ResolveLocalDimmingLegacy()
	{
			if (GcuEcMode.IsEcMode && !IsGcuConnected)
			{
				return AcpiDisplaySwitch.QueryLocalDimmingSupport();
			}
			bool registryFallback = Capabilities.LocalDimming;
			bool resolved;
			string source;
			if (LocalDimmingSupport == true)
			{
				resolved = true;
				source = "gcu";
			}
			else if (registryFallback)
			{
				resolved = true;
				source = "registry";
			}
			else
			{
				resolved = false;
				source = "none";
			}
			LocalDimmingEvidence = $"MiniledOffered={resolved} source={source} flag22={resolved} gcuReported={LocalDimmingSupport.HasValue} gcu={TriState(LocalDimmingSupport)} registry={registryFallback} seen={LocalDimmingSeen}";
			return resolved;
	}

	public string LocalDimmingEvidence { get; private set; } = "";

	private static string TriState(bool? value)
	{
		if (value == true)
		{
			return "true";
		}
		if (value == false)
		{
			return "false";
		}
		return "unset";
	}

	public bool SupportsLcdOverdrive
	{
		get
		{
			// 门控优先（同分区背光）：有后端声明就按声明，未声明才回退旧判据。
			return MROToolkit.Hardware.Architecture.FeatureGate.ResolveSupportOrLegacy(
				MROToolkit.Hardware.Architecture.FeatureId.LcdOverdrive, this, ResolveLcdOverdriveLegacy());
		}
	}

	/// <summary>LCD Overdrive 的旧判据（后端未声明时用）：EC 本地通道 &gt; GCU 上报 &gt; 能力位/状态上报。</summary>
	private bool ResolveLcdOverdriveLegacy()
	{
			if (GcuEcMode.IsEcMode && !IsGcuConnected)
			{
				return AcpiDisplaySwitch.QueryLcdOverdriveSupport();
			}
			if (LcdOverdriveSupport != false)
			{
				if (!Capabilities.LcdOverdrive)
				{
					return LcdOverdriveSeen;
				}
				return true;
			}
			return false;
	}

	public bool SupportsFanBoost
	{
		get
		{
			if (IsIp3Mold)
				return Ip3FanControlAvailable;
			if (!Capabilities.FanBoost)
			{
				return FanBoostSeen;
			}
			return true;
		}
	}

	public bool SupportsFanRespective => FanRespectiveSeen;

	public bool Pl1Adjustable => IsAdjustable(Pl1Minimum, Pl1Maximum);

	public bool Pl2Adjustable => IsAdjustable(Pl2Minimum, Pl2Maximum);

	public bool Pl4Adjustable => IsAdjustable(Pl4Minimum, Pl4Maximum);

	public bool SupportsFanSwitchSpeed => FanSwitchSpeedSeen;

	public int FanSwitchSpeedMinimum { get; private set; } = 100;

	public int FanSwitchSpeedMaximum { get; private set; } = 12700;

	public bool TccAdjustable
	{
		get
		{
			if (TccStatusSeen)
			{
				return IsAdjustable(TccMinimum, TccMaximum);
			}

			// GCU 本身支持 TCC（写 EC 0x786），这里按“支持”处理，范围由界面兜底。
			return IsGcuConnected && !UsesAmdPowerFields;
		}
	}

	public bool GpuTgpAdjustable => IsAdjustable(GpuTgpMinimum, GpuTgpMaximum);

	public bool GpuDynamicBoostAdjustable => IsAdjustable(GpuDbMinimum, GpuDbMaximum);

	public bool DirectGpuOverclockAvailable
	{
		get
		{
			lock (_gpuOverclockLock)
			{
				return _gpuOverclock?.IsAvailable ?? false;
			}
		}
	}

	internal bool DirectGpuOverclockBackendPresent
	{
		get
		{
			lock (_gpuOverclockLock)
			{
				return _gpuOverclock != null;
			}
		}
	}

	public bool DirectGpuCoreRangeAvailable
	{
		get
		{
			GpuClockOffsetRange range;
			return TryGetDirectOffsetRange(core: true, out range);
		}
	}

	public bool DirectGpuMemoryRangeAvailable
	{
		get
		{
			GpuClockOffsetRange range;
			return TryGetDirectOffsetRange(core: false, out range);
		}
	}

	public bool GcuGpuOverclockAvailable
	{
		get
		{
			if (IsConnected)
			{
				bool? lchwocSupportReported = LchwocSupportReported;
				if (!lchwocSupportReported.HasValue)
				{
					if (!Capabilities.OverclockSettings && !IsOffsetAdjustable(GpuCoreOffsetMinimum, GpuCoreOffsetMaximum))
					{
						return IsOffsetAdjustable(GpuMemoryOffsetMinimum, GpuMemoryOffsetMaximum);
					}
					return true;
				}
				return lchwocSupportReported == true;
			}
			return false;
		}
	}

	public int GpuCoreOffsetUserMinimum => Math.Max(GetMergedGpuOffsetRange(core: true).Minimum, -500);

	public int GpuCoreOffsetUserMaximum => Math.Min(GetMergedGpuOffsetRange(core: true).Maximum, 500);

	public int GpuMemoryOffsetUserMinimum => GetMergedGpuOffsetRange(core: false).Minimum;

	public int GpuMemoryOffsetUserMaximum => GetMergedGpuOffsetRange(core: false).Maximum;

	public int EffectiveGpuCoreClockOffset
	{
		get
		{
			bool valueOrDefault;
			lock (_gpuOverclockLock)
			{
				valueOrDefault = _directGpuOverclockEnabled == true;
			}
			if (valueOrDefault)
			{
				return GetEffectiveDirectGpuCoreOffset();
			}
			if (TryGetDirectGpuOverclockReadback(out var core, out var _))
			{
				return core;
			}
			return GpuCoreClockOffset;
		}
	}

	public int EffectiveGpuMemoryClockOffset
	{
		get
		{
			bool valueOrDefault;
			lock (_gpuOverclockLock)
			{
				valueOrDefault = _directGpuOverclockEnabled == true;
			}
			if (valueOrDefault)
			{
				return GetEffectiveDirectGpuMemoryOffset();
			}
			if (TryGetDirectGpuOverclockReadback(out var _, out var memory))
			{
				return memory;
			}
			return GpuMemClockOffset;
		}
	}

	public bool GpuOverclockEnabled
	{
		get
		{
			bool? directGpuOverclockEnabled;
			lock (_gpuOverclockLock)
			{
				directGpuOverclockEnabled = _directGpuOverclockEnabled;
			}
			return directGpuOverclockEnabled ?? OcSwitch;
		}
	}

	public bool HasDiscreteGpu => MROToolkit.Gpu.GpuRouteProbe.ReadPresence() != MROToolkit.Gpu.DgpuPresence.Absent;

	public bool GpuCoreOffsetAdjustable => IsOffsetAdjustable(GpuCoreOffsetUserMinimum, GpuCoreOffsetUserMaximum);

	public bool GpuMemoryOffsetAdjustable => IsOffsetAdjustable(GpuMemoryOffsetUserMinimum, GpuMemoryOffsetUserMaximum);

	public bool SupportsGpuOverclock
	{
		get
		{
			if (!DirectGpuCoreRangeAvailable && !DirectGpuMemoryRangeAvailable)
			{
				bool? lchwocSupportReported = LchwocSupportReported;
				bool num;
				if (!lchwocSupportReported.HasValue)
				{
					if (Capabilities.OverclockSettings || GpuCoreOffsetAdjustable)
					{
						goto IL_0049;
					}
					num = GpuMemoryOffsetAdjustable;
				}
				else
				{
					num = lchwocSupportReported == true;
				}
				if (!num)
				{
					return false;
				}
				goto IL_0049;
			}
			return true;
			IL_0049:
			if (!GpuCoreOffsetAdjustable)
			{
				return GpuMemoryOffsetAdjustable;
			}
			return true;
		}
	}

	public bool GpuOverclockRequiresElevation
	{
		get
		{
			lock (_gpuOverclockLock)
			{
				if (_gpuOverclock == null)
				{
					return false;
				}
				return _gpuOverclock.WritesRequireElevation && (_gpuOverclock.CoreOffset.IsAdjustable || _gpuOverclock.MemoryOffset.IsAdjustable);
			}
		}
	}

	public bool GpuOverclockWritable
	{
		get
		{
			if (SupportsGpuOverclock)
			{
				return !GpuOverclockRequiresElevation;
			}
			return false;
		}
	}

	public bool HasAnyCustomRange
	{
		get
		{
			if (!Pl1Adjustable && !Pl2Adjustable && !TccAdjustable && !GpuTgpAdjustable && !GpuDynamicBoostAdjustable && !GpuCoreOffsetAdjustable)
			{
				return GpuMemoryOffsetAdjustable;
			}
			return true;
		}
	}

	public int ColorCalibrationMode { get; private set; }

	public long FanStatusVersion => Interlocked.Read(in _fanStatusVersion);

	internal long CustomProfileStatusVersion => Interlocked.Read(in _customProfileStatusVersion);

	public long FanTableVersion => Interlocked.Read(in _fanTableVersion);

	public bool SupportsOverclockMenu
	{
		get
		{
			bool? overclockMenuSupport = OverclockMenuSupport;
			if (!overclockMenuSupport.HasValue)
			{
				if (!Capabilities.CpuPerformanceTuning)
				{
					return Capabilities.OverclockSettings;
				}
				return true;
			}
			return overclockMenuSupport == true;
		}
	}

	public bool SupportsWhisperMode => WhisperModeSupport == true;

	public bool SupportsPowerLightBrightness
	{
		get
		{
			if (PowerLightSeen)
			{
				return PowerLightBrightness >= 0;
			}
			return false;
		}
	}

	public bool LcConnected { get; private set; }

	public bool LcReportedConnected { get; private set; }

	public bool LcConnectionStateReported { get; private set; }

	public bool LcConnectStringReported { get; private set; }

	public bool LcGcuControllable
	{
		get
		{
			if (LcConnected)
			{
				if (LcActionSupportReported)
				{
					return LcActionSupported;
				}
				return true;
			}
			return false;
		}
	}

	public string LcConnectString { get; private set; } = "";

	public bool LcAutoConnect { get; private set; }

	public bool LcActionSupported { get; private set; }

	public bool LcActionSupportReported { get; private set; }

	public bool LcCoolingAutoSupported { get; private set; }

	public bool LcMeterNormal { get; private set; } = true;

	public bool LcMeterFaultConfirmed
	{
		get
		{
			if (LcGcuControllable && LcPumpDuty > 0)
			{
				return Volatile.Read(in _lcConsecutiveMeterFaults) >= 2;
			}
			return false;
		}
	}

	public int LcPumpDuty { get; private set; } = -1;

	public int LcFanDuty { get; private set; } = -1;

	public int LcPumpControl { get; private set; } = -1;

	public int LcFanControl { get; private set; } = -1;

	public string LcFwVersion { get; private set; } = "";

	public int LcLedRed { get; private set; } = -1;

	public int LcLedGreen { get; private set; } = -1;

	public int LcLedBlue { get; private set; } = -1;

	public int LcLedRedMinimum { get; private set; } = -1;

	public int LcLedRedMaximum { get; private set; } = -1;

	public int LcLedGreenMinimum { get; private set; } = -1;

	public int LcLedGreenMaximum { get; private set; } = -1;

	public int LcLedBlueMinimum { get; private set; } = -1;

	public int LcLedBlueMaximum { get; private set; } = -1;

	public int LcHeadLightMode { get; private set; } = -1;

	public int LcFanLightMode { get; private set; } = -1;

	public bool LcLightingStatusSeen
	{
		get
		{
			if (LcHeadLightMode < 0 && LcFanLightMode < 0)
			{
				if (LcLedRed >= 0 && LcLedGreen >= 0)
				{
					return LcLedBlue >= 0;
				}
				return false;
			}
			return true;
		}
	}

	public bool LcFanLightingSupported
	{
		get
		{
			bool flag = LcGcuControllable;
			if (flag)
			{
				int lcFanLightMode = LcFanLightMode;
				bool flag2 = (uint)(lcFanLightMode - 4) <= 1u;
				flag = flag2 || (!string.IsNullOrWhiteSpace(LcFwVersion) && !LcFwVersion.StartsWith("CoolingSystem LCT21001", StringComparison.OrdinalIgnoreCase));
			}
			return flag;
		}
	}

	public long LcStatusVersion => Interlocked.Read(in _lcStatusVersion);

	public IReadOnlyList<string> LcDeviceMacs => _lcDeviceMacs;

	public string LcCurrentMac { get; private set; } = "";

	public string KeyboardEffect { get; private set; } = "";

	public int KeyboardLight { get; private set; } = -1;

	public int KeyboardBrightness { get; private set; } = -1;

	public int KeyboardSpeed { get; private set; } = -1;

	public string KeyboardDirection { get; private set; } = "";

	public bool KeyboardPower { get; private set; } = true;

	/// <summary>GCU 上报的键盘灯驱动方案：EC=由 EC 驱动（走 Keyboard/Ctrl 灯效字段）；ITE=走 ITE/HID。</summary>
	public string KeyboardSolution { get; private set; } = "";

	public long KeyboardStatusVersion => Interlocked.Read(in _keyboardStatusVersion);
	// 探测一次、结果缓存；UI 只读 KeyboardLightingCaps 决定亮度滑块范围
	private KeyboardLightingCalibration _kbdCaps;

	private readonly object _kbdCapsGate = new object();
	// （30 系只读诊断）：raw OutData 一次性探测状态（0=未探 / 1=探测中 / 2=完成）。
	private static int _kbdRawProbeState;

	internal KeyboardLightingCalibration KeyboardLightingCaps => Volatile.Read(ref _kbdCaps);
	// <summary> 软件彩虹的状态锁（启动 / 停止 / 亮度更新的唯一串行点）。</summary>
	private readonly object _rainbowGate = new object();

	private CancellationTokenSource _rainbowCts;

	private Task _rainbowTask;

	private byte _rainbowBrightness;

	private int _rainbowGeneration;

	private volatile bool _rainbowRunning;

	internal bool IsKeyboardRainbowRunning => _rainbowRunning;

	internal int LastKeyboardBrightnessRequested { get; private set; } = -1;

	internal int LastKeyboardBrightnessApplied { get; private set; } = -1;

	internal event Action<int> KeyboardBrightnessApplied;

	public int ScreenBrightness { get; private set; } = -1;

	public IReadOnlyList<int> HzList => _hzList;

	public int CurrentHz { get; private set; }

	public bool DcHz { get; private set; }

	public bool DcHzSeen { get; private set; }

	public int GpuSaveMode { get; private set; }

	public bool LocalDimming { get; private set; }

	internal void ApplyLocalDimmingState(bool on)
	{
		LocalDimming = on;
		LocalDimmingSeen = true;
	}

	internal void ApplyLcdOverdriveState(bool on)
	{
		LcdOverdrive = on;
		LcdOverdriveSeen = true;
	}

	public bool LocalDimmingSeen { get; private set; }

	public bool? LocalDimmingSupport { get; private set; }

	public bool LcdOverdrive { get; private set; }

	public bool LcdOverdriveSeen { get; private set; }

	public bool? LcdOverdriveSupport { get; private set; }

	public bool ColorCalibrationSwitch { get; private set; }

	public int ColorCalibrationResult { get; private set; } = -1;

	public long SettingStatusVersion => Interlocked.Read(in _settingStatusVersion);

	public long ColorCalibrationStatusVersion => Interlocked.Read(in _colorCalibrationStatusVersion);

	public long GpuModeStatusVersion => Interlocked.Read(in _gpuModeStatusVersion);

	public int OperatingMode { get; private set; } = -1;

	/// <summary>
	/// EC 直连模式下用 EC 回读的档位回填：该通路没有 GCU 状态包，字段不填就会一直是 -1，
	/// 档位对账和界面都会读成「未知」。
	/// </summary>
	internal void NoteEcOperatingMode(int mode)
	{
		if (mode < 0 || mode > 3 || OperatingMode == mode)
		{
			return;
		}
		int previous = OperatingMode;
		OperatingMode = mode;
		Logger.WriteLine($"[perfmode] EC 回读档位 ⇒ OperatingMode {previous}->{mode}");
	}

	public int Pl1 { get; private set; }

	public int Pl2 { get; private set; }

	public int CpuAmdSpl { get; private set; } = -1;

	public int CpuAmdSppt { get; private set; } = -1;

	public int CpuAmdFppt { get; private set; } = -1;

	public bool AmdPowerStatusSeen { get; private set; }

	public bool? AmdPlatformReported { get; private set; }

	public bool UsesAmdPowerFields
	{
		get
		{
			bool? amdPlatformReported = AmdPlatformReported;
			if (!amdPlatformReported.HasValue)
			{
				if (!Capabilities.AmdPlatform)
				{
					return AmdPowerStatusSeen;
				}
				return true;
			}
			return amdPlatformReported == true;
		}
	}

	internal bool IsAmdPlatformForLimits => AmdPlatformReported ?? Capabilities.AmdPlatform;

	public int TccOffset { get; private set; } = -1;

	public int TccTarget { get; private set; } = -1;

	public int Pl1Minimum { get; private set; } = -1;

	public int Pl1Maximum { get; private set; } = -1;

	public int Pl2Minimum { get; private set; } = -1;

	public int Pl2Maximum { get; private set; } = -1;

	public int Pl4 { get; private set; } = -1;

	public int Pl4Minimum { get; private set; } = -1;

	public int Pl4Maximum { get; private set; } = -1;

	public int TccMinimum { get; private set; } = -1;

	public int TccMaximum { get; private set; } = -1;

	public int TccRawMinimum { get; private set; } = -1;

	public int TccRawMaximum { get; private set; } = -1;

	public int GpuTgpMinimum { get; private set; } = -1;

	public int GpuTgpMaximum { get; private set; } = -1;

	public int GpuDbMinimum { get; private set; } = -1;

	public int GpuDbMaximum { get; private set; } = -1;

	public int GpuCoreOffsetMinimum { get; private set; } = -1;

	public int GpuCoreOffsetMaximum { get; private set; } = -1;

	public int GpuMemoryOffsetMinimum { get; private set; } = -1;

	public int GpuMemoryOffsetMaximum { get; private set; } = -1;

	public int CustomProfileIndex { get; private set; } = -1;

	public int GpuTgp { get; private set; } = -1;

	public bool GpuDbSwitch { get; private set; }

	public int GpuDb { get; private set; } = -1;

	public bool TccSwitch { get; private set; }

	public int TjMax { get; private set; }

	public bool Pl4Double { get; private set; }

	private bool? _pl4UnitOverride;

	internal int Pl4Scale
	{
		get
		{
			if (!(_pl4UnitOverride ?? Pl4Double))
			{
				return 1;
			}
			return 2;
		}
	}

	/// <summary>实验开关：以 EC 0x0727 bit7 为权威判据；GCU 后续回报不覆盖。</summary>
	internal void SetPl4UnitDouble(bool doubleUnit)
	{
		_pl4UnitOverride = doubleUnit;
		Pl4Double = doubleUnit;
		int readScale = Pl4ReadScale();
		if (_pl4Raw >= 0)
		{
			Pl4 = _pl4Raw * readScale;
		}
		if (_pl4RawMinimum >= 0)
		{
			Pl4Minimum = _pl4RawMinimum * readScale;
		}
		if (_pl4RawMaximum >= 0)
		{
			Pl4Maximum = _pl4RawMaximum * readScale;
		}
	}

	/// <summary>EC 判据读不到时清掉覆盖值，回落到后端回报的判据（避免沿用上一次旧判据）。</summary>
	internal void ClearPl4UnitOverride()
	{
		_pl4UnitOverride = null;
		int readScale = Pl4ReadScale();
		if (_pl4Raw >= 0)
		{
			Pl4 = _pl4Raw * readScale;
		}
		if (_pl4RawMinimum >= 0)
		{
			Pl4Minimum = _pl4RawMinimum * readScale;
		}
		if (_pl4RawMaximum >= 0)
		{
			Pl4Maximum = _pl4RawMaximum * readScale;
		}
	}

	/// <summary>按 GCU 回报的 PL4 上限判断判据：上限 &gt;255 ⇒ GCU 回报实际瓦数，不能再乘单位。</summary>
	private int Pl4ReadScale()
	{
		int basis = _pl4RawMaximum >= 0 ? _pl4RawMaximum : _pl4Raw;
		return basis > 255 ? 1 : Pl4Scale;
	}

	/// <summary>PL4 判据诊断：把原始回报值与最终换算值一起打出来，用于判断上限来源。</summary>
	internal string Pl4Diagnostic()
	{
		try
		{
			// EC 直连机器没有 GCU 回报 ⇒ 上面这几个字段会一直是 -1。这时改读本地 EC 槽，

			if (_pl4Raw < 0 && EcPlCustom.InUse && EcPlCustom.TryRead(out int ecPl1, out int ecPl2, out int ecPl4))
			{
				return "pl4=" + ecPl4 + "（EC 回读 · PL1=" + ecPl1 + " PL2=" + ecPl2 + "）"
					+ " · min=" + EcPlCustom.Minimum + " · max=" + EcPlCustom.MaxPl4 + "（EC 声明判据）"
					+ " · 来源=EC 直连（GCU 无回报，raw 未上报）";
			}
			int scale = Pl4ReadScale();
			return "pl4=" + Pl4 + "（raw=" + _pl4Raw + "）"
				+ " · min=" + Pl4Minimum + "（raw=" + _pl4RawMinimum + "）"
				+ " · max=" + Pl4Maximum + "（raw=" + _pl4RawMaximum + "）"
				+ " · scale=" + scale + " · double=" + Pl4Double + " · override=" + (_pl4UnitOverride?.ToString() ?? "无");
		}
		catch (Exception ex)
		{
			return "诊断失败：" + ex.Message;
		}
	}

	internal string Pl4WireKey
	{
		get
		{
			if (!UsesAmdPowerFields)
			{
				return "PL4";
			}
			return "CpuAmdFPPT";
		}
	}

	public bool FanSwitchSpeedEnabled { get; private set; }

	public int FanSwitchSpeed { get; private set; } = -1;

	public bool FanSwitchSpeedSeen { get; private set; }

	public int GpuCoreClockOffset { get; private set; }

	public int GpuMemClockOffset { get; private set; }

	public string ProfileName { get; private set; } = "";

	public bool OcSwitch { get; private set; }

	public bool LchwocSupport { get; private set; }

	public bool LchwocEnable { get; private set; }

	public bool FanRespective { get; private set; }

	public int GpuMode { get; private set; } = -1;

	private long _uefiGpuModeCheckedTick;
	private int _uefiGpuMode = -1;

	public int GpuEcoFlag => (GpuMode == 0) ? 1 : 0;

	public int BatteryProtection { get; private set; } = -1;

	public event Action? BatteryProtectionChanged;

	public int GpuMuxFlag => (GpuMode != 2) ? 1 : 0;

	public string CurveName { get; private set; } = "";

	public string TableName { get; private set; } = "";

	public byte[] CpuCurveUpT { get; private set; } = new byte[16];

	public byte[] CpuCurveDuty { get; private set; } = new byte[16];

	public byte[] GpuCurveUpT { get; private set; } = new byte[16];

	public byte[] GpuCurveDuty { get; private set; } = new byte[16];

	public bool SupportsGpuFanCurve => NucFanTable.GpuCurveSupported;

	internal bool IsGcuConnected
	{
		get
		{
			if (_publishOverride == null)
			{
				if (_subscriptionsReady)
				{
					return _client?.IsConnected ?? false;
				}
				return false;
			}
			return true;
		}
	}

	public bool IsConnected => UsesBuiltInModes || IsGcuConnected || _nucLocalReady || _xingyaoLocalReady;

	internal void MarkNucLocalReady()
	{
		_nucLocalReady = true;
	}

	internal void MarkXingyaoLocalReady()
	{
		_xingyaoLocalReady = true;
	}

	/// <summary>NUC/UMI 本地通道是否已接管（GCU 未连接时的本地键盘/灯带/开关）。</summary>
	internal bool NucLocalReady => _nucLocalReady;

	/// <summary>星耀本地通道是否已接管。</summary>
	internal bool XingyaoLocalReady => _xingyaoLocalReady;

	internal bool UsesLegacyMifs => _legacyMifs != null;

	internal bool UsesBaolongda => _baolongda != null;

	/// <summary>Intel UMI 机器。</summary>
	internal bool IsUmiMachine => BackendRouter.LastDecision?.Identity?.IsUmi == true;

	internal bool IsTongfangFamily => BackendRouter.LastDecision?.Identity?.TongfangFamily == true;

	/// <summary>
	/// 是否提供「GCU 模式 / EC 模式」切换：由后端声明决定（宝龙达声明为不支持 ⇒ 恒否），
	/// 其余后端尚未纳入声明时回退旧判据（同方家族或 GCU 已连接）。界面只读这个结论。
	/// </summary>
	internal bool SupportsControlModeSwitch =>
		MROToolkit.Hardware.Architecture.FeatureGate.ResolveSupportOrLegacy(
			MROToolkit.Hardware.Architecture.FeatureId.ControlModeSwitch, this,
			// 只有同方系的机器才有 GCU 模式 / EC 模式两条路可选；其它模具没有这一路。
			IsTongfangFamily || MachineIdentity.Collect().TongfangFamily);

	/// <summary>控制模式切换门控的判定依据（诊断日志用，只读）。</summary>
	internal string ControlModeSwitchReason
	{
		get
		{
			MROToolkit.Hardware.Architecture.FeatureDecision decision =
				MROToolkit.Hardware.Architecture.FeatureGate.Get(
					MROToolkit.Hardware.Architecture.FeatureId.ControlModeSwitch, this);
			return decision.State + "·" + decision.Reason;
		}
	}

	/// <summary>耀世（同方 GCU，板号 YAOSHI Series-*）。GCU 的 CPU 温度可能长期停在一个值。</summary>
	internal bool IsYaoshiMachine =>
		BoardWhitelist.ReadBoardProduct().StartsWith("YAOSHI", StringComparison.OrdinalIgnoreCase);

	/// <summary>Intel NUC X15 / UMI。</summary>
	internal bool IsIntelNucMachine => BackendRouter.LastDecision?.Identity.IsIntelNuc
		?? (CpuVendor.IsIntel && MachineIdentity.MatchesIntelNuc(CpuVendorKind.Intel, BoardWhitelist.ReadBoardProduct(), null));

	/// <summary>NUC/UMI 本地控制族。</summary>
	internal bool IsNucUmiFamily => IsIntelNucMachine || IsUmiMachine;

	/// <summary>仅 NUC、不含 UMI。</summary>
	internal bool IsNucOnly => IsIntelNucMachine && !IsUmiMachine;

	/// <summary>把 ACPI H2RAM 读到的 NUC 风扇值回写到门面属性，供所有 UI/曲线读取。</summary>
	internal void ApplyIntelNucFanSpeeds(int mainFanRpm, int secondFanRpm)
	{
		if (mainFanRpm >= 0) CpuFanRpm = mainFanRpm;
		if (secondFanRpm >= 0) GpuFanRpm = secondFanRpm;

		// FanDutyText 会因 IsFanInfoFresh=false 把百分比整段省略。
		System.Threading.Interlocked.Exchange(ref _fanInfoReceivedAt, Environment.TickCount64);
	}

	internal void ApplyXingyaoFanSpeeds(int mainFanRpm, int secondFanRpm)
	{
		if (mainFanRpm >= 0) CpuFanRpm = mainFanRpm;
		if (secondFanRpm >= 0) GpuFanRpm = secondFanRpm;
		System.Threading.Interlocked.Exchange(ref _fanInfoReceivedAt, Environment.TickCount64);
	}

	internal void ApplyIntelNucFanDuty(int mainDutyPercent, int secondDutyPercent)
	{
		if (mainDutyPercent >= 0) CpuFanDuty = mainDutyPercent;
		if (secondDutyPercent >= 0) GpuFanDuty = secondDutyPercent;
	}

	/// <summary>无界 EC 主/副扇占空比（0..100%），供悬浮窗/主界面与 RPM 同源显示。</summary>
	internal void ApplyWujieFanDuty(int mainDutyPercent, int secondDutyPercent)
	{
		if (mainDutyPercent >= 0) CpuFanDuty = mainDutyPercent;
		if (secondDutyPercent >= 0) GpuFanDuty = secondDutyPercent;
	}

	internal bool UsesBuiltInModes => _legacyMifs != null || _baolongda != null || UsesIp3Wmi;

    internal bool UsesIp3Wmi => _ip3Wmi != null;
    internal bool IsIp3Mold => UsesIp3Wmi || BackendRouter.LastDecision?.Identity.WujieIp3 == true
        || WujieBoardProbe.IsIp3Board(Capabilities?.BaseboardProduct);
    internal bool Ip3WmiAvailable => _ip3Wmi?.IsAvailable == true;
    internal bool Ip3BacklightAvailable => _ip3Wmi?.HasBacklight == true;
    internal bool Ip3BacklightReadOnly => _ip3Wmi is { CanObserveBacklight: true, HasBacklight: false };
    internal bool Ip3CanSetMode => _ip3Wmi?.CanSetMode == true;
    internal bool Ip3FanControlAvailable => _ip3Wmi?.CanControlFans == true;
    internal bool Ip3FanBoostEnabled => _ip3Wmi?.FanBoostEnabled == true;
    internal bool SoftwareFanActive => _fanCurveArmed || _fanCurveRestorePending || _ip3Wmi?.SoftwareFanActive == true;
    internal bool SetIp3FanBoost(bool on) => _ip3Wmi?.SetFanBoost(on) == true;
    internal void StopIp3FanControl() => _ip3Wmi?.StopFanControl();
    internal (bool Success, string Detail) SaveIp3FanCurve(string modeId, Ip3FanProfile.Settings? settings) =>
        _ip3Wmi?.SaveFanCurve(modeId, settings) ?? (false, "无界 14+ 风扇控制未就绪");
    private volatile bool _ip3SoftwareCustomActive;
    internal bool Ip3SoftwareCustomActive => _ip3SoftwareCustomActive && Ip3AmdSmuApu;
    internal void SetIp3SoftwareCustomActive(bool active) => _ip3SoftwareCustomActive = active;
    internal bool Ip3SmuCandidate => IsIp3Mold
        && WujieSmuGate.IsIp3SmuCandidate(BackendRouter.CurrentIdentity, CpuVendor.IsAmd);
    internal void RefreshIp3FanSpeeds()
    {
        if (FanChannel.TryReadSpeeds(this, out int main, out int secondary))
        {
            CpuFanRpm = main;
            GpuFanRpm = secondary;
            Interlocked.Exchange(ref _fanInfoReceivedAt, Environment.TickCount64);
        }
        else if (!IsFanInfoFresh(TimeSpan.FromSeconds(5)))
        {
            CpuFanRpm = GpuFanRpm = -1;
        }
    }

    internal bool TryReadIp3FanSpeeds(out int main, out int secondary)
    {
        main = secondary = -1;
        return _ip3Wmi?.TryReadFanSpeeds(out main, out secondary) == true;
    }
    internal static bool IsIp3KeyboardSwitch(string key) => key is "fnkey" or "backlightalways";

    internal bool TryGetIp3KeyboardSwitch(string key, out bool on)
    {
        Ip3Wmi backend = _ip3Wmi;
        on = false;
        if (_disposed || backend?.SupportsKeyboardSwitch(key) != true) return false;
        on = backend.KeyboardSwitchState(key);
        return true;
    }

    internal Task<bool> SetIp3KeyboardSwitchAsync(string key, bool on)
    {
        Ip3Wmi backend = _ip3Wmi;
        return !_disposed && backend?.SupportsKeyboardSwitch(key) == true
            ? Task.Run(() => backend.SetKeyboardSwitch(key, on))
            : Task.FromResult(false);
    }

    internal int Ip3LastLitLevel => Volatile.Read(ref _ip3LastLitLevel);
    private int _ip3LastLitLevel = 2;
    private int _ip3ModeRefreshPending;
    private readonly SemaphoreSlim _ip3LightGate = new(1, 1);

    private async Task ApplyIp3BackendAsync(Ip3Wmi backend)
    {
        _ip3Wmi = backend;
        CpuFanRpm = GpuFanRpm = -1;
        _activeBackend = MechrevoBackendKind.Ip3Wmi;
        if (backend.InitialBacklight is int level)
            UpdateIp3Backlight(level);
        backend.Watch(data =>
        {
            if (_disposed) return;
            if (Ip3Wmi.IsPowerEvent(data))
            {
                if (backend.NeedsPowerReadbackAfterEvent)
                {
                    if (Interlocked.Exchange(ref _ip3ModeRefreshPending, 1) == 0)
                        _ = RefreshIp3HotkeyModeAsync();
                }
                else if (backend.ObservePowerEvent(data) is { } snapshot)
                {
                    ApplyBuiltInModeSnapshot(snapshot);
                }
            }
            if (Ip3Wmi.BacklightEvent(data) is int brightness)
                UpdateIp3Backlight(brightness);
        });
        Capabilities = new MechrevoDeviceCapabilities
        {
            ProjectId = "ARN39",
            IsMechrevo = true,
            Keyboard = backend.HasBacklight,
            TurboMode = backend.CanSetMode,
            AmdPlatform = PawnIO.CpuInfo.IsAMD
        };
        await RefreshLegacyModeAsync().ConfigureAwait(false);
        backend.StartFanControl(this);
        RaiseIsolated(CapabilitiesChanged, "CapabilitiesChanged");
        NotifyConnectionReady();
    }

    private async Task RefreshIp3HotkeyModeAsync()
    {
        try
        {
            // 固件通知可能先于 EC 档位更新。
            await Task.Delay(150).ConfigureAwait(false);
            await RefreshLegacyModeAsync().ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Exchange(ref _ip3ModeRefreshPending, 0);
        }
    }

    private void UpdateIp3Backlight(int level)
    {
        if (_disposed) return;
        KeyboardPower = level != 0;
        KeyboardStatusSeen = true;
        KeyboardEffect = level == 0 ? "Off" : "Single";
        KeyboardLight = KeyboardBrightness = level * 2;
        if (level > 0) Volatile.Write(ref _ip3LastLitLevel, level);
        RaiseIsolated(StateChanged, "StateChanged", "Keyboard/Status");
        RaiseIsolated(DataChanged, "DataChanged");
    }

    internal Task<bool> SetIp3BacklightPowerAsync(bool on) =>
        SetIp3BacklightAsync(on ? Volatile.Read(ref _ip3LastLitLevel) : 0);

    internal async Task<bool> SetIp3BacklightAsync(int level)
    {
        Ip3Wmi backend = _ip3Wmi;
        if (backend?.HasBacklight != true || _disposed || level is < 0 or > 2)
            return false;
        await _ip3LightGate.WaitAsync().ConfigureAwait(false);
        try
        {
            int? actual = await Task.Run(() => backend.SetBacklight(level)).ConfigureAwait(false);
            if (actual is int confirmed) UpdateIp3Backlight(confirmed);
            Logger.WriteLine($"[ip3] 键盘背光：请求={level}，回读={actual?.ToString() ?? "无"}");
            return actual == level;
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[ip3] 背光下发失败：" + ex.Message);
            return false;
        }
        finally
        {
            _ip3LightGate.Release();
        }
    }

	internal BaolongdaWmi BaolongdaWmi => _baolongda?.Wmi;

	internal BackendRoute ActiveRoute
	{
		get
		{
			if (UsesIp3Wmi) return BackendRoute.Ip3Wmi;
			if (IsGcuConnected)
			{
				return BackendRoute.Gcu;
			}
			if (UsesBaolongda)
			{
				return BackendRoute.Baolongda;
			}
			if (UsesLegacyMifs)
			{
				return BackendRoute.LegacyMifs;
			}
			return BackendRoute.None;
		}
	}

	internal BackendRoute DeclaredRoute
	{
		get
		{
			BackendRouteDecision decision = BackendRouter.LastDecision;
			return decision == null ? BackendRoute.None : BackendRouter.ToRoute(decision.Backend);
		}
	}

	internal bool RouteDeclarationMatchesActual => DeclaredRoute == BackendRouter.ToRoute(_activeBackend);

	internal FeatureSupport Query(BackendFeature feature)
	{
		BackendRoute route = ActiveRoute;
		switch (route)
		{
			case BackendRoute.Gcu:
				return GcuSupports(feature);
			case BackendRoute.Baolongda:
				return BaolongdaSupports(feature);
			case BackendRoute.LegacyMifs:
				return LegacyMifsSupports(feature);
			case BackendRoute.Ip3Wmi:
				return (feature == BackendFeature.PerfModeSwitch && Ip3CanSetMode) || (feature == BackendFeature.KeyboardLighting && Ip3BacklightAvailable)
					|| ((feature is BackendFeature.FanCurveRead or BackendFeature.FanCurveWrite) && Ip3FanControlAvailable)
					? FeatureSupport.Supported : FeatureSupport.NotSupportedByThisBackend;
			default:

				//    这是三态设计的关键：探测未完成 != 永远做不到。
				return FeatureSupport.Unknown;
		}
	}

	private static FeatureSupport GcuSupports(BackendFeature feature)
	{
		_ = feature;
		return FeatureSupport.Unknown;
	}

	private FeatureSupport BaolongdaSupports(BackendFeature feature)
	{
		MechrevoDeviceCapabilities caps = Capabilities;
		return feature switch
		{
			BackendFeature.PerfModeSwitch => caps.TurboMode ? FeatureSupport.Supported : FeatureSupport.NotSupportedByThisBackend,
			BackendFeature.PowerLimit => caps.CpuPerformanceTuning ? FeatureSupport.Supported : FeatureSupport.NotSupportedByThisBackend,
			BackendFeature.KeyboardLighting => caps.Keyboard ? FeatureSupport.Supported : FeatureSupport.NotSupportedByThisBackend,
			BackendFeature.LogoLight => caps.LogoLight ? FeatureSupport.Supported : FeatureSupport.NotSupportedByThisBackend,
			BackendFeature.Lightbar => caps.Lightbar ? FeatureSupport.Supported : FeatureSupport.NotSupportedByThisBackend,
			BackendFeature.GpuModeSwitch => caps.DgpuDirect ? FeatureSupport.Supported : FeatureSupport.NotSupportedByThisBackend,
			_ => FeatureSupport.Unknown,
		};
	}

	private static FeatureSupport LegacyMifsSupports(BackendFeature feature)
	{
		_ = feature;
		return FeatureSupport.Unknown;
	}

	internal bool IsTransportConnected => _client?.IsConnected ?? false;

	internal bool IsSessionReady => _subscriptionsReady;

	internal bool IsSessionAwaitingSubscribe => !_subscriptionsReady && IsTransportConnected && Volatile.Read(in _subscribeRetryLoop) != 0;

	internal bool TurboFanCurveIsPathological
	{
		get
		{
			if (!IsPathologicalTurboFanCurve(GpuCurveUpT, GpuCurveDuty))
			{
				return IsPathologicalTurboFanCurve(CpuCurveUpT, CpuCurveDuty);
			}
			return true;
		}
	}

	private bool GcuOffsetChannelUsable
	{
		get
		{
			if (LchwocSupportReported != true)
			{
				if (!LchwocSupportReported.HasValue)
				{
					if (!IsOffsetAdjustable(GpuCoreOffsetMinimum, GpuCoreOffsetMaximum))
					{
						return IsOffsetAdjustable(GpuMemoryOffsetMinimum, GpuMemoryOffsetMaximum);
					}
					return true;
				}
				return false;
			}
			return true;
		}
	}

	public event Action<int>? CloseTimerChanged;

	internal event Action? CapabilitiesChanged;

	public event Action? LcChanged;

	public event Action? CustomModeChanged;

	public event Action? DataChanged;

	public event Action<int>? ConnectionReady;

	internal event Action<string>? StateChanged;

	public event Action<int>? ModeChanged;

	public event Action? CurveUpdated;

	public event Action? GpuModeChanged;

	internal event Action<string, string>? RawMessageObserved;

	public void MarkModeSwitchPending(int expectedOperatingMode, int? expectedCustomProfile = null)
	{
		Interlocked.Exchange(ref _pendingModeSwitch, new PendingModeSwitch(expectedOperatingMode, expectedCustomProfile, Environment.TickCount64 + 8000));
	}

	internal void ClearModeSwitchPending()
	{
		Interlocked.Exchange(ref _pendingModeSwitch, null);
	}

	internal bool HasConflictingModeSwitchPending(int mode, int profile)
	{
		PendingModeSwitch pendingModeSwitch = Volatile.Read(in _pendingModeSwitch);
		if ((object)pendingModeSwitch != null && Environment.TickCount64 <= pendingModeSwitch.ExpiresAtTick)
		{
			if (pendingModeSwitch.ExpectedOperatingMode == mode)
			{
				int? expectedCustomProfile = pendingModeSwitch.ExpectedCustomProfile;
				if (expectedCustomProfile.HasValue)
				{
					int valueOrDefault = expectedCustomProfile.GetValueOrDefault();
					return valueOrDefault != profile;
				}
				return false;
			}
			return true;
		}
		return false;
	}

	internal (bool Active, int ExpectedOperatingMode) GetModeSwitchPendingState()
	{
		PendingModeSwitch pendingModeSwitch = Volatile.Read(in _pendingModeSwitch);
		if ((object)pendingModeSwitch == null)
		{
			return (Active: false, ExpectedOperatingMode: -1);
		}
		return (Active: Environment.TickCount64 <= pendingModeSwitch.ExpiresAtTick, ExpectedOperatingMode: pendingModeSwitch.ExpectedOperatingMode);
	}

	public MechrevoHw()
		: this(null, null, null, NvidiaGpuControl.TryCreateOverclockControl, null, null, null)
	{

		// 其余 internal 构造（注入 publishOverride 的测试/UI 审计、注入 capabilities 的假硬件）一律不探
		// ⇒ 审计与单测在**任何机器上**结果都不变（老接口后端绝不参与）。
		_allowLegacyProbe = true;
		// 启动后同步强冷状态，并按当前通道恢复已保存的快捷开关。
		QueueBootStateSync();
	}

	private void QueueBootStateSync()
	{
		Task.Run(async delegate
		{
			try
			{
				await Task.Delay(5000).ConfigureAwait(continueOnCapturedContext: false);
				SyncEcFanBoostState();
				// EC 直连：开机先用 EC 回读把档位补上，否则档位对账读到 -1 会每次重放。
				if (GcuEcMode.IsEcMode && !IsGcuConnected && GcuEcExperimental.TryReadVisualMode(out int ecModeAtBoot))
				{
					NoteEcOperatingMode(ecModeAtBoot);
				}
				if (IsTongfangFamily && !GcuEcMode.IsEcMode && !UsesLegacyMifs)
				{
					QueuePersistedGcuQuickSwitches();
				}
				else
				{
					TongfangEcQuickSwitches.ApplyPersistedUsbCharge(this);
					TongfangEcQuickSwitches.ApplyPersistedAcRecovery(this);
				}
				TongfangEcQuickSwitches.ApplyPersistedFnLock(this);
			}
			catch (Exception ex)
			{
				Logger.WriteError("[boot] 开机状态对齐失败：" + ex.Message);
			}
		});
	}

	private void QueuePersistedGcuQuickSwitches()
	{
		if (!_allowLegacyProbe || _disposed || !IsTongfangFamily || GcuEcMode.IsEcMode || !IsGcuConnected)
		{
			return;
		}
		_ = ReplayPersistedGcuQuickSwitchesAsync();
	}

	internal async Task ReplayPersistedGcuQuickSwitchesAsync()
	{
		if (Interlocked.CompareExchange(ref _bootGcuQuickSwitchSyncRunning, 1, 0) != 0)
		{
			return;
		}
		try
		{
			foreach (var setting in new[]
			{
				(Key: "usb", Config: "usb_charge", Feature: "usbCharge", Action: "USB_CHARGER", Bit: 1),
				(Key: "acrecovery", Config: "ac_recovery", Feature: "acRecovery", Action: "ACRECOVERY_TOGGLE", Bit: 2)
			})
			{
				if (_disposed || GcuEcMode.IsEcMode || !IsGcuConnected)
				{
					return;
				}
				int saved = AppConfig.Get(setting.Config, -1);
				if ((Volatile.Read(ref _bootGcuQuickSwitchesApplied) & setting.Bit) != 0 || saved is not (0 or 1)
					|| !SupportsQuickSwitch(setting.Key)
					|| DeclarationRuntime.FeatureBlocked(setting.Feature, "gcu", "mqtt"))
				{
					continue;
				}
				try
				{
					await Publish("Setting/Control", new Dictionary<string, object>
					{
						["Action"] = setting.Action + (saved == 1 ? "_ON" : "_OFF")
					}).ConfigureAwait(false);
					Interlocked.Or(ref _bootGcuQuickSwitchesApplied, setting.Bit);
					Logger.WriteLine($"[boot-quick] {setting.Key}={saved} · GCU MQTT 记忆值重放命令已发送");
				}
				catch (Exception ex)
				{
					Logger.WriteError($"[boot-quick] {setting.Key} · GCU MQTT 记忆值重放失败：{ex.Message}");
				}
			}
		}
		finally
		{
			Volatile.Write(ref _bootGcuQuickSwitchSyncRunning, 0);
		}
	}

	internal MechrevoHw(string clientId)
		: this(null, null, null, NvidiaGpuControl.TryCreateOverclockControl, null, clientId)
	{
	}

	internal MechrevoHw(Func<string, object, Task>? publishOverride)
		: this(publishOverride, null, null, null, null, null, null)
	{
	}

	internal MechrevoHw(Func<string, object, Task>? publishOverride, MechrevoDeviceCapabilities? capabilities)
		: this(publishOverride, capabilities, null, null, null, null, null)
	{
	}

	internal MechrevoHw(Func<string, object, Task>? publishOverride, MechrevoDeviceCapabilities? capabilities, IGpuOverclockControl? gpuOverclock)
		: this(publishOverride, capabilities, gpuOverclock, null, null, null, null)
	{
	}

	internal MechrevoHw(Func<string, object, Task>? publishOverride, MechrevoDeviceCapabilities? capabilities, IGpuOverclockControl? gpuOverclock, IGpuOverclockElevatedApplier elevatedGpuOverclockApplier)
		: this(publishOverride, capabilities, gpuOverclock, null, elevatedGpuOverclockApplier)
	{
	}

	internal MechrevoHw(Func<string, object, Task>? publishOverride, MechrevoDeviceCapabilities? capabilities, IGpuOverclockControl? gpuOverclock, IGpuOverclockElevatedApplier? elevatedGpuOverclockApplier, Func<bool> isProcessElevated)
		: this(publishOverride, capabilities, gpuOverclock, null, elevatedGpuOverclockApplier, null, isProcessElevated)
	{
	}

	internal MechrevoHw(Func<string, object, Task>? publishOverride, MechrevoDeviceCapabilities? capabilities, Func<IGpuOverclockControl?> gpuOverclockFactory, Func<bool> isProcessElevated)
		: this(publishOverride, capabilities, null, gpuOverclockFactory, null, null, isProcessElevated)
	{
	}

	private MechrevoHw(Func<string, object, Task>? publishOverride, MechrevoDeviceCapabilities? capabilities, IGpuOverclockControl? gpuOverclock, Func<IGpuOverclockControl?>? gpuOverclockFactory, IGpuOverclockElevatedApplier? elevatedGpuOverclockApplier = null, string? clientId = null, Func<bool>? isProcessElevated = null)
	{
		_clientId = clientId ?? PrimaryClientId;
		(_clientUser, _clientPwd) = ResolveClientIdCredentials(_clientId);

		// 只是把本次连接的 IMqttChannelAdapter（本地/远端 IP:port、收发字节）留着，供断开/超时取证。

		_factory = new MqttClientFactory(new MqttClientFactory().DefaultLogger, _diagAdapterFactory);
		_publishOverride = publishOverride;
		_gpuOverclock = gpuOverclock;
		_gpuOverclockFactory = gpuOverclockFactory;
		_elevatedGpuOverclockApplier = elevatedGpuOverclockApplier;
		_persistDirectGpuOverclock = gpuOverclockFactory != null;
		_isProcessElevated = isProcessElevated ?? ((Func<bool>)(() => IsElevatedProcess));

		Capabilities = capabilities ?? MechrevoDeviceCapabilities.Load();
		LoadDefaultCurveFromDisk();
	}

	internal string DescribeResolvedCapabilities()
	{
		return "Resolved caps: " + $"kb={Yn(SupportsKeyboard)} lightbar={Yn(SupportsLightbar)} logo={Yn(SupportsLogoLight)} " + "(reported logo=" + Tri(LightbarLogoSupport) + " " + $"base={Tri(LightbarBaseSupport)} newLogo={Tri(LightbarNewLogoSupport)} mbLogo={Tri(LightbarMbLogoSupport)}; " + $"statusSeen lightbar={Yn(LightbarStatusSeen)} logo={Yn(LogoLightStatusSeen)}) " + $"hinge={Yn(SupportsHingeLight)} sync={Yn(SupportsSyncLight)} bios={BiosProjectId ?? "-"} " + $"| midFan={Yn(MidFanSeen)} fanBoost={Yn(SupportsFanBoost)} fanSwitchSpeed={Yn(SupportsFanSwitchSpeed)} " + $"whisper={Yn(SupportsWhisperMode)} powerLightBrightness={Yn(SupportsPowerLightBrightness)} " + $"pl1={Yn(Pl1Adjustable)} pl2={Yn(Pl2Adjustable)} pl4={Yn(Pl4Adjustable)} " + $"tcc={Yn(TccAdjustable)} tgp={Yn(GpuTgpAdjustable)} lc={Yn(SupportsLiquidCooling)} " + "hz=" + Yn(SupportsDisplayRefresh) + " calib=" + Yn(SupportsColorCalibration);
		static string Tri(bool? value)
		{
			if (value.HasValue)
			{
				if (!value.Value)
				{
					return "n";
				}
				return "Y";
			}
			return "-";
		}
		static string Yn(bool value)
		{
			if (!value)
			{
				return "n";
			}
			return "Y";
		}
	}

	private string SnapshotCapabilityFlags()
	{
		return DescribeResolvedCapabilities() + $"|set={SettingStatusSeen} bright={ScreenBrightnessSeen} gpuDev={GpuDeviceStatusSeen}" + $"|dgpu={SupportsDgpuDirect} igpu={SupportsIgpuOnly}" + $"|dim={SupportsLocalDimming} od={SupportsLcdOverdrive}" + $"|ocMenu={SupportsOverclockMenu} hwoc={LchwocSupportReported}" + $"|wifi={WifiSeen} bt={BluetoothSeen} webcam={WebcamSeen} winkey={WinKeySeen}" + $"|fn={FnKeySeen} numpad={NumpadSeen} deepsleep={DeepSleepSeen} copilot={CopilotSeen}" + $"|ac={AcRecoverySeen} highperf={HighPerformanceSeen} fanboost={FanBoostSeen}" + $"|tpt={TouchpadToggleSeen} sckb={SingleColorKbSeen} uni={UniOmniSeen}" + $"|pl={PowerLightSeen} blogo={BatteryLogoSeen} gw={GameWhitelistSeen}" + $"|cpuadv={CpuAdvancedPerformanceSeen} calibSeen={ColorCalibrationSeen}" + $"|ldSeen={LocalDimmingSeen} odSeen={LcdOverdriveSeen} dchz={DcHzSeen}";
	}

	internal static bool HasLightbarContent(JObject o)
	{
		string[] array = new string[2] { "type", "powerStatus" };
		foreach (string propertyName in array)
		{
			if (!string.IsNullOrWhiteSpace(o.GetValue(propertyName, StringComparison.OrdinalIgnoreCase)?.ToString()))
			{
				return true;
			}
		}
		return false;
	}

	internal static bool HasLightbarPresenceEvidence(JObject o)
	{
		string[] array = new string[3] { "powerStatus", "power", "light" };
		foreach (string propertyName in array)
		{
			JToken? token = o.GetValue(propertyName, StringComparison.OrdinalIgnoreCase);
			if (token == null || token.Type == JTokenType.Null)
			{
				continue;
			}
			string text = token.ToString().Trim();
			if (text.Length == 0 || text == "0")
			{
				continue;
			}
			return true;
		}
		return false;
	}

	internal static bool HasLogoLightEvidence(JObject o)
	{
		// 只认"开关/功率"类字段；brightNess 是亮度回显，缺灯机型也可能带默认值，不能单独作为存在性证据。
		string[] array = new string[3] { "powerStatus", "power", "light" };
		foreach (string propertyName in array)
		{
			if (!string.IsNullOrWhiteSpace(o.GetValue(propertyName, StringComparison.OrdinalIgnoreCase)?.ToString()))
			{
				return true;
			}
		}
		return false;
	}

	internal void SetIgpuOnlyStatusSupportForTests(bool? value)
	{
		IgpuOnlyStatusSupport = value;
	}

	public bool IsGpuActionAllowedByGeneration(string action)
	{
		return DisplayRoutePolicy.AllowsAction(DgpuGeneration, action, ThreeModeCapability);
	}

	private bool TryGetDirectOffsetRange(bool core, [NotNullWhen(true)] out GpuClockOffsetRange? range)
	{
		lock (_gpuOverclockLock)
		{
			if (_gpuOverclock == null)
			{
				range = null;
				return false;
			}
			range = (core ? _gpuOverclock.CoreOffset : _gpuOverclock.MemoryOffset);
			return range.IsAdjustable;
		}
	}

	internal async Task<bool> RequestCustomModePageStateAsync(TimeSpan? timeout = null)
	{
		long before = Interlocked.Read(in _fanTableVersion);
		TimeSpan timeout2 = timeout ?? TimeSpan.FromMilliseconds(4000L);
		using CancellationTokenSource cts = new CancellationTokenSource();
		Task<bool> arrived = WaitForStateAsync(() => FanTableVersion > before, timeout2, cts.Token);
		try
		{
			await Publish("Fan/Control", new Dictionary<string, object> { ["Action"] = "GETSTATUS" }).ConfigureAwait(continueOnCapturedContext: false);
			await Publish("Fan/Control", new Dictionary<string, object> { ["Action"] = "GET_FAN_SPEED_CURVE_SETTING" }).ConfigureAwait(continueOnCapturedContext: false);
			await Publish("LCHWOC/Control", new Dictionary<string, object> { ["Action"] = "GETSTATUS" }).ConfigureAwait(continueOnCapturedContext: false);
			return await arrived.ConfigureAwait(continueOnCapturedContext: false);
		}
		catch
		{
			cts.Cancel();
			throw;
		}
	}

	public bool CanSwitchGpuMode(int mode)
	{

		if (MROToolkit.Hardware.DeclarationRuntime.FeatureBlocked("gpuModeSwitch", "gcu", "ec", "wmi-mailbox"))
		{
			return false;
		}
		// UMI 30 系有显卡模式切换硬件，但能力位可能不上报；只放两档（混合/直连）。
		if (IsUmiMachine && IsGcuConnected && (mode == 1 || mode == 2))
		{
			return true;
		}
		return mode switch
		{
			0 => SupportsDgpuDirect || SupportsIgpuOnly,
			1 => SupportsDgpuDirect || SupportsIgpuOnly,
			2 => SupportsDgpuDirect,
			3 => SupportsIgpuOnly,
			_ => false,
		};
	}

	internal static bool IsRecognizedDgpuDirectStatus(string? status)
	{
		return ContainsAnyStatusToken(status, DgpuDirectStatusTokens);
	}

	internal static bool IsRecognizedIgpuOnlyStatus(string? status)
	{
		return ContainsAnyStatusToken(status, IgpuOnlyStatusTokens);
	}

	private static int ResolveIgpuOnlySaveMode(string? status)
	{
		string s = status?.ToUpperInvariant() ?? "";
		if (s.Contains("IGPU_ONLY_CONNECT_RB_ON") || s.Contains("IGPU_ONLY_ON"))
		{
			return 0;
		}
		if (s.Contains("IGPU_ONLY_CONNECT_RB_AUTO") || s.Contains("IGPU_ONLY_AUTO"))
		{
			return 3;
		}
		if (s.Contains("IGPU_ONLY_CONNECT_RB_OFF") || s.Contains("IGPU_ONLY_OFF"))
		{
			return 1;
		}
		return -1;
	}

	private static bool ContainsAnyStatusToken(string? status, string[] tokens)
	{
		if (string.IsNullOrWhiteSpace(status))
		{
			return false;
		}
		string text = status.ToUpperInvariant();
		foreach (string value in tokens)
		{
			if (text.Contains(value, StringComparison.Ordinal))
			{
				return true;
			}
		}
		return false;
	}

	// 反推出 mode 3(AUTO)/0/1 —— 那是 §9.6 的功能混淆：
	//   · GCU 的显示路由字段本就没有 AUTO 取值（只有 TOGGLE_ON / TOGGLE_OFF / TOGGLE_IGPU）
	//   · 核显省电有独立字段、独立功能与独立按钮（IgpuOnlySaveMode / SetIGpuOnlySaveMode），
	//     不该影响 GpuMode
	//   · 删除「自动切换显卡模式」后 mode 3 已无归宿；50 系把核显省电设为 AUTO 时，
	//     ...RB_AUTO 会让 GpuMode 变成 3，导致三档高亮与切换策略错乱
	// 因此：认不出就沿用上一次的已知模式。
	/// <summary>GCU 未上报显示路由时，从 UEFI NVRAM 的 OemDisplayMode 补读（30s 缓存）。</summary>
	private bool TryReadUefiGpuMode(out int mode)
	{
		mode = -1;
		long now = Environment.TickCount64;
		if (_uefiGpuModeCheckedTick != 0 && now - _uefiGpuModeCheckedTick < 30000)
		{
			mode = _uefiGpuMode;
			return mode >= 0;
		}
		_uefiGpuModeCheckedTick = now;
		try
		{
			if (!MROToolkit.Hardware.UefiGpuMux.TryRead(out int raw, out _, out _))
			{
				_uefiGpuMode = -1;
				return false;
			}
			MROToolkit.Gpu.GpuRoute? route = MROToolkit.Gpu.GpuRouteInference.DecodeOemDisplayMode((byte)raw, IsAmdPlatformForLimits);
			_uefiGpuMode = route.HasValue ? MROToolkit.Gpu.GpuRouteInference.ToGpuMode(route.Value) : -1;
			if (_uefiGpuMode >= 0)
			{
				Logger.WriteLineIfChanged("gpu-mode-uefi", $"GpuMode 由 UEFI NVRAM 补读：raw=0x{raw:X2} ⇒ mode={_uefiGpuMode}");
			}
			mode = _uefiGpuMode;
			return mode >= 0;
		}
		catch
		{
			_uefiGpuMode = -1;
			return false;
		}
	}

	/// <summary>GCU 状态包缺失时，用实际显示路由/NVRAM 补读一次 GpuMode。</summary>
	internal bool TrySyncGpuModeFromLocalReadback()
	{
		try
		{
			GpuRoute route = GpuRouteMonitor.Refresh().Route;
			int mode = GpuRouteInference.ToGpuMode(route);
			if (mode < 0 && TryReadUefiGpuMode(out int uefiMode))
			{
				mode = uefiMode;
			}
			if (mode < 0)
			{
				return false;
			}
			if (mode == GpuMode && GpuModeStatusVersion > 0)
			{
				return true;
			}
			GpuMode = mode;
			Interlocked.Increment(ref _gpuModeStatusVersion);
			Logger.WriteError("[gpu-mode] GCU 状态缺失 ⇒ 本地路由/NVRAM 补读 mode=" + mode);
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[gpu-mode] 本地补读失败：" + ex.Message);
			return false;
		}
	}

	internal static int ResolveGpuModeStatus(int currentMode, string? directStatus)
	{
		string text = directStatus?.ToUpperInvariant() ?? "";
		if (text == "DGPU_DIRECT_CONNECT_TOGGLE_ON" || text.Contains("DIRECT_CONNECT_ON") || text.Contains("DIRECT_CONNECTION_ON"))
		{
			return 2;
		}
		if (text == "DGPU_DIRECT_CONNECT_TOGGLE_IGPU" || text.Contains("DIRECT_CONNECT_IGPU"))
		{
			return 0;
		}
		if (text == "DGPU_DIRECT_CONNECT_TOGGLE_OFF" || text.Contains("DIRECT_CONNECT_OFF") || text.Contains("DIRECT_CONNECTION_OFF"))
		{
			return 1;
		}
		return currentMode;
	}
	// 强冷可见性 = 旧判据（GCU 能力位 / 宝龙达）**或** 无界 APU（GCU 后端；入口恢复，避免能力位刷新前被永久隐藏）。
	internal static readonly string[] QuickSwitchKeys = new string[27]
	{
		"touchpad", "wifi", "bt", "webcam", "winkey", "fnkey", "capslock", "numpad", "osd", "usb",
		"deepsleep", "copilot", "acrecovery", "highperf", "fanboost", "apuboost", "lightbar", "logolight",
		"touchpadtoggle", "singlecolorkb", "uni", "omni", "powerlight", "batterylogo", "gamewhitelist", "cpuadvperf", "backlightalways"
	};
	// <para> 与 SwitchQuick 实现同源维护；FunctionVerifier 自检用它找「可见但静默失败」的缺口 </para>
	internal static bool HasQuickSwitchDispatch(string key)
	{
		switch (key)
		{
		case "touchpad":
		case "wifi":
		case "bt":
		case "webcam":
		case "winkey":
		case "fnkey":
		case "backlightalways":
		case "capslock":
		case "numpad":
		case "osd":
		case "highperf":
		case "apuboost":
			return true;
		case "usb":
			// 30 系 NUC/UMI 的关机 USB 供电走 Setting/Control 的 USB_CHARGER_ON/OFF；

			return true;
		case "fanboost":
		case "micmute":
		case "deepsleep":
		case "gamewhitelist":
		case "cpuadvperf":
		case "lightbar":
		case "logolight":
			return true;
		case "copilot":
		case "acrecovery":
		case "batterylogo":
		case "touchpadtoggle":
		case "singlecolorkb":
		case "uni":
		case "omni":
		case "powerlight":
			return true;
		default:
			return false;
		}
	}
	internal bool SupportsFanBoostQuickSwitch
	{
		get
		{
			if (IsIp3Mold)
				return SupportsFanBoost;

			if (MROToolkit.Hardware.DeclarationRuntime.Flag("fanBoost", "blocked"))
			{
				return false;
			}
			bool oldPredicate = SupportsFanBoost || UsesBaolongda;
			// NUC/UMI 与同方 EC-only 的强冷都走本地 EC 0x751 bit6，不依赖 GCU 能力位。
			// EC-only 由门控（TongfangEc 声明 FanBoost=Supported/Local）决定，旧判据只在 Unknown 时兜底。

			//   EC-only 机型 0x751 同时承载档位信息，把它当"强冷可用"曾把入口放给没有独立强冷位的机型。

			bool ecClampReady = AcpiDriverEc.TryReadByte(0x751, out _);
			bool legacyVisible = oldPredicate || WujieSmuApu || IsNucUmiFamily;
			bool visible = legacyVisible;
			string declared = "n/a";
			try
			{
				MROToolkit.Hardware.Architecture.FeatureDecision decision =
					MROToolkit.Hardware.Architecture.FeatureGate.Get(
						MROToolkit.Hardware.Architecture.FeatureId.FanBoost, this);
				visible = MROToolkit.Hardware.Architecture.FeatureGate.Resolve(decision, legacyVisible);
				declared = decision.State + "/" + decision.Channel;
			}
			catch (Exception ex)
			{
				Logger.WriteLine("[fan] 强冷可见性：门控取值失败，按旧判据处理：" + ex.Message);
			}
			string message = "[fan] 强冷可见性：backend=" + ActiveBackend + " · caps.FanBoost=" + Capabilities.FanBoost
				+ " · 旧判据=" + oldPredicate + " · EC clamp 可读=" + ecClampReady + " · 声明=" + declared + " ⇒ visible=" + visible;
			if (Logger.TryMarkChanged("fan-boost-visible", message))
			{
				Logger.WriteError(message);
			}

			if (visible && !FanWriter.TakeoverWriteAllowed(out string fanBlockReason))
			{
				visible = false;
				Logger.WriteLineIfChanged("fan-boost-write-blocked",
					"[fan] 强冷入口不收： " + fanBlockReason);
			}
			return visible;
		}
	}
	public bool SupportsQuickSwitch(string key)
	{
		if (IsIp3Mold && key == "fanboost")
			return SupportsFanBoostQuickSwitch;
		if (IsIp3Mold && IsIp3KeyboardSwitch(key))
			return TryGetIp3KeyboardSwitch(key, out _);

		return key switch
		{
			"touchpad" => true,
			"wifi" => WifiSeen || (UsesBaolongda && RadioSwitch.Available(RadioSwitchKind.Wifi)),
			"bt" => BluetoothSeen || (UsesBaolongda && RadioSwitch.Available(RadioSwitchKind.Bluetooth)),
			// 现在只读**缓存值**（HasCameraCached，未探测 = false， 不枚举）；
			"webcam" => WebcamSeen || (UsesBaolongda && (CameraPnpControl.HasCameraCached || CameraPrivacy.Available)) || IsNucUmiFamily,
			"winkey" => WinKeySeen || IsNucUmiFamily,
			"fnkey" => FnKeySeen || UsesBaolongda || IsNucUmiFamily,

			//   宝龙达的 WMI 功能号表（8 起）里只有 `FnLock=11` / `TPLock=12`，没有它们；
			//   它们本来就是键盘自身的锁定键 ⇒ 由 Windows 的键盘状态机负责，靠"模拟一次按键"切换
			//   （实现见 `MROToolkit.Helpers.NativeLockKey`：只调 user32 的

			"capslock" => true,
			"numpad" => NumpadSeen || UsesBaolongda,
			"osd" => true,

			"usb" => !UsesBaolongda && !DeclarationRuntime.FeatureBlocked("usbCharge", "ec", "mqtt"),
			"deepsleep" => DeepSleepSeen,
			"copilot" => CopilotSeen || XingyaoQuickSwitch.IsApplicable(this),

			"acrecovery" => !DeclarationRuntime.FeatureBlocked("acRecovery", "ec")
				&& (Capabilities.AcRecovery || AcRecoverySeen || IsNucUmiFamily),

			"highperf" => true,

		"fanboost" => SupportsFanBoostQuickSwitch,
		"apuboost" => CpuVendor.IsAmd,
			"lightbar" => SupportsLightbar,
			"logolight" => SupportsLogoLight,
			"touchpadtoggle" => TouchpadToggleSeen,
			"singlecolorkb" => SingleColorKbSeen,
			"uni" => UniOmniSeen,
			"omni" => UniOmniSeen,
			"powerlight" => PowerLightSeen,
			"batterylogo" => BatteryLogoSeen,
			"gamewhitelist" => GameWhitelistSeen,
			"cpuadvperf" => CpuAdvancedPerformanceSeen && SupportsOverclockMenu,
			"micmute" => MicrophoneService.Available,
			_ => false,
		};
	}

	public bool IsLcStatusFresh(TimeSpan maximumAge, long now = -1L)
	{
		long num = Interlocked.Read(in _lcStatusReceivedAt);
		if (num == 0L)
		{
			return false;
		}
		return (double)(((now >= 0) ? now : Environment.TickCount64) - num) <= maximumAge.TotalMilliseconds;
	}

	public bool IsTemperatureFresh(TimeSpan maximumAge, long now = -1L)
	{
		long current = ((now >= 0) ? now : Environment.TickCount64);
		long receivedAt = Interlocked.Read(in _cpuInfoReceivedAt);
		long receivedAt2 = Interlocked.Read(in _gpuInfoReceivedAt);
		if (!Within(receivedAt))
		{
			return Within(receivedAt2);
		}
		return true;
		bool Within(long num)
		{
			if (num != 0L)
			{
				return (double)(current - num) <= maximumAge.TotalMilliseconds;
			}
			return false;
		}
	}

	public bool IsSensorInfoFresh(bool cpu, TimeSpan maximumAge, long now = -1L)
	{
		long num = (cpu ? Interlocked.Read(in _cpuInfoReceivedAt) : Interlocked.Read(in _gpuInfoReceivedAt));
		if (num == 0L)
		{
			return false;
		}
		return (double)(((now >= 0) ? now : Environment.TickCount64) - num) <= maximumAge.TotalMilliseconds;
	}

	public bool IsFanInfoFresh(TimeSpan maximumAge, long now = -1L)
	{
		long num = Interlocked.Read(in _fanInfoReceivedAt);
		if (num == 0L)
		{
			return false;
		}
		return (double)(((now >= 0) ? now : Environment.TickCount64) - num) <= maximumAge.TotalMilliseconds;
	}

	internal void MarkCpuInfoReceived()
	{
		Interlocked.Exchange(ref _cpuInfoReceivedAt, Environment.TickCount64);
	}

	internal void MarkGpuInfoReceived()
	{
		Interlocked.Exchange(ref _gpuInfoReceivedAt, Environment.TickCount64);
	}

	internal void MarkExternalGpuTemp(int celsius)
	{
		if (celsius <= 0)
		{
			return;
		}
		GpuTemp = celsius;
		Interlocked.Exchange(ref _gpuInfoReceivedAt, Environment.TickCount64);
	}

	internal void MarkExternalCpuTemp(int celsius)
	{
		if (celsius <= 0)
		{
			return;
		}
		CpuTemp = celsius;
		Interlocked.Exchange(ref _cpuInfoReceivedAt, Environment.TickCount64);
	}

	internal void MarkFanInfoReceived()
	{
		Interlocked.Exchange(ref _fanInfoReceivedAt, Environment.TickCount64);
	}

	internal int Pl4ToWire(int watts)
	{
		return ModeDetailEncoding.Pl4WireWatts(watts, UsesAmdPowerFields, Pl4Scale);
	}

	internal int Pl4Effective(int watts)
	{
		if (!UsesAmdPowerFields)
		{
			return Pl4ToWire(watts) * Pl4Scale;
		}
		return watts;
	}

	// 空值一律显示 n/a（不把 null 直接拼进日志）；换行压成空格、超长截断，
	// 保证“一次断开 = 一行日志”，不会被日志切行。
	private static string MqttDiagText(string? value)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			return "n/a";
		}
		string text = value.Replace('\r', ' ').Replace('\n', ' ');
		return (text.Length <= 300) ? text : (text.Substring(0, 300) + "…");
	}

	// 异常取“类型: 消息”（含 InnerException），无异常显示 n/a。

	// SocketException 时补记 SocketError（被 RST 时典型是 ConnectionReset / 10054）；
	// 只有加长、没有改写既有文案判据。
	private static string MqttDiagExceptionText(Exception? exception)
	{
		if (exception == null)
		{
			return "n/a";
		}
		string text = exception.GetType().Name + ": " + MqttDiagText(exception.Message);
		Exception? inner = exception.InnerException;
		int depth = 0;
		while (inner != null && depth < 2)
		{
			text = text + " <- " + inner.GetType().Name + ": " + MqttDiagText(inner.Message);
			inner = inner.InnerException;
			depth++;
		}
		if (inner != null)
		{
			text += " <- …(内层更深)";
		}
		SocketError? socketError = MqttDiagSocketError(exception);
		if (socketError.HasValue)
		{
			text = text + " [SocketError=" + socketError.Value + "/" + (int)socketError.Value + "]";
		}
		return text;
	}

	// 沿 InnerException 链找第一处 SocketException 的 SocketError（判断是否被 RST）。
	private static SocketError? MqttDiagSocketError(Exception? exception)
	{
		for (Exception? current = exception; current != null; current = current.InnerException)
		{
			if (current is SocketException socketException)
			{
				return socketException.SocketErrorCode;
			}
		}
		return null;
	}

	/// <summary>
	/// 把本会话切到**老机型后端**：替换能力位为"仅内置性能档"的最小集、起 3 s 定时刷新、
	/// 立刻读一次档位，然后对外宣布"连接就绪"（对照 A-22 里 ConnectAsync 先探那一段）。
	/// </summary>
	private async Task ApplyLegacyBackendAsync(LegacyMifsWmi legacy)
	{
		_activeBackend = MechrevoBackendKind.LegacyMifs;

		LogNonBaolongdaPeriodicGateOnce("LegacyMifs");

		Capabilities = new MechrevoDeviceCapabilities
		{
			ProjectId = "MICommonInterface",
			IsMechrevo = true,
			ProfileAvailable = true,
			TurboMode = true,
			AmdPlatform = PawnIO.CpuInfo.IsAMD
		};
		// 计划书 :704 的验收标准 4：日志出现这一行。
		Logger.WriteLine("Hardware backend: legacy MICommonInterface; built-in modes only.");
		_legacyTimer = new Timer(delegate
		{
			_ = RefreshLegacyModeAsync();
			// 但仍是纯空转调用，其中 ApplyBaolongdaFanCurveStep 还会打"未验证"日志 ）
			if (UsesBaolongda)
			{
				RefreshBaolongdaSensors();
				RefreshBaolongdaSwitchStates();
				RunBaolongdaFanCurveTick();
			}
		}, null, LegacyRefreshIntervalMs, LegacyRefreshIntervalMs);
		await RefreshLegacyModeAsync().ConfigureAwait(continueOnCapturedContext: false);
		RaiseIsolated(CapabilitiesChanged, "CapabilitiesChanged");
		NotifyConnectionReady();
	}

	internal async Task<bool> RefreshLegacyModeAsync(CancellationToken ct = default(CancellationToken))
	{

		if (!UsesBuiltInModes || _disposed)
		{
			return false;
		}
		await _legacyRefreshGate.WaitAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
		try
		{
            LegacyMifsSnapshot? snapshot = await Task.Run(ReadBuiltInMode, ct).ConfigureAwait(false);
            return snapshot is { } mode && ApplyBuiltInModeSnapshot(mode)
                && (!UsesIp3Wmi || mode.OperatingMode >= 0);
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			Logger.WriteLineIfChanged("legacy-mifs-read", "Legacy MIFS read failed: " + ex.Message);
			return false;
		}
		finally
		{
			_legacyRefreshGate.Release();
		}
	}

    private bool ApplyBuiltInModeSnapshot(LegacyMifsSnapshot snapshot)
    {
        bool changed;
        lock (_legacyStateGate)
        {
            if (_disposed || snapshot.Version <= _legacySnapshotVersion)
                return IsConnected;
            _legacySnapshotVersion = snapshot.Version;
            changed = OperatingMode != snapshot.OperatingMode;
            if (UsesIp3Wmi && changed && OperatingMode >= 0 && snapshot.OperatingMode >= 0)
                _ip3SoftwareCustomActive = false;
            OperatingMode = snapshot.OperatingMode;
            FanStatusSeen = true;
        }
        if (UsesIp3Wmi && !changed) return true;
        if (changed && (!UsesIp3Wmi || snapshot.OperatingMode >= 0))
            RaiseIsolated(ModeChanged, "ModeChanged", snapshot.OperatingMode);
        RaiseIsolated(StateChanged, "StateChanged", "Fan/Status");
        RaiseIsolated(DataChanged, "DataChanged");
        return true;
    }

	internal async Task<bool> SwitchLegacyModeAsync(int operatingMode, CancellationToken ct)
	{
		if (!UsesBuiltInModes || operatingMode < 0 || operatingMode > 2)
		{
			return false;
		}
		bool confirmed = await SwitchBuiltInModeAsync(operatingMode, ct).ConfigureAwait(continueOnCapturedContext: false);
		if (UsesIp3Wmi && confirmed) _ip3SoftwareCustomActive = false;
		bool readback = await RefreshLegacyModeAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
		return confirmed && (!UsesIp3Wmi || readback) && OperatingMode == operatingMode;
	}

	// ══════════════════════════════════════════════════════════════════════════

	//

	//     · 同一个 `root\WMI:MICommonInterface`、同一个实例
	//     · 同样 `InData[1]` = 250/251、`InData[3]` = 功能号 8

	// ══════════════════════════════════════════════════════════════════════════

	private LegacyMifsSnapshot? ReadBuiltInMode()
	{
		if (_ip3Wmi is Ip3Wmi ip3) return ip3.ReadMode();
		BaolongdaWmi baolongda = _baolongda?.Wmi;
		if (baolongda != null)
		{
			return baolongda.ReadMode();
		}
		LegacyMifsWmi legacy = _legacyMifs;
		if (legacy != null)
		{
			return legacy.ReadMode();
		}
		throw new InvalidOperationException("没有任何「内置档位」后端在管事。");
	}

	private Task<bool> SwitchBuiltInModeAsync(int operatingMode, CancellationToken ct)
	{
		if (_ip3Wmi is Ip3Wmi ip3) return ip3.SetModeAsync(operatingMode, ct);
		BaolongdaWmi baolongda = _baolongda?.Wmi;
		if (baolongda != null)
		{
			return baolongda.SwitchModeAsync(operatingMode, ct);
		}
		LegacyMifsWmi legacy = _legacyMifs;
		if (legacy != null)
		{
			return legacy.SwitchModeAsync(operatingMode, ct);
		}
		return Task.FromResult(result: false);
	}

	// ══════════════════════════════════════════════════════════════════════════

	//

	//

	// ══════════════════════════════════════════════════════════════════════════

	internal void SyncLogoLightQuickSwitch(bool on, string source)
	{
		SyncBaolongdaQuickSwitch("logolight", on ? 1 : 0);

		Logger.WriteLineIfChanged("logo-state-sync", $"[logo] 状态同步 ⇒ {(on ? "on" : "off")}（来源：{source}）");
	}

	internal bool TrySetLogoLightViaBackend(bool on, out bool confirmed)
	{
		confirmed = false;
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null || _disposed)
		{
			return false;
		}
		try
		{
			if (!wmi.TrySetLogoLight(on))
			{
				Logger.WriteLine("宝龙达 LOGO 灯：⭐ 写入失败（详见上一行）⇒ 本次未生效");
				return true;
			}

			bool readbackSeen = false;
			bool readbackValue = false;
			for (int attempt = 0; attempt < 5; attempt++)
			{
				if (wmi.TryReadLogoLight(out bool current))
				{
					readbackSeen = true;
					readbackValue = current;
					if (current == on)
					{
						confirmed = true;
						Logger.WriteLine($"宝龙达 LOGO 灯：⭐ 已{(on ? "点亮" : "熄灭")}并回读确认 ✅（第 {attempt + 1} 次）");

						SyncLogoLightQuickSwitch(on, "功能号15 回读确认");
						return true;
					}
				}
				Thread.Sleep(150);
			}

			if (readbackSeen)
			{
				SyncLogoLightQuickSwitch(readbackValue, "功能号15 回读（与目标不一致）");
			}
			Logger.WriteLine($"宝龙达 LOGO 灯：⚠️ 写入完成但 {(5 * 150)} ms 内**回读不一致** ⇒ 如实报告未确认 ⚠️");
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达 LOGO 灯：⭐ 操作异常（已吞掉，不影响别处）：" + ex.Message);
			return true;
		}
	}

	internal bool TrySetLightPowerViaBackend(string topic, bool on, out bool confirmed)
	{
		confirmed = false;
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null || _disposed)
		{
			return false;
		}

		if (string.Equals(topic, "HidLightbar_Logo/Ctrl", StringComparison.Ordinal))
		{
			bool logoHandled = TrySetLogoLightViaBackend(on, out confirmed);
			if (logoHandled && confirmed)
			{

				//      ⇒ `ConfirmLightPower` 的 180 ms／500 ms／700 ms 等待**等不到**它 ❌ ⇒ 它去发 MQTT

				//      `SyncLogoLightQuickSwitch`（含 `[logo] 状态同步` 日志）⇒ 下面这句现在只是**兜底**

				SyncBaolongdaQuickSwitch("logolight", on ? 1 : 0);
			}
			return logoHandled;
		}

		if (!string.Equals(topic, "Keyboard/Ctrl", StringComparison.Ordinal))
		{
			return false;
		}
		try
		{
			if (!on)
			{

				if (!TrySetKeyboardLightingViaBackend(false, 0, 0, out confirmed))
				{
					return false;
				}
				// （30 系）：开关镜像只认 EC 0x1807；读不到就保留上一次（ 不凭 WMI16 恢复 ON）
				if (DgpuGeneration == DgpuGenerationKind.Gen30 && UsesBaolongda)
				{
					if (TryReadKeyboardPowerFromEc(out bool ecOff, out int ecOffValue))
					{
						TraceKeyboardPowerWrite(ecOff, "关灯后-EC回读");
						KeyboardPower = ecOff;
						confirmed = !ecOff;
						Logger.WriteError($"[kbd] 30 系关灯后开关状态：EC 0x1807=0x{ecOffValue:X2} ⇒ {(ecOff ? "ON" : "OFF")}"
							+ $" · confirmed={confirmed}");
					}
					else
					{
						Logger.WriteError("[kbd] 30 系关灯后 EC 0x1807 读不到 ⇒ 保留上一次开关状态（⛔ 不凭 WMI16 改）");
					}
				}
				// （40 系）：开关镜像只认 WMI18；读不到保留上一次（ 不凭 WMI16）
				if (DgpuGeneration == DgpuGenerationKind.Gen40 && UsesBaolongda)
				{
					if (TryReadKeyboardPowerFromWmi18(out bool wmi18Off, out int wmi18OffLevel))
					{
						TraceKeyboardPowerWrite(wmi18Off, "40系关灯后-WMI18回读");
						KeyboardPower = wmi18Off;
						confirmed = !wmi18Off;
						Logger.WriteError($"[kbd] 宝龙达 40 系关灯后开关状态：WMI18={wmi18OffLevel} ⇒ {(wmi18Off ? "ON" : "OFF")}"
							+ $" · confirmed={confirmed}");
					}
					else
					{
						Logger.WriteError("[kbd] 宝龙达 40 系关灯后 WMI18 读不到 ⇒ 保留上一次开关状态（⛔ 不凭 WMI16 改）");
					}
				}
				return true;
			}
			else
			{

				LightChannelSettings stored = LightingSettingsStore.Load("Keyboard/Ctrl", "Single");
				int defaultArgb = stored.EffectiveColorArgb();
				int defaultBrightness = Math.Clamp(Math.Max(1, stored.Light), 1, EffectiveKeyboardBrightnessMax());
				// 现在：已保存效果 → 模式；彩虹（1）⇒ 统一写入入口会启动**软件刷色**
				byte powerOnMode = 2;
				if (TryMapBaolongdaKeyboardMode(stored.Effect, out byte mappedMode) && mappedMode != 0)
				{
					powerOnMode = mappedMode;
				}
				Logger.WriteError($"宝龙达 灯光：⭐ 本入口只带开关（topic={topic}）⇒ 点亮**沿用已保存颜色/效果**"
					+ $"（#{(defaultArgb & 0xFFFFFF):X6} · 效果={stored.Effect} ⇒ 模式 {powerOnMode}"
					+ $" · 界面亮度 {stored.Light} ⇒ 硬件 {defaultBrightness}/{EffectiveKeyboardBrightnessMax()}）✅"
					+ " —— ⭐ 界面若另有配色/亮度入口，那条会各自下发 ✅");
				if (!TrySetKeyboardLightingViaBackend(true, defaultArgb, defaultBrightness, powerOnMode, out confirmed))
				{
					return false;
				}

			}

			if (DgpuGeneration == DgpuGenerationKind.Gen30 && UsesBaolongda)
			{
				if (TryReadKeyboardPowerFromEc(out bool ecOn, out int ecValue))
				{
					TraceKeyboardPowerWrite(ecOn, "开灯后-EC回读");
					KeyboardPower = ecOn;
					confirmed = ecOn == on;
					Logger.WriteError($"[kbd] 30 系开关确认：EC 0x1807=0x{ecValue:X2} ⇒ {(ecOn ? "ON" : "OFF")}"
						+ $"（目标={(on ? "开" : "关")} · confirmed={confirmed}）");
					return true;
				}

				Logger.WriteError("[kbd] 30 系开关确认：EC 0x1807 读不到 ⇒ 保留上一次状态（⛔ 不凭 WMI16 改）");
				return true;
			}
			// （40 系）：开关镜像只认 WMI18（WMI16 恒 2，不能拿来判「开」）
			if (DgpuGeneration == DgpuGenerationKind.Gen40 && UsesBaolongda)
			{
				if (TryReadKeyboardPowerFromWmi18(out bool wmi18On, out int wmi18Level))
				{
					TraceKeyboardPowerWrite(wmi18On, "40系开灯后-WMI18回读");
					KeyboardPower = wmi18On;
					confirmed = wmi18On == on;
					Logger.WriteError($"[kbd] 宝龙达 40 系开关确认：WMI18={wmi18Level} ⇒ {(wmi18On ? "ON" : "OFF")}"
						+ $"（目标={(on ? "开" : "关")} · confirmed={confirmed}）");
					return true;
				}
				Logger.WriteError("[kbd] 宝龙达 40 系开关确认：WMI18 读不到 ⇒ 保留上一次状态（⛔ 不凭 WMI16 改）");
				return true;
			}
			for (int attempt = 0; attempt < 5; attempt++)
			{
				if (wmi.TryReadByte(BaolongdaWmi.Function.RgbKeyboardMode, out byte mode) && mode != 255)
				{
					bool actual = mode != 0;
					TraceKeyboardPowerWrite(actual, "开关确认-WMI16回读(non30)");
					KeyboardPower = actual;
					confirmed = actual == on;
					Logger.WriteError($"宝龙达 灯光：⭐ 键盘灯电源已{(on ? "开" : "关")}并回读确认"
						+ $"（⭐ 功能号 16 模式={mode} · ⭐ 实际={(actual ? "开" : "关")} · ⭐ 第 {attempt + 1} 次）"
						+ (confirmed ? " ✅" : " ⚠️ 与目标不一致 ⇒ 如实报告未确认 ⚠️"));
					return true;
				}
				Thread.Sleep(150);
			}
			Logger.WriteError($"宝龙达 灯光：⚠️ 键盘灯电源写入完成但 {5 * 150} ms 内读不到模式"
				+ "（⭐ 功能号 16）⇒ 如实报告未确认 ⚠️（⭐ 本地镜像保持不变、⛔ 不编造状态 ✅）");
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteError("宝龙达 灯光：⭐ 操作异常（已吞掉，不影响别处）：" + ex.Message);
			return true;
		}
	}

	internal bool TryConfirmLightPowerViaBackend(string topic, bool on, out bool confirmed)
	{
		confirmed = false;
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null || _disposed)
		{
			return false;
		}
		try
		{
			if (string.Equals(topic, "Keyboard/Ctrl", StringComparison.Ordinal))
			{
				// 门控：**必须同时是宝龙达**（同方 30 系也 Gen30， 不进 EC）
				if (DgpuGeneration == DgpuGenerationKind.Gen30 && UsesBaolongda)
				{
					if (TryReadKeyboardPowerFromEc(out bool ecOn, out int ecValue))
					{
						TraceKeyboardPowerWrite(ecOn, "TryConfirm-topic-EC回读");
						KeyboardPower = ecOn;
						confirmed = ecOn == on;
						Logger.WriteError($"[kbd] 30 系开关确认（topic）：EC 0x1807=0x{ecValue:X2} ⇒ {(ecOn ? "ON" : "OFF")}"
							+ $"（目标={(on ? "开" : "关")} · confirmed={confirmed}）");
						return true;
					}

					Logger.WriteError("[kbd] 30 系开关确认（topic）：EC 0x1807 读不到 ⇒ 保留上一次状态（⛔ 不凭 WMI16 改）");
					return true;
				}
				// （40 系）：开关确认只认 WMI18（WMI16 恒 2，不能判「开」）
				if (DgpuGeneration == DgpuGenerationKind.Gen40 && UsesBaolongda)
				{
					if (TryReadKeyboardPowerFromWmi18(out bool wmi18On, out int wmi18Level))
					{
						TraceKeyboardPowerWrite(wmi18On, "TryConfirm-topic-WMI18回读");
						KeyboardPower = wmi18On;
						confirmed = wmi18On == on;
						Logger.WriteError($"[kbd] 宝龙达 40 系开关确认（topic）：WMI18={wmi18Level} ⇒ {(wmi18On ? "ON" : "OFF")}"
							+ $"（目标={(on ? "开" : "关")} · confirmed={confirmed}）");
						return true;
					}
					Logger.WriteError("[kbd] 宝龙达 40 系开关确认（topic）：WMI18 读不到 ⇒ 保留上一次状态（⛔ 不凭 WMI16 改）");
					return true;
				}

				if (wmi.TryReadByte(BaolongdaWmi.Function.RgbKeyboardMode, out byte mode) && mode != 255)
				{
					bool actual = mode != 0;
					TraceKeyboardPowerWrite(actual, "TryConfirm-topic-WMI16回读");
					KeyboardPower = actual;
					confirmed = actual == on;
					return true;
				}
				return true;
			}
			if (string.Equals(topic, "HidLightbar_Logo/Ctrl", StringComparison.Ordinal))
			{
				if (wmi.TryReadLogoLight(out bool logoOn))
				{

					SyncLogoLightQuickSwitch(logoOn, "功能号15 回读确认");
					confirmed = logoOn == on;
					return true;
				}
				return true;
			}
			return false;
		}
		catch (Exception ex)
		{
			Logger.WriteError("宝龙达 灯光：⭐ 确认分派异常（已吞掉，不影响别处）：" + ex.Message);
			return true;
		}
	}

	internal bool HandlesLightTopicViaBackend(string topic)
	{
		if (_baolongda?.Wmi == null || _disposed || string.IsNullOrEmpty(topic))
		{
			return false;
		}
		return string.Equals(topic, "Keyboard/Ctrl", StringComparison.Ordinal)
			|| string.Equals(topic, "HidLightbar_Logo/Ctrl", StringComparison.Ordinal);
	}

	internal bool TrySetLightEffectViaBackend(string topic, string effect, int light, int? colorArgb, out bool confirmed)
	{
		confirmed = false;
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null || _disposed)
		{
			return false;
		}
		if (string.IsNullOrEmpty(topic))
		{
			return false;
		}
		try
		{

			bool off = IsLightEffectOff(effect) || light <= 0;

			if (topic.IndexOf("Logo", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				if (!off)
				{
					Logger.WriteError("宝龙达 LOGO 灯：⭐ 本机只有【开 ／ 关】（⭐ 功能号 15）⚠️ ⇒ 界面给的效果「"
						+ effect + "」／亮度 " + light + " ⭐ **没有对应字段 ⇒ 已忽略** ✅");
				}
				return TrySetLogoLightViaBackend(!off, out confirmed);
			}

			if (!topic.StartsWith("Keyboard/", StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}
			if (off)
			{

				return TrySetKeyboardLightingViaBackend(false, 0, 0, 0, out confirmed);
			}
			else
			{

				int argb;
				if (colorArgb.HasValue)
				{
					argb = colorArgb.Value & 0xFFFFFF;
				}
				else if (TryReadKeyboardColorViaBackend(wmi, out int currentArgb))
				{
					argb = currentArgb;
					Logger.WriteError("宝龙达 键盘灯效：⭐ 界面没给颜色 ⇒ ⭐ **沿用当前回读值** #"
						+ argb.ToString("X6") + " ✅（⛔ 不拿白色去冲掉用户已设的色 ✅）");
				}
				else
				{

					LightChannelSettings storedColor = LightingSettingsStore.Load("Keyboard/Ctrl", "Single");
					argb = storedColor.EffectiveColorArgb();
					Logger.WriteError("宝龙达 键盘灯效：⚠️ 界面没给颜色、⭐ 回读也读不到当前值 ⇒"
						+ " 用**已保存的用户颜色** #" + (argb & 0xFFFFFF).ToString("X6") + " ✅（⛔ 不再硬编码白色 ✅）");
				}

				byte mode;
				if (!TryMapBaolongdaKeyboardMode(effect, out mode))
				{
					mode = 2;
					Logger.WriteError("宝龙达 键盘灯效：⚠️ 效果「" + effect + "」**没有对应的固件模式** ⇒ ⭐ 降级为固定色（模式 2）✅"
						+ "（⭐ 本机固件可写的模式只有 自动循环／固定色 两种 ⚠️；"
						+ "⭐ speed/direction 在宝龙达协议里没有对应字段 ⇒ ⭐ 已忽略 ✅）");
				}

				int brightness = BaolongdaBrightnessFromUi(light);
				if (light < 0 || light > 4)
				{
					Logger.WriteError("宝龙达 键盘灯效：⭐ 亮度 " + light + " 超出界面范围（0~4）⇒ ⭐ **夹紧到 "
						+ brightness + "**（⭐ 宝龙达硬件只有 0~3 共 4 级、且 0 ＝ 灭 ✅）");
				}
				if (!TrySetKeyboardLightingViaBackend(true, argb, brightness, mode, out confirmed))
				{
					return false;
				}
				return true;
			}

		}
		catch (Exception ex)
		{
			Logger.WriteError("宝龙达 键盘灯效：⭐ 操作异常（已吞掉，不影响别处）：" + ex.Message);
			return true;
		}
	}

	internal static bool IsLightEffectOff(string? effect)
	{
		return string.IsNullOrWhiteSpace(effect)
			|| effect.Equals("Off", StringComparison.OrdinalIgnoreCase)
			|| effect.Equals("None", StringComparison.OrdinalIgnoreCase);
	}

	private static bool TryReadKeyboardColorViaBackend(BaolongdaWmi wmi, out int argb)
	{
		argb = 0;
		if (!wmi.TryReadBytesChecked(BaolongdaWmi.Function.RgbKeyboardColor, 3, out byte[] rgb)
			|| rgb == null || rgb.Length < 3)
		{
			return false;
		}
		argb = (rgb[0] << 16) | (rgb[1] << 8) | rgb[2];
		return true;
	}

	internal bool TryReadLogoLightViaBackend(out bool on)
	{
		on = false;
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null || _disposed)
		{
			return false;
		}
		try
		{
			return wmi.TryReadLogoLight(out on);
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达 LOGO 灯：⭐ 读取异常：" + ex.Message);
			return false;
		}
	}

	internal bool TryReadKeyboardLightingViaBackend(out bool on, out int mode, out int brightness, out string detail)
	{
		on = false;
		mode = -1;
		brightness = -1;
		detail = string.Empty;
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null || _disposed)
		{
			detail = "宝龙达后端不可用";
			return false;
		}

		if (UsesBaolongda && DgpuGeneration == DgpuGenerationKind.Gen30)
		{
			string ecStateMessage = "[kbd] 30 系宝龙达：开关状态=亮度（EC 0x1807）";
			if (Logger.TryMarkChanged("kbd30-state-source", ecStateMessage))
			{
				Logger.WriteError(ecStateMessage);
			}
		}
		else if (!UsesBaolongda)
		{
			string nonBaolongdaMessage = "[kbd] 非宝龙达：沿用原 WMI/GCU 判据（⛔ 不读 EC）";
			if (Logger.TryMarkChanged("kbd-nonbd-state-source", nonBaolongdaMessage))
			{
				Logger.WriteError(nonBaolongdaMessage);
			}
		}
		try
		{
			// EC 读不到 ⇒ 返回 false（调用方保留上一次状态； 绝不凭 WMI16 恢复 ON）
			if (TryReadKeyboardPowerFromEc(out bool ecOn, out int ecValue))
			{
				on = ecOn;
				detail = $"30 系判据：EC 0x1807=0x{ecValue:X2} ⇒ {(ecOn ? "ON" : "OFF")}（⛔ 忽略 WMI16/18）";
				return true;
			}
			if (DgpuGeneration == DgpuGenerationKind.Gen30 && UsesBaolongda)
			{
				detail = "30 系 EC 0x1807 读不到 ⇒ 保留上一次状态（⛔ 不凭 WMI16/18 判开关）";
				return false;
			}
			if (DgpuGeneration == DgpuGenerationKind.Gen40 && UsesBaolongda)
			{
				if (TryReadKeyboardPowerFromWmi18(out bool wmi18On, out int wmi18Level))
				{
					on = wmi18On;
					detail = $"宝龙达 40 系：开关状态=亮度（WMI18={wmi18Level} ⇒ {(wmi18On ? "ON" : "OFF")}；⛔ 不用 16）";
					return true;
				}
				detail = "40 系 WMI18 读不到 ⇒ 保留上一次状态（⛔ 不凭 WMI16 判开关）";
				return false;
			}
			bool modeRead = wmi.TryReadByte(BaolongdaWmi.Function.RgbKeyboardMode, out byte modeValue) && modeValue != 255;
			bool brightRead = wmi.TryReadByte(BaolongdaWmi.Function.RgbKeyboardBrightness, out byte brightValue) && brightValue != 255;
			if (modeRead)
			{
				mode = modeValue;
			}
			if (brightRead)
			{
				brightness = brightValue;
			}
			if (!modeRead && !brightRead)
			{
				detail = "功能号 16/18 都读不到";
				return false;
			}

			on = modeRead && brightRead && modeValue != 0 && brightValue > 0;
			detail = "16=" + (modeRead ? modeValue.ToString() : "读不到")
				+ " · 18=" + (brightRead ? brightValue.ToString() : "读不到");
			return true;
		}
		catch (Exception ex)
		{
			detail = ex.GetType().Name + " " + ex.Message;
			return false;
		}
	}
	// <para>日志格式：[kbd-trace] KeyboardPower=True ← 来源=… · 调用链=类型.方法 ← …（ 只截前 3 帧，不打整栈）。</para>
	private void TraceKeyboardPowerWrite(bool value, string source)
	{

		if (UsesBaolongda && (DgpuGeneration == DgpuGenerationKind.Gen30 || DgpuGeneration == DgpuGenerationKind.Gen40))
		{
			Logger.WriteError($"[kbd-trace] KeyboardPower={value}（电源意图={(value ? "开" : "关")}）"
				+ $" ← 来源={source} · 调用链={DescribeCallChain(3)}");
		}
	}
	// <summary> 截前 N 帧调用链（类型.方法 ← …）， 不打完整栈 。</summary>
	private static string DescribeCallChain(int maxFrames)
	{
		try
		{
			System.Diagnostics.StackTrace stackTrace = new System.Diagnostics.StackTrace(2, fNeedFileInfo: false);
			StringBuilder text = new StringBuilder();
			int count = Math.Min(Math.Max(0, maxFrames), stackTrace.FrameCount);
			for (int i = 0; i < count; i++)
			{
				var method = stackTrace.GetFrame(i)?.GetMethod();
				if (method == null)
				{
					continue;
				}
				if (text.Length > 0)
				{
					text.Append(" ← ");
				}
				text.Append(method.DeclaringType?.Name).Append('.').Append(method.Name);
			}
			return (text.Length > 0) ? text.ToString() : "n/a";
		}
		catch
		{
			return "n/a";
		}
	}
	// <para> 40 系不再用 WMI16 判开关（16 恒 2）；读失败返回 false（调用方保留上一次状态）。</para>
	private bool TryReadKeyboardPowerFromWmi18(out bool on, out int brightness)
	{
		on = false;
		brightness = -1;
		if (DgpuGeneration != DgpuGenerationKind.Gen40 || !UsesBaolongda)
		{
			return false;
		}
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null || _disposed)
		{
			return false;
		}
		if (!wmi.TryReadByte(BaolongdaWmi.Function.RgbKeyboardBrightness, out byte value) || value == 255)
		{
			return false;
		}
		brightness = value;
		on = value != 0;
		string message = $"[kbd] 宝龙达 40 系：开关状态=亮度（WMI18={value} ⇒ {(on ? "ON" : "OFF")}）";
		if (Logger.TryMarkChanged("kbd40-wmi18-state", message))
		{
			Logger.WriteError(message);
		}
		return true;
	}
	// <para>0x00 ⇒ OFF；!=0 ⇒ ON；读失败返回 <c>false</c>（调用方保留上一次状态； 不凭 WMI16/18 恢复 ON）。</para>
	internal bool TryReadKeyboardPowerFromEc(out bool on, out int ecValue)
	{
		on = false;
		ecValue = -1;
		if (DgpuGeneration != DgpuGenerationKind.Gen30)
		{
			return false;
		}

		if (!UsesBaolongda)
		{
			string nonBaolongdaMessage = "[kbd] 非宝龙达：沿用原 WMI/GCU 判据（⛔ 不读 EC）";
			if (Logger.TryMarkChanged("kbd-nonbd-state-source", nonBaolongdaMessage))
			{
				Logger.WriteError(nonBaolongdaMessage);
			}
			string skipMessage = $"[kbd] 30 系 EC 键盘：跳过（非宝龙达 · gen={DgpuGeneration}）";
			if (Logger.TryMarkChanged("kbd30-ec-skip", skipMessage))
			{
				Logger.WriteError(skipMessage);
			}
			return false;
		}

		string ecStateMessage = "[kbd] 30 系宝龙达：开关状态=亮度（EC 0x1807）";
		if (Logger.TryMarkChanged("kbd30-state-source", ecStateMessage))
		{
			Logger.WriteError(ecStateMessage);
		}
		if (!EcPortIo.TryReadByte(KeyboardEcBrightness.RegisterAddress, out int value))
		{
			return false;
		}
		ecValue = value;
		on = value != 0;
		string message = $"[kbd] 宝龙达 30 系：开关状态=亮度（EC 0x1807=0x{value:X2} ⇒ {(on ? "ON" : "OFF")}）"
			+ (on ? "" : "（⛔ 忽略 WMI16=2 的“开”）");
		if (Logger.TryMarkChanged("kbd30-ec-power", message))
		{
			Logger.WriteError(message);
		}
		return true;
	}

	internal void SyncKeyboardPowerFromHardware(bool on, string source)
	{
		if (KeyboardPower == on)
		{
			return;
		}
		TraceKeyboardPowerWrite(on, "SyncKeyboardPowerFromHardware(" + source + ")");
		KeyboardPower = on;
		Logger.WriteLine($"[light] 键盘灯电源镜像同步 ⇒ {(on ? "On" : "Off")}（来源：{source}；⛔ 未写硬件）");
	}

	// ══════════════════════════════════════════════════════════════════════════

	// ══════════════════════════════════════════════════════════════════════════

	internal bool TrySetKeyboardLightingViaBackend(bool on, int colorArgb, int brightness0to3, out bool confirmed)
	{
		return TrySetKeyboardLightingViaBackend(on, colorArgb, brightness0to3, 2, out confirmed);
	}
	// 键盘灯下发的**唯一实现** （ 固定色顺序：模式 16 ⇒ 500ms ⇒ 颜色 17 ⇒ 亮度 18 ）。
	internal bool TrySetKeyboardLightingViaBackend(bool on, int colorArgb, int brightness0to3, byte mode, out bool confirmed)
	{
		confirmed = false;
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null || _disposed)
		{
			return false;
		}
		// 白光键盘（声明 wmiWhite）：固件只有亮度档 —— 直写功能号 18，
		// 不读状态（该机型读功能号 10/18 拿不到有效值）、不碰颜色/模式。
		if (MROToolkit.Hardware.EcKeyboardLight.IsWmiWhite)
		{
			int whiteLevel = on ? Math.Clamp(brightness0to3, 1, EffectiveKeyboardBrightnessMax()) : 0;
			bool whiteWrote = wmi.TrySetKeyboardBrightness((byte)whiteLevel);
			// 该通道没有可用的亮度回读 ⇒ 只认下发结果，不做回读校验。
			confirmed = whiteWrote;
			if (whiteWrote)
			{
				RecordKeyboardBrightnessApplied(whiteLevel);
			}
			Logger.WriteLine("[kbd-white] 亮度档=" + whiteLevel + "/" + EffectiveKeyboardBrightnessMax()
				+ " ⇒ " + (whiteWrote ? "已下发" : "下发失败"));
			return true;
		}
		// （30 系只读诊断）：每进程一次 raw OutData 探测（ 不写任何字节）
		ProbeKeyboardRawOnce(wmi);
		// （追踪「谁把开关/亮度改回开」）：只在宝龙达 30/40 系才打（ 不刷别的机型）
		if (UsesBaolongda && (DgpuGeneration == DgpuGenerationKind.Gen30 || DgpuGeneration == DgpuGenerationKind.Gen40))
		{
			Logger.WriteError($"[kbd-trace] TrySetKeyboardLightingViaBackend(on={on} · level={brightness0to3} · mode={mode})"
				+ $" · 电源镜像={(KeyboardPower ? "开" : "关")} ← 调用链={DescribeCallChain(3)}");
		}
		try
		{

			if (!wmi.TryReadByte(BaolongdaWmi.Function.RgbKeyboardStatus, out byte status))
			{
				Logger.WriteError("宝龙达 键盘灯：⚠️ 读不到键盘灯状态（⭐ 功能号 10）⇒ ⭐ 拒绝盲写，本轮不动 ✅"
					+ "（⚠️ 说明 16/17/18 这条链在本机可能不成立 ⇒ ⭐ 需真机进一步确认）");
				return true;
			}
			_ = status;
			if (!on)
			{
				// （软件彩虹生命周期）： 关灯 ⇒ **先停掉后台刷色**
				StopKeyboardRainbow();
				// ⇒ 30 系统一走 EC（与档位 1/2/3 同一套：读→写→回读→失败再试 LPC→不重试）
				if (DgpuGeneration == DgpuGenerationKind.Gen30 && UsesBaolongda)
				{
					LogKeyboardLightingState(wmi, "关灯前");
					bool ecOffOk = KeyboardEcBrightness.TrySetOff(wmi, out int ecOffReadback, out int ecOffWmi18,
						"关灯写(EC) · TrySetKeyboardLightingViaBackend(on=false)");
					confirmed = ecOffOk;
					if (ecOffOk)
					{
						RecordKeyboardBrightnessApplied(0);
					}
					else
					{
						RecordAppliedKeyboardBrightness(wmi, requestedLevel: 0);
					}
					Logger.WriteError("宝龙达 键盘灯：⭐ 30 系关灯走 EC 0x1807："
						+ (ecOffOk ? "成功" : "失败（不重试）")
						+ $" · 回读={(ecOffReadback >= 0 ? "0x" + ecOffReadback.ToString("X2") : "读不到")}"
						+ $" · WMI18={(ecOffWmi18 >= 0 ? ecOffWmi18.ToString() : "读不到")}"
						+ " · ③ ⚠️ 灯是否真的灭了 —— **我们测不到，需目视确认** ⚠️");
					LogKeyboardLightingState(wmi, "关灯后");
					return true;
				}
				if (DgpuGeneration == DgpuGenerationKind.Gen40 && UsesBaolongda)
				{
					// （宝龙达 40 系：状态=亮度）：关灯 = WMI18=0；先记忆关灯前档位
					int priorLevel = -1;
					if (wmi.TryReadByte(BaolongdaWmi.Function.RgbKeyboardBrightness, out byte prior18) && prior18 != 255 && prior18 > 0)
					{
						priorLevel = Math.Clamp((int)prior18, 1, EffectiveKeyboardBrightnessMax());
						KeyboardEcBrightness.RememberCurrentLevel(priorLevel);
					}
					LogKeyboardLightingState(wmi, "关灯前");
					bool wrote = wmi.TrySetKeyboardBrightness(0);
					bool readOk = wmi.TryReadByte(BaolongdaWmi.Function.RgbKeyboardBrightness, out byte read18) && read18 != 255;
					bool offOk = wrote && readOk && read18 == 0;
					confirmed = offOk;
					if (offOk)
					{
						RecordKeyboardBrightnessApplied(0);
					}
					else
					{
						RecordAppliedKeyboardBrightness(wmi, requestedLevel: 0);
					}
					if (TryReadKeyboardPowerFromWmi18(out bool wmi18On, out int wmi18Level))
					{
						TraceKeyboardPowerWrite(wmi18On, "40系关灯后-WMI18回读");
						KeyboardPower = wmi18On;
					}
					Logger.WriteError($"[kbd] 宝龙达 40 系关灯：WMI18=0（写={(wrote ? "ok" : "失败")}"
						+ $" · 回读={(readOk ? read18.ToString() : "读不到")}）· 记忆档位={KeyboardEcBrightness.GetLastLevel()}"
						+ $" ⇒ {(offOk ? "成功" : "失败（不重试，如实报告；若固件忽略 18=0 则本机无真正关灯手段）")}");
					LogKeyboardLightingState(wmi, "关灯后");
					return true;
				}

				LogKeyboardLightingState(wmi, "关灯前");
				if (!wmi.TrySetKeyboardBrightness(0))
				{
					Logger.WriteError("宝龙达 键盘灯：⚠️ 关灯失败 —— 写「亮度 0」（功能号 18）未被接受"
						+ " ⇒ ⭐ 如实报告未确认 ⚠️");
					LogKeyboardLightingState(wmi, "关灯失败后");
					return true;
				}
				// （只读诊断）：写 18=0 后连续读 5 次 raw（看是否滞后/是否夹回）
				LogKeyboardRawAfterBrightnessWrite(wmi, 0);
				confirmed = TryConfirmKeyboardBrightness(wmi, 0);

				RecordAppliedKeyboardBrightness(wmi, requestedLevel: 0);
				if (confirmed)
				{
					Logger.WriteError("宝龙达 键盘灯：⭐ 关灯已写「亮度 0」（功能号 18）"
						+ " ⇒ ⭐ ① 写成功=是 · ② 回读一致=是（=0）✅"
						+ " · ③ ⚠️ 灯是否真的灭了 —— **我们测不到，需目视确认** ⚠️");
				}
				else
				{
					Logger.WriteError("宝龙达 键盘灯：⚠️ 已写「亮度 0」（功能号 18）但**回读不一致**"
						+ " ⇒ ⭐ 如实报告未确认 ⚠️（⭐ 若回读也不是 0 ⇒ 本机固件不接受亮度 0"
						+ " ⇒ ⭐ 那本机可能**没有关灯手段** ⚠️ —— ⭐ 届时应按能力位处理，⛔ 留着「能点没反应」更糟 ✅）");
				}
				LogKeyboardLightingState(wmi, "关灯后");
				return true;
			}

			if (mode == 1)
			{

				int rainbowLevel = Math.Clamp(brightness0to3, 1, EffectiveKeyboardBrightnessMax());
				if (IsKeyboardRainbowRunning)
				{

					UpdateKeyboardRainbowBrightness((byte)rainbowLevel);
					confirmed = true;
					Logger.WriteError($"[kbd] 软件彩虹：已在运行 ⇒ 只更新亮度={rainbowLevel}（⛔ 不重启刷色循环）");
					return true;
				}
				StartKeyboardRainbow((byte)rainbowLevel, CancellationToken.None);
				confirmed = true;
				Logger.WriteError($"[kbd] 软件彩虹：已启动（模式 16=2 + 每帧 17 刷色 · 亮度={rainbowLevel}）");
				LogKeyboardLightingState(wmi, "软件彩虹启动后");
				return true;
			}

			StopKeyboardRainbow();

			//     `SetValue(RGBKeyboardMode, Mode_RGBFixedMode)` **先写模式 2**

			//     固件可能据此重新应用配置 ⇒ 颜色被顶掉
			//     （真机现象：亮度可调、颜色/效果无反应，而 16/17/18 回读全"成功" —— 完全对得上）

			if (!BaolongdaProfile.IsKeyboardModeWritable(mode))
			{
				Logger.WriteError("宝龙达 键盘灯：⚠️ 模式 " + mode + " 本机固件不支持（40 系实测写 3 回读仍为 2）"
					+ " ⇒ ⭐ 降级为固定色（模式 2）✅ —— ⛔ 不假装写进去了 ✅");
				mode = 2;
			}

			bool modeKnown = wmi.TryReadByte(BaolongdaWmi.Function.RgbKeyboardMode, out byte curMode);
			bool modeChanged = !modeKnown || curMode != mode;
			bool modeOk = !modeChanged || wmi.TrySetKeyboardMode(mode);

			DgpuGenerationKind kbGen = DgpuGeneration;
			if (modeChanged && (kbGen == DgpuGenerationKind.Gen40 || kbGen == DgpuGenerationKind.Gen50))
			{
				Thread.Sleep(500);
			}

			int r = (colorArgb >> 16) & 0xFF;
			int g = (colorArgb >> 8) & 0xFF;
			int b = colorArgb & 0xFF;
			bool colorOk = wmi.TrySetKeyboardColor((byte)r, (byte)g, (byte)b);

			byte level = (byte)Math.Clamp(brightness0to3, 0, EffectiveKeyboardBrightnessMax());

			bool wantOn = on && mode != 0;
			if (wantOn && level == 0)
			{
				level = 1;
				Logger.WriteLine("[kbd] 开灯时亮度为 0 ⇒ 自动抬到 1（否则表现为\"开了不亮\"，需再拖亮度）");
			}
			bool needBright = false;
			bool brightOk;
			bool ecBrightnessUsed = false;
			bool ecBrightnessOk = false;
			bool wmi18BrightnessUsed = false;
			bool wmi18BrightnessOk = false;
			int ecBrightnessReadback = -1;
			int ecBrightnessWmi18 = -1;
			if (kbGen == DgpuGenerationKind.Gen30 && UsesBaolongda)
			{
				// 关灯（档位 0）仍走上面 !on 分支的原有 18=0 路径，**未改**；
				ecBrightnessUsed = true;

				if (EcPortIo.TryReadByte(KeyboardEcBrightness.RegisterAddress, out int currentPwm) && currentPwm == 0)
				{
					int rememberedLevel = KeyboardEcBrightness.GetLastLevel();
					if (rememberedLevel != level)
					{
						Logger.WriteError($"[kbd] 30 系开灯：EC 0x1807=0x00 ⇒ 用上次亮度记忆={rememberedLevel}"
							+ $"（请求档位={level}）");
						level = (byte)rememberedLevel;
					}
				}
				ecBrightnessOk = KeyboardEcBrightness.TrySetLevel(level, wmi, out ecBrightnessReadback, out ecBrightnessWmi18,
					"亮度下发(固定色) · TrySetKeyboardLightingViaBackend(on=true)");
				brightOk = ecBrightnessOk;
				// （单源状态机）：电源镜像**只由 EC 回读推导**（ 不用请求值）
				if (ecBrightnessOk && TryReadKeyboardPowerFromEc(out bool ecOnAfter, out int _))
				{
					TraceKeyboardPowerWrite(ecOnAfter, "亮度路径后-EC回读");
					KeyboardPower = ecOnAfter;
				}
				Logger.WriteError($"[kbd] 30 系亮度走 EC 0x1807：档位={level} ⇒ 回读="
					+ $"{(ecBrightnessReadback >= 0 ? "0x" + ecBrightnessReadback.ToString("X2") : "读不到")}"
					+ $" · WMI18={(ecBrightnessWmi18 >= 0 ? ecBrightnessWmi18.ToString() : "读不到")}"
					+ $" ⇒ {(ecBrightnessOk ? "成功" : "失败（不重试）")}");
			}
			else if (kbGen == DgpuGenerationKind.Gen40 && UsesBaolongda)
			{
				// （宝龙达 40 系：状态=亮度）：WMI18 是唯一状态源；
				wmi18BrightnessUsed = true;
				int targetLevel = level;
				if (wmi.TryReadByte(BaolongdaWmi.Function.RgbKeyboardBrightness, out byte current18) && current18 == 0)
				{
					int rememberedLevel = Math.Clamp(KeyboardEcBrightness.GetLastLevel(), 1, EffectiveKeyboardBrightnessMax());
					if (rememberedLevel != targetLevel)
					{
						Logger.WriteError($"[kbd] 宝龙达 40 系开灯：WMI18=0 ⇒ 用上次亮度记忆={rememberedLevel}（请求档位={targetLevel}）");
						targetLevel = rememberedLevel;
					}
				}
				targetLevel = Math.Clamp(targetLevel, 1, EffectiveKeyboardBrightnessMax());
				bool wrote = wmi.TrySetKeyboardBrightness((byte)targetLevel);
				int readback = ReadKeyboardBrightnessAfterWrite(wmi, (byte)targetLevel, attempts: 3, delayMs: 60);
				wmi18BrightnessOk = wrote && readback == targetLevel;
				brightOk = wmi18BrightnessOk;
				level = (byte)targetLevel;
				if (wmi18BrightnessOk)
				{
					KeyboardEcBrightness.RememberCurrentLevel(targetLevel);
				}
				if (TryReadKeyboardPowerFromWmi18(out bool wmi18On, out int wmi18Level))
				{
					TraceKeyboardPowerWrite(wmi18On, "40系亮度路径后-WMI18回读");
					KeyboardPower = wmi18On;
				}
				Logger.WriteError($"[kbd] 宝龙达 40 系亮度：档位={targetLevel} ⇒ WMI18 写={(wrote ? "ok" : "失败")}"
					+ $" · 回读={(readback < 0 ? "读不到" : readback.ToString())} · 记忆={KeyboardEcBrightness.GetLastLevel()}"
					+ $" ⇒ {(wmi18BrightnessOk ? "成功" : "失败（不重试，如实报告）")}");
			}
			else
			{
				bool brightKnown = wmi.TryReadByte(BaolongdaWmi.Function.RgbKeyboardBrightness, out byte curBright);
				needBright = !brightKnown || curBright != level;
				if (!needBright)
				{
					brightOk = true;
				}
				else
				{

					byte maxLevel = (byte)EffectiveKeyboardBrightnessMax();
					wmi.TrySetKeyboardBrightness(maxLevel);
					Thread.Sleep(120);
					wmi.TrySetKeyboardBrightness(0);
					Thread.Sleep(120);
					brightOk = wmi.TrySetKeyboardBrightness(level);
					Logger.WriteLine($"[kbd] 亮度复位序列：{maxLevel} → 0 → {level}（7.3 做法）⇒ ok={brightOk}");
				}
				// （只读诊断）：真的写了 18 之后连续读 5 次 raw（看滞后/夹回）
				if (needBright)
				{
					LogKeyboardRawAfterBrightnessWrite(wmi, level);
				}
			}

			bool modeMatch = TryConfirmModeExact(wmi, mode);
			bool brightMatch = ecBrightnessUsed
				? ecBrightnessOk
				: (wmi18BrightnessUsed ? wmi18BrightnessOk : TryConfirmKeyboardBrightness(wmi, level));
			confirmed = modeMatch && brightMatch;

			if (ecBrightnessUsed && ecBrightnessOk)
			{

				RecordKeyboardBrightnessApplied(level);
			}
			else if (wmi18BrightnessUsed && wmi18BrightnessOk)
			{

				RecordKeyboardBrightnessApplied(level);
			}
			else
			{
				RecordAppliedKeyboardBrightness(wmi, level);
			}
			Logger.WriteError($"宝龙达 键盘灯：⭐ 下发 rgb=#{r:X2}{g:X2}{b:X2} · 模式={mode} · 亮度={level}"
				+ (ecBrightnessUsed
					? $" · 30系亮度=EC 0x1807（{(ecBrightnessOk ? "成功" : "失败")}）"
					: $" · ⭐ 本次**只写变化项**（模式={modeChanged} · 颜色=是 · 亮度={needBright}）")
				+ $" ⇒ ⭐ ① 写成功={colorOk && modeOk && brightOk}（色={colorOk} 模式={modeOk} 亮度={brightOk}）"
				+ $" · ⭐ ② 回读一致={confirmed}（模式={modeMatch} 亮度={brightMatch}）"
				+ " · ⭐ ③ ⚠️ 灯效/亮度是否**真的**变了 —— **我们测不到，需目视确认** ⚠️");
			LogKeyboardLightingState(wmi, "下发后");
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteError("宝龙达 键盘灯：⭐ 操作异常（已吞掉）：" + ex.Message);
			return true;
		}
	}

	private static bool TryConfirmModeExact(BaolongdaWmi wmi, byte expected)
	{
		for (int attempt = 0; attempt < 4; attempt++)
		{
			if (wmi.TryReadByte(BaolongdaWmi.Function.RgbKeyboardMode, out byte mode) && mode != 255 && mode == expected)
			{
				return true;
			}
			Thread.Sleep(100);
		}
		return false;
	}

	private static bool TryConfirmKeyboardBrightness(BaolongdaWmi wmi, byte expected)
	{
		for (int attempt = 0; attempt < 4; attempt++)
		{
			if (wmi.TryReadByte(BaolongdaWmi.Function.RgbKeyboardBrightness, out byte level) && level == expected)
			{
				return true;
			}
			Thread.Sleep(100);
		}
		return false;
	}
	// 亮度写入后**立刻回读**，把【请求值 / 实际值】都记下来，并在被固件夹回时记一条 [kbd-cal] 日志 。
	private void RecordAppliedKeyboardBrightness(BaolongdaWmi wmi, int requestedLevel)
	{
		LastKeyboardBrightnessRequested = requestedLevel;
		int actual = -1;
		if (wmi.TryReadByte(BaolongdaWmi.Function.RgbKeyboardBrightness, out byte readback))
		{
			actual = readback;
		}
		LastKeyboardBrightnessApplied = actual;
		if (actual >= 0 && actual != requestedLevel)
		{
			Logger.WriteError($"[kbd-cal] ⚠️ 亮度写入被夹回：请求={requestedLevel} · 回读实际={actual}"
				+ $" ⇒ ⭐ UI 显示**实际生效值 {actual}**（⛔ 不显示用户拖到的 {requestedLevel}）"
				+ " —— ⭐ 本机固件只接受 0~" + EffectiveKeyboardBrightnessMax() + " 档 ⚠️");
		}
		else if (actual < 0)
		{
			Logger.WriteError($"[kbd-cal] ⚠️ 亮度写入后**回读不到**：请求={requestedLevel}"
				+ " ⇒ ⭐ UI 无法显示实际值（⛔ 不拿请求值冒充实际值）⚠️");
		}
		Action<int> handler = KeyboardBrightnessApplied;
		if (handler == null)
		{
			return;
		}
		try
		{
			handler(actual);
		}
		catch (Exception ex)
		{

			Logger.WriteLine("[kbd-cal] 亮度实际值通知 UI 时异常（已吞掉）：" + ex.Message);
		}
	}
	// （30 系 EC 亮度）：EC 0x1807 写成功且回读已校验 ⇒ 直接把**目标档位**作为实际生效值
	private void RecordKeyboardBrightnessApplied(int appliedLevel)
	{
		LastKeyboardBrightnessRequested = appliedLevel;
		LastKeyboardBrightnessApplied = appliedLevel;
		Action<int> handler = KeyboardBrightnessApplied;
		if (handler == null)
		{
			return;
		}
		try
		{
			handler(appliedLevel);
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[kbd-cal] 亮度实际值通知 UI 时异常（已吞掉）：" + ex.Message);
		}
	}

	private bool TryApplyKeyboardBrightnessLevel(BaolongdaWmi wmi, byte level, string source)
	{
		if (DgpuGeneration == DgpuGenerationKind.Gen30 && UsesBaolongda)
		{
			return KeyboardEcBrightness.TrySetLevel(level, wmi, out int _, out int _, source);
		}
		return wmi.TrySetKeyboardBrightness(level);
	}
	// （30 系只读诊断）： **每进程一次**，连续 5 次读 16/17/18 的**完整 OutData**
	private void ProbeKeyboardRawOnce(BaolongdaWmi wmi)
	{
		if (DgpuGeneration != DgpuGenerationKind.Gen30)
		{
			return;
		}
		if (Interlocked.CompareExchange(ref _kbdRawProbeState, 1, 0) != 0)
		{
			return;
		}
		try
		{
			for (int round = 1; round <= 5; round++)
			{
				Logger.WriteError($"[kbd-probe] 第 {round} 次 16={FormatKeyboardRaw(wmi, BaolongdaWmi.Function.RgbKeyboardMode)}"
					+ $" · 17={FormatKeyboardRaw(wmi, BaolongdaWmi.Function.RgbKeyboardColor)}"
					+ $" · 18={FormatKeyboardRaw(wmi, BaolongdaWmi.Function.RgbKeyboardBrightness)}");
				if (round < 5)
				{
					Thread.Sleep(60);
				}
			}
		}
		catch (Exception ex)
		{
			Logger.WriteError("[kbd-probe] raw 探测异常（已吞掉）：" + ex.Message);
		}
		finally
		{
			Volatile.Write(ref _kbdRawProbeState, 2);
		}
	}

	private static string FormatKeyboardRaw(BaolongdaWmi wmi, BaolongdaWmi.Function function)
	{
		if (!wmi.TryReadRawOutData(function, out byte[] data) || data == null)
		{
			return "fail";
		}
		int end = Math.Min(data.Length - 1, 8);
		string text = "";
		for (int i = 2; i <= end; i++)
		{
			text += (i == 2 ? "" : "-") + data[i].ToString("X2");
		}
		return "raw(OutData[2.." + end + "])=" + text + " (len=" + data.Length + ")";
	}
	// （写完立刻读是旧值、稍后读才对）。 只读； 不改写入顺序/不重试写入 。
	private void LogKeyboardRawAfterBrightnessWrite(BaolongdaWmi wmi, int requestedLevel)
	{
		if (DgpuGeneration != DgpuGenerationKind.Gen30)
		{
			return;
		}
		string text = "";
		for (int round = 1; round <= 5; round++)
		{
			if (round > 1)
			{
				Thread.Sleep(60);
			}
			text += (round == 1 ? "" : " · ") + $"[{round}]" + FormatKeyboardRaw(wmi, BaolongdaWmi.Function.RgbKeyboardBrightness);
		}
		Logger.WriteError($"[kbd-probe] 写 18={requestedLevel} 后连续读 5 次 raw：{text}");
	}

	internal static bool TryMapBaolongdaKeyboardMode(string? effect, out byte mode)
	{
		mode = 2;
		if (string.IsNullOrWhiteSpace(effect))
		{
			return false;
		}
		if (effect.Equals("Off", StringComparison.OrdinalIgnoreCase) || effect.Equals("None", StringComparison.OrdinalIgnoreCase))
		{
			mode = 0;
			return true;
		}
		if (effect.Equals("Single", StringComparison.OrdinalIgnoreCase) || effect.Equals("Static", StringComparison.OrdinalIgnoreCase) || effect.Equals("Fixed", StringComparison.OrdinalIgnoreCase))
		{
			mode = 2;
			return true;
		}
		if (effect.Equals("Rainbow", StringComparison.OrdinalIgnoreCase))
		{
			// （软件彩虹）： 模式 1 是**本仓的哨兵值** ——
			mode = 1;
			return true;
		}

		return false;
	}

	internal static byte BaolongdaBrightnessFromUi(int ui0to4)
	{
		if (ui0to4 <= 0)
		{
			return 0;
		}
		// 现在上限 = **运行时自校准值**（探测失败才退回声明常量，当前声明值也是 3）
		return (byte)Math.Clamp(ui0to4, 1, EffectiveKeyboardBrightnessMax());
	}

	internal static int EffectiveKeyboardBrightnessMax()
	{

		if (MROToolkit.Hardware.EcKeyboardLight.IsWmiWhite)
		{
			int wmiLevels = MROToolkit.Hardware.EcKeyboardLight.DeclaredLevelsFromManifest;
			return wmiLevels > 0 ? wmiLevels : 3;
		}
		// 声明了亮暗档数的机型以声明为准（例如只有开/关的白光机，界面不该再给出两个亮度）。
		int declaredLevels = MROToolkit.Hardware.EcKeyboardLight.DeclaredLevels;
		if (declaredLevels > 0)
		{
			return declaredLevels;
		}
		MechrevoHw hw = Program.hw;
		KeyboardLightingCalibration caps = hw?.KeyboardLightingCaps;
		if (caps != null && caps.BrightnessProbed)
		{
			return Math.Max(1, caps.BrightnessMax);
		}
		return Math.Max(1, BaolongdaProfile.BrightnessMax(hw?.DgpuGeneration ?? DgpuGenerationKind.Unknown));
	}
	// 键盘灯**亮度上限探测** —— 打开键盘灯设置时调用一次，结果缓存。
	internal KeyboardLightingCalibration EnsureKeyboardLightingCalibration()
	{
		KeyboardLightingCalibration cached = Volatile.Read(ref _kbdCaps);
		if (cached != null)
		{
			return cached;
		}
		lock (_kbdCapsGate)
		{
			cached = _kbdCaps;
			if (cached != null)
			{
				return cached;
			}
			KeyboardLightingCalibration probed = ProbeKeyboardLightingCapabilities();
			Volatile.Write(ref _kbdCaps, probed);
			return probed;
		}
	}

	private KeyboardLightingCalibration ProbeKeyboardLightingCapabilities()
	{
		DgpuGenerationKind gen = DgpuGeneration;
		int declaredMax = Math.Max(1, BaolongdaProfile.BrightnessMax(gen));
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null || _disposed)
		{
			string reason = "非宝龙达后端 / 实例不可用";
			Logger.WriteError("[kbd-cal] 跳过探测（" + reason + "）⇒ 保守：亮度上限=" + declaredMax + "（声明值）");
			return KeyboardLightingCalibration.Conservative(declaredMax, reason);
		}

		bool brightnessKnown = wmi.TryReadByte(BaolongdaWmi.Function.RgbKeyboardBrightness, out byte originalBrightness);
		Logger.WriteError($"[kbd-cal] 开始探测键盘灯亮度上限：当前亮度={(brightnessKnown ? originalBrightness.ToString() : "读不到")}"
			+ $" · 声明上限={declaredMax}（探测后**恢复原值**）");
		LogKeyboardLightingState(wmi, "探测前");
		int probedMax = 0;
		string clampNote = string.Empty;
		try
		{

			if (!brightnessKnown)
			{
				Logger.WriteError("[kbd-cal] ⚠️ 原始亮度读不到 ⇒ **跳过亮度写入探测**"
					+ "（无法恢复 ⇒ 宁可不测，⛔ 不把键盘留在探测状态）");
			}
			else
			{
				for (int k = 1; k <= declaredMax; k++)
				{
					bool writeOk = wmi.TrySetKeyboardBrightness((byte)k);
					int readback = writeOk ? ReadKeyboardBrightnessAfterWrite(wmi, k, attempts: 3, delayMs: 80) : -1;
					string readText = (readback < 0) ? "读不到" : readback.ToString();
					Logger.WriteError($"[kbd-cal] 亮度探测：写 {k} ⇒ 回读 {readText}");
					if (readback == k)
					{
						probedMax = k;
						continue;
					}
					clampNote = (readback >= 0)
						? $"写到 {k} 回读为 {readback} 被夹回"
						: $"写 {k} 后回读不到";
					break;
				}
			}
		}
		finally
		{

			RestoreKeyboardBrightnessAfterCalibration(wmi, brightnessKnown, originalBrightness);
		}

		bool brightnessProbed = probedMax >= 1;
		int brightnessMax = brightnessProbed ? Math.Clamp(probedMax, 1, declaredMax) : declaredMax;
		string brightnessPart;
		if (brightnessProbed)
		{
			brightnessPart = (brightnessMax >= declaredMax)
				? $"亮度上限={brightnessMax}（与判据一致）"
				: $"亮度上限={brightnessMax}（{clampNote}；声明上限={declaredMax}）";
		}
		else
		{
			brightnessPart = (clampNote.Length > 0)
				? $"亮度上限={brightnessMax}（声明值 · 探测失败：{clampNote}）"
				: $"亮度上限={brightnessMax}（声明值 · 探测失败）";
		}
		Logger.WriteError("[kbd-cal] " + brightnessPart);
		return KeyboardLightingCalibration.FromProbe(declaredMax, probedMax, brightnessPart);
	}

	private static int ReadKeyboardBrightnessAfterWrite(BaolongdaWmi wmi, int expected, int attempts, int delayMs)
	{
		int last = -1;
		for (int attempt = 0; attempt < attempts; attempt++)
		{
			Thread.Sleep(delayMs);
			if (!wmi.TryReadByte(BaolongdaWmi.Function.RgbKeyboardBrightness, out byte value))
			{
				continue;
			}
			last = value;
			if (value == expected)
			{
				return value;
			}
		}
		return last;
	}

	private static void RestoreKeyboardBrightnessAfterCalibration(BaolongdaWmi wmi, bool brightnessKnown, byte originalBrightness)
	{
		if (!brightnessKnown)
		{
			Logger.WriteError("[kbd-cal] ⚠️ 原亮度读不到 ⇒ 无法恢复（探测未写亮度，键盘仍在原状态）");
			return;
		}
		int restoredBrightness = -1;
		for (int attempt = 0; attempt < 3; attempt++)
		{
			wmi.TrySetKeyboardBrightness(originalBrightness);
			restoredBrightness = ReadKeyboardBrightnessAfterWrite(wmi, originalBrightness, attempts: 2, delayMs: 60);
			if (restoredBrightness == originalBrightness)
			{
				break;
			}
		}
		Logger.WriteError($"[kbd-cal] 恢复亮度：写 {originalBrightness} ⇒ 回读 {(restoredBrightness < 0 ? "读不到" : restoredBrightness.ToString())}"
			+ (restoredBrightness == originalBrightness ? " ✅" : " ⚠️ 恢复不一致（如实记录）"));
		LogKeyboardLightingState(wmi, "探测后（已恢复）");
	}

	private static void LogKeyboardLightingState(BaolongdaWmi wmi, string phase)
	{
		bool ok10 = wmi.TryReadByte(BaolongdaWmi.Function.RgbKeyboardStatus, out byte v10);
		bool ok16 = wmi.TryReadByte(BaolongdaWmi.Function.RgbKeyboardMode, out byte v16);
		bool ok18 = wmi.TryReadByte(BaolongdaWmi.Function.RgbKeyboardBrightness, out byte v18);
		bool ok17 = wmi.TryReadBytesChecked(BaolongdaWmi.Function.RgbKeyboardColor, 3, out byte[] c17);
		string rgb = (ok17 && c17 != null && c17.Length >= 3)
			? $"{c17[0]},{c17[1]},{c17[2]}"
			: "读不到";
		Logger.WriteError($"宝龙达 键盘灯[{phase}]：功能号 10 状态={(ok10 ? v10.ToString() : "读不到")}"
			+ $" · 16 模式={(ok16 ? v16.ToString() : "读不到")} · 17 颜色={rgb}"
			+ $" · 18 亮度={(ok18 ? v18.ToString() : "读不到")}"
			+ "（⭐ 判据用 16：0=关 · 非0=开；⚠️ 10 恒 0 故不作判据 ⚠️）");
	}
	// ④ 停止后**再无周期性 WMI 写入**：Stop 先取消、等循环退出，再恢复单色
	private const double RainbowHueStepDegrees = 3.0;

	private const int RainbowFrameIntervalMs = 50;

	private const int RainbowSlowWriteThresholdMs = 40;

	private const int RainbowSlowFrameIntervalMs = 80;

	internal void StartKeyboardRainbow(byte brightness, CancellationToken token)
	{
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null || _disposed)
		{
			return;
		}

		StopKeyboardRainbowCore(restoreSingleColor: false, noRestoreLog: "[kbd] 软件彩虹：停止（准备重新启动）");
		byte level = (byte)Math.Clamp((int)brightness, 1, EffectiveKeyboardBrightnessMax());

		bool modeOk = wmi.TrySetKeyboardMode(2);
		bool brightOk = TryApplyKeyboardBrightnessLevel(wmi, level, "软件彩虹起始亮度");
		CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(token);
		int generation;
		lock (_rainbowGate)
		{
			generation = Interlocked.Increment(ref _rainbowGeneration);
			_rainbowCts = linked;
			_rainbowBrightness = level;
			_rainbowRunning = true;
			_rainbowTask = Task.Run(() => RunKeyboardRainbowLoopAsync(generation, linked.Token));
		}
		Logger.WriteError($"[kbd] 软件彩虹：启动（{RainbowFrameIntervalMs}ms/帧 · 色相步进 {RainbowHueStepDegrees:0}° · 亮度={level}）"
			+ $"（起始 16=2 {(modeOk ? "ok" : "失败")} · 18 {(brightOk ? "ok" : "失败")}）");
	}

	internal void StopKeyboardRainbow()
	{
		StopKeyboardRainbowCore(restoreSingleColor: true);
	}

	private void StopKeyboardRainbowCore(bool restoreSingleColor, string noRestoreLog = null)
	{
		CancellationTokenSource cts;
		Task task;
		byte brightness;
		lock (_rainbowGate)
		{
			cts = _rainbowCts;
			task = _rainbowTask;
			brightness = _rainbowBrightness;
			_rainbowCts = null;
			_rainbowTask = null;
			_rainbowRunning = false;
			Interlocked.Increment(ref _rainbowGeneration);
		}
		if (cts == null)
		{
			return;
		}
		try
		{
			cts.Cancel();
		}
		catch (ObjectDisposedException)
		{
		}

		try
		{
			if (task != null && !task.Wait(500))
			{
				Logger.WriteError("[kbd] 软件彩虹：⚠️ 停止等待超时（后台循环 500ms 内未退出，仍会尽快自行退出）");
			}
		}
		catch (AggregateException)
		{

		}
		cts.Dispose();
		if (restoreSingleColor)
		{
			RestoreKeyboardAfterRainbow(brightness);
		}
		else if (noRestoreLog != null)
		{
			Logger.WriteError(noRestoreLog);
		}
	}

	internal void UpdateKeyboardRainbowBrightness(byte brightness)
	{
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null)
		{
			return;
		}
		byte level = (byte)Math.Clamp((int)brightness, 1, EffectiveKeyboardBrightnessMax());
		lock (_rainbowGate)
		{
			_rainbowBrightness = level;
		}
		bool ok = TryApplyKeyboardBrightnessLevel(wmi, level, "软件彩虹亮度更新");
		Logger.WriteError($"[kbd] 软件彩虹：亮度更新={level}（循环继续，⛔ 不重启）⇒ ok={ok}");
	}

	private void RestoreKeyboardAfterRainbow(byte brightness)
	{
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null || _disposed)
		{
			return;
		}
		LightChannelSettings stored = LightingSettingsStore.Load("Keyboard/Ctrl", "Single");
		int argb = stored.EffectiveColorArgb();
		int level = Math.Clamp(Math.Max(1, (int)brightness), 1, EffectiveKeyboardBrightnessMax());
		int r = (argb >> 16) & 0xFF;
		int g = (argb >> 8) & 0xFF;
		int b = argb & 0xFF;
		bool modeOk = wmi.TrySetKeyboardMode(2);
		bool colorOk = wmi.TrySetKeyboardColor((byte)r, (byte)g, (byte)b);
		bool brightOk = TryApplyKeyboardBrightnessLevel(wmi, (byte)level, "彩虹停止恢复单色亮度");
		Logger.WriteError($"[kbd] 软件彩虹：停止 ⇒ 恢复单色 rgb=#{(argb & 0xFFFFFF):X6} 亮度={level}"
			+ $"（16=2 {(modeOk ? "ok" : "失败")} · 17 {(colorOk ? "ok" : "失败")} · 18 {(brightOk ? "ok" : "失败")}）");
	}

	private async Task RunKeyboardRainbowLoopAsync(int generation, CancellationToken token)
	{
		double hue = 0.0;
		int intervalMs = RainbowFrameIntervalMs;
		System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
		long nextDueMs = 0;
		try
		{
			while (!token.IsCancellationRequested)
			{
				BaolongdaWmi wmi = _baolongda?.Wmi;
				if (wmi == null)
				{
					Logger.WriteError("[kbd] 软件彩虹：⚠️ 宝龙达后端已不可用 ⇒ 停止");
					return;
				}
				(byte r, byte g, byte b) = HsbToRgb(hue, 1.0, 1.0);
				long frameStartMs = clock.ElapsedMilliseconds;

				if (!wmi.TryWriteColor(r, g, b))
				{
					Logger.WriteError("[kbd] 软件彩虹：⚠️ 写颜色（功能号 17）失败 ⇒ 停止");
					return;
				}
				long writeMs = clock.ElapsedMilliseconds - frameStartMs;
				if (writeMs > RainbowSlowWriteThresholdMs && intervalMs != RainbowSlowFrameIntervalMs)
				{
					intervalMs = RainbowSlowFrameIntervalMs;
					Logger.WriteError($"[kbd] 软件彩虹：⚠️ 单帧写入耗时 {writeMs}ms > {RainbowSlowWriteThresholdMs}ms"
						+ $" ⇒ 自动放慢到 {intervalMs}ms/帧");
				}
				hue += RainbowHueStepDegrees;
				if (hue >= 360.0)
				{
					hue -= 360.0;
				}
				nextDueMs += intervalMs;
				long delayMs = nextDueMs - clock.ElapsedMilliseconds;
				if (delayMs > 0)
				{
					await Task.Delay((int)delayMs, token).ConfigureAwait(continueOnCapturedContext: false);
				}
				else if (clock.ElapsedMilliseconds - nextDueMs > 1000)
				{

					nextDueMs = clock.ElapsedMilliseconds;
				}
			}
		}
		catch (OperationCanceledException)
		{

		}
		catch (Exception ex)
		{

			Logger.WriteError("[kbd] 软件彩虹：⚠️ 异常已停止：" + ex.Message);
		}
		finally
		{
			clock.Stop();

			if (generation == Volatile.Read(ref _rainbowGeneration))
			{
				_rainbowRunning = false;
			}
		}
	}

	private static (byte R, byte G, byte B) HsbToRgb(double hueDegrees, double saturation, double value)
	{
		double h = hueDegrees % 360.0;
		if (h < 0.0)
		{
			h += 360.0;
		}
		h /= 60.0;
		double s = Math.Clamp(saturation, 0.0, 1.0);
		double v = Math.Clamp(value, 0.0, 1.0);
		int sector = (int)Math.Floor(h) % 6;
		double f = h - Math.Floor(h);
		double p = v * (1.0 - s);
		double q = v * (1.0 - s * f);
		double t = v * (1.0 - s * (1.0 - f));
		(double r, double g, double b) = sector switch
		{
			0 => (v, t, p),
			1 => (q, v, p),
			2 => (p, v, t),
			3 => (p, q, v),
			4 => (t, p, v),
			_ => (v, p, q)
		};
		return (
			(byte)Math.Round(r * 255.0),
			(byte)Math.Round(g * 255.0),
			(byte)Math.Round(b * 255.0));
	}

	//

	//

	//

	//

	internal const int BaolongdaFanRpmAtFullPercent = BaolongdaProfile.FanPercentDenominatorRpm;

	public int FanRpmMaxForPercent => UsesBaolongda
		? BaolongdaProfile.FanPercentDenominatorRpmFor(DgpuGeneration)
		: 0;

	public int FanRpmPercentDisplayMax => UsesBaolongda ? FanRpmMaxForPercent : DeclaredRpmPercentMax();

	/// <summary>
	/// 只报转速、没有占空比读数的机型（声明 fanTelemetry.params.rpmPercentMax）按转速折算显示。
	/// <para>没有声明的机型保持原判据：占空比读得到就直接用占空比，不做任何折算。</para>
	/// </summary>
	private static int DeclaredRpmPercentMax()
	{
		try
		{
			string? text = MROToolkit.Hardware.DeclarationRuntime.Param("fanTelemetry", "rpmPercentMax");
			if (string.IsNullOrWhiteSpace(text))
			{
				return 0;
			}
			return int.TryParse(text.Trim(), out int value) && value > 0 ? value : 0;
		}
		catch
		{
			return 0;
		}
	}

	internal const int BaolongdaFanPercentDisplayMax = 140;

	internal bool TryApplyCpuPowerLimitViaBackend(bool enable, int pl1Watts, int pl2Watts, int tempWallC, out bool confirmed)
	{
		confirmed = false;
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null && !_disposed && CpuVendor.IsIntel && !IsNucUmiFamily)
		{
			return TryApplyIntelMsrPowerLimit(enable, pl1Watts, pl2Watts, tempWallC, out confirmed);
		}
		if (wmi == null || _disposed)
		{
			return false;
		}
		try
		{
			if (!enable)
			{
				wmi.TrySetCpuCustomEnabled(false);
				confirmed = wmi.TryReadCpuCustomEnabled(out bool offNow) && !offNow;
				Logger.WriteError($"宝龙达 功耗墙：⭐ 已关闭自定义 ⇒ 回读确认={confirmed}");
				return true;
			}

			int pl1 = (pl1Watts > 0) ? Math.Clamp(pl1Watts, BaolongdaPlMinWatts, BaolongdaPl1MaxWatts) : BaolongdaUnset;
			int pl2 = (pl2Watts > 0) ? Math.Clamp(pl2Watts, BaolongdaPlMinWatts, BaolongdaPl2MaxWatts) : BaolongdaUnset;
			int wall = (tempWallC > 0) ? Math.Clamp(tempWallC, BaolongdaTccMinCelsius, BaolongdaTccMaxCelsius) : BaolongdaUnset;
			if (pl1 <= BaolongdaUnset && pl2 <= BaolongdaUnset && wall <= BaolongdaUnset)
			{

				Logger.WriteError("宝龙达 功耗墙：⚠️ PL1／PL2／温度墙**三项都未设置**"
					+ " ⇒ ⭐ 本次**不下发任何子命令**（⛔ 不编造默认值）✅ —— ⭐ 这是如实行为、⛔ 不是失败 ✅");
				confirmed = true;
				return true;
			}

			bool ok1 = (pl1 <= BaolongdaUnset) || wmi.TrySetCpuLongPower((byte)pl1);
			bool ok2 = (pl2 <= BaolongdaUnset) || wmi.TrySetCpuShortPower((byte)pl2);
			bool ok3 = (wall <= BaolongdaUnset) || wmi.TrySetCpuTempWall((byte)wall);
			if (!(ok1 && ok2 && ok3))
			{
				Logger.WriteError($"宝龙达 功耗墙：⚠️ 有子命令写入失败（⭐ PL1={ok1} · ⭐ PL2={ok2} · ⭐ 温度墙={ok3}）⇒ 如实报告");
			}

			if (ok1 && pl1 > BaolongdaUnset)
			{
				_baolongdaMemPl1 = pl1;
				Pl1 = pl1;
			}
			if (ok2 && pl2 > BaolongdaUnset)
			{
				_baolongdaMemPl2 = pl2;
				Pl2 = pl2;
			}
			if (ok3 && wall > BaolongdaUnset)
			{
				_baolongdaMemTempWall = wall;
				TccTarget = wall;
			}

			confirmed = (pl1 <= BaolongdaUnset || ok1)
				&& (pl2 <= BaolongdaUnset || ok2)
				&& (wall <= BaolongdaUnset || ok3);

			string switchInfo = (wmi.TryReadCpuCustomEnabled(out bool nowOn) ? (nowOn ? "1" : "0") : "读不到");

			Logger.WriteError($"宝龙达 功耗墙：⭐ 已下发（⭐ 顺序 PL1→PL2→温度墙 · ⛔ 未做 enable）"
				+ $" ⇒ ⭐ ① 写成功={confirmed}（⭐ PL1={ok1} · ⭐ PL2={ok2} · ⭐ 温度墙={ok3}）"
				+ $" · ⭐ 下发值 PL1={ShowUnset(pl1, "W")} PL2={ShowUnset(pl2, "W")} 温度墙={ShowUnset(wall, "℃")}"
				+ $" · ⭐ 自定义开关（只读、仅参考）={switchInfo}"
				+ " ⇒ ⚠️ ② 数值**是否真生效我们测不到**（⭐ 协议读不回 ⚠️）⇒ ⭐ 需目视/实测确认 ⚠️");
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达 功耗墙：⭐ 操作异常（已吞掉）：" + ex.Message);
			return false;
		}
	}

	private static string ShowUnset(int value, string unit)
	{
		return (value > BaolongdaUnset) ? (value.ToString() + unit) : "未设置";
	}

	private static volatile bool _fanBoostActive;
	private static int _fanBoostStopRequested;
	private static volatile bool _fanBoostReleasePending;
	private const int FanBoostReleaseMaxAttempts = 3;
	private const int FanBoostReassertMs = 2500;
	private const int FanBoostReassertBackoffMs = 5000;
	private static int _fanBoostUnits;
	private long _fanBoostNextReassertTick;
	private int _fanBoostReassertFailures;
	private int _fanBoostReleaseAttempts;
	private long _fanBoostNextReleaseTick;

	private static BaolongdaFanCurveSettings _fanBoostSavedCurve;
	// 快照对应的档位；关强冷必须写回原档，不能按当前游标覆盖别的档。
	private static string _fanBoostSavedCurveModeId;

	private static int _fanCurveLastCh0 = -1;

	private static int _fanCurveLastCh1 = -1;

	private static long _fanCurveLastWriteTick;

	private const long FanCurveForceRewriteMs = 30000;

	// ══════════════════════════════════════════════════════════════════

	//       ⇒ 对 EC/WMI 的高频**无效**写入 = 卡死高风险 ❌

	// ══════════════════════════════════════════════════════════════════

	private static bool _fanCurveUnsupported;

	private static int _fanCurveManualRejectStreak;

	private const int FanCurveRejectLimit = 3;

	private static long _fanCurveLastAttemptTick;

	private const long FanCurveMinWriteIntervalMs = 5000;

	internal static bool FanCurveManualUnsupported => _fanCurveUnsupported;

	// ══════════════════════════════════════════════════════════════════

	// ══════════════════════════════════════════════════════════════════

	private static string _fanCurveModeId = "default";

	internal static string CurrentFanCurveModeId => _fanCurveModeId;

	private static bool? _fanCurveVerifiedGen30;

	private static bool? _fanCurveVerifiedGen40;

	private static string _fanCurveVerifyNote = "尚未验证";

	private static long _fanCurveVerifyTick;

	private static int _fanCurveLazyInitState; // 0=未开始 · 1=进行中 · 2=已完成

	private static readonly object _fanCurveLazyInitLock = new object();

	private static bool _fanCurveDeferredCleanupDone;

	internal bool FanCurveVerified
	{
		get
		{
			if (!UsesBaolongda)
			{
				return false;
			}
			// **getter 只读缓存/配置文件， 不触发 EC 验证**（原实现在这里调 EnsureFanCurveLazyInit()
			if (DgpuGeneration == DgpuGenerationKind.Gen30)
			{
				return _fanCurveVerifiedGen30 ?? FanEcVerifyStore.Load(is30Series: true);
			}
			return _fanCurveVerifiedGen40 ?? FanEcVerifyStore.Load(is30Series: false);
		}
	}
	// **显式**确保风扇闸门只读验证已跑过（进程内缓存一次； 不发 WMI 写、 不写 EC）。
	internal void EnsureFanCurveReady()
	{
		EnsureFanCurveLazyInit();
	}

	private void EnsureFanCurveLazyInit()
	{
		if (!UsesBaolongda || Volatile.Read(ref _fanCurveLazyInitState) == 2)
		{
			return;
		}
		lock (_fanCurveLazyInitLock)
		{
			if (Volatile.Read(ref _fanCurveLazyInitState) == 2)
			{
				return;
			}
			_fanCurveLazyInitState = 1;
			try
			{
				long start = Environment.TickCount64;
				TryVerifyFanCurveReadOnly(out _);
				_fanCurveLazyInitState = 2;
				Logger.WriteLine("[init] 首次需要风扇能力 ⇒ 只读验证（耗时 " + (Environment.TickCount64 - start) + " ms，已缓存）");
			}
			catch (Exception ex)
			{
				_fanCurveLazyInitState = 2;
				Logger.WriteLine("[init] 风扇闸门懒加载异常（已吞掉，按未验证处理）：" + ex.GetType().Name + " " + ex.Message);
			}
		}
	}

	internal void RunDeferredFanStartupCleanup()
	{
		if (!UsesBaolongda || _fanCurveDeferredCleanupDone)
		{
			return;
		}
		_fanCurveDeferredCleanupDone = true;
		if (_fanCurveArmed)
		{
			Logger.WriteLine("[init] 曲线已被本次启动重放武装 ⇒ 跳过启动交回清理（避免刚接管就被停掉）");
			return;
		}
		long start = Environment.TickCount64;
		EnsureFanCurveLazyInit();

		RestoreBaolongdaFanFirmwareControl();
		Logger.WriteLine("[init] 首次打开设置 ⇒ 初始化风扇闸门/清理（耗时 " + (Environment.TickCount64 - start) + " ms，已缓存）");
	}
	// <para> 只读；SMU 是否真的可用另判 SmuAvailability.IsReady（与 PerfModeCapabilities 同源）。</para>
	internal bool WujieSmuApu
	{
		get
		{
			bool flag = WujieSmuGate.IsWujieApu();

			if (flag && !PawnIO.RyzenSmuService.IsPawnInstalled() && !_wujiePawnIoWarned)
			{
				_wujiePawnIoWarned = true;
				Logger.WriteError("[smu] ⛔ 无界 APU 机型但 PawnIO 驱动未安装 => SMU 自定义（PL/温度墙）不可用；"
					+ "请到「设置」或「CPU 调节」页安装 PawnIO 驱动");
			}
			return flag;
		}
	}

	internal bool XingyaoAmdSmuApu
	{
		get
		{
			WujieSmuGate.LogXingyaoPredicate();
			return WujieSmuGate.IsXingyaoSmuAllowed();
		}
	}

	internal bool GpuTelemetryCapability =>
		DgpuGeneration != MROToolkit.Gpu.DgpuGenerationKind.NoDgpu
		|| (MROToolkit.HardwareControl.lhm?.GpuHardwareSeen ?? false);

	internal bool T14AmdSmuApu => WujieSmuGate.IsT14SmuAllowed();

	internal bool SmuCustomApu => IsIp3Mold ? Ip3AmdSmuApu : WujieSmuApu || XingyaoAmdSmuApu || T14AmdSmuApu;

	internal bool CustomPowerUsesSmu =>
		PerfModeCapabilities.UsesSmuForCustomPower(UsesBaolongda, IsBaolongda30Series, smuReady: true, wujieApu: SmuCustomApu)
		&& SmuAvailability.IsReady;

	internal bool Ip3AmdSmuApu => IsIp3Mold && WujieSmuGate.IsIp3SmuAllowed();

	internal bool CustomModeIsLocalOnly =>
		IsIp3Mold || UsesBaolongda || SmuCustomApu || UsesWjGcuPayload || XingyaoLocalReady;

	/// <summary>同方 GCU 体系：无界、星耀，以及已连接 GCU 的同方机型（不含 NUC/UMI/宝龙达）。</summary>
	internal bool IsTongfangGcuMachine =>
		!UsesBaolongda
		&& (WujieSmuApu || XingyaoAmdSmuApu || (IsGcuConnected && !IsNucUmiFamily));

	/// <summary>无界机型 PawnIO 缺失提示只记一次（避免刷屏）。</summary>
	private static bool _wujiePawnIoWarned;

	internal static string FanCurveVerifyNote => _fanCurveVerifyNote;

	internal static bool FanBoostActive => _fanBoostActive && !FanBoostReleasePending;

	internal static bool FanBoostReleasePending => _fanBoostReleasePending || Volatile.Read(ref _fanBoostStopRequested) != 0;
	// ③ 读功能号 13 **回读确认转速真的上去了**（ 给风扇起转时间，多次采样）④ 关闭时恢复强冷前的曲线并重启闭环
	private bool TryApplyIntelMsrPowerLimit(bool enable, int pl1Watts, int pl2Watts, int tempWallC, out bool confirmed)
	{
		confirmed = false;
		if (!enable)
		{
			return true;
		}
		if (tempWallC > 0)
		{
			Logger.WriteError("[intel-msr] 温度墙暂不通过 MSR 写入，本次跳过");
		}
		bool ok = PawnIO.IntelMsrPowerLimit.TryApply(pl1Watts, pl2Watts, out bool locked, out string detail);
		confirmed = ok;
		if (ok)
		{
			int maxWatts = MROToolkit.Hardware.XingyaoPmc2.IsXingyaoPlatform() ? 100 : 200;
			if (pl1Watts > 0) Pl1 = Math.Clamp(pl1Watts, 5, maxWatts);
			if (pl2Watts > 0) Pl2 = Math.Clamp(pl2Watts, 5, maxWatts);
		}
		Logger.WriteError("[intel-msr] 自定义功耗 PL1=" + pl1Watts + "W PL2=" + pl2Watts + "W lock=" + locked + " ⇒ " + detail);
		return true;
	}

	internal bool TrySetEcFanBoost(bool on, out bool confirmed)
	{
		confirmed = false;

		if (on && MROToolkit.Hardware.DeclarationRuntime.FeatureBlocked("fanBoost", "ec", "gcu", "wmi-mailbox"))
		{
			return false;
		}
		try
		{
			if (!AcpiDriverEc.TryReadByte(1873, out byte value))
			{
				return false;
			}
			byte target = on ? (byte)(value | 0x40) : (byte)(value & ~0x40);
			if (!AcpiDriverEc.TryWriteByte(1873, target))
			{
				return false;
			}
			confirmed = AcpiDriverEc.TryReadByte(1873, out byte read)
				&& ((read & 0x40) != 0) == on;
			if (confirmed)
			{

				//   以前只写 QuickSwitches，导致关闭时被 upstream 判成"已经是关"而根本不下发。
				QuickSwitches["fanboost"] = on;
				FanBoost = on;
				_fanBoostActive = on;
			}
			Logger.WriteError("[fan] EC强冷=" + on + " clamp=0x" + target.ToString("X2") + " confirmed=" + confirmed);
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteError("[fan] EC强冷失败：" + ex.GetType().Name + " " + ex.Message);
			return false;
		}
	}

	/// <summary>
	/// 按 EC 回读刷新强冷状态。重启后软件侧是关、硬件 bit6 可能仍是开，
	/// 不同步就会出现「外面开关显示关、实际强冷还在」。
	/// </summary>
	internal bool SyncEcFanBoostState()
	{
		try
		{
			if (IsNucUmiFamily || IsGcuConnected || !AcpiDriverEc.TryReadByte(1873, out byte value))
			{
				return false;
			}
			bool on = (value & 0x40) != 0;
			QuickSwitches["fanboost"] = on;
			FanBoost = on;
			_fanBoostActive = on;
			Logger.WriteLineIfChanged("fan-boost-state-sync", "[fan] 强冷状态按 EC 回读同步 ⇒ " + (on ? "开" : "关"));
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[fan] 强冷状态同步失败：" + ex.Message);
			return false;
		}
	}

	internal bool TrySetFanBoostViaBackend(bool on, out bool confirmed)
	{
		if (!UsesBaolongda)
		{
			confirmed = false;
			return false;
		}
		if (!on)
		{
			Interlocked.Exchange(ref _fanBoostStopRequested, 1);
		}
		if (!Monitor.TryEnter(_fanCurveIoGate, 1000))
		{
			confirmed = false;
			Logger.WriteLine(on ? "[fan] 强冷：有风扇操作正在处理" : "[fan] 强冷：关闭请求已登记，等待当前操作结束");
			return true;
		}
		try
		{
			return SetBaolongdaFanBoost(on, out confirmed);
		}
		finally
		{
			Monitor.Exit(_fanCurveIoGate);
		}
	}

	private bool SetBaolongdaFanBoost(bool on, out bool confirmed)
	{
		confirmed = false;
		if (!on)
		{
			confirmed = !FanBoostReleasePending || TryReleaseBaolongdaFanBoost(onlyIfOwned: false);
			return true;
		}
		if (FanBoostReleasePending)
		{
			Interlocked.Exchange(ref _fanBoostStopRequested, 1);
			TryReleaseBaolongdaFanBoost(onlyIfOwned: false);
			return true;
		}
		if (MROToolkit.Hardware.DeclarationRuntime.FeatureBlocked("fanBoost", "ec", "gcu", "wmi-mailbox"))
		{
			Logger.WriteError("[fan] 强冷：声明表判为不可用 ⇒ 拒绝写入（未碰 EC）");
			return true;
		}
		if (_fanBoostActive)
		{
			confirmed = true;
			return true;
		}

		//   懒加载改造后「点强冷」这条路径**漏了** `EnsureFanCurveReady()` ⇒ EC 通道没打开 ⇒
		//   `FanWriter` 写入直接失败（日志 `通道=None` / `读 3 次仅成功 0 次`）⇒ 乐观勾选又被回滚 = "闪一下"。

		EnsureFanCurveReady();

		//   （EC 写入靠 PawnIO 模块；WMI 转速读取不需要它，所以"能看转速却点不了强冷"）。

		// 宝龙达模具走厂商 EC 窗口时不依赖 PawnIO，只有两条通道都不可用才提示。
		if (!PawnIO.RyzenSmuService.IsPawnInstalled() && !BaolongdaVendorEc.EnsureReady())
		{
			// 是否真的成功由后面的 FanWriter 写入/回读决定，失败再回滚。
			Logger.WriteError("[fan] PawnIO 驱动未安装且厂商 EC 通道不可用 ⇒ EC 写入会失败，请安装后再试");
		}

		_fanBoostSavedCurve = LoadBaolongdaFanCurve();
		_fanBoostSavedCurveModeId = _fanCurveModeId;
		ResetBaolongdaFanCurveSmoothing();
		if (_fanBoostSavedCurve != null && _fanBoostSavedCurve.Enabled)
		{
			SaveBaolongdaFanCurveOnly(_fanBoostSavedCurveModeId, CloneCurve(_fanBoostSavedCurve, enabled: false));
		}
		int baselineFirst = -1;
		int baselineSecond = -1;
		for (int attempt = 0; attempt < 3; attempt++)
		{
			if (TryReadFanSpeedsViaBackend(out baselineFirst, out baselineSecond))
			{
				break;
			}
			baselineFirst = baselineSecond = -1;
			if (attempt < 2)
			{
				Thread.Sleep(250);
			}
		}
		int units = DgpuGeneration == DgpuGenerationKind.Gen30
			? BaolongdaProfile.FanTrueMaxUnits30Series
			: BaolongdaProfile.FanTrueMaxUnits40Series;
		units = Math.Clamp(units, 1, BaolongdaProfile.FanManualMaxUnits100Rpm);
		int targetRpm = units * 100;
		if (FanBoostReleasePending)
		{
			TryReleaseBaolongdaFanBoost(onlyIfOwned: false);
			return true;
		}
		FanApplyResult applyResult = FanWriter.ApplyManualTargets(units, units, out string ecDetail, forBoost: true);
		bool takeoverVerified = applyResult == FanApplyResult.TakeoverVerified;
		bool sampled = false;
		int peakFirst = -1;
		int peakSecond = -1;
		long start = Environment.TickCount64;
		if (applyResult != FanApplyResult.Failed)
		{
			// 升速慢的机型要给足时间；一旦有响应就立刻返回，不必等满窗口。
			int timeoutMs = takeoverVerified ? 20_000 : 30_000;
			var response = new BaolongdaFanBoostResponse(targetRpm, baselineFirst, baselineSecond, takeoverVerified);
			while (!FanBoostReleasePending && Environment.TickCount64 - start < timeoutMs)
			{
				Thread.Sleep(500);
				if (FanBoostReleasePending)
				{
					break;
				}
				bool readOk = TryReadFanSpeedsViaBackend(out int first, out int second);
				if (readOk)
				{
					sampled = true;
					peakFirst = Math.Max(peakFirst, first);
					peakSecond = Math.Max(peakSecond, second);
				}
				if (response.Observe(readOk, first, second))
				{
					confirmed = true;
					break;
				}
			}
		}
		bool stopRequested = FanBoostReleasePending;
		confirmed = confirmed && !stopRequested;
		string result = stopRequested ? "收到关闭请求" : confirmed ? "双路转速已响应" : applyResult == FanApplyResult.Failed
			? "EC 下发失败" : sampled ? "EC 未响应（转速无抬升）" : "未取得转速采样";
		double waitedSeconds = (Environment.TickCount64 - start) / 1000.0;
		Logger.WriteLine($"[fan] 强冷：{result} · 目标={targetRpm} RPM · {ecDetail}"
			+ $" · 基线={baselineFirst}/{baselineSecond} · 峰值={peakFirst}/{peakSecond} RPM · 观察={waitedSeconds:0.0}s");
		if (confirmed)
		{
			_fanBoostActive = true;
			FanBoost = true;
			QuickSwitches["fanboost"] = true;
			_fanBoostUnits = units;
			_fanBoostReassertFailures = 0;
			_fanBoostNextReassertTick = Environment.TickCount64 + FanBoostReassertMs;
			return true;
		}
		bool rolledBack = TryReleaseBaolongdaFanBoost(onlyIfOwned: !stopRequested);
		Logger.WriteLine("[fan] 强冷：停止尝试 · 交回确认=" + rolledBack);
		return true;
	}

	/// <summary>有界重试交回：切档/退出时不依赖后续节拍。</summary>
	internal bool ReleaseFanBoostForExit(int attempts = 3)
	{
		bool released = false;
		for (int i = 0; i < Math.Max(1, attempts); i++)
		{
			released = TryReleaseBaolongdaFanBoost(onlyIfOwned: false);
			if (released)
			{
				break;
			}
			Thread.Sleep(200);
		}
		Logger.WriteLine("[fan] 强冷交回 · 尝试 " + attempts + " 次 · 确认=" + released + " · 待重试=" + FanBoostReleasePending);
		return released;
	}

	private bool TryReleaseBaolongdaFanBoost(bool onlyIfOwned)
	{
		_fanBoostReleasePending = true;
		if (Interlocked.Exchange(ref _fanBoostStopRequested, 0) != 0)
		{
			_fanBoostReleaseAttempts = 0;
		}
		_fanBoostActive = false;
		FanBoost = false;
		QuickSwitches["fanboost"] = false;
		_fanCurveArmed = false;
		if (_fanBoostReleaseAttempts == 0)
		{
			ClearRememberedFanBoost();
		}
		_fanBoostUnits = 0;
		_fanBoostReassertFailures = 0;
		_fanBoostNextReassertTick = 0;
		_fanBoostReleaseAttempts++;
		_fanBoostNextReleaseTick = Environment.TickCount64 + 2000;
		if (!FanWriter.TryReleaseBoostToFirmware(out string detail, onlyIfOwned))
		{
			Logger.WriteError($"[fan] 强冷：软件已关闭 · EC 交回未确认（{_fanBoostReleaseAttempts}/{FanBoostReleaseMaxAttempts}）· {detail}");
			return false;
		}
		Interlocked.Exchange(ref _fanBoostStopRequested, 0);
		_fanBoostReleasePending = false;
		_fanBoostReleaseAttempts = 0;
		_fanBoostNextReleaseTick = 0;
		_fanCurveRestorePending = false;
		_fanCurveRestoreAttempts = 0;
		ResetBaolongdaFanCurveSmoothing();
		BaolongdaFanCurveSettings saved = _fanBoostSavedCurve;
		string savedModeId = _fanBoostSavedCurveModeId;
		_fanBoostSavedCurve = null;
		_fanBoostSavedCurveModeId = null;
		Logger.WriteLine("[fan] 强冷：已交回固件 · " + detail);
		if (saved != null && saved.Enabled && !saved.IsUnreadableArchive
			&& !SaveBaolongdaFanCurve(savedModeId, saved))
		{
			Logger.WriteError("[fan] 强冷：EC 已交回，曲线存档恢复失败");
		}
		return true;
	}

	private void ReassertBaolongdaFanBoost()
	{
		if (_fanBoostUnits <= 0 || Environment.TickCount64 < _fanBoostNextReassertTick)
		{
			return;
		}
		bool ok = FanWriter.TryReassertManualTargets(_fanBoostUnits, _fanBoostUnits, out string detail);
		if (ok)
		{
			if (_fanBoostReassertFailures > 0)
			{
				Logger.WriteLine("[fan] 强冷：接管重申已恢复 · " + detail);
			}
			_fanBoostReassertFailures = 0;
			_fanBoostNextReassertTick = Environment.TickCount64 + FanBoostReassertMs;
			return;
		}
		_fanBoostReassertFailures++;
		_fanBoostNextReassertTick = Environment.TickCount64 + FanBoostReassertBackoffMs;
		Logger.WriteLineIfChanged("baolongda-fanboost-reassert", "[fan] 强冷：接管重申未确认 · " + detail);
	}

	private static void ClearRememberedFanBoost()
	{
		try
		{
			if (AppConfig.Get("fanboost_quick", 0) == 1)
			{
				AppConfig.Set("fanboost_quick", 0);
				AppConfig.Flush();
			}
		}
		catch (Exception ex)
		{
			Logger.WriteError("[fan] 强冷：保存关闭状态失败 · " + ex.Message);
		}
	}

	private static BaolongdaFanCurveSettings CloneCurve(BaolongdaFanCurveSettings c, bool enabled)
	{
		return new BaolongdaFanCurveSettings
		{
			Enabled = enabled,
			FormatVersion = c.FormatVersion,
			SyncEnabled = c.SyncEnabled,
			HysteresisC = c.HysteresisC,
			IntervalMs = c.IntervalMs,
			MinRpm = c.MinRpm,
			MaxRpm = c.MaxRpm,
			Channel0Temperatures = c.Channel0Temperatures.ToArray(),
			Channel0Rpms = c.Channel0Rpms.ToArray(),
			Channel1Temperatures = c.Channel1Temperatures.ToArray(),
			Channel1Rpms = c.Channel1Rpms.ToArray()
		};
	}

	internal bool TrySetFanManualViaBackend(bool enable, int firstChannelUnits100Rpm, int secondChannelUnits100Rpm, out bool confirmed, out bool manualAccepted)
	{
		confirmed = false;
		manualAccepted = false;
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null || _disposed)
		{
			return false;
		}
		try
		{

			Logger.WriteLineIfChanged("baolongda-fanwmi-write-disabled",
				"[fan] WMI 写风扇已禁用（功能号 20=1 在真机会卡死）⇒ 本次不写 20/21（⭐ 风扇接管将改走 EC，见 --fan-ec-test）");
			return false;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达 风扇：⭐ 操作异常（已吞掉）：" + ex.Message);
			return true;
		}
	}

	internal bool TryReadFanSpeedsViaBackend(out int firstChannelRpm, out int secondChannelRpm)
	{
		firstChannelRpm = 0;
		secondChannelRpm = 0;
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null || _disposed)
		{
			return false;
		}
		try
		{
			if (!wmi.TryReadFanSpeeds(out BaolongdaWmi.FanSpeeds speeds))
			{
				return false;
			}
			firstChannelRpm = (speeds.First > 0) ? speeds.First : 0;
			secondChannelRpm = (speeds.Second > 0) ? speeds.Second : 0;
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达 风扇：⭐ 读取异常：" + ex.Message);
			return false;
		}
	}

	private const int BaolongdaPlMinWatts = BaolongdaProfile.PlMinWatts;
	private const int BaolongdaPl1MaxWatts = BaolongdaProfile.Pl1MaxWatts;
	private const int BaolongdaPl2MaxWatts = BaolongdaProfile.Pl2MaxWatts;
	private const int BaolongdaTccMinCelsius = BaolongdaProfile.TccMinCelsius;
	private const int BaolongdaTccMaxCelsius = BaolongdaProfile.TccMaxCelsius;

	private const int BaolongdaUnset = BaolongdaProfile.Unset;
	private int _baolongdaMemPl1;
	private int _baolongdaMemPl2;
	private int _baolongdaMemTempWall;
	// * 板号/代际缓存 = 静态判据只读一次注册表。
	private PawnIO.SmuPowerSnapshot _baolongdaSmuSnapshot;
	private DateTime _baolongdaSmuSnapshotAt = DateTime.MinValue;
	private int _baolongda30SeriesCache = -1;

	private void ApplyBaolongdaPowerRanges()
	{
		Pl1Minimum = BaolongdaPlMinWatts;
		Pl1Maximum = BaolongdaPl1MaxWatts;
		Pl2Minimum = BaolongdaPlMinWatts;
		Pl2Maximum = BaolongdaPl2MaxWatts;
		TccMinimum = BaolongdaTccMinCelsius;
		TccMaximum = BaolongdaTccMaxCelsius;

		Pl1 = _baolongdaMemPl1;
		Pl2 = _baolongdaMemPl2;
		TccTarget = _baolongdaMemTempWall;
	}

	public bool BaolongdaPl1Unset => UsesBaolongda && _baolongdaMemPl1 <= BaolongdaUnset;

	public bool BaolongdaPl2Unset => UsesBaolongda && _baolongdaMemPl2 <= BaolongdaUnset;

	public bool BaolongdaTempWallUnset => UsesBaolongda && _baolongdaMemTempWall <= BaolongdaUnset;
	// ⇒ PL1/PL2/温度墙**只能走 SMU**；40 系（<c>MRID6-23</c>）有功能号 23 ⇒ 保持原 WMI 路径不变。</para>
	internal bool IsBaolongda30Series
	{
		get
		{
			if (!UsesBaolongda)
			{
				return false;
			}
			if (DgpuGeneration == DgpuGenerationKind.Gen30)
			{
				return true;
			}
			int cached = Volatile.Read(ref _baolongda30SeriesCache);
			if (cached >= 0)
			{
				return cached == 1;
			}

			string board = BoardWhitelist.ReadBoardProduct();
			bool match = string.Equals(board, "MRID6", StringComparison.OrdinalIgnoreCase);
			Volatile.Write(ref _baolongda30SeriesCache, match ? 1 : 0);
			return match;
		}
	}

	internal int BaolongdaStapmTimeSeconds { get; private set; }
	/// <summary>当前 SMU slow 时间窗（秒，0 = 读不到）；30 系与无界共用，只读采样。</summary>
	internal int SmuSlowTimeSeconds { get; private set; }

	internal bool UsesWjGcuPayload => string.Equals(GcuIdentity.Variant, "WJ", StringComparison.OrdinalIgnoreCase);

	internal int WujieLiveStapmWatts { get; private set; }

	internal int WujieLiveFastWatts { get; private set; }

	/// <summary>当前 SMU 慢速功率(sPPT)（W，0 = 读不到）；只读采样。</summary>
	internal int SmuSlowLimitWatts { get; private set; }

	/// <summary>最近一次 30 系 SMU **只读**采样（null = 还没读/读不到；仅供日志与 UI 判断，不参与下发）。</summary>
	internal PawnIO.SmuPowerSnapshot BaolongdaSmuSnapshot => _baolongdaSmuSnapshot;
	// <para> 失败方向：PawnIO 不可用 / 非 AMD / 读表失败 ⇒ 返回 false + 日志；调用方必须如实处理

	internal void RefreshWujieSmuSnapshot()
	{
		try
		{
			PawnIO.RyzenSmuService smu = MROToolkit.Mode.ModeControl.SharedSmu;
			if (smu == null)
			{
				return;
			}
			PawnIO.SmuPowerSnapshot snapshot = smu.GetPowerSnapshot(writeLog: false);
			if (snapshot == null)
			{
				return;
			}
			_baolongdaSmuSnapshot = snapshot;
			_baolongdaSmuSnapshotAt = DateTime.UtcNow;

			BaolongdaStapmTimeSeconds = 0;
			SmuSlowTimeSeconds = 0;
			SmuSlowLimitWatts = 0;
			int wjStapm = (snapshot.Stapm > 0f && !float.IsNaN(snapshot.Stapm)) ? (int)Math.Round(snapshot.Stapm) : 0;
			int wjFast = (snapshot.Fast > 0f && !float.IsNaN(snapshot.Fast)) ? (int)Math.Round(snapshot.Fast) : 0;
			int wjLo = MROToolkit.Hardware.WujieSmuGate.PlMinWatts;
			int wjHi = MROToolkit.Hardware.WujieSmuGate.PlMaxWatts;

			// 固件可能把 STAPM 改回默认值，覆盖会把回退值当成基线再写回去。

			try
			{
				if (WujieLiveStapmWatts > 0 && wjStapm > 0 && Math.Abs(wjStapm - WujieLiveStapmWatts) > 1)
				{
					Logger.WriteError("[smu] 无界 STAPM 外部变化：" + WujieLiveStapmWatts + "W → " + wjStapm + "W（非本次下发；可能固件回退/GCU 下发/切换性能模式）");
				}
				if (WujieLiveFastWatts > 0 && wjFast > 0 && Math.Abs(wjFast - WujieLiveFastWatts) > 1)
				{
					Logger.WriteError("[smu] 无界 fPPT 外部变化：" + WujieLiveFastWatts + "W → " + wjFast + "W（非本次下发；可能固件回退/GCU 下发/切换性能模式）");
				}
			}
			catch
			{
			}
			if (wjStapm >= wjLo && wjStapm <= wjHi)
			{
				WujieLiveStapmWatts = wjStapm;
			}
			if (wjFast >= wjLo && wjFast <= wjHi)
			{
				WujieLiveFastWatts = wjFast;
			}
			Logger.WriteLine("[smu] 无界当前值（只读 PM 表）：STAPM(PL1)=" + (wjStapm > 0 ? wjStapm + "W" : "读不到")
				+ " · fast(PL2)=" + (wjFast > 0 ? wjFast + "W" : "读不到"));
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[smu] 无界时间窗刷新异常（已吞掉）：" + ex.GetType().Name + " " + ex.Message);
		}
	}

	private static bool TryReadWujieFanWord(int address, out int rpm)
	{
		rpm = -1;
		// 优先 ACPI EC；ACPIDriver 不可用再走 I2EC/LPC。
		if (AcpiDriverEc.TryReadByte(address, out byte highByte)
			&& AcpiDriverEc.TryReadByte(address + 1, out byte lowByte))
		{
			int acpiRpm = (highByte << 8) | lowByte;
			if (acpiRpm > 0 && acpiRpm < 8000)
			{
				rpm = acpiRpm;
				return true;
			}
		}
		if (EcPortIo.TryReadBytes(address, 2, out int[] values) && values.Length == 2)
		{
			rpm = ((values[0] & 0xFF) << 8) | (values[1] & 0xFF);
			return true;
		}
		return false;
	}

	/// <summary>GCU FanInfo 缺失时的只读 EC 兜底：CPU 0x0464/0x0465，GPU 0x046C/0x046D（大端）。</summary>
	internal bool TryReadGcuEcFanSpeeds(out int cpuRpm, out int gpuRpm)
	{
		cpuRpm = -1;
		gpuRpm = -1;
		// 无 GCU 服务的同方机型也要能读 EC；只排除确实不走这套地址的机型。
		if (UsesBaolongda || WujieSmuApu || IsNucUmiFamily)
		{
			return false;
		}
		// 先读占空比：0xFFFF 在风扇停转时也可能是“全 1/停转”标志，
		// 若占空比为 0 就按 0 RPM 处理，而不是当成 65535 转速。
		bool dutyOk = TryReadGcuEcFanDuties();
		// 一次打开 ACPIDriver 批量读 4 个寄存器；失败再走单字节 ACPI/I2EC/LPC。
		bool acpiOk = AcpiDriverEc.TryReadFanWords(0x0464, 0x0465, 0x046C, 0x046D, out int acpiCpu, out int acpiGpu);
		bool cpuOk = IsPlausibleFanRpm(acpiCpu)
			|| (acpiCpu == 0xFFFF && dutyOk && CpuFanDuty <= 0);
		bool gpuOk = IsPlausibleFanRpm(acpiGpu)
			|| (acpiGpu == 0xFFFF && dutyOk && GpuFanDuty <= 0);
		if (acpiCpu == 0xFFFF && dutyOk && CpuFanDuty <= 0) acpiCpu = 0;
		if (acpiGpu == 0xFFFF && dutyOk && GpuFanDuty <= 0) acpiGpu = 0;
		if (cpuOk) cpuRpm = acpiCpu;
		if (gpuOk) gpuRpm = acpiGpu;
		if (!cpuOk)
		{
			cpuOk = TryReadEcFanWord(0x0464, out int fallbackCpu, lowOffset: 1, allowAcpi: false)
				&& IsPlausibleFanRpm(fallbackCpu);
			if (cpuOk) cpuRpm = fallbackCpu;
		}
		if (!gpuOk)
		{
			gpuOk = TryReadEcFanWord(0x046C, out int fallbackGpu, lowOffset: 1, allowAcpi: false)
				&& IsPlausibleFanRpm(fallbackGpu);
			if (gpuOk) gpuRpm = fallbackGpu;
		}

		// GCU 的 FanInfo 也是从 EC 0x75B/0x75C 读占空比后 /2；
		// FanInfo 缺失时用同一对只读寄存器补百分比，避免只剩 RPM、没有百分比。
		return acpiOk || cpuOk || gpuOk || dutyOk;
	}

	// 255（0xFF）是脏值/未映射，不能当有效转速。
	private static bool IsPlausibleFanRpm(int rpm) => rpm is > 0 and < 12000 && rpm != 255;

	internal bool TryReadGcuEcFanDuties()
	{
		try
		{
			// 同一句柄一次读两个字节：避免两次独立打开之间被固件改写，减少"时有时无"。
			if (AcpiDriverEc.TryReadMany(new[] { 1883, 1884 }, out byte[] dutyPair))
			{
				byte cpuDuty = dutyPair[0];
				byte gpuDuty = dutyPair[1];
				// 0xFF 是未映射/停转填充值，不能换算成 100%。
				if (cpuDuty == 0xFF || gpuDuty == 0xFF)
				{
					// 读失败/未映射时保留上一次的有效值，不要退回 0%，避免界面"时有时无"。
					Logger.WriteLineIfChanged("gcu-ec-duty-bad", "[fan] 主界面占空比不可用：0x75B=0x" + cpuDuty.ToString("X2") + " · 0x75C=0x" + gpuDuty.ToString("X2") + "（保留上次值）");
					return false;
				}
				CpuFanDuty = Math.Clamp(cpuDuty / 2, 0, 100);
				GpuFanDuty = Math.Clamp(gpuDuty / 2, 0, 100);
				Logger.WriteLineIfChanged("gcu-ec-duty-raw", "[fan] 主界面占空比来源=EC 0x75B/0x75C：" + cpuDuty + "/" + gpuDuty + " ⇒ " + CpuFanDuty + "%/" + GpuFanDuty + "%");
				return true;
			}
		}
		catch
		{
		}
		return false;
	}

	private static bool TryReadEcFanWord(int highAddress, out int rpm, int lowOffset, bool allowAcpi = true)
	{
		rpm = -1;
		try
		{
			// 优先 ACPI EC（与 OpenRevo 一致）；ACPIDriver 不可用时再退 I2EC/LPC。
			if (allowAcpi && AcpiDriverEc.TryReadByte(highAddress, out byte highByte)
				&& AcpiDriverEc.TryReadByte(highAddress + lowOffset, out byte lowByte))
			{
				rpm = (highByte << 8) | lowByte;
				if (rpm > 0 && rpm < 8000) return true;
			}
			if (EcPortIo.TryReadByte(highAddress, out int highValue)
				&& EcPortIo.TryReadByte(highAddress + lowOffset, out int lowValue))
			{
				rpm = ((highValue & 0xFF) << 8) | (lowValue & 0xFF);
				return rpm > 0 && rpm < 8000;
			}
		}
		catch
		{
		}
		return false;
	}

	internal void ApplyGcuEcFanSpeeds(int cpuRpm, int gpuRpm)
	{
		if (cpuRpm >= 0) CpuFanRpm = cpuRpm;
		if (gpuRpm >= 0) GpuFanRpm = gpuRpm;
		MarkFanInfoReceived();
	}

	internal bool TryReadWujieEcFanSpeeds(out int fan1Rpm, out int fan2Rpm)
	{
		fan1Rpm = -1;
		fan2Rpm = -1;
		if (!WujieSmuApu)
		{
			return false;
		}
		try
		{

			// 无界风扇转速改用与风扇曲线同源的 I2EC 寄存器：主扇 0x0464/0x0465（大端），副扇 0x046C/0x046D；
			// 主扇 = CPU 侧、副扇 = GPU 侧。读取优先 ACPIDriver，其次 I2EC/LPC，最后回退旧的 0xC834/0xC835（×100）。
			bool okMain = TryReadWujieFanWord(0x0464, out int mainRpm);
			bool okSecondary = TryReadWujieFanWord(0x046C, out int secondaryRpm);
			if (okMain)
			{
				fan1Rpm = mainRpm;
			}
			if (okSecondary)
			{
				fan2Rpm = secondaryRpm;
			}
			if (okMain || okSecondary)
			{
				return true;
			}
			bool ok1 = EcPortIo.TryReadByte(0xC834, out int byte1);
			bool ok2 = EcPortIo.TryReadByte(0xC835, out int byte2);
			if (!ok1 && !ok2)
			{
				return false;
			}
			if (ok1)
			{
				fan1Rpm = byte1 * 100;
			}
			if (ok2)
			{
				fan2Rpm = byte2 * 100;
			}
			return true;
		}
		catch
		{
			return false;
		}
	}

	internal void NoteSmuSlowTimeApplied(int seconds)
	{
		SmuSlowTimeSeconds = seconds;
		if (_baolongdaSmuSnapshot != null)
		{
			_baolongdaSmuSnapshot = _baolongdaSmuSnapshot with { SlowTimeSeconds = seconds };
		}
	}

	internal bool RefreshBaolongda30SeriesSmuPower(bool force = false, bool requireStableStapmTime = false)
	{
		if (!IsBaolongda30Series)
		{
			return false;
		}
		if (!force && _baolongdaSmuSnapshot != null && (DateTime.UtcNow - _baolongdaSmuSnapshotAt).TotalSeconds < 30.0)
		{
			return true;
		}
		try
		{
			PawnIO.RyzenSmuService smu = MROToolkit.Mode.ModeControl.SharedSmu;
			if (smu == null)
			{
				Logger.WriteError("[smu-30] 读取当前功耗墙失败：PawnIO/SMU 不可用（30 系的 PL/温度墙只能走 SMU；需要管理员权限）");
				return false;
			}
			PawnIO.SmuPowerSnapshot snapshot = smu.GetPowerSnapshot(writeLog: false);
			if (snapshot == null)
			{
				Logger.WriteError("[smu-30] 读取当前功耗墙失败：PM 表读不到（SMU 初始化过了但表没有数据）");
				return false;
			}
			_baolongdaSmuSnapshot = snapshot;
			_baolongdaSmuSnapshotAt = DateTime.UtcNow;
			// * 下发基线/回读确认不需要它时传 false（省一次 ~0.4 s 的 PM 表读）。
			int stapmTimeSeconds = snapshot.StapmTimeSeconds ?? 0;
			if (requireStableStapmTime && stapmTimeSeconds > 0)
			{
				PawnIO.SmuPowerSnapshot second = smu.GetPowerSnapshot(writeLog: false);
				int secondTime = (second != null) ? (second.StapmTimeSeconds ?? 0) : 0;
				if (secondTime <= 0 || Math.Abs(secondTime - stapmTimeSeconds) > 1)
				{
					Logger.WriteError($"[smu] STAPM 时间窗读数不稳定（{stapmTimeSeconds}s → {secondTime}s）"
						+ " ⇒ 视为「未设置」：UI 行照建、值显示「未设置」；也不拿它做写入回读确认（⛔ 不显示不可信的值）");
					stapmTimeSeconds = 0;
				}
			}
			BaolongdaStapmTimeSeconds = stapmTimeSeconds;
		SmuSlowTimeSeconds = snapshot.SlowTimeSeconds ?? 0;
		SmuSlowLimitWatts = RoundPositive(snapshot.Slow);

			int pl1 = RoundPositive(snapshot.Slow);
			if (pl1 >= BaolongdaPlMinWatts && pl1 <= BaolongdaPl1MaxWatts)
			{
				_baolongdaMemPl1 = pl1;
				Pl1 = pl1;
			}
			int pl2 = RoundPositive(snapshot.Fast);
			if (pl2 >= BaolongdaPlMinWatts && pl2 <= BaolongdaPl2MaxWatts)
			{
				_baolongdaMemPl2 = pl2;
				Pl2 = pl2;
			}
			int wall = RoundPositive(snapshot.TctlTemp);
			if (wall >= BaolongdaTccMinCelsius && wall <= BaolongdaTccMaxCelsius)
			{
				_baolongdaMemTempWall = wall;
				TccTarget = wall;
			}
			Logger.WriteError($"[smu-30] 当前功耗墙（只读 PM 表）：PL1(slow)={ShowUnset(_baolongdaMemPl1, "W")} "
				+ $"PL2(fast)={ShowUnset(_baolongdaMemPl2, "W")} 温度墙(tctl)={ShowUnset(_baolongdaMemTempWall, "℃")} "
				+ $"STAPM 时间窗={(BaolongdaStapmTimeSeconds > 0 ? BaolongdaStapmTimeSeconds + "s" : "读不到")} "
			+ $"slow 时间窗={(SmuSlowTimeSeconds > 0 ? SmuSlowTimeSeconds + "s" : "读不到")} "
				+ $"(PM 表 0x{snapshot.TableVersion:X6})");
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteError("[smu-30] 读取当前功耗墙异常（已吞掉、按读不到处理）：" + ex.GetType().Name + " " + ex.Message);
			return false;
		}
		static int RoundPositive(float value)
		{
			if (float.IsNaN(value) || float.IsInfinity(value) || value <= 0f)
			{
				return 0;
			}
			return (int)Math.Round(value, MidpointRounding.AwayFromZero);
		}
	}
	// 30 系 SMU 没有"恢复默认"命令 ⇒ 至少把**本地记忆**清成"未设置"，让界面如实显示"本次运行未下发过"
	internal void ClearBaolongdaPowerLimitMemory()
	{
		_baolongdaMemPl1 = 0;
		_baolongdaMemPl2 = 0;
		_baolongdaMemTempWall = 0;
		Pl1 = 0;
		Pl2 = 0;
		TccTarget = 0;

		_baolongdaSmuSnapshot = null;
		_baolongdaSmuSnapshotAt = DateTime.MinValue;
	}
	// （30 系 · SMU 功耗墙）：某几项 **SMU 写成功**后更新"本地记忆"与只读快照
	internal void NoteBaolongdaSmuLimitsApplied(int pl1Watts, int pl2Watts, int tempWallC)
	{
		if (pl1Watts > 0)
		{
			_baolongdaMemPl1 = pl1Watts;
			Pl1 = pl1Watts;
		}
		if (pl2Watts > 0)
		{
			_baolongdaMemPl2 = pl2Watts;
			Pl2 = pl2Watts;
		}
		if (tempWallC > 0)
		{
			_baolongdaMemTempWall = tempWallC;
			TccTarget = tempWallC;
		}
		if (_baolongdaSmuSnapshot != null)
		{
			PawnIO.SmuPowerSnapshot snapshot = _baolongdaSmuSnapshot;
			_baolongdaSmuSnapshot = snapshot with
			{
				Stapm = (pl1Watts > 0) ? pl1Watts : snapshot.Stapm,
				Slow = (pl1Watts > 0) ? pl1Watts : snapshot.Slow,
				Fast = (pl2Watts > 0) ? pl2Watts : snapshot.Fast,
				TctlTemp = (tempWallC > 0) ? tempWallC : snapshot.TctlTemp
			};
			_baolongdaSmuSnapshotAt = DateTime.UtcNow;
		}
	}
	// （30 系 · SMU 功耗墙）：STAPM 时间窗 **SMU 写成功**后更新本地记忆/快照（单位：秒）。
	internal void NoteBaolongdaSmuStapmTimeApplied(int seconds)
	{
		if (seconds <= 0)
		{
			return;
		}
		BaolongdaStapmTimeSeconds = seconds;
		if (_baolongdaSmuSnapshot != null)
		{
			_baolongdaSmuSnapshot = _baolongdaSmuSnapshot with { StapmTimeSeconds = seconds };
			_baolongdaSmuSnapshotAt = DateTime.UtcNow;
		}
	}

	// 宝龙达没有曲线表：协议只提供"手动开关 + 固定目标转速"，
	// 所以曲线由程序读温度 → 查表 → 写目标转速，形成软件闭环。
	// 通道归属：FanType 0（大扇）跟 GPU 温度、FanType 1（小扇）跟 CPU 温度；
	// 若出现 CPU 满载时 GPU 扇狂转，先把 FanChannelMappingConfirmed 改回 false 再复查归属。

	internal static readonly bool FanChannelMappingConfirmed = true;

	/// <summary>风扇通道 0（大扇）对应协议的 FanType 值。</summary>
	internal const int BaolongdaFanTypeLarge = BaolongdaProfile.FanTypeLarge;

	/// <summary>风扇通道 1（小扇）对应协议的 FanType 值。</summary>
	internal const int BaolongdaFanTypeSmall = BaolongdaProfile.FanTypeSmall;

	private volatile bool _baolongdaFanCurveApplied;

	private readonly FanCurveDecider _baolongdaCurveDecider0 = new FanCurveDecider();
	private readonly FanCurveDecider _baolongdaCurveDecider1 = new FanCurveDecider();

	// 软件闭环是否已被当前目标档“武装”；交回固件后必须 disarm，否则 3 s tick 会重新接管。
	private volatile bool _fanCurveArmed;
	private volatile bool _fanCurveRestorePending;
	/// <summary>本轮交回已尝试次数（成功或重新武装后清零）。</summary>
	private int _fanCurveRestoreAttempts;
	/// <summary>交回最多试几次（每次由下一轮 tick 重试），之后才认定交不回去。</summary>
	private const int FanCurveRestoreMaxAttempts = 3;
	private readonly object _fanCurveIoGate = new object();

	private const int BaolongdaCurveReassertMs = 30000;

	private long _baolongdaCurveLastWriteTick;

	private const double BaolongdaFanCurveAlphaUp = 0.5;

	private const double BaolongdaFanCurveAlphaDown = 0.2;

	private const double BaolongdaFanCurveSyncRatio = 0.85;

	private static double _baolongdaFanCurveSmoothedGpuTemp = double.NaN;

	private static double _baolongdaFanCurveSmoothedCpuTemp = double.NaN;

	private static int _fanCurveRampCh0Units = -1;

	private static int _fanCurveRampCh1Units = -1;

	private static int SmoothBaolongdaFanCurveTemp(ref double smoothedTempC, int rawTempC)
	{
		if (rawTempC <= 0)
		{
			return double.IsNaN(smoothedTempC)
				? rawTempC
				: (int)Math.Round(smoothedTempC, MidpointRounding.AwayFromZero);
		}
		if (double.IsNaN(smoothedTempC))
		{
			smoothedTempC = rawTempC;
			return rawTempC;
		}
		double alpha = (rawTempC >= smoothedTempC) ? BaolongdaFanCurveAlphaUp : BaolongdaFanCurveAlphaDown;
		smoothedTempC += alpha * (rawTempC - smoothedTempC);
		return (int)Math.Round(smoothedTempC, MidpointRounding.AwayFromZero);
	}

	private static void ResetBaolongdaFanCurveSmoothing()
	{
		_baolongdaFanCurveSmoothedGpuTemp = double.NaN;
		_baolongdaFanCurveSmoothedCpuTemp = double.NaN;

		_fanCurveRampCh0Units = -1;
		_fanCurveRampCh1Units = -1;
	}

	private static int RampFanUnitsToward(ref int state, int targetUnits, int maxUpUnits, int maxDownUnits)
	{
		if (state < 0)
		{
			state = targetUnits;
			return state;
		}
		int diff = targetUnits - state;
		if (diff > 0)
		{
			state += Math.Max(0, Math.Min(diff, maxUpUnits));
		}
		else if (diff < 0)
		{
			state -= Math.Max(0, Math.Min(-diff, maxDownUnits));
		}
		return state;
	}

	internal bool BaolongdaFanCurveApplied => _baolongdaFanCurveApplied;

	internal BaolongdaFanCurveSettings LoadBaolongdaFanCurve()
	{
		return LoadBaolongdaFanCurve(_fanCurveModeId);
	}

	internal BaolongdaFanCurveSettings LoadBaolongdaFanCurve(string modeId)
	{
		string id = string.IsNullOrWhiteSpace(modeId) ? "default" : modeId;
		BaolongdaFanCurveSettings settings = BaolongdaFanCurveStore.LoadForMode(id, FanRpmMaxForPercent, out bool fromModeFile);
		Logger.WriteLineIfChanged("fan-curve-mode-load-" + id,
			"[fan] 曲线：读取档位=" + id + "（来源=" + (fromModeFile ? "档位存档" : "默认兜底") + "）");
		return settings;
	}

	internal bool SaveBaolongdaFanCurve(BaolongdaFanCurveSettings settings)
	{
		return SaveBaolongdaFanCurve(_fanCurveModeId, settings);
	}

	/// <summary>只保存到指定档位，不立即接管风扇（用于编辑非活动档）。</summary>
	internal bool SaveBaolongdaFanCurveOnly(string modeId, BaolongdaFanCurveSettings settings)
	{
		if (!Monitor.TryEnter(_fanCurveIoGate, 2000))
		{
			Logger.WriteError("[fan] 曲线：仅保存等待 I/O 锁超时（档位=" + modeId + "）");
			return false;
		}
		try
		{
			return SaveBaolongdaFanCurveOnlyLocked(modeId, settings);
		}
		finally
		{
			Monitor.Exit(_fanCurveIoGate);
		}
	}

	private bool SaveBaolongdaFanCurveOnlyLocked(string modeId, BaolongdaFanCurveSettings settings)
	{
		if (settings == null)
		{
			return false;
		}
		string id = string.IsNullOrWhiteSpace(modeId) ? "default" : modeId;
		bool ok = BaolongdaFanCurveStore.SaveForMode(id, settings, out string path);
		Logger.WriteLine("[fan] 曲线：仅保存到档位 " + id + "（path=" + path + " · 不接管）⇒ ok=" + ok);
		return ok;
	}

	/// <summary>曲线目标档是否为当前活动档；只有活动档才允许武装软件闭环。</summary>
	private static bool IsFanCurveModeActive(string modeId)
	{
		string active = MROToolkit.Mode.PerfModeService.Instance?.ActiveModeId;
		return string.IsNullOrWhiteSpace(active) || string.Equals(active, modeId, StringComparison.Ordinal);
	}

	internal bool SaveBaolongdaFanCurve(string modeId, BaolongdaFanCurveSettings settings)
	{
		// 与周期 tick / 交回固件共用同一把门；最多等 2 秒，避免 UI 线程被 EC 校验拖死。
		if (!Monitor.TryEnter(_fanCurveIoGate, 2000))
		{
			Logger.WriteError("[fan] 曲线：保存等待 I/O 锁超时（档位=" + modeId + "）");
			return false;
		}
		try
		{
			return SaveBaolongdaFanCurveLocked(modeId, settings);
		}
		finally
		{
			Monitor.Exit(_fanCurveIoGate);
		}
	}

	private bool SaveBaolongdaFanCurveLocked(string modeId, BaolongdaFanCurveSettings settings)
	{
		if (settings == null)
		{
			return false;
		}
		string id = string.IsNullOrWhiteSpace(modeId) ? "default" : modeId;
		bool activeMode = IsFanCurveModeActive(id);
		if (activeMode)
		{
			_fanCurveModeId = id;
		}
		bool ok = BaolongdaFanCurveStore.SaveForMode(id, settings, out string path);
		Logger.WriteLine("[fan] 曲线：保存到档位 " + id + "（path=" + path + "）⇒ ok=" + ok);
		if (!ok)
		{
			if (!settings.Enabled && activeMode)
			{
				// 关闭当前曲线但落盘失败：仍必须交回固件，不能把风扇停在旧手动目标。
				_fanCurveArmed = false;
				Logger.WriteError("[fan] 曲线：关闭写入档位 " + id + " 失败 ⇒ 停用闭环并尝试交回固件");
				RestoreBaolongdaFanFirmwareControl();
			}
			else
			{
				Logger.WriteError("[fan] 曲线：写入档位 " + id + " 失败 ⇒ 保持当前曲线/武装状态不变");
			}
			return false;
		}
		if (activeMode)
		{
			_fanCurveArmed = settings.Enabled;
			// 只有活动档保存才影响当前闭环；非活动档不能重置活动档的决策器/熔断状态。
			// 曲线被保存（含只改开关）⇒ 决策器清零 ⇒ 下一个 tick **必定重写**。
			_baolongdaCurveDecider0.Reset();
			_baolongdaCurveDecider1.Reset();
			if (settings.Enabled && _fanCurveUnsupported)
			{
				_fanCurveUnsupported = false;
				_fanCurveManualRejectStreak = 0;
				_fanCurveLastAttemptTick = 0;
				Logger.WriteLine("[fan] 用户重新启用软件闭环 ⇒ 已重置失败熔断（⭐ 连续 3 次手动接管未生效会再次自动停用）");
			}
		}
		if (!settings.Enabled)
		{
			if (activeMode)
			{
				RestoreBaolongdaFanFirmwareControl();
			}
			else
			{
				Logger.WriteLine("[fan] 曲线：非活动档 " + id + " 已关闭，当前闭环不受影响");
			}
		}
		else if (activeMode)
		{
			ApplyBaolongdaFanCurveStep();
		}
		else
		{
			Logger.WriteLine("[fan] 曲线：非活动档 " + id + " 已保存，但不武装、不接管当前风扇");
		}
		return ok;
	}

	internal bool TryVerifyFanCurveReadOnly(out string conclusion)
	{
		conclusion = "尚未验证";
		if (!UsesBaolongda)
		{
			conclusion = "非宝龙达后端 ⇒ 不适用（⛔ 不开放）";
			return false;
		}
		bool is30 = DgpuGeneration == DgpuGenerationKind.Gen30;
		string genName = is30 ? "30系" : "40系";
		// ── A. EC 只读（主管道）：0xC83C=Fan1 目标 · 0xC83D=Fan2 目标 · 0xB20=手动接管掩码 ──
		bool ecOk = false;
		int fan1Set = -1;
		int fan2Set = -1;
		int mask = -1;
		string ecDetail;
		// 厂商通道优先且独占：可用时完全不碰 PawnIO（两边同一组 EC 端口，会互相抢）。
		byte vk1 = 0;
		byte vk2 = 0;
		byte vkMask = 0;
		bool vendorKid = BaolongdaVendorEc.TryReadEcIdentity(out _, out _, out string vendorKidNote)
			&& BaolongdaVendorEc.TryReadByte(0xC83C, out vk1)
			&& BaolongdaVendorEc.TryReadByte(0xC83D, out vk2)
			&& BaolongdaVendorEc.TryReadByte(0xB20, out vkMask)
			&& vk1 <= 0xC8 && vk2 <= 0xC8;
		if (vendorKid)
		{
			ecOk = true;
			fan1Set = vk1;
			fan2Set = vk2;
			mask = vkMask;
			ecDetail = "厂商EC：" + vendorKidNote + $" · 0xC83C=0x{vk1:X2} · 0xC83D=0x{vk2:X2} · 0xB20=0x{vkMask:X2} ⇒ ok=True（PawnIO 未参与）";
		}
		else try
		{
			bool r1 = EcLpcIo.TryReadByte(EcLpcIo.Fan1TargetAddress, out fan1Set);
			bool r2 = EcLpcIo.TryReadByte(EcLpcIo.Fan2TargetAddress, out fan2Set);
			bool r3 = EcLpcIo.TryReadByte(EcLpcIo.FanManualMaskAddress, out mask);

			//   而 `0xC834/0xC835=0x14`（2000 RPM）与 WMI 13 吻合 ⇒ 旧条件会造成**假否决** ❌
			bool identityOk = EcLpcIo.TryReadEcIdentity(out _, out _, out string idNote);
			ecOk = identityOk
				&& r1 && r2 && r3
				&& fan1Set >= 0 && fan1Set <= 0xC8
				&& fan2Set >= 0 && fan2Set <= 0xC8;
			ecDetail = $"EC 身份：{idNote} ⇒ {(identityOk ? "可访问" : "不可访问")}"
				+ $" · 0xC83C={(r1 ? fan1Set.ToString("X2") : "读不到")}"
				+ $" · 0xC83D={(r2 ? fan2Set.ToString("X2") : "读不到")}"
				+ $" · 0xB20={(r3 ? mask.ToString("X2") : "读不到")} ⇒ ok={ecOk}";
			// PawnIO 缺失时厂商驱动窗口是等效通道：判据不变（身份 + 三地址可读）。
			if (!ecOk)
			{
				bool vId = BaolongdaVendorEc.TryReadEcIdentity(out _, out _, out string vIdNote);
				bool v1 = BaolongdaVendorEc.TryReadByte(0xC83C, out byte vFan1);
				bool v2 = BaolongdaVendorEc.TryReadByte(0xC83D, out byte vFan2);
				bool v3 = BaolongdaVendorEc.TryReadByte(0xB20, out byte vMask);
				bool vendorOk = vId && v1 && v2 && v3 && vFan1 <= 0xC8 && vFan2 <= 0xC8;
				ecDetail += " · 厂商EC：" + (vId ? vIdNote : "身份读不到")
					+ $" · 0xC83C={(v1 ? "0x" + vFan1.ToString("X2") : "读不到")}"
					+ $" · 0xC83D={(v2 ? "0x" + vFan2.ToString("X2") : "读不到")}"
					+ $" · 0xB20={(v3 ? "0x" + vMask.ToString("X2") : "读不到")} ⇒ ok={vendorOk}";
				ecOk = vendorOk;
			}
		}
		catch (Exception ex)
		{
			ecDetail = "EC 读取异常：" + ex.GetType().Name;
		}

		string wmiDetail = "WMI 不可用";
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi != null)
		{
			try
			{
				string rpmText = wmi.TryReadFanSpeeds(out BaolongdaWmi.FanSpeeds speeds)
					? speeds.First + "/" + speeds.Second
					: "读不到";
				string sw20 = "读不到";
				if (wmi.TryInvokeRawGet(BaolongdaWmi.Function.MaxFanSpeedSwitch, new byte[1], out byte[] raw20) && raw20 != null)
				{
					int count = Math.Min(8, raw20.Length);
					string hex = count > 0 ? BitConverter.ToString(raw20, 0, count).Replace('-', ' ') : "空";
					sw20 = hex;
				}
				wmiDetail = $"WMI 13={rpmText} RPM · WMI20=[{sw20}]（⚠️ 仅对照，不作为开放依据）";
			}
			catch
			{
			}
		}

		bool verified = FanEcVerifyStore.Load(is30);
		if (is30)
		{
			_fanCurveVerifiedGen30 = verified;
		}
		else
		{
			_fanCurveVerifiedGen40 = verified;
		}
		_fanCurveVerifyTick = Environment.TickCount64;
		conclusion = verified
			? $"cfg 已标记（{genName} · 仅诊断）"
			: (ecOk
				? $"EC 只读可用（{genName}）· cfg 未标记（仅诊断；UI 已直接开放）"
				: $"不可用（{genName} · EC 三地址未全部读到合理值）");
		_fanCurveVerifyNote = conclusion;
		Logger.WriteLine($"[fan] 风扇接管只读验证（诊断）：{genName} · {ecDetail} · {wmiDetail} ⇒ {conclusion}");
		Logger.WriteLine($"[fan] 风扇控制：宝龙达 ⇒ 直接开放（30/40 系已验证；cfg 仅诊断，不再作为 UI 开关条件）");

		//   宝龙达的风扇强冷 / 风扇曲线 / 电池充电阈值全部走 EC 写入 => 依赖 PawnIO；

		if (!PawnIO.RyzenSmuService.IsPawnInstalled() && !BaolongdaVendorEc.EnsureReady())
		{
			Logger.WriteError("[fan] 厂商 EC 不可用，且未检测到 PawnIO 驱动");
		}
		return ecOk;
	}

	private void RunBaolongdaFanCurveTick()
	{
		ApplyBaolongdaFanCurveStep();
	}

	/// <summary>曲线单步入口：tick 与保存/接管/交回共用一把互斥，避免并发改决策器/斜坡状态。</summary>
	internal bool ApplyBaolongdaFanCurveStep()
	{
		if (!Monitor.TryEnter(_fanCurveIoGate))
		{
			return false;
		}
		try
		{
			if (FanBoostReleasePending)
			{
				if (Volatile.Read(ref _fanBoostStopRequested) != 0
					|| (_fanBoostReleaseAttempts < FanBoostReleaseMaxAttempts && Environment.TickCount64 >= _fanBoostNextReleaseTick))
				{
					TryReleaseBaolongdaFanBoost(onlyIfOwned: false);
				}
				return false;
			}
			if (_fanBoostActive)
			{
				// 强冷期间按固定节拍重申接管位，固件丢位后自动补回。
				ReassertBaolongdaFanBoost();
			}
			if (_fanCurveRestorePending && !_fanBoostActive)
			{
				_fanCurveRestorePending = false;
				Logger.WriteLine("[fan] 曲线：重试上次未完成的交回固件");
				RestoreBaolongdaFanFirmwareControl();
				return false;
			}
			return ApplyBaolongdaFanCurveStepLocked();
		}
		finally
		{
			Monitor.Exit(_fanCurveIoGate);
		}
	}

	private bool ApplyBaolongdaFanCurveStepLocked()
	{
		if (_fanCurveUnsupported)
		{
			Logger.WriteLineIfChanged("baolongda-fancurve-unsupported",
				"[fan] 曲线：⛔ 已熔断停用（本机固件不接受手动风扇接管）⇒ 本轮及以后不再写 20/21；"
				+ "请检查 --fan-probe 报告，或重启后在「风扇曲线」里手动重新启用再试 ✅");
			return false;
		}

		try
		{
			return ApplyBaolongdaFanCurveStepCore();
		}
		catch (Exception ex)
		{
			_fanCurveUnsupported = true;
			Logger.WriteError("[fan] ⚠️ 曲线单步异常 ⇒ 已自动停用软件闭环（防止异常穿透定时器导致界面卡死）："
				+ ex.GetType().Name + " " + ex.Message);
			return false;
		}
	}

	private bool ApplyBaolongdaFanCurveStepCore()
	{
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null || _disposed)
		{
			return false;
		}

		if (_fanBoostActive)
		{
			Logger.WriteLineIfChanged("baolongda-fancurve-boost",
				"[fan] 曲线：强冷进行中 ⇒ 跳过软件闭环（⛔ 不覆盖强冷的直接满转）");
			return false;
		}
		if (!_fanCurveArmed)
		{
			Logger.WriteLineIfChanged("baolongda-fancurve-disarmed",
				"[fan] 曲线：当前档位未武装软件闭环 ⇒ 本轮不写（交回固件后不会被 tick 自动接管）");
			return false;
		}
		string activeModeId = MROToolkit.Mode.PerfModeService.Instance?.ActiveModeId;
		if (!string.IsNullOrWhiteSpace(activeModeId)
			&& !string.Equals(activeModeId, _fanCurveModeId, StringComparison.Ordinal))
		{
			// 外部按键/EC 切档不会经过 PerfModeService：这里发现档位已变就立即交回固件。
			_fanCurveArmed = false;
			Logger.WriteError("[fan] 曲线：活动档=" + activeModeId + " 与曲线档=" + _fanCurveModeId
				+ " 不一致 ⇒ 自动交回固件（停止软件接管）");
			RestoreBaolongdaFanFirmwareControl();
			return false;
		}

		if (!FanChannelMappingConfirmed)
		{
			Logger.WriteLineIfChanged("baolongda-fancurve-gate",
				"宝龙达风扇曲线：⚠️ **通道归属尚未确认**（⭐ 用 --fan-watch 在 CPU/GPU 分别加载下观察 ✅）"
				+ " ⇒ ⭐ 软件闭环**已就绪但【拒绝执行】**，⛔ 一个字节都不写 ✅"
				+ "（⭐ 确认后把 MechrevoHw.FanChannelMappingConfirmed 改成 true 即生效 ✅）");
			return false;
		}
		try
		{

			BaolongdaFanCurveSettings settings = LoadBaolongdaFanCurve();
			if (!settings.Enabled)
			{

				Logger.WriteLineIfChanged("baolongda-fancurve-disabled",
					$"宝龙达风扇曲线：⭐ 未启用（Enabled=false）⇒ 本轮不写任何字节 · 曲线源={settings.Channel0Temperatures.Length}点/ch0 · 归档可读={!settings.IsUnreadableArchive}");
				return false;
			}
			Logger.WriteLineIfChanged("baolongda-fancurve-enabled",
				$"宝龙达风扇曲线：⭐ 已启用 ⇒ 开始按温度下发（ch0={settings.Channel0Temperatures.Length}点 · ch1={settings.Channel1Temperatures.Length}点 · 双风扇联动={settings.SyncEnabled}）");

			int cpuTemp = CpuTemp;
			int gpuTemp = GpuTemp;
			if (cpuTemp <= 0 && gpuTemp <= 0)
			{
				Logger.WriteLineIfChanged("baolongda-fancurve-notemp", "宝龙达风扇曲线：⚠️ 两个温度都没有有效值 ⇒ 本轮跳过（⛔ 不瞎写风扇 ✅）");
				return false;
			}
			// 平滑值用**整数℃**进决策器（回差/日志都是整数 ）；保留 double 状态供下一轮迭代
			int gpuTempSmooth = SmoothBaolongdaFanCurveTemp(ref _baolongdaFanCurveSmoothedGpuTemp, gpuTemp);
			int cpuTempSmooth = SmoothBaolongdaFanCurveTemp(ref _baolongdaFanCurveSmoothedCpuTemp, cpuTemp);

			FanCurvePoint[] channel0Points = FanCurveEngine.BuildPoints(settings.Channel0Temperatures, settings.Channel0Rpms);
			FanCurvePoint[] channel1Points = FanCurveEngine.BuildPoints(settings.Channel1Temperatures, settings.Channel1Rpms);

			if (channel0Points.Length == 0 || channel1Points.Length == 0)
			{
				Logger.WriteLineIfChanged("baolongda-fancurve-nopoints",
					"宝龙达风扇曲线：⚠️ 至少一个通道没有可用曲线点 ⇒ ⭐ 本轮不写（⛔ 不拿最低转速顶替 ✅）");
				return false;
			}

			int? decided0 = _baolongdaCurveDecider0.Decide(channel0Points, gpuTempSmooth, settings.EffectiveMinRpm, settings.MaxRpm, settings.HysteresisC);
			int? decided1 = _baolongdaCurveDecider1.Decide(channel1Points, cpuTempSmooth, settings.MinRpm, settings.MaxRpm, settings.HysteresisC);
			long nowTick = Environment.TickCount64;
			bool reassertDue = (nowTick - _baolongdaCurveLastWriteTick) >= BaolongdaCurveReassertMs;

			int channel0Rpm = decided0 ?? _baolongdaCurveDecider0.LastRpm;
			int channel1Rpm = decided1 ?? _baolongdaCurveDecider1.LastRpm;

			int channel0RpmBeforeSync = channel0Rpm;
			int channel1RpmBeforeSync = channel1Rpm;
			if (settings.SyncEnabled)
			{
				channel0Rpm = Math.Max(channel0RpmBeforeSync, (int)(channel1RpmBeforeSync * BaolongdaFanCurveSyncRatio));
				channel1Rpm = Math.Max(channel1RpmBeforeSync, (int)(channel0RpmBeforeSync * BaolongdaFanCurveSyncRatio));
			}

			//   ① 目标档上限不再按"百分比分母"夹（分母只决定 100% 在哪：40 系 6000 / 30 系 4900），而是按**协议档位上限**

			//   ② 真正下发的值按**斜坡**向目标靠拢：涨 ≤800 RPM/s、降 ≤150 RPM/s（1 档 = 100 RPM）⇒

			int fullRpm = BaolongdaProfile.FanManualMaxUnits100Rpm * 100;
			channel0Rpm = Math.Clamp(channel0Rpm, 0, fullRpm);
			channel1Rpm = Math.Clamp(channel1Rpm, 0, fullRpm);
			int channel0Units = FanCurveEngine.ToUnits100Rpm(channel0Rpm);
			int channel1Units = FanCurveEngine.ToUnits100Rpm(channel1Rpm);

			int rampIntervalMs = (settings.IntervalMs > 0) ? settings.IntervalMs : LegacyRefreshIntervalMs;
			int maxUpUnits = Math.Max(0, (int)((long)BaolongdaProfile.FanCurveRampUpRpmPerSec * rampIntervalMs / 1000L / 100L));
			int maxDownUnits = Math.Max(0, (int)((long)BaolongdaProfile.FanCurveRampDownRpmPerSec * rampIntervalMs / 1000L / 100L));
			int sentUnits0 = RampFanUnitsToward(ref _fanCurveRampCh0Units, channel0Units, maxUpUnits, maxDownUnits);
			int sentUnits1 = RampFanUnitsToward(ref _fanCurveRampCh1Units, channel1Units, maxUpUnits, maxDownUnits);

			if (sentUnits0 != channel0Units || sentUnits1 != channel1Units)
			{
				Logger.WriteLineIfChanged("baolongda-fancurve-ramp",
					$"[fan] 曲线：目标 cpu={channel1Rpm} gpu={channel0Rpm} RPM → 下发 cpu={sentUnits1 * 100} gpu={sentUnits0 * 100} RPM"
					+ $"（斜坡 +{BaolongdaProfile.FanCurveRampUpRpmPerSec}/s · -{BaolongdaProfile.FanCurveRampDownRpmPerSec}/s 限制）");
			}

			bool rampPending = (sentUnits0 != channel0Units) || (sentUnits1 != channel1Units);
			if (!decided0.HasValue && !decided1.HasValue && !reassertDue && !rampPending)
			{
				return false;
			}
			// 每 30 秒**强制重写一次**（防固件静默丢状态）； 强冷/开关变化会清空缓存 ⇒ 下一轮必写
			bool sameAsLast = _fanCurveLastCh0 == sentUnits0 && _fanCurveLastCh1 == sentUnits1;
			long curveTick = Environment.TickCount64;
			bool forceRewrite = curveTick - _fanCurveLastWriteTick >= FanCurveForceRewriteMs;
			if (sameAsLast && !forceRewrite)
			{
				// 接管是否还在：以 EC 侧 0xB20 掩码为准（WMI 功能号 20 在部分机型恒读 0，只能当证据）。
				bool maskHeld = FanWriter.TryReadMask(out int maskState, out string maskNote) && (maskState & 0x0A) == 0x0A;
				if (maskHeld)
				{
					bool wmiOn0 = false;
					bool wmiOn1 = false;
					bool wmiReadOk = wmi != null && wmi.TryReadFanManualSwitches(out wmiOn0, out wmiOn1);
					Logger.WriteLineIfChanged("baolongda-fancurve-skip-same",
						$"[fan] 曲线：下发值未变（cpu={sentUnits1} gpu={sentUnits0} x100RPM）且 {maskNote}（bit1/bit3 仍在）⇒ ⛔ 本轮不写"
						+ (wmiReadOk ? $"（20 回读={(wmiOn0 ? "1" : "0")}/{(wmiOn1 ? "1" : "0")}，仅作证据）" : ""));
					return true;
				}

				Logger.WriteLineIfChanged("baolongda-fancurve-manual-lost",
					$"[fan] 曲线：⚠️ 接管掩码已丢失（{maskNote}）⇒ 本轮重申（每 {FanCurveMinWriteIntervalMs / 1000} s 最多一次）");
			}

			long attemptTick = Environment.TickCount64;
			if (attemptTick - _fanCurveLastAttemptTick < FanCurveMinWriteIntervalMs)
			{
				Logger.WriteLineIfChanged("baolongda-fancurve-throttle",
					$"[fan] 曲线：写入节流（间隔 < {FanCurveMinWriteIntervalMs / 1000} s）⇒ ⛔ 本轮不写");
				return false;
			}
			_fanCurveLastAttemptTick = attemptTick;

			FanApplyResult curveApply = FanWriter.ApplyManualTargets(sentUnits1, sentUnits0, out string fanWriteDetail);
			bool handled = curveApply != FanApplyResult.Failed;
			if (curveApply == FanApplyResult.TargetsVerified)
			{
				Logger.WriteLineIfChanged("baolongda-curve-mask-unconfirmed", "[fan] 曲线：接管位回读未确认，按目标回读继续接管 · " + fanWriteDetail);
			}
			if (handled)
			{
				_fanCurveManualRejectStreak = 0;
			}
			else
			{
				_fanCurveManualRejectStreak++;
				if (_fanCurveManualRejectStreak >= FanCurveRejectLimit)
				{
					_fanCurveUnsupported = true;
					Logger.WriteError("[fan] ⚠️ 风扇写入/回读未确认（连续3次）⇒ 已自动停用软件闭环"
						+ "（防止反复无效写入导致卡死）；请检查 --fan-probe / --fan-smu-ec-test 报告");
				}
			}
			if (handled)
			{
				_fanCurveLastCh0 = sentUnits0;
				_fanCurveLastCh1 = sentUnits1;
				_fanCurveLastWriteTick = Environment.TickCount64;
			}

			bool rpmReadOk = false;
			int nowFirstRpm = 0;
			int nowSecondRpm = 0;
			if (handled)
			{
				Thread.Sleep(300);
				rpmReadOk = TryReadFanSpeedsViaBackend(out nowFirstRpm, out nowSecondRpm);
			}

			Logger.WriteLineIfChanged("baolongda-fancurve-step",
				$"[fan] 曲线：cpu={cpuTemp}℃/gpu={gpuTemp}℃（平滑 cpu={cpuTempSmooth}/gpu={gpuTempSmooth}）"
				+ $" → rpm cpu={channel1RpmBeforeSync} gpu={channel0RpmBeforeSync}"
				+ $"（联动后 cpu={channel1Rpm} gpu={channel0Rpm}）"
				+ $" → 写 EC cpu={sentUnits1} gpu={sentUnits0} · 接管确认={handled}"
				+ $" · {fanWriteDetail}"
				+ $" · 档位 cpu={sentUnits1} gpu={sentUnits0}"
				+ (rampPending ? $"（斜坡中，目标 cpu={channel1Units} gpu={channel0Units}）" : "")
				+ $" · 13={(rpmReadOk ? nowFirstRpm + "/" + nowSecondRpm : "读不到")} RPM（有延迟）"
				+ (settings.SyncEnabled ? "" : " · 联动=关")
				+ (reassertDue && !decided0.HasValue && !decided1.HasValue ? " · 仅重申" : ""));
			if (!handled)
			{
				Logger.WriteError("[fan] 曲线：EC 接管未确认 · " + fanWriteDetail);
				return false;
			}
			_baolongdaCurveLastWriteTick = nowTick;
			_baolongdaFanCurveApplied = true;

			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达风扇曲线：⭐ 单步异常（已吞掉，⛔ 不影响别处）：" + ex.Message);

			_fanCurveUnsupported = true;
			Logger.WriteError("[fan] ⚠️ 曲线单步异常 ⇒ 已自动停用软件闭环（防止反复异常导致界面卡死）："
				+ ex.GetType().Name + " " + ex.Message);
			return false;
		}
	}

	/// <summary>切到指定档位并立即武装软件闭环（不写存档；用于激活已有曲线的目标档）。</summary>
	internal void EngageBaolongdaFanCurve(string modeId)
	{
		if (_baolongda?.Wmi == null)
		{
			Logger.WriteLine("[fan] 曲线接管跳过：宝龙达 WMI 不可用（档位=" + modeId + "）");
			return;
		}
		string id = string.IsNullOrWhiteSpace(modeId) ? "default" : modeId;
		BaolongdaFanCurveSettings curve = LoadBaolongdaFanCurve(id);
		if (curve.IsUnreadableArchive || !curve.Enabled)
		{
			Logger.WriteLine("[fan] 曲线目标档 " + id + " 没有可用的启用曲线（"
				+ (curve.IsUnreadableArchive ? "存档读不懂" : "Enabled=false") + "）⇒ 不武装、交回固件");
			RestoreBaolongdaFanFirmwareControl();
			return;
		}

		// 这里只记一行并照常武装；曲线写入由 tick 的强冷短路挡住，强冷关掉后自动恢复闭环。
		if (_fanBoostActive)
		{
			Logger.WriteLineIfChanged("baolongda-fancurve-arm-while-boost",
				"[fan] 曲线：强冷进行中 ⇒ 本次只记档位、不写 EC（强冷与曲线只能一个生效；关闭强冷后闭环自动接管）");
		}
		_fanCurveModeId = id;
		_fanCurveArmed = true;
		_baolongdaCurveDecider0.Reset();
		_baolongdaCurveDecider1.Reset();
		ResetBaolongdaFanCurveSmoothing();
		_fanCurveLastAttemptTick = 0;
		Logger.WriteLine("[fan] 曲线目标档已切到 " + id + "（已武装，立即接管）");
		ApplyBaolongdaFanCurveStep();
	}

	/// <summary>把风扇交回固件控制（两通道手动开关置 0，确认后再把目标归零）。</summary>
	internal void RestoreBaolongdaFanFirmwareControl()
	{
		if (!Monitor.TryEnter(_fanCurveIoGate, 5000))
		{
			// 先停掉闭环，避免交回后 tick 继续写旧目标；再由下一轮 tick 重试交回。
			_fanCurveArmed = false;
			_fanCurveRestorePending = true;
			Logger.WriteError("[fan] 交回固件：曲线步长时间占用 I/O 锁 ⇒ 本次跳过，下一轮 tick 重试（避免与 tick 并发写 EC）");
			return;
		}
		try
		{
		// 切到无曲线档/交回固件时，强冷状态也必须结束；否则 UI 仍显示强冷开、tick 被永久挡住。
		if (_fanBoostActive || FanBoostReleasePending)
		{
			if (_fanBoostSavedCurve is { Enabled: true, IsUnreadableArchive: false })
			{
				SaveBaolongdaFanCurveOnly(_fanBoostSavedCurveModeId, _fanBoostSavedCurve);
			}
			_fanBoostSavedCurve = null;
			_fanBoostSavedCurveModeId = null;
			_fanCurveRestorePending = false;
			Interlocked.Exchange(ref _fanBoostStopRequested, 1);
			ReleaseFanBoostForExit();
			return;
		}
		_fanCurveArmed = false;
		_fanCurveLastAttemptTick = 0;
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null)
		{
			return;
		}

		_baolongdaCurveDecider0.Reset();
		_baolongdaCurveDecider1.Reset();
		// 同时清零温度平滑 ⇒ 重新启用时从真实温度重新收敛（ 不在旧平滑值上慢慢爬）
		ResetBaolongdaFanCurveSmoothing();
		_baolongdaCurveLastWriteTick = 0;
		try
		{

			bool released = FanWriter.TryReleaseToFirmware(out string releaseDetail, CpuTemp, GpuTemp);
			if (released)
			{
				_baolongdaFanCurveApplied = false;
				_fanCurveRestoreAttempts = 0;
				_fanCurveRestorePending = false;
				Logger.WriteLine($"宝龙达风扇曲线：⭐ 已交回固件控制（{releaseDetail} ✅）");
			}
			else
			{
				_baolongdaFanCurveApplied = false;
				_fanCurveRestoreAttempts++;
				Logger.WriteLine("宝龙达风扇曲线：⚠️ 交回固件未确认（第 " + _fanCurveRestoreAttempts + " 次 · 通道均失败）⇒ ⛔ 不假装成功：" + releaseDetail);
				if (_fanCurveRestoreAttempts < FanCurveRestoreMaxAttempts)
				{
					// 宝龙达响应慢：EC 可能只是还没接住 ⇒ 下一轮 tick 再试，别急着把控制权抢回来。
					_fanCurveRestorePending = true;
					Logger.WriteLine("[fan] 交回未确认 ⇒ 下一轮 tick 重试（" + _fanCurveRestoreAttempts + "/" + FanCurveRestoreMaxAttempts + "）");
				}
				else
				{

					string targetModeId = string.IsNullOrWhiteSpace(_fanCurveModeId)
						? MROToolkit.Mode.PerfModeService.Instance?.ActiveModeId
						: _fanCurveModeId;
					BaolongdaFanCurveSettings fallbackCurve = LoadBaolongdaFanCurve(targetModeId);
					if (fallbackCurve != null && fallbackCurve.Enabled && !fallbackCurve.IsUnreadableArchive
						&& !_fanCurveUnsupported && !_fanBoostActive)
					{
						_fanCurveRestoreAttempts = 0;
						_fanCurveArmed = true;
						_baolongdaCurveDecider0.Reset();
						_baolongdaCurveDecider1.Reset();
						Logger.WriteError("[fan] ⚠️ 交回固件连续 " + FanCurveRestoreMaxAttempts + " 次未确认 ⇒ 重新武装曲线闭环（档位="
							+ targetModeId + "），风扇继续按曲线跑，⛔ 不停在固定转速");
						ApplyBaolongdaFanCurveStep();
					}
					else
					{
						Logger.WriteError("[fan] ⚠️ 交回固件连续 " + FanCurveRestoreMaxAttempts
							+ " 次未确认且没有可用曲线 ⇒ 风扇停在当前目标，需重启或切换档位恢复");
					}
				}
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达风扇曲线：⭐ 交回固件失败（已吞掉）：" + ex.Message);
		}
		}
		finally
		{
			Monitor.Exit(_fanCurveIoGate);
		}
	}

	internal static int InterpolateDuty(int[] temperatures, int[] duties, int temperature)
	{
		if (temperatures == null || duties == null
			|| temperatures.Length != duties.Length || temperatures.Length == 0)
		{
			return 0;
		}
		int n = temperatures.Length;
		int[] order = new int[n];
		for (int i = 0; i < n; i++)
		{
			order[i] = i;
		}
		Array.Sort(order, (int a, int b) => temperatures[a].CompareTo(temperatures[b]));
		if (temperature <= temperatures[order[0]])
		{
			return Math.Clamp(duties[order[0]], 0, 100);
		}
		if (temperature >= temperatures[order[n - 1]])
		{
			return Math.Clamp(duties[order[n - 1]], 0, 100);
		}
		for (int i = 0; i < n - 1; i++)
		{
			int lo = order[i];
			int hi = order[i + 1];
			int tLo = temperatures[lo];
			int tHi = temperatures[hi];
			if (temperature >= tLo && temperature <= tHi)
			{
				if (tHi == tLo)
				{
					return Math.Clamp(duties[hi], 0, 100);
				}
				int dLo = duties[lo];
				int dHi = duties[hi];
				int value = dLo + (int)Math.Round((double)(temperature - tLo) * (dHi - dLo) / (tHi - tLo));
				return Math.Clamp(value, 0, 100);
			}
		}
		return Math.Clamp(duties[order[n - 1]], 0, 100);
	}

	// ══════════════════════════════════════════════════════════════════════

	// ══════════════════════════════════════════════════════════════════════

	internal bool TryReadGpuModeViaBackend(out int mode)
	{
		mode = -1;
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null || _disposed)
		{
			return false;
		}
		try
		{
			return wmi.TryReadGpuMode(out mode);
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达 显卡模式：⭐ 读取异常：" + ex.Message);
			return false;
		}
	}

	internal bool TrySyncGpuModeViaBackend()
	{
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null || _disposed)
		{
			return false;
		}
		for (int attempt = 0; attempt < 3; attempt++)
		{
			try
			{
				if (wmi.TryReadGpuMode(out int raw))
				{
					int mapped;
					if (raw == BaolongdaWmi.GpuModeHybrid)
					{
						mapped = 1;
					}
					else if (raw == BaolongdaWmi.GpuModeDiscrete)
					{
						mapped = 2;
					}
					else
					{
						Logger.WriteLine($"宝龙达 显卡模式：⭐ 功能号 9 读到未知取值 raw={raw} ⇒ ⭐ 不认（⛔ 不用旧值冒充 ✅）");
						return false;
					}
					if (GpuMode != mapped)
					{
						GpuMode = mapped;
						Logger.WriteLine($"宝龙达 显卡模式：⭐ 回读成功 ⇒ raw={raw} ⇒ 界面判据={mapped}"
							+ "（⭐ 1=混合 · ⭐ 2=独显直连 ✅）⇒ ⭐ 已同步进 GpuMode ✅");
					}
					return true;
				}
			}
			catch (Exception ex)
			{
				Logger.WriteLine("宝龙达 显卡模式：⭐ 同步异常：" + ex.Message);
				return false;
			}
			if (attempt < 2)
			{
				Thread.Sleep(60);
			}
		}
		Logger.WriteLine("宝龙达 显卡模式：⭐ 功能号 9 重试 3 次仍读不到 ⇒ ⭐ 本次不同步（⚠️ 界面会如实报「读不到」✅）");
		return false;
	}

	internal bool TrySetGpuModeViaBackend(int mode, out bool confirmed)
	{
		confirmed = false;
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null || _disposed)
		{
			return false;
		}
		if (mode != BaolongdaWmi.GpuModeHybrid && mode != BaolongdaWmi.GpuModeDiscrete)
		{
			Logger.WriteLine($"宝龙达 显卡模式：⭐ 拒绝不支持的值 {mode}（⭐ 只接受 0=混合 / 1=独显直连 ✅）");
			return true;
		}
		try
		{
			if (!wmi.TrySetGpuMode(mode))
			{
				Logger.WriteLine("宝龙达 显卡模式：⚠️ 写入未执行（⭐ 详见协议层日志 —— ⭐ 多半是「读不到当前模式」⭐ 而拒绝盲写 ⚠️）");
				return true;
			}
			for (int attempt = 0; attempt < 5; attempt++)
			{
				if (wmi.TryReadGpuMode(out int now) && now == mode)
				{
					confirmed = true;
					Logger.WriteLine($"宝龙达 显卡模式：⭐ 已切到 {(mode == BaolongdaWmi.GpuModeDiscrete ? "独显直连" : "混合模式")}"
						+ $"（⭐ {mode}）并回读确认 ✅（⭐ 第 {attempt + 1} 次）");
					return true;
				}
				Thread.Sleep(150);
			}
			Logger.WriteLine($"宝龙达 显卡模式：⚠️ 写入完成但 {5 * 150} ms 内**回读不一致或读不到** ⇒ ⭐ 如实报告未确认 ⚠️");
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达 显卡模式：⭐ 操作异常（已吞掉，⛔ 不影响别处）：" + ex.Message);
			return true;
		}
	}

	internal bool TrySetFnLockViaBackend(bool on, out bool confirmed)
	{
		return TrySetBaolongdaToggleViaBackend(BaolongdaWmi.Function.FnLock, "Fn键锁", on, out confirmed);
	}

	internal bool TrySetTouchpadViaBackend(bool on, out bool confirmed)
	{
		return TrySetBaolongdaToggleViaBackend(BaolongdaWmi.Function.TPLock, "触摸板", on, out confirmed);
	}

	internal bool TrySetOsdViaBackend(bool on, out bool confirmed)
	{
		confirmed = false;

		if (!BaolongdaBackend.IsBaolongdaModelWhitelisted(out _))
		{
			return false;
		}
		try
		{

			AppConfig.Set("osd_hidden", on ? 0 : 1);

			QuickSwitches["osd"] = on;

			if (AppConfig.Get("osd_hidden", -1) == (on ? 0 : 1))
			{
				confirmed = true;
				Logger.WriteError("⭐ 宝龙达 OSD 提示：⭐ 已设为「" + (on ? "显示" : "隐藏") + "」并回读确认 ✅"
					+ "（⭐ 本地方案：⭐ 控 LM 自己的 OSD，⛔ 未发任何 MQTT ✅）");
				return true;
			}
			Logger.WriteError("⭐ 宝龙达 OSD 提示：⚠️ 已写入但**回读不一致**（⭐ 未确认 ⚠️）");
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteError("⭐ 宝龙达 OSD 提示：⚠️ 设置抛错 ⇒ ⭐ 本次未生效 ⚠️（" + ex.Message + "）");
			return true;
		}
	}

	private static bool BaolongdaToggleInverted(BaolongdaWmi.Function function)
	{

		return function == BaolongdaWmi.Function.TPLock;
	}

	private bool TrySetBaolongdaToggleViaBackend(BaolongdaWmi.Function function, string label, bool on, out bool confirmed)
	{
		confirmed = false;
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null || _disposed)
		{
			return false;
		}
		try
		{

			bool inverted = BaolongdaToggleInverted(function);
			byte target = (byte)((inverted ? !on : on) ? 1 : 0);
			// 写成功后立刻同步界面镜像：否则要等下一次整机状态回读（秒级），
			// 这段时间里界面读到的是旧值 ⇒ 开关会先弹回去再翻回来。
			string mirrorKey = function == BaolongdaWmi.Function.TPLock ? "touchpad"
				: (function == BaolongdaWmi.Function.FnLock ? "fnkey" : string.Empty);
			void Mirror()
			{
				if (mirrorKey.Length > 0)
				{
					QuickSwitches[mirrorKey] = on;
				}
			}

			if (!wmi.TryReadByteChecked(function, out byte before))
			{
				Logger.WriteError($"宝龙达 {label}：⚠️ 写前**读不到**当前值 ⇒ ⭐ **拒绝盲写**（⭐ 未下发任何命令 ✅）");
				return true;
			}
			if (before == target)
			{
				confirmed = true;
				Mirror();
				Logger.WriteLine($"宝龙达 {label}：⭐ 当前寄存器值已是 {target}（⭐ 界面={on}"
					+ $" · ⭐ 极性{(inverted ? "相反(已取反)" : "相同")} ✅）⇒ ⛔ 不必写（⭐ 直接算确认 ✅）");
				return true;
			}

			if (!wmi.TryWriteByte(function, target))
			{
				Logger.WriteError($"宝龙达 {label}：⚠️ **写入未执行**（⭐ 详见协议层日志 ✅）");
				return true;
			}

			for (int attempt = 0; attempt < 5; attempt++)
			{
				if (wmi.TryReadByteChecked(function, out byte now) && now == target)
				{
					confirmed = true;
					Mirror();
					Logger.WriteLine($"宝龙达 {label}：⭐ 已写寄存器值 {target}（⭐ 界面={on}"
						+ $" · ⭐ 极性{(inverted ? "相反(已取反)" : "相同")} ✅）并回读确认 ✅（⭐ 第 {attempt + 1} 次）");
					return true;
				}
				Thread.Sleep(150);
			}
			Logger.WriteError($"宝龙达 {label}：⚠️ **写入完成但 750 ms 内回读不一致或读不到** ⇒ ⭐ 如实报告未确认 ⚠️"
				+ $"（⭐ 目标寄存器={target} · ⭐ 界面={on} · ⭐ 极性{(inverted ? "相反(已取反)" : "相同")} · ⭐ 写前={before} ✅）");
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteError($"宝龙达 {label}：⭐ 操作异常（已吞掉，⛔ 不影响别处）：" + ex.Message);
			return true;
		}
	}

	private async Task ApplyBaolongdaBackendAsync(BaolongdaBackend backend)
	{
		_activeBackend = MechrevoBackendKind.Baolongda;
		// ⇒ 立刻停掉 Program 里同方/GCU 的 2s 空闲计时器（若已建/已动作则恢复）
		Program.StopVendorLightingIdleMonitorForBaolongda();

		Capabilities = backend.BuildCapabilities();

		RadioSwitch.Start();

		RadioSwitch.AvailabilityChanged = delegate
		{
			RaiseIsolated(DataChanged, "DataChanged");
		};

		ApplyBaolongdaPowerRanges();

		Logger.WriteLine("[init] 启动跳过设置预热（懒加载）：风扇闸门/EC 只读验证延后到首次需要");
		Logger.WriteLine("[fan] 风扇控制：宝龙达 ⇒ 直接开放（30/40 系已验证）");
		Logger.WriteLine($"Hardware backend: Baolongda ({backend.Wmi.InstancePath});"
			+ $" 功耗墙范围 PL1/PL2=[{Pl1Minimum},{Pl1Maximum}]W · 温度墙=[{TccMinimum},{TccMaximum}]℃（⭐ 本地记忆 PL1={Pl1} PL2={Pl2} 温度墙={TccTarget} ⚠️ 非从机器读回）");
		Logger.WriteLine($"Hardware backend: Baolongda ({backend.Wmi.InstancePath}); built-in modes only (本轮)."
			+ $" fans={backend.Wmi.FanCount} modes={backend.Wmi.ModeCount}");

		Logger.WriteLine("宝龙达平台事实表（声明）："
			+ $"转速百分比分母={FanRpmMaxForPercent} RPM · "
			+ $"手动转速上限={BaolongdaProfile.FanManualMaxUnits100Rpm}（x100RPM） · "
			+ $"功耗墙范围 PL1=[{BaolongdaProfile.PlMinWatts},{BaolongdaProfile.Pl1MaxWatts}]W "
			+ $"PL2=[{BaolongdaProfile.PlMinWatts},{BaolongdaProfile.Pl2MaxWatts}]W "
			+ $"温度墙=[{BaolongdaProfile.TccMinCelsius},{BaolongdaProfile.TccMaxCelsius}]℃ · "
			+ $"温度来源顺序 {BaolongdaProfile.DescribeTemperatureSources()}");

		_legacyTimer = new Timer(delegate
		{
			_ = RefreshLegacyModeAsync();
			RefreshBaolongdaSensors(); RefreshBaolongdaSwitchStates();
			// 宝龙达软件闭环的周期 tick：传感器刷新后再按曲线写 20/21。
			RunBaolongdaFanCurveTick();
		}, null, LegacyRefreshIntervalMs, LegacyRefreshIntervalMs);
		await RefreshLegacyModeAsync().ConfigureAwait(continueOnCapturedContext: false);

		RefreshBaolongdaSensors(); RefreshBaolongdaSwitchStates();
		RaiseIsolated(CapabilitiesChanged, "CapabilitiesChanged");
		NotifyConnectionReady();
	}

	internal int BaolongdaCpuTemp { get; private set; }

	internal BaolongdaStateSnapshot BaolongdaState { get; private set; }

	private void RefreshBaolongdaSwitchStates()
	{
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null || _disposed)
		{
			return;
		}
		try
		{
			BaolongdaStateSnapshot snap = BaolongdaStateSnapshot.Capture(wmi);
			BaolongdaState = snap;

			if (snap.LogoLight.HasValue)
			{
				SyncLogoLightQuickSwitch(snap.LogoLight.Value != 0, "功能号15 回读确认");
			}

			SyncBaolongdaQuickSwitch("touchpad", snap.TouchpadLock, BaolongdaToggleInverted(BaolongdaWmi.Function.TPLock));

			SyncBaolongdaQuickSwitch("fnkey", snap.FnLock);

			if (RadioSwitch.Available(RadioSwitchKind.Wifi) && RadioSwitch.TryGet(RadioSwitchKind.Wifi, out bool wifiOn, out string wifiNote))
			{
				if (!QuickSwitches.TryGetValue("wifi", out bool wifiCur) || wifiCur != wifiOn)
				{
					QuickSwitches["wifi"] = wifiOn;
					Logger.WriteLine($"宝龙达状态回读：⭐ wifi ⇒ {(wifiOn ? "开" : "关")}（⭐ 来源：Windows Radio · {wifiNote} ✅）");
				}
			}
			if (RadioSwitch.Available(RadioSwitchKind.Bluetooth) && RadioSwitch.TryGet(RadioSwitchKind.Bluetooth, out bool btOn, out string btNote))
			{
				if (!QuickSwitches.TryGetValue("bt", out bool btCur) || btCur != btOn)
				{
					QuickSwitches["bt"] = btOn;
					Logger.WriteLine($"宝龙达状态回读：⭐ bt ⇒ {(btOn ? "开" : "关")}（⭐ 来源：Windows Radio · {btNote} ✅）");
				}
			}

			{
				bool hiOn = MROToolkit.Mode.PerfModeService.Instance?.WindowsPowerOverlayEnabled ?? true;
				if (!QuickSwitches.TryGetValue("highperf", out bool hiCur) || hiCur != hiOn)
				{
					QuickSwitches["highperf"] = hiOn;
					Logger.WriteLine($"宝龙达状态回读：⭐ highperf ⇒ {(hiOn ? "开" : "关")}（⭐ 来源：LM 配置 bd_power_overlay）");
				}
			}
			// （APU 防缩缸）： 状态直接读 Windows 策略（boost mode == 5）
			{
				bool apuOn = MROToolkit.Mode.PerfModeService.Instance?.ApuAntiDegradeEnabled ?? false;
				if (!QuickSwitches.TryGetValue("apuboost", out bool apuCur) || apuCur != apuOn)
				{
					QuickSwitches["apuboost"] = apuOn;
					Logger.WriteLine($"宝龙达状态回读：⭐ apuboost ⇒ {(apuOn ? "开" : "关")}（⭐ 来源：Windows 电源策略）");
				}
			}

			if (CameraPnpControl.TryGetEnabled(out bool camEnabled, out string camPnpNote))
			{
				if (!QuickSwitches.TryGetValue("webcam", out bool camCur) || camCur != camEnabled)
				{
					QuickSwitches["webcam"] = camEnabled;
					Logger.WriteLine($"宝龙达状态回读：⭐ webcam ⇒ {(camEnabled ? "开" : "关")}"
						+ $"（⭐ 来源：Windows 摄像头设备状态（PnP）· {camPnpNote} ✅）");
				}
			}
			else if (CameraPrivacy.TryGetDenied(out bool camDenied, out string camPrivacyNote))
			{
				bool camOn = !camDenied;
				if (!QuickSwitches.TryGetValue("webcam", out bool camCur2) || camCur2 != camOn)
				{
					QuickSwitches["webcam"] = camOn;
					Logger.WriteLine($"宝龙达状态回读：⭐ webcam ⇒ {(camOn ? "开" : "关")}"
						+ $"（⭐ 无 PnP 摄像头设备 ⇒ 兜底来源：Windows 摄像头隐私 · {camPrivacyNote} ⚠️）");
				}
			}

			bool osdShow = AppConfig.Get("osd_hidden", 0) == 0;
			if (!QuickSwitches.TryGetValue("osd", out bool osdCurrent) || osdCurrent != osdShow)
			{
				QuickSwitches["osd"] = osdShow;
				Logger.WriteLine($"宝龙达 OSD 提示：⭐ 开关状态 ⇒ {(osdShow ? "显示" : "隐藏")}"
					+ "（⭐ 本地配置判据，⛔ 非硬件回读 ✅）");
			}

		}
		catch (Exception ex)
		{
			Logger.WriteLineIfChanged("baolongda-state-fail", "宝龙达状态回读失败（已吞掉）：" + ex.Message);
		}
	}

	private void SyncBaolongdaQuickSwitch(string key, int? value, bool invert = false)
	{
		if (!value.HasValue || string.IsNullOrEmpty(key))
		{
			return;
		}

		bool next = value.Value != 0;
		bool inverted = false;
		if (invert && (value.Value == 0 || value.Value == 1))
		{
			next = !next;
			inverted = true;
		}
		if (!QuickSwitches.TryGetValue(key, out bool current) || current != next)
		{
			QuickSwitches[key] = next;
			Logger.WriteLine($"宝龙达状态回读：⭐ {key} ⇒ {(next ? "开" : "关")}（⭐ 由硬件真实状态同步而来 ✅"
				+ (inverted ? $" · ⭐ 寄存器原值={value.Value}（⭐ 本功能号是「锁」语义 ⇒ ⭐ 已取反 ✅）" : string.Empty)
				+ "）");
		}
	}

	internal void SyncCameraPnpQuickSwitch(bool on, string source)
	{
		if (!QuickSwitches.TryGetValue("webcam", out bool current) || current != on)
		{
			QuickSwitches["webcam"] = on;
			Logger.WriteLine($"[camera] 状态同步 ⇒ {(on ? "On" : "Off")}（来源：{source}）");
		}
	}

	private void RefreshBaolongdaSensors()
	{
		BaolongdaWmi wmi = _baolongda?.Wmi;
		if (wmi == null || _disposed)
		{
			return;
		}

		try
		{
			if (wmi.TryReadFanSpeeds(out BaolongdaWmi.FanSpeeds speeds))
			{
				// 通道归属按模具分：风扇顺序这一支模具与 MRID6 相反 ⇒ 标签必须跟着换，
				// 否则界面上 CPU/GPU 两行会互换（读数本身都对，只是贴错名字）。
				bool fanOrderSwapped = MROToolkit.Hardware.T14Mold.IsMold(out string _);
				int gpu = fanOrderSwapped
					? ((speeds.Second > 0) ? speeds.Second : 0)
					: ((speeds.First > 0) ? speeds.First : 0);
				int cpu = fanOrderSwapped
					? ((speeds.First > 0) ? speeds.First : 0)
					: ((speeds.Second > 0) ? speeds.Second : 0);
				lock (_legacyStateGate)
				{
					GpuFanRpm = gpu;
					CpuFanRpm = cpu;
					FanStatusSeen = true;

					_baolongdaFanSeen = true;

					Interlocked.Exchange(ref _fanInfoReceivedAt, Environment.TickCount64);
				}

				Logger.WriteLineIfChanged("bd-fan-ok",
					$"宝龙达 风扇（⭐ 非 GCU 路径）：⭐ 读成功 ✅ ⇒ ⭐ First={speeds.First} Second={speeds.Second}"
					+ $" Third={speeds.Third} ⇒ ⭐ 映射 First→GpuFanRpm={gpu} · Second→CpuFanRpm={cpu}");

				if (Interlocked.Exchange(ref _bdFanFailLogged, 0) == 1)
				{
					Logger.WriteError("宝龙达 风扇（⭐ 非 GCU 路径）：⭐ 已恢复正常 ✅ —— 现在能读到 "
						+ speeds.First + "/" + speeds.Second + " rpm ✅（⭐ 之前有一段读不到 ⚠️）");
				}
			}
			else
			{

				if (Interlocked.Exchange(ref _bdFanFailLogged, 1) == 0)
				{
					Logger.WriteError("宝龙达 风扇（⭐ 非 GCU 路径）：⚠️ TryReadFanSpeeds 返回 false ⇒ "
						+ "CpuFanRpm/GpuFanRpm **保持原值不变**（⭐ 界面会显示 0rpm ⚠️）；"
						+ "⭐ 本条只在「读不到」开始的那一刻记一次 ✅");
				}
			}
		}
		catch (Exception ex)
		{
			Logger.WriteError("宝龙达 风扇（⭐ 非 GCU 路径）：⭐ 读风扇转速抛异常 ⇒ " + ex.Message);
		}

		try
		{
			if (wmi.TryReadCpuTemperature(out int celsius))
			{
				BaolongdaCpuTemp = celsius;

				lock (_legacyStateGate)
				{
					CpuTemp = celsius;
					Interlocked.Exchange(ref _cpuInfoReceivedAt, Environment.TickCount64);
				}
			}
		}
		catch (Exception ex2)
		{
			Logger.WriteLineIfChanged("baolongda-temp", "宝龙达读 CPU 温度失败: " + ex2.Message);
		}
	}

	public async Task<bool> ConnectAsync()
	{
		await _connectLock.WaitAsync();
		try
		{
			if (_disposed)
			{
				return false;
			}
			if (_publishOverride != null)
			{
				return true;
			}

			// 新机型（含 50 系）也可能带 ⇒ 会被误判成老机型、**根本不去连 GCU**）。
			// 探中的是老接口就**完全不走 GCU**、直接收工；否则落到 GCU 照旧往下走 MQTT。

			if (_allowLegacyProbe && !_legacyProbed && !Program.UiAuditMode)
			{
				_legacyProbed = true;
				(MechrevoBackendKind kind, object created) = await Task.Run((Func<(MechrevoBackendKind, object)>)MechrevoBackendOrder.Probe).ConfigureAwait(continueOnCapturedContext: false);

				//   只读（复用 Probe 里已经采集的 MachineIdentity，不重读 WMI/注册表），不改任何控制流；

				LogMachineRouteGate(kind);

				//    就整机退回 legacy**（性能模式/FN 锁/灯光/触摸板/校色 全部失效 ❌）。

				if (kind == MechrevoBackendKind.Baolongda && created is BaolongdaBackend baolongdaBackend)
				{
					_baolongda = baolongdaBackend;
					await ApplyBaolongdaBackendAsync(baolongdaBackend).ConfigureAwait(continueOnCapturedContext: false);
					return true;
				}
				if (kind == MechrevoBackendKind.LegacyMifs && created is LegacyMifsWmi legacyBackend)
				{
					_legacyMifs = legacyBackend;
					await ApplyLegacyBackendAsync(legacyBackend).ConfigureAwait(continueOnCapturedContext: false);
					return true;
				}
                if (kind == MechrevoBackendKind.Ip3Wmi && created is Ip3Wmi ip3)
                {
                    await ApplyIp3BackendAsync(ip3).ConfigureAwait(false);
                    return true;
                }
                if (kind == MechrevoBackendKind.XingyaoPmc)
                {
                    _activeBackend = kind;
                    MarkXingyaoLocalReady();
                    return true;
                }
                if (kind == MechrevoBackendKind.NucUmiLocal)
                {
                    _activeBackend = kind;
                    MarkNucLocalReady();
                    return true;
                }
				// 声明后端探测失败 ⇒ 不换后端；NUC/UMI 本地通道另行处理。
				if (kind != MechrevoBackendKind.Gcu)
				{
					_activeBackend = MechrevoBackendKind.None;
					Logger.WriteError("[backend] 声明后端探测失败 ⇒ 不换后端（不回落 GCU），如实保持未连接");
					return false;
				}
				// 没探到老接口（或 GCU 服务已装、直接优先 GCU）⇒ 落到 GCU（默认后端）。

				_activeBackend = MechrevoBackendKind.Gcu;

				LogNonBaolongdaPeriodicGateOnce("Gcu");

				// 区分"被误判成老机型"与"确实走的是 GCU 通路、连不上另有原因"。

				Logger.WriteLine($"Hardware backend: GCU (MQTT). IsGcuServiceInstalled={IsGcuServiceInstalled}, legacyProbe={kind}");
			}
			// NUC/UMI 直接走本地 ACPI/EC：不再尝试连接 GCU/MQTT。
			if (IsNucUmiFamily)
			{
				Logger.WriteLine("[backend] NUC/UMI 本地 ACPI 模式：跳过 GCU/MQTT");
				MarkNucLocalReady();
				return true;
			}
			if (UsesBuiltInModes)
			{

				return await RefreshLegacyModeAsync().ConfigureAwait(continueOnCapturedContext: false);
			}
			if (_allowLegacyProbe && _legacyProbed && _activeBackend != MechrevoBackendKind.Gcu)
			{
				return _nucLocalReady || _xingyaoLocalReady;
			}
			// 只有同方模具且当前选择 GCU 模式时才建立/重建 GCU 会话；本地后端在上方已提前返回。
			if (!IsTongfangFamily || GcuEcMode.IsEcMode)
			{
				string reason = !IsTongfangFamily ? "非同方模具" : "当前为 EC 模式";
				Logger.WriteLineIfChanged("mqtt-connect-route-denied", "[mqtt-route] 跳过 GCU 连接：" + reason);
				return false;
			}
			if (_subscriptionsReady && (_client?.IsConnected ?? false))
			{
				return true;
			}

			// 别的调用方一律让位，免得重连循环按自己的 250ms→30s 节奏再插一次 CONNECT，
			// 把重试循环「判死→重建→再试 SUBSCRIBE」的 2s→4s→…→30s 退避叠成更密的拆连。
			if (Volatile.Read(in _subscribeRetryLoop) != 0 && Volatile.Read(in _subscribeRetryReconnecting) == 0)
			{
				return false;
			}

			// 绝不重复 CONNECT（也绝不在这里回退 clientId）：重试 SUBSCRIBE 由 _packetWatch + 重试循环负责。
			// 这一条对「重试循环自己」同样生效：它重建连接时若连接已恢复，就转去同一条连接上重发 SUBSCRIBE。

			// 该由订阅重试循环在**同一条连接**上慢速重发 SUBSCRIBE（2s→4s→…→30s 封顶），绝不能在这里重复 CONNECT
			// ⇒ 直接把「未就绪」标成原因交回上层（重连循环会据此让位、只记日志、不再按 250ms 猛敲 CONNECT）。
			if (Volatile.Read(in _subscribeRetryLoop) != 0 && (_client?.IsConnected ?? false))
			{
				MarkReconnectReason("订阅未就绪(连接仍在)");
				return false;
			}
			if (_client == null)
			{
				_client = _factory.CreateMqttClient();
				_client.ApplicationMessageReceivedAsync += (MqttApplicationMessageReceivedEventArgs e) =>
				{
					HandleMessage(e.ApplicationMessage.Topic, e.ApplicationMessage.ConvertPayloadToString());
					return Task.CompletedTask;
				};

				// SUBSCRIBE / SUBACK 各写一行（含字节数、packetId、返回码、时刻），其余报文只计数。
				// 这一条就是「SUBSCRIBE 到底有没有发出去」的唯一硬证据。
				_client.InspectPacketAsync += OnInspectMqttPacketAsync;
				_client.DisconnectedAsync += (MqttClientDisconnectedEventArgs disconnectedArgs) =>
				{
					bool subscriptionsReady = _subscriptionsReady;
					_subscriptionsReady = false;

					// 断开原因（ReasonString / 异常 / 断开类型）此前完全不落盘，现场只留得下
					// “订阅失败: The MQTT client is disconnected.”，没法区分“broker/bridge 后端把连接掐了”

					// 用 WriteLine 而不是 WriteLineIfChanged：连续几次断开很可能拿到完全相同的
					// Reason/Exception 文案，走“同键+同文案”去重只会留下 1 行，反而丢掉断开次数。
					// clientId 取 _client.Options.ClientId（本次连接真正用的 id）：订阅失败路径会先
					// TryFallbackClientId 再 DisconnectAsync，停在这里时字段 _clientId 可能已是下一个 id。
					Logger.WriteLine($"MQTT 断开: clientId={MqttDiagText((_client == null) ? null : _client.Options?.ClientId)} 字段clientId={_clientId} 已订阅={((subscriptionsReady) ? "是" : "否")} ClientWasConnected={disconnectedArgs.ClientWasConnected} Reason={disconnectedArgs.Reason} ReasonString={MqttDiagText(disconnectedArgs.ReasonString)} Ex={MqttDiagExceptionText(disconnectedArgs.Exception)} ConnectResult={(disconnectedArgs.ConnectResult?.ResultCode.ToString() ?? "n/a")} 回退过={((_clientIdFallbackCount > 0) ? "是" : "否")} fallbackCount={_clientIdFallbackCount} 四元组={_diagAdapterFactory.DescribeSocket()}");

					// 并把它记成**本次重连的原因**（重连循环会原样打出来，真机核对时不用再猜）。

					//（只是「没有入站数据到点」），不是「对端拒绝/被 RST」；但传输确实已经断了 ⇒ 仍然要重连，
					// 只是不再把这种正常空闲误当成「对端在反抗」。

					// 枚举原文写在下面那条专门的"断开"日志里（那条本来就按断开记）。
					SocketError? disconnectSocketError = MqttDiagSocketError(disconnectedArgs.Exception);
					bool idleTimeout = disconnectSocketError == SocketError.TimedOut || disconnectedArgs.Reason == MqttClientDisconnectReason.KeepAliveTimeout;
					MarkReconnectReason(idleTimeout
						? "空闲无入站到点(Idle): " + (disconnectSocketError.HasValue ? ("SocketErr=" + disconnectSocketError.Value) : "看门狗窗口到点")
						: $"对端断开(Reason={disconnectedArgs.Reason})");
					if (idleTimeout)
					{

						// 断开枚举原文在上面那条既有的「MQTT 断开」日志里，这里只留"按 Idle 归类"这个结论。
						Logger.WriteLine($"MQTT 空闲无入站到点: 按 Idle 语义归类（不是对端 RST） clientId={_clientId} SocketErr={(disconnectSocketError.HasValue ? disconnectSocketError.Value.ToString() : "n/a")} 处理=照常重连、退避走正常节奏（keepalive={ResolveKeepAlivePeriod().TotalSeconds}s，看门狗窗口=1.5×keepalive）");
					}
					if (subscriptionsReady)
					{
						long num2 = Environment.TickCount64 - Volatile.Read(in _sessionReadyTick);
						int num3 = NextQuickDropStreak(Volatile.Read(in _quickDropStreak), num2);
						Volatile.Write(ref _quickDropStreak, num3);
						if (num3 >= 3)
						{
							Logger.WriteLineIfChanged("mqtt-flap", $"MQTT 会话就绪后 {num2}ms 即断开（连续 {num3} 次）：可能有其他程序使用相同的客户端标识，重连退避 {ReconnectInitialDelayMs(num3)}ms");
						}
					}
					if (!_disposed)
					{
						_reconnect.MarkDisconnectRequested();
						_ = ReconnectLoopAsync();
					}
					return Task.CompletedTask;
				};
			}

			// 有没有回退过"。这一条是"同 clientId 被占/被顶"与"bridge 后端没起来"两种嫌疑的分界证据。
			// 每次发起 CONNECT 各写一条；重连有退避（250ms→30s），不会周期性刷屏。

			// ② keepalive 实际值（config 可调）③ 是否由「clientId 回退可恢复」把 id 换成首选。
			bool clientIdRecovered = TryRecoverPreferredClientId();
			TimeSpan keepAlive = ResolveKeepAlivePeriod();
			Logger.WriteLine($"MQTT CONNECT 发起: clientId={_clientId} 首选={PrimaryClientId} 回退过={((_clientIdFallbackCount > 0) ? "是" : "否")} fallbackCount={_clientIdFallbackCount} 恢复首选={((clientIdRecovered) ? "是" : "否")} keepalive={keepAlive.TotalSeconds}s 原因={ReconnectReasonText()} broker=127.0.0.1:13688");
			try
			{
				MqttClientConnectResult mqttClientConnectResult = await _client.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer("127.0.0.1", 13688).WithCredentials(_clientUser, _clientPwd).WithClientId(_clientId)
					.WithProtocolVersion(MqttProtocolVersion.V311)
					.WithCleanSession()
					.WithKeepAlivePeriod(keepAlive)
					.Build());

				// CONNACK 成功这一半证据是空的）。用 WriteLine 而不是 WriteLineIfChanged：
				// 取值随每次尝试的 ResultCode / 回退次数变化，且成功这条此前完全没有日志，不会被去重吞掉。
				Logger.WriteLine($"MQTT CONNACK: clientId={_clientId} ResultCode={mqttClientConnectResult.ResultCode} 成功={((mqttClientConnectResult.ResultCode == MqttClientConnectResultCode.Success) ? "是" : "否")} fallbackCount={_clientIdFallbackCount}");
				if (mqttClientConnectResult.ResultCode != MqttClientConnectResultCode.Success)
				{
					Logger.WriteLineIfChanged("mqtt-connect:" + _clientId, $"MechrevoHw 首次连接未就绪: clientId={_clientId} ResultCode={mqttClientConnectResult.ResultCode} 原因=broker 在 CONNACK 里返回非 Success");

					// 与「传输掉线」在日志上是两种原因；回退一档后由重连循环按正常退避再来。
					MarkReconnectReason($"CONNACK 未就绪: {mqttClientConnectResult.ResultCode}");
					TryFallbackClientId("首连未就绪: " + mqttClientConnectResult.ResultCode);
					if (!_disposed)
					{
						_ = ReconnectLoopAsync();
					}
					return false;
				}
			}
			catch (Exception ex)
			{
				Logger.WriteLineIfChanged("mqtt-connect:" + _clientId, $"MechrevoHw 连接尚未就绪: clientId={_clientId} ResultCode=(无 CONNACK，连接阶段异常) 原因={ex.Message}");
				MarkReconnectReason("无 CONNACK(连接阶段抛错): " + ex.Message);
				if (!_disposed)
				{
					_ = ReconnectLoopAsync();
				}
				return false;
			}

			// 现场之所以放大成「约每 30 秒无限循环」：_4→_3→_2 每次都是
			// 「CONNECT 成功 → SUBSCRIBE 没成 → 立刻断开 → 回退 clientId → 整段重连（退避封顶 30s）」。
			// 现在：① 一次订阅不成**不再**立刻判「断开」、**不再**立刻回退 clientId；
			//       ② 连接仍可用就在同一条连接上重试 SUBSCRIBE（400ms/1200ms），仍不成 ⇒ 保持连接、
			//          交给订阅重试循环（2s→4s→…→30s 封顶）只重发 SUBSCRIBE；
			//       ③ 只有「连续 RoundsBeforeFallback 轮」都没成，才回退 clientId 一档（总次数仍是既有上限 2，
			//          耗尽后停在最后一个 id 且不再回退）；

			//          改由订阅重试循环复用 ConnectAsync 重建连接后继续重试同一批 SUBSCRIBE（退避 2s→30s 封顶，
			//          一轮循环内最多 MaxReconnectRounds 次重建）。
			int epoch = Interlocked.Increment(ref _connectEpoch);
			bool subscribed = false;
			int subscribeAttempts = 0;
			Exception? subscribeError = null;
			long lastSubscribeElapsedMs = -1L;
			for (int attempt = 1; attempt <= MqttSubscribeRetryPolicy.AttemptsPerConnection; attempt++)
			{
				subscribeAttempts = attempt;
				_packetWatch.BeginSubscribeWait();
				long attemptStartTick = Environment.TickCount64;
				// 「即将发出」这一条是刻意的：它与下面的「报文 发出: 类型=SUBSCRIBE」成对出现（或缺席）——

				Logger.WriteLine($"MQTT SUBSCRIBE 即将发出: clientId={_clientId} 尝试={attempt}/{MqttSubscribeRetryPolicy.AttemptsPerConnection} topics={SubscribedTopicFilters.Length} qos=0 等待上限={DescribeSubscribeTimeout()} 明细=[{string.Join(",", SubscribedTopicFilters)}] 时刻={MqttPacketWatch.DiagClock(attemptStartTick)}");
				MqttClientSubscribeResult? subscribeResult = null;
				try
				{
					subscribeResult = await _client.SubscribeAsync(BuildSubscribeOptions());
					lastSubscribeElapsedMs = Environment.TickCount64 - attemptStartTick;
					string[] rejected = (from item in subscribeResult.Items
						where item.ResultCode > MqttClientSubscribeResultCode.GrantedQoS2
						select $"{item.TopicFilter.Topic}={item.ResultCode}").ToArray();
					if (rejected.Length != 0)
					{
						throw new InvalidOperationException("broker 拒绝订阅: " + string.Join(", ", rejected));
					}
					subscribed = true;
					_subscriptionsReady = true;
					_subscribeFailureRounds = 0;
					Volatile.Write(ref _sessionReadyTick, Environment.TickCount64);

					// "MechrevoHw connection ready: generation=N" 文案完全不同，便于按时间序看
					// 「CONNECT → CONNACK → 订阅成功 → connection ready」四段，判断断点落在哪一段。
					// 本次再补：尝试次数、实际耗时、SUBACK 报文级观察窗、结果码汇总、连接四元组。
					Logger.WriteLine($"MQTT 订阅成功: clientId={_clientId} topics={SubscribedTopicFilters.Length} 全部 GrantedQoS≤2 尝试={attempt}/{MqttSubscribeRetryPolicy.AttemptsPerConnection} 耗时={lastSubscribeElapsedMs}ms packetId={subscribeResult.PacketIdentifier} 结果码=[{MqttSubscribeForensics.DescribeSubscribeResultCodes(subscribeResult)}] {_packetWatch.DescribeWaitOutcome()} 四元组={_diagAdapterFactory.DescribeSocket()}");
					break;
				}
				catch (Exception ex2)
				{
					subscribeError = ex2;
					lastSubscribeElapsedMs = Environment.TickCount64 - attemptStartTick;
					bool connectionAlive = _client?.IsConnected ?? false;
					// 「没发出去」与「发了没回」在这里被明确写开：报文级窗口（发出去几个 SUBSCRIBE / 收到几个 SUBACK）
					// + 异常类型判定（等回包到点 = 发了没回；IOException/SocketException = 写出失败，RST 也在 SocketError 里）。
					Logger.WriteLine($"MQTT 订阅失败: clientId={_clientId} 尝试={attempt}/{MqttSubscribeRetryPolicy.AttemptsPerConnection} (CONNACK 已成功，断在 Subscribe) 耗时={lastSubscribeElapsedMs}ms 等待上限={DescribeSubscribeTimeout()} 发出判定={MqttSubscribeForensics.DescribeSendVerdict(ex2)} 连接仍在={((connectionAlive) ? "是" : "否")} 例外={MqttDiagExceptionText(ex2)} {_packetWatch.DescribeWaitOutcome()} 四元组={_diagAdapterFactory.DescribeSocket()}");
					Logger.WriteLineIfChanged("mqtt-connect:" + _clientId, $"MechrevoHw 订阅失败: clientId={_clientId} (CONNACK 已成功，断在 Subscribe) 原因={ex2.Message}");
					if (!connectionAlive)
					{

						// 整段拆连 + 立刻回退 clientId，只退出本次尝试，交给下面的统一处理 —— 保持连接不可用时
						// 由订阅重试循环用 ConnectAsync 重建连接后继续重试同一批 SUBSCRIBE。
						break;
					}
					if (attempt < MqttSubscribeRetryPolicy.AttemptsPerConnection)
					{
						int retryDelayMs = MqttSubscribeRetryPolicy.RetryDelayMs(attempt);
						Logger.WriteLine($"MQTT 订阅重试: clientId={_clientId} 第 {attempt} 次没成但连接仍在，保持连接 {retryDelayMs}ms 后重试 SUBSCRIBE（不断开、不回退 clientId）");
						await Task.Delay(retryDelayMs);
						if (!(_client?.IsConnected ?? false))
						{
							Logger.WriteLine($"MQTT 订阅重试中止: clientId={_clientId} 退避期间连接已不可用");
							break;
						}
					}
				}
			}
			if (!subscribed)
			{

				// ① 都先只记「连续失败轮数」，绝不因为「判死」就立刻回退 clientId；
				// ② 只有连续 RoundsBeforeFallback 轮都没成，才回退一档（总次数仍受 MaxClientIdFallbacks=2 约束，
				//    耗尽后停在最后一个 id、不再回退）；
				// ③ 连接仍在 ⇒ 保持连接只重发 SUBSCRIBE；连接已判死 ⇒ 由订阅重试循环用既有 ConnectAsync
				//    **重建连接后继续重试同一批 SUBSCRIBE**（不再整段拆连）。
				bool connectionAlive = _client?.IsConnected ?? false;
				_subscribeFailureRounds++;

				MarkReconnectReason(connectionAlive ? "订阅未就绪(连接仍在)" : "订阅未就绪且连接不可用");
				if (connectionAlive)
				{
					Logger.WriteLine($"MQTT 订阅未建立但连接可用: clientId={_clientId} 本轮尝试={subscribeAttempts} 次 连续失败轮数={_subscribeFailureRounds}/{MqttSubscribeRetryPolicy.RoundsBeforeFallback} 处理=保持连接并由订阅重试循环只重发 SUBSCRIBE（不整段重连）");
				}
				else
				{
					Logger.WriteLine($"MQTT 订阅失败且连接不可用: clientId={_clientId} 本轮尝试={subscribeAttempts} 次 连续失败轮数={_subscribeFailureRounds}/{MqttSubscribeRetryPolicy.RoundsBeforeFallback} 发出判定={MqttSubscribeForensics.DescribeSendVerdict(subscribeError)} 处理=由订阅重试循环用 ConnectAsync 重建连接后继续重试同一批 SUBSCRIBE（不整段拆连、不立刻回退 clientId） {_packetWatch.DescribeWaitOutcome()} 四元组={_diagAdapterFactory.DescribeSocket()}");
				}
				if (_subscribeFailureRounds >= MqttSubscribeRetryPolicy.RoundsBeforeFallback)
				{
					_subscribeFailureRounds = 0;
					if (TryFallbackClientId($"订阅连续 {MqttSubscribeRetryPolicy.RoundsBeforeFallback} 轮没成（最后一次: {MqttDiagText(subscribeError?.Message)}）"))
					{
						await DropConnectionAndReconnectAsync("订阅连续失败后回退 clientId");
						return false;
					}
					Logger.WriteLine($"mqtt clientId 回退已耗尽: 停在 {_clientId}（fallbackCount={_clientIdFallbackCount}/{MaxClientIdFallbacks}），不再回退，改为按 2s→30s 退避继续重试 SUBSCRIBE");
				}
				StartSubscribeRetryLoop(epoch);
				return false;
			}
			try
			{
				if (_disposed)
				{
					return false;
				}
				await RequestInitialStateAsync();
			}
			catch (Exception ex4)
			{
				Logger.WriteLineIfChanged("mqtt-connect:" + _clientId, "MechrevoHw 初始状态请求失败: " + ex4.Message);
				MarkReconnectReason("初始状态未就绪: " + ex4.Message);
				_subscriptionsReady = false;
				_reconnect.MarkDisconnectRequested();
				try
				{
					await _client.DisconnectAsync();
				}
				catch (Exception ex5)
				{
					Logger.WriteLine("MQTT disconnect after initialization failure: " + ex5.Message);
				}
				if (!_disposed)
				{
					_ = ReconnectLoopAsync();
				}
				return false;
			}
			if (_disposed)
			{
				return false;
			}
			NotifyConnectionReady();
			return true;
		}
		finally
		{
			_connectLock.Release();
		}
	}

	internal async Task RequestInitialStateAsync()
	{

		if (UsesBuiltInModes)
		{
			await RefreshLegacyModeAsync().ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		await Publish("System/Control", new Dictionary<string, object> { ["Action"] = "System_ON" });
		await Publish("Fan/Control", new Dictionary<string, object> { ["Action"] = "GETSTATUS" });
		await Publish("Fan/Control", new Dictionary<string, object> { ["Action"] = "GET_FAN_SPEED_CURVE_SETTING" });
		await Publish("Setting/Control", new Dictionary<string, object> { ["Action"] = "GETSTATUS" });
		await Publish("LCHWOC/Control", new Dictionary<string, object> { ["Action"] = "GETSTATUS" });
		await Publish("Keyboard/Ctrl", new Dictionary<string, object> { ["Action"] = "GETSTATUS" });
		await Publish("HidLightbar/Ctrl", new Dictionary<string, object> { ["Action"] = "GETSTATUS" });
		await Publish("HidLightbar_Logo/Ctrl", new Dictionary<string, object> { ["Action"] = "GETSTATUS" });
        await Publish("HidLightbar_Hinge/Ctrl", new Dictionary<string, object> { ["Action"] = "GETSTATUS" });
        await Publish("HidLightbar_Sync/Ctrl", new Dictionary<string, object> { ["Action"] = "GETSTATUS" });
		await Publish("BT_LC/Control", new Dictionary<string, object> { ["Action"] = "GETSTATUS" });
		await Publish("Customize/Control", new Dictionary<string, object> { ["Action"] = "GETSUPPORT" });
		await Publish("BatteryProtection/Control", new Dictionary<string, object> { ["Report"] = "GET" });
	}

	internal async Task RequestBatteryProtectionAsync()
	{
		if (!IsConnected)
		{
			return;
		}
		await Publish("BatteryProtection/Control", new Dictionary<string, object> { ["Report"] = "GET" });
	}

	internal static void OnServiceProfileMayHaveChanged()
	{
		MechrevoDeviceCapabilities.Invalidate();
	}

	// 首选 clientId 连不上/订阅失败时，按白名单链回退一档（次数有上限，只前进不回头）。
	internal static (string User, string Pwd) ResolveClientIdCredentials(string clientId)
	{
		if (clientId == HelperClientId)
		{
			return (User3, Pwd3);
		}
		if (clientId == SecondaryClientId)
		{
			return (User2, Pwd2);
		}
		return (User, Pwd);
	}

	internal bool TryFallbackClientId(string reason)
	{

		if (_disposed || _clientIdFallbackCount >= MaxClientIdFallbacks)
		{
			return false;
		}
		int num = Array.IndexOf(ClientIdFallbackChain, _clientId);
		if (num < 0 || num + 1 >= ClientIdFallbackChain.Length)
		{
			return false;
		}
		string text = ClientIdFallbackChain[num + 1];
		string text2 = _clientId;
		_clientId = text;
		(_clientUser, _clientPwd) = ResolveClientIdCredentials(text);
		_clientIdFallbackCount++;
		Logger.WriteLine($"mqtt clientId 回退: {text2} -> {text} (原因: {reason})");
		return true;
	}

	private static void LogMachineRouteGate(MechrevoBackendKind actual)
	{
		try
		{
			BackendRouteDecision decision = BackendRouter.LastDecision;
			MachineIdentity identity;
			string declared;
			if (decision != null)
			{
				identity = decision.Identity;
				declared = decision.Backend + "(rule=#" + decision.RuleIndex + " " + decision.Rule + " · decl=" + (decision.DeclarationPassed ? "pass" : "fail") + ")";
			}
			else
			{
				identity = MachineIdentity.Collect();
				declared = "(路由未运行)";
			}
			BackendRoute declaredRoute = decision == null ? BackendRoute.None : BackendRouter.ToRoute(decision.Backend);
			BackendRoute actualRoute = BackendRouter.ToRoute(actual);
			bool consistent = declaredRoute == actualRoute;
			string message = "[gate] 机型分类：" + identity.Summary
				+ " ⇒ declared=" + declared
				+ " · actual=" + actual
				+ " · 一致=" + consistent;
			Logger.WriteLineIfChanged("machine-route-gate", message);
			if (!consistent)
			{
				Logger.WriteError("[强化机型分流] ⚠️ [gate] 机型分类：路由声明与实际后端不一致 ⇒ 已按实际后端运行（诊断包会记录）：" + message);
			}
		}
		catch (Exception ex)
		{
			// 日志失败绝不影响启动（与启动诊断既有约定一致）。
			Logger.WriteLine("[gate] 机型分类日志失败（已吞掉，不影响启动）：" + ex.GetType().Name + " " + ex.Message);
		}
	}

	private static void LogNonBaolongdaPeriodicGateOnce(string backend)
	{
		string msg = "[gate] 非宝龙达（backend=" + backend + "）⇒ 跳过 6 项宝龙达周期任务"
			+ "（传感器回读 / 开关状态回读 / 风扇闸门只读验证 / 软件闭环+强冷轮询 / 灯光自动关闭计时器 / 软件彩虹刷色）";
		if (Logger.TryMarkChanged("non-baolongda-periodic-gate", msg))
		{
			Logger.WriteError(msg);
		}
	}

	internal int NotifyConnectionReady()
	{
		OnServiceProfileMayHaveChanged();
		QueuePersistedGcuQuickSwitches();
		int num = Interlocked.Increment(ref _connectionGeneration);
		Volatile.Write(ref _reconnectStartedTick, 0L);

		Interlocked.Exchange(ref _sessionReadySinceTick, Environment.TickCount64);
		Logger.ResetChangeTracking("mqtt-connect:" + _clientId);
		Logger.ResetChangeTracking("mqtt-reconnect:" + _clientId);
		Logger.WriteLine($"MechrevoHw connection ready: generation={num}");
		Logger.WriteLineIfChanged("mqtt-clientid-active", "mqtt clientId 生效: " + _clientId + ((_clientIdFallbackCount > 0) ? $" (已回退 {_clientIdFallbackCount} 次, 首选 {PrimaryClientId})" : " (首选, 未回退)"));
		string[] statusLogKeys = StatusLogKeys;
		for (int i = 0; i < statusLogKeys.Length; i++)
		{
			Logger.ResetChangeTracking(statusLogKeys[i]);
		}
		Action<int> action = ConnectionReady;
		if (action == null)
		{
			return num;
		}
		Delegate[] invocationList = action.GetInvocationList();
		for (int i = 0; i < invocationList.Length; i++)
		{
			Action<int> action2 = (Action<int>)invocationList[i];
			try
			{
				action2(num);
			}
			catch (Exception ex)
			{
				Logger.WriteLine("ConnectionReady handler failed: " + ex.Message);
			}
		}
		return num;
	}

	internal bool HasTelemetrySince(long tick)
	{
		return Interlocked.Read(in _lastTelemetryTick) >= tick;
	}

	internal bool IsTelemetryStale(TimeSpan maximumAge, long now = -1L)
	{
		long num = Interlocked.Read(in _lastTelemetryTick);
		if (num == 0L)
		{
			return true;
		}
		return (double)(((now >= 0) ? now : Environment.TickCount64) - num) > maximumAge.TotalMilliseconds;
	}

	private async Task ReconnectLoopAsync()
	{
		_reconnect.MarkDisconnectRequested();
		if (!_reconnect.TryEnterLoop())
		{
			return;
		}
		Interlocked.Exchange(ref _reconnecting, 1);
		if (Volatile.Read(in _reconnectStartedTick) == 0L)
		{
			Volatile.Write(ref _reconnectStartedTick, Environment.TickCount64);
		}
		try
		{

			// 这一轮根本不该由本循环驱动（ConnectAsync 会在护栏处直接返回 false）：
			// 那样本循环只会「250ms 醒一次 → 被护栏挡回 → 翻倍」地空转，还让 UI 一直显示"重连中"。
			// 现在明确**让位**：写一条能看出区别的日志就退出，SUBSCRIBE 的重发由订阅重试循环（2s→30s）负责。
			bool transportAlive = IsTransportConnected;
			if (transportAlive && !IsSessionReady && Volatile.Read(in _subscribeRetryLoop) != 0)
			{
				Logger.WriteLine($"MQTT 重连循环让位: 原因={ReconnectReasonText()} clientId={_clientId} 传输连接=是 会话就绪=否 ⇒ 不 CONNECT、不重连，交回订阅重试循环（只重发 SUBSCRIBE，2s→30s 封顶）");
				return;
			}
			int retryDelayMs = ReconnectInitialDelayMs(Volatile.Read(in _quickDropStreak));

			// **传输/会话两种状态**、**短命会话计数**一次写清 —— 真机核对重连循环就看这一行。
			Logger.WriteLine($"MQTT 断线，重连中… 原因={ReconnectReasonText()} clientId={_clientId} 首选={PrimaryClientId} fallbackCount={_clientIdFallbackCount} 退避起步={retryDelayMs}ms（250ms 起、×2、30s 封顶） 短命会话连击={Volatile.Read(in _quickDropStreak)} 传输连接={(transportAlive ? "是" : "否")}");
			int attempt = 0;
			while (_reconnect.ShouldContinue(_subscriptionsReady && (_client?.IsConnected ?? false), _disposed))
			{
				await Task.Delay(retryDelayMs).ConfigureAwait(continueOnCapturedContext: false);
				if (_disposed)
				{
					break;
				}

				if (IsTransportConnected && !IsSessionReady && Volatile.Read(in _subscribeRetryLoop) != 0)
				{
					Logger.WriteLine($"MQTT 重连循环让位(等待中): 原因={ReconnectReasonText()} clientId={_clientId} 传输连接=是 会话就绪=否 ⇒ 停止本循环的 CONNECT 尝试（交回订阅重试循环）");
					break;
				}
				attempt++;
				try
				{
					if (await ConnectAsync())
					{
						break;
					}
				}
				catch (Exception ex)
				{
					Logger.WriteLineIfChanged("mqtt-reconnect:" + _clientId, "MQTT reconnect attempt failed: " + ex.Message);
				}
				Logger.WriteLine($"MQTT 重连尝试 #{attempt}: 原因={ReconnectReasonText()} clientId={_clientId} 本次退避={retryDelayMs}ms 下次退避={NextReconnectDelayMs(retryDelayMs)}ms 传输连接={((_client?.IsConnected ?? false) ? "是" : "否")} 会话就绪={(_subscriptionsReady ? "是" : "否")}");
				retryDelayMs = NextReconnectDelayMs(retryDelayMs);
			}
		}
		finally
		{
			Volatile.Write(ref _reconnecting, 0);
			if (_reconnect.ExitLoop() && !_disposed)
			{
				_ = ReconnectLoopAsync();
			}
		}
	}

	private void MarkReconnectReason(string reason)
	{
		Volatile.Write(ref _reconnectReason, reason ?? "(未标注)");
	}

	/// <summary>本次重连原因的可读文本（空则给占位，保证日志格式稳定）。</summary>
	private string ReconnectReasonText()
	{
		string text = Volatile.Read(ref _reconnectReason);
		return string.IsNullOrWhiteSpace(text) ? "(未标注)" : text;
	}

	private bool TryRecoverPreferredClientId()
	{
		if (_disposed || _clientIdFallbackCount <= 0 || string.Equals(_clientId, PrimaryClientId, StringComparison.Ordinal))
		{
			return false;
		}
		long now = Environment.TickCount64;
		long readySince = Interlocked.Read(in _sessionReadySinceTick);
		if (readySince == 0L || now - readySince < ClientIdRecoverStableMs)
		{
			return false;
		}
		long lastRecover = Interlocked.Read(in _lastClientIdRecoverTick);
		if (lastRecover != 0L && now - lastRecover < ClientIdRecoverCooldownMs)
		{
			return false;
		}
		Interlocked.Exchange(ref _lastClientIdRecoverTick, now);
		string previous = _clientId;
		_clientId = PrimaryClientId;
		(_clientUser, _clientPwd) = ResolveClientIdCredentials(_clientId);
		_clientIdFallbackCount = 0;
		Logger.WriteLine($"mqtt clientId 恢复首选: {previous} -> {PrimaryClientId}（会话已稳定 {(now - readySince) / 1000}s ≥ {ClientIdRecoverStableMs / 1000}s ⇒ 回退计数清零，下次再降级仍有 {MaxClientIdFallbacks} 次预算；冷却 {ClientIdRecoverCooldownMs / 1000}s 内不再恢复）");
		return true;
	}

	internal static int NextQuickDropStreak(int streak, long sessionLifetimeMs)
	{
		if (sessionLifetimeMs >= 10000)
		{
			if (sessionLifetimeMs < 30000)
			{
				return streak;
			}
			return 0;
		}
		return Math.Min(streak + 1, 16);
	}

	internal static int ReconnectInitialDelayMs(int quickDropStreak)
	{
		if (quickDropStreak > 1)
		{
			return (int)Math.Min(30000L, 250L << Math.Min(quickDropStreak, 7));
		}
		return 250;
	}

	internal static int NextReconnectDelayMs(int delayMs)
	{
		return (int)Math.Min(30000L, Math.Max(250L, delayMs) * 2);
	}

	// 记账 + 给 SUBSCRIBE/SUBACK 各写一行日志；绝不改报文、不改时序，异常一律吞掉（取证不允许影响收发）。
	private Task OnInspectMqttPacketAsync(InspectMqttPacketEventArgs args)
	{
		try
		{
			string? line = _packetWatch.Observe(args.Direction, args.Buffer);
			if (line != null)
			{
				Logger.WriteLine(line);
			}
		}
		catch
		{
		}
		return Task.CompletedTask;
	}

	// 不新增订阅、不改主题集合、不改 QoS）。
	private MqttClientSubscribeOptions BuildSubscribeOptions()
	{
		MqttClientSubscribeOptionsBuilder mqttClientSubscribeOptionsBuilder = new MqttClientSubscribeOptionsBuilder();
		string[] subscribedTopicFilters = SubscribedTopicFilters;
		foreach (string topic in subscribedTopicFilters)
		{
			mqttClientSubscribeOptionsBuilder.WithTopicFilter(topic);
		}
		return mqttClientSubscribeOptionsBuilder.Build();
	}

	// （连成功路径也会污染 Errors 环形缓冲），所以这里只写毫秒数与中文说明。
	private string DescribeSubscribeTimeout()
	{
		try
		{
			TimeSpan? timeout = _client?.Options?.Timeout;
			if (timeout.HasValue && timeout.Value > TimeSpan.Zero)
			{
				return timeout.Value.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture) + "ms(客户端操作上限)";
			}
			return "n/a";
		}
		catch
		{
			return "n/a";
		}
	}

	// 立刻回退 clientId 已从这条路径上摘掉，改由调用方决定是否回退）。
	private async Task DropConnectionAndReconnectAsync(string reason)
	{
		_subscriptionsReady = false;
		_reconnect.MarkDisconnectRequested();
		Logger.WriteLine($"MQTT 断开重连: clientId={_clientId} 原因={reason} 四元组={_diagAdapterFactory.DescribeSocket()}");
		IMqttClient? client = _client;
		if (client != null)
		{
			try
			{
				await client.DisconnectAsync();
			}
			catch (Exception ex)
			{
				Logger.WriteLine("MQTT disconnect after subscribe failure: " + ex.Message);
			}
		}
		if (_client?.IsConnected ?? false)
		{
			try
			{
				_client.Dispose();
			}
			catch
			{
			}
			_client = null;
		}
		if (!_disposed)
		{
			_ = ReconnectLoopAsync();
		}
	}

	// 全部逐字复用 ConnectAsync，不另写一套连接逻辑。
	private async Task<bool> ReconnectForSubscribeRetryAsync()
	{
		Volatile.Write(ref _subscribeRetryReconnecting, 1);
		try
		{
			return await ConnectAsync();
		}
		finally
		{
			Volatile.Write(ref _subscribeRetryReconnecting, 0);
		}
	}

	private void StartSubscribeRetryLoop(int epoch)
	{
		if (Interlocked.CompareExchange(ref _subscribeRetryLoop, 1, 0) != 0)
		{
			return;
		}
		_ = SubscribeRetryLoopAsync(epoch);
	}

	// ① 连接仍在：**只重发 SUBSCRIBE**（不换 clientId、不重发 CONNECT、不断开），间隔 2s→4s→…→30s 封顶；
	// ② 连接已被看门狗判死（IsConnected=false）：用既有 ConnectAsync（含它的「不重复 CONNECT」护栏 + 世代号）
	//    **重建连接**，连上后继续重试同一批 SUBSCRIBE，退避同样 2s→4s→…→30s 封顶 —— 不再「整段拆连」，
	//    也不再把「判死」当成回退 clientId 的理由；判死重建一轮循环内最多 MaxReconnectRounds 次，到点退出
	//    本循环、交回既有重连机制（绝不在这里长出新的无限拆连循环）；
	// ③ 连续失败轮数到阈值才允许回退 clientId 一档（总次数仍受 MaxClientIdFallbacks=2 约束，
	//    耗尽后停在最后一个 id、不再回退）。世代号变了 / 订阅成了 / 被 Dispose ⇒ 立刻退出。
	private async Task SubscribeRetryLoopAsync(int epoch)
	{
		int delayMs = MqttSubscribeRetryPolicy.FirstRoundDelayMs;
		int reconnectRounds = 0;
		try
		{
			while (!_disposed)
			{
				await Task.Delay(delayMs).ConfigureAwait(continueOnCapturedContext: false);
				if (_disposed || Volatile.Read(in _connectEpoch) != epoch)
				{
					return;
				}
				if (_subscriptionsReady)
				{
					return;
				}
				IMqttClient? retryClient = _client;
				if (retryClient == null || !retryClient.IsConnected)
				{

					// **重建连接**，而不是把整段拆掉再回退 clientId。
					if (reconnectRounds >= MqttSubscribeRetryPolicy.MaxReconnectRounds)
					{
						Logger.WriteLine($"MQTT 订阅重试停止: clientId={_clientId} 判死重建已达上限 重试={reconnectRounds}/{MqttSubscribeRetryPolicy.MaxReconnectRounds} 轮仍未订上，退出重试循环交回既有重连机制（重连退避 30s 封顶、回退仍受 连续{MqttSubscribeRetryPolicy.RoundsBeforeFallback}轮 + MaxClientIdFallbacks={MaxClientIdFallbacks} 约束）");
						return;
					}
					reconnectRounds++;
					Logger.WriteLine($"MQTT 订阅重试: 判死后重建连接 clientId={_clientId} 世代={epoch} 重试={reconnectRounds}/{MqttSubscribeRetryPolicy.MaxReconnectRounds} 退避={delayMs}ms 连接仍在=否 处理=复用 ConnectAsync 重建连接（不重复 CONNECT 护栏生效）后继续重试同一批 SUBSCRIBE（不整段拆连、不立刻回退 clientId） 四元组={_diagAdapterFactory.DescribeSocket()}");
					try
					{
						await ReconnectForSubscribeRetryAsync();
					}
					catch (Exception exReconnect)
					{
						Logger.WriteLine("MQTT 订阅重试重建连接异常: " + MqttDiagExceptionText(exReconnect));
					}
					if (_disposed)
					{
						return;
					}
					if (_subscriptionsReady)
					{
						// 刚才那次重建里的订阅成了（ConnectAsync / 本循环自己会 NotifyConnectionReady），收工。
						return;
					}
					// ConnectAsync 每次真正 CONNECT 都会推进 _connectEpoch。重建职责归本循环（这期间 ConnectAsync
					// 的护栏会挡掉重连循环 / 诊断等别的调用方），所以把基准世代刷新成刚才那次 CONNECT 的世代，
					// 免得下一轮把自己引起的世代变化误判成「别人重连了」而提前退出。
					epoch = Volatile.Read(in _connectEpoch);
					delayMs = MqttSubscribeRetryPolicy.NextRoundDelayMs(delayMs);
					continue;
				}
				_packetWatch.BeginSubscribeWait();
				long attemptStartTick = Environment.TickCount64;
				Logger.WriteLine($"MQTT SUBSCRIBE 即将发出: clientId={_clientId} 尝试=重试循环 topics={SubscribedTopicFilters.Length} qos=0 等待上限={DescribeSubscribeTimeout()} 明细=[{string.Join(",", SubscribedTopicFilters)}] 时刻={MqttPacketWatch.DiagClock(attemptStartTick)}");
				try
				{
					MqttClientSubscribeResult retryResult = await retryClient.SubscribeAsync(BuildSubscribeOptions());
					if (_disposed || Volatile.Read(in _connectEpoch) != epoch)
					{
						return;
					}
					if (!_subscriptionsReady)
					{
						_subscriptionsReady = true;
						_subscribeFailureRounds = 0;
						Volatile.Write(ref _sessionReadyTick, Environment.TickCount64);
						Logger.WriteLine($"MQTT 订阅成功(保持连接的订阅重试): clientId={_clientId} topics={SubscribedTopicFilters.Length} 全部 GrantedQoS≤2 耗时={Environment.TickCount64 - attemptStartTick}ms packetId={retryResult.PacketIdentifier} 结果码=[{MqttSubscribeForensics.DescribeSubscribeResultCodes(retryResult)}] {_packetWatch.DescribeWaitOutcome()} 四元组={_diagAdapterFactory.DescribeSocket()}");
						try
						{
							await RequestInitialStateAsync();
						}
						catch (Exception ex)
						{
							Logger.WriteLine("MQTT 订阅重试后初始状态请求失败: " + MqttDiagExceptionText(ex));
						}
						if (!_disposed)
						{
							NotifyConnectionReady();
						}
					}
					return;
				}
				catch (Exception ex2)
				{
					Logger.WriteLine($"MQTT 订阅失败(重试循环): clientId={_clientId} 耗时={Environment.TickCount64 - attemptStartTick}ms 等待上限={DescribeSubscribeTimeout()} 发出判定={MqttSubscribeForensics.DescribeSendVerdict(ex2)} 连接仍在={((_client?.IsConnected ?? false) ? "是" : "否")} 例外={MqttDiagExceptionText(ex2)} {_packetWatch.DescribeWaitOutcome()} 四元组={_diagAdapterFactory.DescribeSocket()}");

					// 记完连续失败轮数后回到循环顶部，走「判死后重建连接」分支再试一次 SUBSCRIBE。
				}
				_subscribeFailureRounds++;
				if (_subscribeFailureRounds >= MqttSubscribeRetryPolicy.RoundsBeforeFallback)
				{
					_subscribeFailureRounds = 0;
					if (TryFallbackClientId($"订阅重试连续 {MqttSubscribeRetryPolicy.RoundsBeforeFallback} 轮没成"))
					{
						await DropConnectionAndReconnectAsync("订阅重试连续失败后回退 clientId");
						return;
					}
					Logger.WriteLine($"mqtt clientId 回退已耗尽: 停在 {_clientId}（fallbackCount={_clientIdFallbackCount}/{MaxClientIdFallbacks}），不再回退，继续在保持连接上重试 SUBSCRIBE");
				}
				if (_subscriptionsReady)
				{
					return;
				}
				delayMs = MqttSubscribeRetryPolicy.NextRoundDelayMs(delayMs);
			}
		}
		catch (Exception ex3)
		{
			Logger.WriteLine("MQTT 订阅重试循环异常: " + MqttDiagExceptionText(ex3));
		}
		finally
		{
			Volatile.Write(ref _subscribeRetryLoop, 0);
		}
	}

	internal static bool ShouldApplyBuiltInCurveDefaults(MechrevoDeviceCapabilities capabilities)
	{
		ArgumentNullException.ThrowIfNull(capabilities, "capabilities");
		if (!capabilities.FanSettings)
		{
			return !capabilities.ProfileAvailable;
		}
		return true;
	}

	private void LoadDefaultCurveFromDisk()
	{
		string[] array = new string[3] { "DefaultCurve_Gaming.json", "DefaultCurve_Office.json", "DefaultCurve_Turbo.json" };
		if (!ShouldApplyBuiltInCurveDefaults(Capabilities))
		{
			Logger.WriteLine("LoadDefaultCurve skipped: the service profile denies fan settings (FanSettingsSupport=0).");
			return;
		}
		try
		{
			for (int i = 0; i < 3; i++)
			{
				string path = Path.Combine(AppContext.BaseDirectory, "Resources", array[i]);
				if (File.Exists(path))
				{
					JObject jObject = JObject.Parse(File.ReadAllText(path));
					var (array2, array3) = ParseCurve(jObject["CPU"] as JArray);
					var (array4, array5) = ParseCurve(jObject["GPU"] as JArray);
					_defaultCpuUpT[i] = array2;
					_defaultGpuUpT[i] = array4;
					_defaultCpuDuty[i] = array3;
					_defaultGpuDuty[i] = array5;
				}
			}
			CurveName = "DefaultCurve_Gaming";
			byte[] array6 = _defaultCpuUpT[0];
			if (array6 != null)
			{
				Array.Copy(array6, CpuCurveUpT, 16);
			}
			byte[] array7 = _defaultCpuDuty[0];
			if (array7 != null)
			{
				Array.Copy(array7, CpuCurveDuty, 16);
			}
			byte[] array8 = _defaultGpuUpT[0];
			if (array8 != null)
			{
				Array.Copy(array8, GpuCurveUpT, 16);
			}
			byte[] array9 = _defaultGpuDuty[0];
			if (array9 != null)
			{
				Array.Copy(array9, GpuCurveDuty, 16);
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLine("LoadDefaultCurve fail: " + ex.Message);
		}
		Logger.WriteLine("LoadDefaultCurve done: files=" + string.Join(",", array.Select((string f) => (!File.Exists(Path.Combine(AppContext.BaseDirectory, "Resources", f))) ? "N" : "Y")));
	}

	internal void HandleMessage(string topic, string payload)
	{
		try
		{
			RawMessageObserved?.Invoke(topic, payload);
		}
		catch (Exception ex)
		{
			Logger.WriteLine("RawMessageObserved subscriber failed: " + ex.Message);
		}
		try
		{
			JObject o = JObject.Parse(payload);

			// （type/power/light/presence），看不出每个值取自哪个 JSON 字段，Logo 判据排查时无法对照；
			// 这里在收到灯条四主题之一时额外打一行原始 JSON。仅日志，不改任何判定，也不写任何硬件设置。
			if (IsLightbarStatusTopic(topic))
			{
				LogLightbarRawPayload(topic, o);
			}
			string text = (IsCapabilityStatusTopic(topic) ? SnapshotCapabilityFlags() : null);
			switch (topic)
			{
			case "System/CpuInfo":
				OnSystemCpuInfo(o);
				break;
			case "System/GpuInfo":
				OnSystemGpuInfo(o);
				break;
			case "System/MemoryInfo":
				OnSystemMemoryInfo(o);
				break;
			case "System/FanInfo":
				OnSystemFanInfo(o);
				break;
			case "System/BatteryInfo":
				OnSystemBatteryInfo(o);
				break;
			case "System/NetworkInfo":
				OnSystemNetworkInfo(o);
				break;
			case "System/HardwareInfo":
				OnSystemHardwareInfo(o);
				break;
			case "System/FanErrorInfo":
				OnSystemFanErrorInfo(o);
				break;
			case "HidLightbar/Status":
			case "HidLightbar_Logo/Status":
					OnLightbarOrLogoLightStatus(topic, o);
					break;
				case "HidLightbar_Hinge/Status":
				case "HidLightbar_Sync/Status":
					OnHingeOrSyncLightStatus(topic, o);
					break;
			case "Keyboard/Status":
				OnKeyboardStatus(o);
				break;
			case "Setting/Control":
				OnSettingControl(o);
				break;
			case "BT_LC/Status":
				OnBtLcStatus(o);
				break;
			case "System/BatteryProtection":
				OnSystemBatteryProtection(o);
				break;
			case "Fan/Table":
				OnFanTable(o);
				break;
			case "GPUDevice/Status":
				OnGpuDeviceStatus(o);
				break;
			case "Settings/DeviceSwitchItemStatus":
				OnSettingsDeviceSwitchItemStatus(o);
				break;
			case "Setting/Status":
				OnSettingStatus(o);
				break;
			case "Customize/Info":
				OnCustomizeInfo(o);
				break;
			case "Display/Status":
				OnDisplayStatus(o);
				break;
			case "Fan/Status":
				OnFanStatus(o);
				break;
			case "LCHWOC/Status":
				OnLchwocStatus(o);
				break;
			}

			if ((topic == "Keyboard/Status" || topic == "Setting/Status") && Capabilities != null)
			{
				if (Logger.TryMarkChanged("kbd-diag-" + topic, "type=" + Capabilities.KeyboardType + "|sol=" + KeyboardSolution
					+ "|eff=" + KeyboardEffect + "|light=" + KeyboardLight + "|bri=" + KeyboardBrightness + "|pwr=" + KeyboardPower))
				{
					Logger.WriteError("[kbd] 状态诊断 " + topic + "：KeyboardType=" + Capabilities.KeyboardType
						+ " · solution=" + KeyboardSolution + " · effect=" + KeyboardEffect + " · light=" + KeyboardLight
						+ " · brightness=" + KeyboardBrightness + " · power=" + KeyboardPower);
				}
			}
			if (text != null)
			{
				string b = SnapshotCapabilityFlags();
				Logger.WriteLineIfChanged("resolved-caps", DescribeResolvedCapabilities());
				if (!string.Equals(text, b, StringComparison.Ordinal))
				{
					RaiseIsolated(CapabilitiesChanged, "CapabilitiesChanged");
				}
			}
			RaiseIsolated(StateChanged, "StateChanged", topic);
			if (IsTelemetryTopic(topic))
			{
				Interlocked.Exchange(ref _lastTelemetryTick, Environment.TickCount64);
				RaiseIsolated(DataChanged, "DataChanged");
			}
		}
		catch (Exception ex2)
		{
			Logger.WriteLineThrottled("parse-fail-" + topic, $"MechrevoHw parse fail {topic}: {ex2.GetType().Name}: {ex2.Message}");
		}
	}

	private int? _mqttColorCalibrationLevel;

	/// <summary>GCU 实时上报的校色档位数（Customize/Info），优先于注册表 ItemSupport。</summary>
	public int? MqttColorCalibrationLevel => _mqttColorCalibrationLevel;

	/// <summary>GCU Setting/Control 的 Mins 字段，单位为秒，-1 表示尚未收到。</summary>
	internal int KeyboardAutoOffSeconds { get; private set; } = -1;

	internal int CustomizeKeyboardType { get; private set; } = -1;

	internal int CustomizeLightbarType { get; private set; } = -1;

	private void OnCustomizeInfo(JObject o)
	{

		// Setting/Status 里没有这两个键 ⇒ 旧代码 KeyboardType 恒 0（UI 误落单键 RGB 兜底）。
		try
		{
			string kbTypeText = o.GetValue("KeyboardType", StringComparison.OrdinalIgnoreCase)?.ToString();
			if (!string.IsNullOrWhiteSpace(kbTypeText) && int.TryParse(kbTypeText, System.Globalization.NumberStyles.Integer, CultureInfo.InvariantCulture, out int kbType) && kbType >= 0)
			{
				if (CustomizeKeyboardType != kbType)
				{
					CustomizeKeyboardType = kbType;
					Logger.WriteLine("[kbd] Customize/Info: KeyboardType=" + kbType);
				}
			}
			string lbTypeText = o.GetValue("LightbarType", StringComparison.OrdinalIgnoreCase)?.ToString();
			if (!string.IsNullOrWhiteSpace(lbTypeText) && int.TryParse(lbTypeText, System.Globalization.NumberStyles.Integer, CultureInfo.InvariantCulture, out int lbType) && lbType >= 0)
			{
				CustomizeLightbarType = lbType;
			}
		}
		catch (Exception exKbInfo)
		{
			Logger.WriteLine("[kbd] Customize/Info 键盘字段解析失败（已吞掉）：" + exKbInfo.Message);
		}
		string? projectId = o.GetValue("ProjectID", StringComparison.OrdinalIgnoreCase)?.ToString()
			?? o.GetValue("BIOS_PROJECT_ID", StringComparison.OrdinalIgnoreCase)?.ToString();

		// 那不是 BIOS 画像码。改前会无条件覆盖掉画像读到的 IDA/IDB/IDX/IDY/IDZ，
		// 于是 IsZoneProbedBios 变 false ⇒ 耀世（IDY）的铰链灯 / 同步灯带恒 hidden。
		// 现在只在「新值不是纯数字」或「当前值还不是画像码」时才接受（纯数字日志照旧打印）。
		string? candidate = string.IsNullOrWhiteSpace(projectId) ? null : projectId.Trim();
		bool candidateIsNumeric = candidate != null && candidate.Length > 0;
		if (candidate != null)
		{
			foreach (char ch in candidate)
			{
				if (!char.IsAsciiDigit(ch))
				{
					candidateIsNumeric = false;
					break;
				}
			}
		}
		if (candidate != null && (!candidateIsNumeric || BiosProjectId == null) && BiosProjectId != candidate)
		{
			BiosProjectId = candidate;
			Logger.WriteLine("Customize/Info: ProjectID=" + BiosProjectId + (candidateIsNumeric ? "（纯数字，仅作记录）" : ""));
		}
		JToken? v = o["SupportColorCalibration"];
		if (v == null || v.Type != JTokenType.Integer)
		{
			return;
		}
		int level = (int)v;
		if (level <= 0)
		{
			return;
		}
		if (_mqttColorCalibrationLevel != level)
		{
			_mqttColorCalibrationLevel = level;
			Logger.WriteLine("Customize/Info: SupportColorCalibration=" + level);
		}
	}

	private void OnDisplayStatus(JObject o)
	{
		JToken sw = o["DisplaySwitch"];
		if (sw != null && sw.Type != JTokenType.Null && bool.TryParse(sw.ToString(), out bool swOn))
		{
			DisplayEffectOn = swOn;
		}
		string mode = o["CurrentSelectName"]?.ToString();
		if (!string.IsNullOrWhiteSpace(mode))
		{
			DisplayEffectMode = mode;
		}
		JArray list = o["ProfileNameList"] as JArray;
		if (list != null)
		{
			DisplayEffectProfiles.Clear();
			foreach (JObject item in list.OfType<JObject>())
			{
				string name = item["colorProfileName"]?.ToString() ?? "";
				if (name.Length == 0)
				{
					continue;
				}
				DisplayEffectProfiles[name] = new DisplayEffectProfile
				{
					Name = name,
					Brightness = OptionalInt(item, "brightness", 0),
					ColorTemp = OptionalInt(item, "ColorTemp", 0),
					ColorR = OptionalFloat(item, "ColorR", 0f),
					ColorG = OptionalFloat(item, "ColorG", 0f),
					ColorB = OptionalFloat(item, "ColorB", 0f),
					VibrantValue = OptionalFloat(item, "VibrantValue", 0f),
					Constrast = OptionalFloat(item, "Constrast", 0f),
					Gamma = OptionalFloat(item, "Gamma", 0f)
				};
			}
		}
		Logger.WriteLineIfChanged("display-effect", $"DisplayEffect: on={(DisplayEffectOn?.ToString() ?? "-")} mode={DisplayEffectMode} profiles={DisplayEffectProfiles.Count}");
	}

	private void OnSystemCpuInfo(JObject o)
	{
		CpuTemp = Int(o, "CpuTemperature");
		CpuUsage = Int(o, "CpuUsage");
		CpuFrequency = Int(o, "CpuFrequency");
		Interlocked.Exchange(ref _cpuInfoReceivedAt, Environment.TickCount64);
	}

	private void OnSystemGpuInfo(JObject o)
	{
		GpuTemp = Int(o, "GpuTemperature");
		GpuUsage = Int(o, "GpuUsage");
		GpuCoreFreq = Int(o, "GpuCoreFreq");
		VramUsedMb = Int(o, "GpuMem");
		Interlocked.Exchange(ref _gpuInfoReceivedAt, Environment.TickCount64);
	}

	private void OnSystemMemoryInfo(JObject o)
	{
		RamUsage = Int(o, "MemoryUsage");
		RamUsedGb = Double(o, "TotalUsingMemory", RamUsedGb);
	}

	private void OnSystemFanInfo(JObject o)
	{
		Interlocked.Exchange(ref _fanInfoReceivedAt, Environment.TickCount64);
		// 无界这类机型：转速与占空比一律以 EC 为准（0x0464/0x046C、0x75B/0x75C）。

		if (FanChannel.FamilyOf(this) == FanChannel.Family.WujieTable)
		{
			return;
		}
		CpuFanDuty = Int(o, "CpuFanDuty");
		GpuFanDuty = Int(o, "GpuFanDuty");
		CpuFanRpm = Int(o, "CpuFanRpm");
		GpuFanRpm = Int(o, "GpuFanRpm");
	}

	private void OnSystemBatteryInfo(JObject o)
	{
		int gcuPercent = Int(o, "BatteryLifePercent");
		int winPercent = ReadWindowsBatteryLifePercent();
		BatteryPercent = (winPercent >= 0) ? winPercent : gcuPercent;
		BatteryCycleCount = OptionalInt(o, BatteryCycleCount, "BatteryCycleCount");
		BatteryAbnormal = OptionalBool(o, "BatteryAbnormal") == true;
		string text = o["BatteryCapacity"]?.ToString();
		if (text != null)
		{
			BatteryCapacityText = text;
		}
		Logger.WriteLineIfChanged("battery-info", $"BatteryInfo percent={BatteryPercent} (gcu={gcuPercent}, win={winPercent}) cycles={BatteryCycleCount} capacity={BatteryCapacityText} abnormal={BatteryAbnormal}");
	}

	private static int ReadWindowsBatteryLifePercent()
	{
		try
		{
			var sps = new SystemPowerStatus();
			if (GetSystemPowerStatus(sps) && sps.BatteryLifePercent <= 100)
			{
				return sps.BatteryLifePercent;
			}
		}
		catch
		{
		}
		return -1;
	}

	[DllImport("Kernel32")]
	private static extern bool GetSystemPowerStatus(SystemPowerStatus sps);

	[StructLayout(LayoutKind.Sequential)]
	private sealed class SystemPowerStatus
	{
		public byte ACLineStatus;
		public byte BatteryFlag;
		public byte BatteryLifePercent;
		public byte SystemStatusFlag;
		public int BatteryLifeTime;
		public int BatteryFullLifeTime;
	}

	private void OnSystemNetworkInfo(JObject o)
	{
		NetworkDownload = o["NetworkDownload"]?.ToString() ?? NetworkDownload;
		NetworkUpload = o["NetworkUpload"]?.ToString() ?? NetworkUpload;
		NetworkInfoSeen = true;
	}

	private void OnSystemHardwareInfo(JObject o)
	{
		HardwareInfoSeen = true;
		string text = FirstField(o, "ECVersion", "EcVersion", "EC_Version", "ECFWVersion")?.ToString();
		if (!string.IsNullOrWhiteSpace(text))
		{
			EcFirmwareVersion = text;
		}
		Logger.WriteLineIfChanged("hardware-info", "HardwareInfo: " + o.ToString(Formatting.None));
	}

	private void OnSystemFanErrorInfo(JObject o)
	{
		FanErrorSeen = true;
		bool fanError = false;
		foreach (JProperty item in o.Properties())
		{
			if ((item.Name.Contains("Error", StringComparison.OrdinalIgnoreCase) || item.Name.Contains("Abnormal", StringComparison.OrdinalIgnoreCase)) && OptionalBool(o, item.Name) == true)
			{
				fanError = true;
			}
		}
		FanError = fanError;
		Logger.WriteLineIfChanged("fan-error", "FanErrorInfo: " + o.ToString(Formatting.None));
	}

	private static bool IsLightbarStatusTopic(string topic)
	{
		return topic.Equals("HidLightbar/Status", StringComparison.OrdinalIgnoreCase)
			|| topic.Equals("HidLightbar_Logo/Status", StringComparison.OrdinalIgnoreCase)
			|| topic.Equals("HidLightbar_Hinge/Status", StringComparison.OrdinalIgnoreCase)
			|| topic.Equals("HidLightbar_Sync/Status", StringComparison.OrdinalIgnoreCase);
	}

	private static void LogLightbarRawPayload(string topic, JObject o)
	{
		if (Logger.CurrentLevel != Logger.LogLevel.All)
		{
			return;
		}
		string keys = "type=" + LightbarRawField(o, "type")
			+ " powerStatus=" + LightbarRawField(o, "powerStatus")
			+ " power=" + LightbarRawField(o, "power")
			+ " light=" + LightbarRawField(o, "light")
			+ " brightNess=" + LightbarRawField(o, "brightNess");
		string raw = o.ToString(Formatting.None);
		if (raw.Length > RawPayloadMaxLength)
		{
			raw = raw.Substring(0, RawPayloadMaxLength) + "...(truncated)";
		}
		Logger.WriteInfo($"LB-RAW {topic}: keys[{keys}] raw={raw}");
	}

	private const int RawPayloadMaxLength = 700;

	private static string LightbarRawField(JObject o, string name)
	{
		JToken? token = o.GetValue(name, StringComparison.OrdinalIgnoreCase);
		if (token == null || token.Type == JTokenType.Null)
		{
			return "-";
		}
		string text = token.ToString();
		return string.IsNullOrEmpty(text) ? "-" : text;
	}

	private void OnLightbarOrLogoLightStatus(string topic, JObject o)
	{

		// Program 的灯带去重靠它判断灯带行与 Logo 行是不是同一块物理灯带；只读缓存，不改任何判定。
		_lightbarStatusFingerprint[topic] = LightbarFingerprint(o);

		NoteLightbarStatusDivergence(topic);
		bool flag = HasLightbarContent(o);

		// 后者只说明 GCU 回了一帧（占位帧 type=Normal 也算）。灯带行的"存在"只认前者，理由见
		// HasLightbarPresenceEvidence 的注释；type/powerStatus 的旧判据 flag 仍供 Hinge/Sync 与日志使用。
		bool lightbarPresence = HasLightbarPresenceEvidence(o);
		bool logoEvidence = false;
		string key;
		if (topic == "HidLightbar_Logo/Status")
		{

			// 真·空报文（所有存在性字段都空）仍视为不存在，避免把空状态当成有灯带。
			logoEvidence = HasLogoLightEvidence(o);
			LogoLightStatusSeen |= (flag && logoEvidence);
			key = "logolight";
		}
		else
		{

			// type=Normal 让 LightbarStatusSeen 恒真 ⇒ SupportsLightbar 的 Status 回退在"画像明确没有灯带"
			// 的机型上也成立 ⇒ 灯带行出现且照旧发帧。现在只认实值证据。
			LightbarStatusSeen |= lightbarPresence;
			key = "lightbar";
					string? lightbarType = o.GetValue("type", StringComparison.OrdinalIgnoreCase)?.ToString();
					if (!string.IsNullOrWhiteSpace(lightbarType)) { LightbarStatusType = lightbarType; }
					LightbarHingeSupport = OptionalBool(o, "HingeSupport") ?? LightbarHingeSupport;
					LightbarLogoSupport = OptionalBool(o, "LogoSupport") ?? LightbarLogoSupport;
			LightbarBaseSupport = OptionalBool(o, "BaseSupport") ?? LightbarBaseSupport;
			LightbarNewLogoSupport = OptionalBool(o, "NewlogoSupport") ?? LightbarNewLogoSupport;
			LightbarMbLogoSupport = OptionalBool(o, "MBlogoSupport") ?? LightbarMbLogoSupport;
		}
		string text = o["powerStatus"]?.ToString();
		if (text != null)
		{
			QuickSwitches[key] = string.Equals(text, "On", StringComparison.OrdinalIgnoreCase);
		}
		Logger.WriteLineIfChanged("lb-status-" + topic, (flag || logoEvidence) ? $"LB {topic}: type={o["type"]?.ToString() ?? "-"} power={text ?? "-"} light={o.GetValue("brightNess", StringComparison.OrdinalIgnoreCase)?.ToString() ?? "-"} -> presence={(topic == "HidLightbar_Logo/Status" ? (logoEvidence ? "logo-present" : "logo-absent") : (lightbarPresence ? "lightbar-present" : (flag ? "lightbar-absent(placeholder:type-only)" : "lightbar-absent")))}" : ("LB " + topic + ": no hardware evidence (type/powerStatus/power/light/brightNess all empty), raw=" + o.ToString(Formatting.None)));
	}

	private void OnHingeOrSyncLightStatus(string topic, JObject o)
	{
		bool flag = HasLightbarContent(o);
		string type = o.GetValue("type", StringComparison.OrdinalIgnoreCase)?.ToString() ?? "";
		string key;
		if (topic == "HidLightbar_Hinge/Status")
		{
			HingeLightStatusSeen |= flag;
			if (!string.IsNullOrWhiteSpace(type)) HingeStatusType = type;
			key = "hingelight";
		}
		else
		{
			SyncLightStatusSeen |= flag;
			if (!string.IsNullOrWhiteSpace(type)) SyncStatusType = type;
			key = "synclight";
		}
		string? power = o["powerStatus"]?.ToString();
		if (!string.IsNullOrWhiteSpace(power))
		{
			QuickSwitches[key] = string.Equals(power, "On", StringComparison.OrdinalIgnoreCase);
		}
		Logger.WriteLineIfChanged("lb-status-" + topic, flag ? $"LB {topic}: type={type ?? "-"} power={power ?? "-"} light={o["brightNess"]?.ToString() ?? "-"}" : ("LB " + topic + ": no hardware evidence"));
	}

	private void OnSettingControl(JObject o)
	{
		try
		{
			string action = o["Action"]?.ToString();
			if (!string.Equals(action, "KEYBOARD_LIGHTBAR_TIMER_ON", StringComparison.OrdinalIgnoreCase))
			{
				return;
			}
			JToken timerToken = o["Mins"];
			if (timerToken == null || timerToken.Type != JTokenType.Integer)
			{
				return;
			}
			int seconds = (int)timerToken;
			if (KeyboardAutoOffSeconds == seconds)
			{
				return;
			}
			KeyboardAutoOffSeconds = seconds;
			Logger.WriteError($"[kbd] 键盘和灯带自动关闭时间 = {seconds} 秒（Setting/Control.Mins）");
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[kbd] Setting/Control 解析失败（已吞掉）：" + ex.Message);
		}
	}

	private void OnKeyboardStatus(JObject o)
	{
		KeyboardStatusSeen = true;
			LightbarHingeSupport = OptionalBool(o, "HingeSupport") ?? LightbarHingeSupport;
		string text = o["effect"]?.ToString();
		if (text != null)
		{
			KeyboardEffect = text;
		}
		string text2 = o["light"]?.ToString();
		if (text2 != null && int.TryParse(text2, out var result))
		{
			KeyboardLight = result;
		}
		string text3 = o.GetValue("brightNess", StringComparison.OrdinalIgnoreCase)?.ToString();
		int result4;
		if (text3 != null && double.TryParse(text3, NumberStyles.Float, CultureInfo.InvariantCulture, out var result2))
		{
			int legacyLevel = (int.TryParse(text2, out var result3) ? result3 : (-1));
			KeyboardBrightness = KeyboardRgb.MapReportedHardwareBrightness((int)Math.Round(result2), legacyLevel);
		}
		else if (int.TryParse(text2, out result4))
		{
			KeyboardBrightness = KeyboardRgb.MapReportedHardwareBrightness(-1, result4);
		}
		string text4 = o["speed"]?.ToString();
		if (text4 != null && int.TryParse(text4, out var result5))
		{
			KeyboardSpeed = result5;
		}
		string text5 = o["direction"]?.ToString();
		if (text5 != null)
		{
			KeyboardDirection = text5;
		}
		string text6 = o["powerStatus"]?.ToString();
		if (text6 != null)
		{

			if (!(UsesBaolongda && (DgpuGeneration == DgpuGenerationKind.Gen30 || DgpuGeneration == DgpuGenerationKind.Gen40)))
			{
				bool gcuKeyboardOn = text6 == "On";
				TraceKeyboardPowerWrite(gcuKeyboardOn, "GCU payload 解析(powerStatus)");
				KeyboardPower = gcuKeyboardOn;
			}
		}
		string text7 = o["solution"]?.ToString();
		if (text7 != null)
		{
			KeyboardSolution = text7;
		}
		Interlocked.Increment(ref _keyboardStatusVersion);
		Logger.WriteLineIfChanged("kb-status", $"KB: solution={KeyboardSolution} effect={KeyboardEffect} light={KeyboardLight} brightness={KeyboardBrightness}% speed={KeyboardSpeed} direction={KeyboardDirection} power={KeyboardPower}");
	}

	private void OnBtLcStatus(JObject o)
	{
		LcStatusSeen = true;
		string text = o.GetValue("connected", StringComparison.OrdinalIgnoreCase)?.ToString();
		string text2 = o.GetValue("ConnectString", StringComparison.OrdinalIgnoreCase)?.ToString();
		if (text != null || text2 != null)
		{
			LcConnectionStateReported = true;
		}
		if (text != null)
		{
			LcReportedConnected = OptionalBool(o, "connected") ?? string.Equals(text, "Connected", StringComparison.OrdinalIgnoreCase);
			if (text2 == null)
			{
				LcConnectString = (LcReportedConnected ? "Connected" : "Disconnected");
				LcConnectStringReported = false;
			}
		}
		if (text2 != null)
		{
			LcConnectStringReported = true;
			LcConnectString = text2;
			if (text == null)
			{
				LcReportedConnected = string.Equals(text2, "Connected", StringComparison.OrdinalIgnoreCase);
			}
		}
		if (LcConnectionStateReported)
		{
			LcConnected = LcReportedConnected && (text2 == null || string.Equals(text2, "Connected", StringComparison.OrdinalIgnoreCase));
		}
		bool? flag = OptionalBool(o, "AutoConnect");
		if (flag.HasValue)
		{
			bool valueOrDefault = flag == true;
			LcAutoConnect = valueOrDefault;
		}
		flag = OptionalBool(o, "LC_action");
		if (flag.HasValue)
		{
			bool valueOrDefault2 = flag == true;
			LcActionSupported = valueOrDefault2;
			LcActionSupportReported = true;
		}
		flag = OptionalBool(o, "LC_CoolingAuto");
		if (flag.HasValue)
		{
			bool valueOrDefault3 = flag == true;
			LcCoolingAutoSupported = valueOrDefault3;
		}
		LcPumpDuty = OptionalInt(o, "PumpDuty", LcPumpDuty);
		LcFanDuty = OptionalInt(o, "FanDuty", LcFanDuty);
		flag = OptionalBool(o, "LC_MeterNormal");
		if (flag.HasValue)
		{
			bool flag2 = (LcMeterNormal = flag == true);
			if (!flag2 && LcGcuControllable && LcPumpDuty > 0)
			{
				Interlocked.Increment(ref _lcConsecutiveMeterFaults);
			}
			else
			{
				Interlocked.Exchange(ref _lcConsecutiveMeterFaults, 0);
			}
		}
		else if (!LcGcuControllable || LcPumpDuty <= 0)
		{
			Interlocked.Exchange(ref _lcConsecutiveMeterFaults, 0);
		}
		LcPumpControl = OptionalInt(o, "LC_PumpCtrl", LcPumpControl);
		LcFanControl = OptionalInt(o, "LC_FanCtrl", LcFanControl);
		string text3 = o.GetValue("DevFWVersion", StringComparison.OrdinalIgnoreCase)?.ToString();
		if (!string.IsNullOrWhiteSpace(text3))
		{
			LcFwVersion = text3;
		}
		LcLedRed = OptionalInt(o, "LCLED_R", LcLedRed);
		LcLedGreen = OptionalInt(o, "LCLED_G", LcLedGreen);
		LcLedBlue = OptionalInt(o, "LCLED_B", LcLedBlue);
		LcLedRedMinimum = OptionalInt(o, "LCLED_RMinimum", LcLedRedMinimum);
		LcLedRedMaximum = OptionalInt(o, "LCLED_RMaximum", LcLedRedMaximum);
		LcLedGreenMinimum = OptionalInt(o, "LCLED_GMinimum", LcLedGreenMinimum);
		LcLedGreenMaximum = OptionalInt(o, "LCLED_GMaximum", LcLedGreenMaximum);
		LcLedBlueMinimum = OptionalInt(o, "LCLED_BMinimum", LcLedBlueMinimum);
		LcLedBlueMaximum = OptionalInt(o, "LCLED_BMaximum", LcLedBlueMaximum);
		LcHeadLightMode = OptionalInt(o, "LCLED_Mode", LcHeadLightMode);
		LcFanLightMode = OptionalInt(o, "LCFanLED_Mode", LcFanLightMode);
		JToken value = o.GetValue("DeviceMacList", StringComparison.OrdinalIgnoreCase);
		if (value is JArray source)
		{
			_lcDeviceMacs = (from mac in source
				select mac?.ToString() into mac
				where !string.IsNullOrWhiteSpace(mac)
				select mac).Cast<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
		}
		else if (value != null && value.Type == JTokenType.String)
		{
			string text4 = value.ToString();
			if (text4 != null && text4.Length > 0)
			{
				string[] array = (text4.TrimStart().StartsWith("[", StringComparison.Ordinal) ? TryParseMacArray(text4) : text4.Split(new char[2] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
				if (array.Length != 0)
				{
					_lcDeviceMacs = array.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
				}
			}
		}
		string text5 = o.GetValue("DevMACString", StringComparison.OrdinalIgnoreCase)?.ToString();
		if (!string.IsNullOrWhiteSpace(text5))
		{
			LcCurrentMac = text5;
		}
		Interlocked.Increment(ref _lcStatusVersion);
		Interlocked.Exchange(ref _lcStatusReceivedAt, Environment.TickCount64);
		Logger.WriteLineIfChanged("lc-status", $"LC: reported={LcReportedConnected} controllable={LcGcuControllable} state={LcConnectString} pump={LcPumpDuty} fan={LcFanDuty} pumpCtrl={LcPumpControl} fanCtrl={LcFanControl} auto={LcCoolingAutoSupported} fw={LcFwVersion} macs={LcDeviceMacs.Count} curMac={LcCurrentMac}");
		RaiseIsolated(LcChanged, "LcChanged");
	}

	private void OnSystemBatteryProtection(JObject o)
	{
		int num = Int(o, "HealthProtectionStatus");
		if (num >= 0 && num != BatteryProtection)
		{
			BatteryProtection = num;
			BatteryProtectionChanged?.Invoke();
		}
	}

	private void OnFanTable(JObject o)
	{
		FanCurveSeen = true;
		CurveName = o["Name"]?.ToString() ?? CurveName;
		bool? flag = OptionalBool(o, "FanControlRespective");
		bool flag2 = flag.HasValue && (!FanRespectiveSeen || FanRespective != flag.Value);
		if (flag.HasValue)
		{
			FanRespective = flag.Value;
			FanRespectiveSeen = true;
		}
		(byte[] upT, byte[] duty) tuple = ParseCurve(o["CPU"] as JArray);
		byte[] item = tuple.upT;
		byte[] item2 = tuple.duty;
		(byte[] upT, byte[] duty) tuple2 = ParseCurve(o["GPU"] as JArray);
		byte[] item3 = tuple2.upT;
		byte[] item4 = tuple2.duty;
		int num = TableNameToMode(CurveName);
		if (num < 0)
		{
			num = OperatingMode switch
			{
				0 => 1,
				1 => 0,
				2 => 2,
				_ => 0,
			};
		}
		Logger.WriteLineIfChanged("fan-table", $"Fan/Table [{CurveName}] fallbackMode={num} cpuDuty={string.Join(",", item2.Take(8))} uninitialized={IsUninitializedCurve(item2)}");
		if (num >= 0 && IsUninitializedCurve(item2))
		{
			byte[] array = _defaultCpuDuty[num];
			if (array != null)
			{
				byte[] array2 = _defaultCpuUpT[num];
				if (array2 != null)
				{
					Array.Copy(array2, item, 16);
					Array.Copy(array, item2, 16);
					Logger.WriteLine("fallback CPU -> duty=" + string.Join(",", item2.Take(8)) + " upT=" + string.Join(",", item.Take(8)));
				}
			}
		}
		if (num >= 0 && IsUninitializedCurve(item4))
		{
			byte[] array3 = _defaultGpuDuty[num];
			if (array3 != null)
			{
				byte[] array4 = _defaultGpuUpT[num];
				if (array4 != null)
				{
					Array.Copy(array4, item3, 16);
					Array.Copy(array3, item4, 16);
					Logger.WriteLine("fallback GPU -> duty=" + string.Join(",", item4.Take(8)) + " upT=" + string.Join(",", item3.Take(8)));
				}
			}
		}
		// 表数据不可信（温度不单调/超范围/点数不足）⇒ 保留上一份可用曲线，避免界面出现乱码轴
		if (!CurveLooksSane(item, item2))
		{
			Logger.WriteLineIfChanged("fan-table-cpu-sane", "[fan] Fan/Table [" + CurveName + "] CPU 表不可信 ⇒ 保留上一份曲线");
			item = (byte[])CpuCurveUpT.Clone();
			item2 = (byte[])CpuCurveDuty.Clone();
		}
		if (!CurveLooksSane(item3, item4))
		{
			Logger.WriteLineIfChanged("fan-table-gpu-sane", "[fan] Fan/Table [" + CurveName + "] GPU 表不可信 ⇒ 保留上一份曲线");
			item3 = (byte[])GpuCurveUpT.Clone();
			item4 = (byte[])GpuCurveDuty.Clone();
		}
		CpuCurveUpT = item;
		CpuCurveDuty = item2;
		GpuCurveUpT = item3;
		GpuCurveDuty = item4;
		string text = CurveName + "|" + string.Join(",", CpuCurveDuty) + "|" + string.Join(",", GpuCurveDuty);
		if (text != _lastCurveHash)
		{
			_lastCurveHash = text;
			RaiseIsolated(CurveUpdated, "CurveUpdated");
		}
		if (flag2)
		{
			RaiseIsolated(CustomModeChanged, "CustomModeChanged");
		}
		Interlocked.Increment(ref _fanTableVersion);
		if (OperatingMode == 2 && TurboFanCurveIsPathological)
		{
			_ = RepairPathologicalTurboFanCurveAsync();
		}
	}

	private void OnGpuDeviceStatus(JObject o)
	{
		GpuDeviceStatusSeen = true;
		if (o["currentHZList"] is JArray source)
		{
			_hzList = (from value in (from h in source
					select int.TryParse(h?.ToString(), out var result) ? result : 0 into value
					where value > 0
					select value).Distinct()
				orderby value descending
				select value).ToArray();
		}
		CurrentHz = Int(o, "currentHZ");
		GpuSaveMode = Int(o, "currentSaveingMode");
		bool? flag = OptionalBool(o, "DC_HZ");
		if (flag.HasValue)
		{
			DcHz = flag.Value;
			DcHzSeen = true;
		}
		Logger.WriteLine($"GPUDevice/Status parsed: hasHZList={o["currentHZList"] != null} hzList=[{string.Join(",", _hzList)}] currentHz={CurrentHz} gpuSaveMode={GpuSaveMode} dcHzSeen={DcHzSeen} dcHz={(DcHzSeen ? DcHz.ToString() : "?")}");
		RefreshRefreshRateFromActiveDisplay();
	}

	// 根因：currentHZList / currentHZ 是「GCU 报什么就是什么」的单一列表，不区分"当前活动显示器"：
	// 接外接屏时 GCU 上报的可能是外接屏的档位 ⇒ 切回内屏后列表里没有内屏那一档、当前值也对不上。

	//    `InternalScreenConfidence.Embedded`（输出技术明确是 INTERNAL / DISPLAYPORT_EMBEDDED＝eDP）的那块屏；
	//    只靠型号名匹配（UniqueName）、认不出（None）、或"退化为 primary"时**一律不校正** ——
	//    否则会把外接屏/虚拟屏（极光X 外接屏是 300Hz）的档位塞进内屏这一行、并用它的刷新率当"当前值"（那是回归）。
	// 内屏读不到或 GCU 从未上报过状态时同样一律不动 —— 保持

	internal bool RefreshRefreshRateFromActiveDisplay()
	{
		if (!GpuDeviceStatusSeen)
		{
			return false;
		}
		lock (_hzCorrectionLock)
		{
			try
			{
				string? laptopScreen = MROToolkit.Display.ScreenNative.FindLaptopScreen(out MROToolkit.Display.ScreenNative.InternalScreenConfidence screenConfidence, out string screenTechnology);
				if (screenConfidence != MROToolkit.Display.ScreenNative.InternalScreenConfidence.Embedded)
				{
					LogHzScreenIdentify(laptopScreen, screenConfidence, screenTechnology, null, -1);
					return false;
				}
				int realHz = MROToolkit.Display.ScreenNative.GetRefreshRate(laptopScreen);
				if (realHz <= 0)
				{
					LogHzScreenIdentify(laptopScreen, screenConfidence, screenTechnology, null, -1);
					return false;
				}
				IReadOnlyList<int> measured = MROToolkit.Display.ScreenNative.GetAvailableRefreshRates(laptopScreen);
				int maxHz = 0;
				foreach (int hz in measured)
				{
					if (hz > maxHz)
					{
						maxHz = hz;
					}
				}
				LogHzScreenIdentify(laptopScreen, screenConfidence, screenTechnology, measured, realHz);
				int gcuHz = CurrentHz;
				string gcuList = string.Join(",", _hzList);
				List<int> list = new List<int>();
				foreach (int hz in _hzList)
				{
					if (maxHz <= 0 || hz <= maxHz)
					{
						AddNearHz(list, hz);
					}
				}
				foreach (int hz in measured)
				{
					AddNearHz(list, hz);
				}
				AddNearHz(list, realHz);
				list.Sort((int a, int b) => b.CompareTo(a));
				int current = ((CurrentHz > 0 && list.Any((int hz) => Math.Abs(hz - CurrentHz) <= 2)) ? CurrentHz : list.First((int hz) => Math.Abs(hz - realHz) <= 2));
				bool changed = current != CurrentHz || !list.SequenceEqual(_hzList);
				_hzList = list.ToArray();
				CurrentHz = current;
				if (changed)
				{
					Logger.WriteLine($"Hz corrected for active display {laptopScreen}: gcu=[{gcuList}] gcuHz={gcuHz} measured=[{string.Join(",", measured)}] max={maxHz} real={realHz} -> hzList=[{string.Join(",", _hzList)}] currentHz={CurrentHz}");
				}
				return changed;
			}
			catch (Exception ex)
			{
				Logger.WriteLine("Hz correction failed: " + ex.Message);
				return false;
			}
		}
	}

	// 把 hz 并入档位列表：已有 ±2Hz 内的档位视为同一档（规避 59.94 取整出现 59 与 60 两个按钮）。
	private static void AddNearHz(List<int> list, int hz)
	{
		if (hz <= 0)
		{
			return;
		}
		foreach (int item in list)
		{
			if (Math.Abs(item - hz) <= 2)
			{
				return;
			}
		}
		list.Add(hz);
	}

	// confidence=Embedded（eDP/INTERNAL）才会校正；None/UniqueName 一律不校正并把原因写清楚。
	private void LogHzScreenIdentify(string? screen, MROToolkit.Display.ScreenNative.InternalScreenConfidence confidence, string technology, IReadOnlyList<int>? measured, int realHz)
	{
		string text = (screen ?? "(null)") + "|" + confidence + "|" + technology + "|" + ((measured == null) ? "-" : string.Join(",", measured)) + "|" + realHz;
		if (text == _hzScreenDiagKey)
		{
			return;
		}
		_hzScreenDiagKey = text;
		Logger.WriteLine($"Hz screen identify: device={screen ?? "(null)"} tech={technology} confidence={confidence} measured=[{((measured == null) ? "-" : string.Join(",", measured))}] real={realHz} (仅 Embedded 才参与校正)");
	}

	private void OnSettingsDeviceSwitchItemStatus(JObject o)
	{
		DeviceSwitchStatusSeen = true;
		int num = Int(o, "ScreenBrightness");
		if (num >= 0)
		{
			ScreenBrightness = num;
			ScreenBrightnessSeen = true;
		}
		bool? flag = OptionalBool(o, "TochpadEnable");
		if (flag.HasValue)
		{
			bool valueOrDefault = flag == true;
			QuickSwitches["touchpad"] = valueOrDefault;
			TouchpadSeen = true;
		}
		flag = OptionalBool(o, "WIFIEnable");
		if (flag.HasValue)
		{
			bool valueOrDefault2 = flag == true;
			QuickSwitches["wifi"] = valueOrDefault2;
			WifiSeen = true;
		}
		flag = OptionalBool(o, "BTEnable");
		if (flag.HasValue)
		{
			bool valueOrDefault3 = flag == true;
			QuickSwitches["bt"] = valueOrDefault3;
			BluetoothSeen = true;
		}
		flag = OptionalBool(o, "WebCamEnable");
		if (flag.HasValue)
		{
			bool valueOrDefault4 = flag == true;
			QuickSwitches["webcam"] = valueOrDefault4;
			WebcamSeen = true;
		}
	}

	private void OnSettingStatus(JObject o)
	{
		SettingStatusSeen = true;
		bool? lcdOverdriveSupport = FirstOptionalBool(o, "LCDOverdriveSupport", "LcdOverdriveSupport");
		if (lcdOverdriveSupport.HasValue)
		{
			LcdOverdriveSupport = lcdOverdriveSupport;
		}
		bool? localDimmingSupport = FirstOptionalBool(o, "LocalDimmingSupport");
		if (localDimmingSupport.HasValue)
		{
			LocalDimmingSupport = localDimmingSupport;
		}
		string text = o["LocalDimmingSwitch"]?.ToString();
		if (text != null)
		{
			LocalDimming = text == "LOCALDIMMING_ON";
			if (LocalDimmingSupport != false)
			{
				LocalDimmingSeen = true;
			}
		}
		string text2 = o["LCDOverdriveSwitch"]?.ToString();
		if (text2 != null)
		{
			LcdOverdrive = text2 == "LCDOverdrive_ON";
			if (LcdOverdriveSupport != false)
			{
				LcdOverdriveSeen = true;
			}
		}
		JToken token = FirstField(o, "ColorCalibrationSwitch", "ColorCalibrationSwitch_Status", "ColorCalibrationStatus");
		bool? flag = null;
		bool flag2 = false;
		try
		{
			flag = MechrevoService.ResolveColorCalibrationSwitch(MechrevoService.TryReadColorCalibrationOn(), ParseColorCalibrationSwitch(token));
			if (flag.HasValue)
			{
				ColorCalibrationSwitch = flag.Value;
				ColorCalibrationSwitchSeen = true;
				ColorCalibrationSeen = true;
				flag2 = true;
			}
			else if (!ColorCalibrationSwitchSeen)
			{
				ColorCalibrationSwitch = MechrevoService.IsColorCalibrationOn();
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLineThrottled("cc-registry", "ColorCalibration registry read failed: " + ex.Message);
		}
		int num = ParseColorCalibrationMode(FirstField(o, "CurrentColorCalibration", "ColorCalibrationMode", "ColorCalibration"));
		if (num >= 1 && num <= 4)
		{
			ColorCalibrationMode = num;
			ColorCalibrationModeSeen = true;
			ColorCalibrationSeen = true;
			flag2 = true;
		}
		string text3 = o["ColorCalibrationResultCode"]?.ToString();
		if (text3 != null && int.TryParse(text3, out var result))
		{
			ColorCalibrationResult = result;
			ColorCalibrationSeen = true;
			flag2 = true;
		}
		if (flag2)
		{
			Interlocked.Increment(ref _colorCalibrationStatusVersion);
		}
		int? num2 = null;
		string text4 = o["CloseTimer"]?.ToString();
		if (text4 != null && int.TryParse(text4, out var result2) && result2 != CloseTimerMinutes)
		{
			CloseTimerMinutes = result2;
			Logger.WriteLine($"CloseTimer -> {result2} 秒");
			num2 = result2;
		}
		string text5 = o["UsbCharger"]?.ToString();
		if (text5 != null)
		{
			UsbCharger = !text5.Contains("OFF", StringComparison.OrdinalIgnoreCase);
			UsbChargerSeen = true;
		}
		string text6 = o["OSD"]?.ToString();
		if (text6 != null)
		{
			QuickSwitches["osd"] = text6.Contains("OFF", StringComparison.OrdinalIgnoreCase);
			OsdSeen = true;
		}
		string text7 = o["WinKey"]?.ToString();
		if (text7 != null)
		{
			QuickSwitches["winkey"] = !text7.Contains("UNLOCK", StringComparison.OrdinalIgnoreCase);
			WinKeySeen = true;
		}
		string text8 = o["FnKey"]?.ToString();
		if (text8 != null)
		{
			QuickSwitches["fnkey"] = !text8.Contains("UNLOCK", StringComparison.OrdinalIgnoreCase);
			FnKeySeen = true;
		}
		string text9 = o["NumPad"]?.ToString();
		if (text9 != null)
		{
			QuickSwitches["numpad"] = !text9.Contains("UNLOCK", StringComparison.OrdinalIgnoreCase);
			NumpadSeen = true;
		}
		string text10 = o["BatteryLogo_Status"]?.ToString();
		if (!string.IsNullOrWhiteSpace(text10))
		{
			QuickSwitches["batterylogo"] = !text10.Contains("OFF", StringComparison.OrdinalIgnoreCase);
			BatteryLogoSeen = true;
		}
		string text11 = o["TouchpadToggle"]?.ToString();
		if (text11 != null)
		{
			QuickSwitches["touchpadtoggle"] = !text11.Contains("OFF", StringComparison.OrdinalIgnoreCase);
			TouchpadToggleSeen = true;
		}
		string text12 = o["SingleColorKBBL"]?.ToString();
		if (text12 != null)
		{
			QuickSwitches["singlecolorkb"] = !text12.Contains("OFF", StringComparison.OrdinalIgnoreCase);
			SingleColorKbSeen = true;
		}
		string text13 = o["UniSwitch"]?.ToString();
		string text14 = o["OmniSwitch"]?.ToString();
		if (text13 != null)
		{
			QuickSwitches["uni"] = !text13.Contains("OFF", StringComparison.OrdinalIgnoreCase);
			UniOmniSeen = true;
		}
		if (text14 != null)
		{
			QuickSwitches["omni"] = !text14.Contains("OFF", StringComparison.OrdinalIgnoreCase);
			UniOmniSeen = true;
		}
		string text15 = o["PowerLightSwitch"]?.ToString();
		if (text15 != null)
		{
			QuickSwitches["powerlight"] = !text15.Contains("OFF", StringComparison.OrdinalIgnoreCase);
			PowerLightSeen = true;
		}
		if (HasField(o, "PowerLightBrightness"))
		{
			int num3 = Int(o, "PowerLightBrightness");
			if (num3 >= 0)
			{
				PowerLightBrightness = Math.Clamp(num3, 0, 100);
			}
		}
		string text16 = o["HighPerformancePowerModeSwitch"]?.ToString();
		if (text16 != null)
		{
			// （解耦 GCU）： 状态一律以 LM 自己的开关为准（AppConfig bd_power_overlay）
			bool hiOn = MROToolkit.Mode.PerfModeService.Instance?.WindowsPowerOverlayEnabled ?? true;
			QuickSwitches["highperf"] = hiOn;
			HighPerformanceSeen = true;
			HighPerformanceSeen = true;
		}
		string text17 = o["AcRecoverySwitch_Status"]?.ToString();
		if (text17 != null)
		{
			QuickSwitches["acrecovery"] = !text17.Contains("OFF", StringComparison.OrdinalIgnoreCase);
			AcRecoverySeen = true;
		}
		string text18 = o["DeepSleepSwitch"]?.ToString();
		if (text18 != null)
		{
			QuickSwitches["deepsleep"] = !text18.Contains("OFF", StringComparison.OrdinalIgnoreCase);
			DeepSleepSeen = true;
		}
		string text19 = o["CopilotKey"]?.ToString();
		if (text19 != null)
		{
			QuickSwitches["copilot"] = !text19.Contains("UNLOCK", StringComparison.OrdinalIgnoreCase);
			CopilotSeen = true;
		}
		string text20 = o["DeepSleepTime"]?.ToString();
		if (text20 != null && int.TryParse(text20, out var result3))
		{
			DeepSleepTime = result3;
		}
		string text21 = o["DisplayMode"]?.ToString();
		if (!string.IsNullOrWhiteSpace(text21))
		{
			DisplayColorMode = text21;
		}
		string text22 = o["DisplayFeatureStatus"]?.ToString();
		if (!string.IsNullOrWhiteSpace(text22))
		{
			DisplayFeatureOn = !text22.Contains("OFF", StringComparison.OrdinalIgnoreCase);
		}
		string text23 = o["DGpu"]?.ToString();
		if (!string.IsNullOrWhiteSpace(text23))
		{
			NvControlPanelPreference = text23;
		}
		string[] displayColorParameterFields = DisplayColorParameterFields;
		foreach (string key in displayColorParameterFields)
		{
			int num4 = OptionalInt(o, key, int.MinValue);
			if (num4 != int.MinValue)
			{
				_displayColorParameters[key] = num4;
			}
		}
		if (DisplayColorMode.Length > 0 || DisplayFeatureOn.HasValue || NvControlPanelPreference.Length > 0 || _displayColorParameters.Count > 0)
		{
			Logger.WriteLineIfChanged("display-color", $"Display: mode={((DisplayColorMode.Length > 0) ? DisplayColorMode : "-")} feature={((!DisplayFeatureOn.HasValue) ? "-" : (DisplayFeatureOn.Value ? "On" : "Off"))} nvPanel={((NvControlPanelPreference.Length > 0) ? NvControlPanelPreference : "-")} params={{{string.Join(",", _displayColorParameters.Select((KeyValuePair<string, int> p) => p.Key + "=" + p.Value))}}}");
		}
		string text24 = FirstField(o, "DiscreteGpuDirectConnectionSwitch_Status", "DGpuDirectConnectionSwitch_Status", "DGPU_DIRECT_STATUS")?.ToString();
		string text25 = FirstField(o, "IGpuOnlyConnectionSwitch_Status", "IGPUOnlyConnectionSwitch_Status", "IGPU_ONLY_STATUS")?.ToString();
		bool flag3 = !string.IsNullOrWhiteSpace(text24) || !string.IsNullOrWhiteSpace(text25);

		// "GCU 明确说不支持独显直连 -> 隐藏显卡行"时写一行可读日志（见 CanOfferGpuModeSwitch）。
		// 解析规则完全没变：仍是 FirstOptionalBool（= 逐个键做 ParseFlexibleBool，认不出就换下一个键）。
		string? gcuDgpuDirectSupportRaw = FirstField(o, "DiscreteGpuDirectConnectionSwitch_Support", "DGpuDirectConnectionSwitch_Support", "DGPU_DIRECT_SUPPORT")?.ToString()?.Trim();
		bool? gcuDgpuDirectSupportParsed = FirstOptionalBool(o, "DiscreteGpuDirectConnectionSwitch_Support", "DGpuDirectConnectionSwitch_Support", "DGPU_DIRECT_SUPPORT");
		DgpuDirectStatusSupport = gcuDgpuDirectSupportParsed ?? DgpuDirectStatusSupport;
		if (gcuDgpuDirectSupportParsed.HasValue && ParseFlexibleBool(gcuDgpuDirectSupportRaw) == gcuDgpuDirectSupportParsed)
		{
			GcuDgpuDirectSupportRaw = gcuDgpuDirectSupportRaw;
		}
		IgpuOnlyStatusSupport = FirstOptionalBool(o, "IGpuOnlyConnectionSwitch_Support", "IGPUOnlyConnectionSwitch_Support", "IGPU_ONLY_SUPPORT") ?? IgpuOnlyStatusSupport;
		if (IsRecognizedDgpuDirectStatus(text24))
		{
			bool? dgpuDirectStatusSupport = DgpuDirectStatusSupport;
			bool valueOrDefault = dgpuDirectStatusSupport == true;
			if (!dgpuDirectStatusSupport.HasValue)
			{
				valueOrDefault = true;
				bool? dgpuDirectStatusSupport2 = valueOrDefault;
				DgpuDirectStatusSupport = dgpuDirectStatusSupport2;
			}
		}
		if (IsRecognizedIgpuOnlyStatus(text25))
		{
			bool? dgpuDirectStatusSupport = IgpuOnlyStatusSupport;
			bool valueOrDefault = dgpuDirectStatusSupport == true;
			if (!dgpuDirectStatusSupport.HasValue)
			{
				valueOrDefault = true;
				bool? dgpuDirectStatusSupport2 = valueOrDefault;
				IgpuOnlyStatusSupport = dgpuDirectStatusSupport2;
			}
		}
		string text26 = o.GetValue("CheckDGpuStatusforIGpuOnlyOnSuccess", StringComparison.OrdinalIgnoreCase)?.ToString();
		bool flag4 = !string.IsNullOrWhiteSpace(text26);
		if (flag4)
		{
			GpuSwitchResult = (text26.Contains('1') ? 1 : (text26.Contains('2') ? 2 : 0));
			GpuSwitchResultReported = true;
		}
		else
		{
			string text27 = o.GetValue("CheckDGpuStatusforIGpuOnlySwitch", StringComparison.OrdinalIgnoreCase)?.ToString();
			if (!string.IsNullOrWhiteSpace(text27) && int.TryParse(text27.Trim(), out var result4))
			{
				GpuSwitchResult = ((result4 == 85) ? 2 : ((result4 == 170) ? 1 : 0));
				GpuSwitchResultReported = true;
			}
		}
		int igpuOnlySave = ResolveIgpuOnlySaveMode(text25);
		if (igpuOnlySave >= 0)
		{
			IgpuOnlySaveMode = igpuOnlySave;
		}

		int num5 = ResolveGpuModeStatus(GpuMode, text24);
		// GCU 在部分 AMD/Gen50 机型（如 YILONG）不回报 DiscreteGpuDirectConnectionSwitch_Status；
		// 此时从 UEFI NVRAM OemDisplayMode 补读当前模式，避免显卡模式按钮没有高亮。
		if (num5 < 0 && TryReadUefiGpuMode(out int uefiMode))
		{
			num5 = uefiMode;
		}
		string text28 = FirstField(o, "IGpuCannotBeSwitchNowVisibility")?.ToString();
		if (!string.IsNullOrWhiteSpace(text28))
		{
			IgpuSwitchBlocked = num5 != 2 && !text28.Contains("false", StringComparison.OrdinalIgnoreCase);
		}
		bool flag5 = num5 != GpuMode;
		if (flag5)
		{
			GpuMode = num5;
		}
		if (flag4)
		{
			Interlocked.Increment(ref _gpuSwitchResultVersion);
		}
		if (flag3)
		{
			Interlocked.Increment(ref _gpuModeStatusVersion);
		}
		Interlocked.Increment(ref _settingStatusVersion);
		if (flag5)
		{
			Logger.WriteLine($"GpuMode -> {num5} (dgpu={text24 ?? "-"}, igpu={text25 ?? "-"})");
		}
		if (num2.HasValue)
		{
			RaiseIsolated(argument: num2.GetValueOrDefault(), handlers: CloseTimerChanged, eventName: "CloseTimerChanged");
		}
		if (flag5)
		{
			RaiseIsolated(GpuModeChanged, "GpuModeChanged");
		}
	}

	private void OnFanStatus(JObject o)
	{
		int num = Int(o, "OperatingMode");
		int num2 = OptionalInt(o, "CustomProfileIndex", -1);
		PendingModeSwitch pendingModeSwitch = Volatile.Read(in _pendingModeSwitch);
		if ((object)pendingModeSwitch != null && Environment.TickCount64 <= pendingModeSwitch.ExpiresAtTick)
		{
			bool conflicting = false;
			if (num >= 0 && num != pendingModeSwitch.ExpectedOperatingMode)
			{
				conflicting = true;
			}
			else if (pendingModeSwitch.ExpectedCustomProfile.HasValue)
			{
				int expectedProfile = pendingModeSwitch.ExpectedCustomProfile.GetValueOrDefault();
				if (num2 >= 0 && (num == 3 || num < 0) && num2 != expectedProfile)
				{
					conflicting = true;
				}
			}
			if (conflicting)
			{
				Logger.WriteLineThrottled("stale-op-mode", $"Ignored stale mode/profile {num}/{num2}; pending={pendingModeSwitch.ExpectedOperatingMode}/{pendingModeSwitch.ExpectedCustomProfile}", 500);
				return;
			}
		}
		FanStatusSeen = true;
		if (num == (int)ConsoleOperatingMode.Turbo || (num < 0 && OperatingMode == (int)ConsoleOperatingMode.Turbo))
		{
			int silent = OptionalInt(o, "Silent", -1);
			int extreme = OptionalInt(o, "Extreme", -1);
			if (silent is 0 or 1 && extreme == 1 - silent)
				Volatile.Write(ref _turboSubModeReport, new TurboSubModeReport(silent == 1, Volatile.Read(ref _connectEpoch)));
		}
		IsAC = OptionalBool(o, "IsAC") ?? IsAC;
		bool? flag = OptionalBool(o, "FanBoostEnable");
		if (flag.HasValue)
		{
			FanBoost = flag.Value;
			FanBoostSeen = true;
		}
		int? num2Handled = null;
		if (num != OperatingMode && num >= 0)
		{
			(bool Active, int ExpectedOperatingMode) modeSwitchPendingState = GetModeSwitchPendingState();
			bool item = modeSwitchPendingState.Active;
			int item2 = modeSwitchPendingState.ExpectedOperatingMode;
			bool flag2 = item && item2 == num;
			if (item && item2 >= 0 && num != item2)
			{
				Logger.WriteLineThrottled("stale-op-mode", $"Ignored stale opMode {num}; pending={item2}", 500);
			}
			else
			{
				Logger.WriteLine($"opMode {OperatingMode}->{num} pending={item} expected={flag2}");
				OperatingMode = num;
				if (!item | flag2)
				{
					num2Handled = num;
				}
			}
		}
		int num3 = Int(o, "CPU_PL1");
		int num4 = Int(o, "CPU_PL2");
		bool? amdPlatformFlag = FirstOptionalBool(o, "IsAMDPlatform", "IsAmdPlatform");
		if (amdPlatformFlag.HasValue)
		{
			AmdPlatformReported = amdPlatformFlag.Value;
		}
		bool? amdPlatformReported2 = AmdPlatformReported;
		bool usesAmdByFields;
		if (!amdPlatformReported2.HasValue)
		{
			usesAmdByFields = Capabilities.AmdPlatform || HasUsablePowerValue(o, "CPU_AmdSPL") || HasUsablePowerValue(o, "CPU_AmdSPPT") || HasUsablePowerValue(o, "CPU_AmdFPPT");
		}
		else
		{
			usesAmdByFields = amdPlatformReported2 == true;
		}
		if (usesAmdByFields)
		{
			AmdPowerStatusSeen = true;
		}
		CpuAmdSpl = OptionalUsablePowerValue(o, "CPU_AmdSPL", CpuAmdSpl);
		CpuAmdSppt = OptionalUsablePowerValue(o, "CPU_AmdSPPT", CpuAmdSppt);
		CpuAmdFppt = OptionalUsablePowerValue(o, "CPU_AmdFPPT", CpuAmdFppt);
		Pl1 = ((UsesAmdPowerFields && CpuAmdSpl > 0) ? CpuAmdSpl : num3);
		Pl2 = ((UsesAmdPowerFields && CpuAmdSppt > 0) ? CpuAmdSppt : num4);

		try
		{
			if ((UsesWjGcuPayload || WujieSmuApu) && num3 > 0 && num4 > 0
				&& (num3 != _gcuReportedPl1 || num4 != _gcuReportedPl2))
			{
				Logger.WriteError("[gcu] 上报功耗变化：CPU_PL1 " + (_gcuReportedPl1 > 0 ? _gcuReportedPl1 + "W" : "(首见)")
					+ " → " + num3 + "W · CPU_PL2 " + (_gcuReportedPl2 > 0 ? _gcuReportedPl2 + "W" : "(首见)")
					+ " → " + num4 + "W（OP=" + num + " · 本项来自 GCU 上报，不是 LM 下发）");
				_gcuReportedPl1 = num3;
				_gcuReportedPl2 = num4;
			}
		}
		catch (Exception exGcuPl)
		{
			Logger.WriteLine("[gcu] 上报功耗日志失败（已吞掉）：" + exGcuPl.Message);
		}
		TccOffset = Int(o, "CPU_TccOffset");
		if (HasField(o, "CPU_TccOffset") || HasField(o, "CPU_TccOffsetMinimum") || HasField(o, "CPU_TccOffsetMaximum") || HasField(o, "CPU_TccOffsetSwitch") || HasField(o, "CPU_AmdTccTarget"))
		{
			TccStatusSeen = true;
		}
		Pl1Minimum = OptionalInt(o, Pl1Minimum, "CPU_AmdSPLMinimum", "CPU_AmdSPLMin", "CPU_AmdSPL_Minimum", "CPU_AmdSPL_Min", "CPU_PL1Minimum");
		Pl1Maximum = OptionalInt(o, Pl1Maximum, "CPU_AmdSPLMaximum", "CPU_AmdSPLMax", "CPU_AmdSPL_Maximum", "CPU_AmdSPL_Max", "CPU_PL1Maximum");
		Pl2Minimum = OptionalInt(o, Pl2Minimum, "CPU_AmdSPPTMinimum", "CPU_AmdSPPTMin", "CPU_AmdSPPT_Minimum", "CPU_AmdSPPT_Min", "CPU_PL2Minimum");
		Pl2Maximum = OptionalInt(o, Pl2Maximum, "CPU_AmdSPPTMaximum", "CPU_AmdSPPTMax", "CPU_AmdSPPT_Maximum", "CPU_AmdSPPT_Max", "CPU_PL2Maximum");

		// 部分 Intel + GCU 机型只在 Status 里给当前 PL 值，不给上下限（ItemSupport 仍声明 CPU 性能菜单支持）
		// ⇒ 用当前值兜出可调范围，避免自定义页 PL1/PL2 行被当成不可用而隐藏/禁灰。
		if (IsGcuConnected && !UsesAmdPowerFields && Capabilities.CpuPerformanceTuning)
		{
			if (Pl1 > 0 && !(Pl1Minimum >= 0 && Pl1Maximum > Pl1Minimum))
			{
				Pl1Minimum = 5;
				Pl1Maximum = Math.Max(200, Pl1);
				Logger.WriteLine("[caps] Intel GCU 未上报 PL1 范围 ⇒ 按当前值回退 5.." + Pl1Maximum + "W（当前=" + Pl1 + "）");
			}
			if (Pl2 > 0 && !(Pl2Minimum >= 0 && Pl2Maximum > Pl2Minimum))
			{
				Pl2Minimum = 5;
				Pl2Maximum = Math.Max(200, Pl2);
				Logger.WriteLine("[caps] Intel GCU 未上报 PL2 范围 ⇒ 按当前值回退 5.." + Pl2Maximum + "W（当前=" + Pl2 + "）");
			}
			if (Pl4 > 0 && !(Pl4Minimum >= 0 && Pl4Maximum > Pl4Minimum))
			{
				Pl4Minimum = 5;
				Pl4Maximum = Math.Max(250, Pl4);
				Logger.WriteLine("[caps] Intel GCU 未上报 PL4 范围 ⇒ 按当前值回退 5.." + Pl4Maximum + "W（当前=" + Pl4 + "）");
			}
		}

		TccRawMinimum = OptionalInt(o, "CPU_TccOffsetMinimum", TccRawMinimum);
		TccRawMaximum = OptionalInt(o, "CPU_TccOffsetMaximum", TccRawMaximum);
		GpuTgpMinimum = OptionalInt(o, "GPU_ConfigurableTGPMinimum", GpuTgpMinimum);
		GpuTgpMaximum = OptionalInt(o, "GPU_ConfigurableTGPMaximum", GpuTgpMaximum);
		GpuDbMinimum = OptionalInt(o, "GPU_DynamicBoostMinimum", GpuDbMinimum);
		GpuDbMaximum = OptionalInt(o, "GPU_DynamicBoostMaximum", GpuDbMaximum);
		UpdateGpuOffsetRanges(o);
		TableName = o["FAN_TableName"]?.ToString() ?? TableName;
		JToken jToken2 = o["ProfileName"];
		if (jToken2 != null && jToken2.Type == JTokenType.String)
		{
			ProfileName = jToken2.ToString();
		}
		string text = o["CustomProfileIndex"]?.ToString();
		if (text != null && int.TryParse(text, out var result))
		{
			CustomProfileIndex = result;
		}
		int num5 = OptionalUsablePowerValue(o, "GPU_ConfigurableTGPTarget", -1);
		if (num5 > 0)
		{
			GpuTgp = num5;
		}
		string text2 = o["GPU_DynamicBoostSwitch"]?.ToString();
		if (text2 != null)
		{
			GpuDbSwitch = text2 == "1";
		}
		int num6 = OptionalUsablePowerValue(o, "GPU_DynamicBoost", -1);
		if (num6 > 0)
		{
			GpuDb = num6;
		}
		string text3 = o["CPU_TccOffsetSwitch"]?.ToString();
		if (text3 != null)
		{
			TccSwitch = text3 == "1" || string.Equals(text3, "true", StringComparison.OrdinalIgnoreCase);
		}
		string text4 = o["TjMax"]?.ToString();
		if (text4 != null && int.TryParse(text4, out var result2) && result2 > 0)
		{
			TjMax = result2;
		}
			// GCU 未上报 TjMax 时，Intel 直接读 MSR 0x1A2（TjMax 逐 CPU 不同，不能写死 100/105）
			if (TjMax <= 0 && CpuVendor.IsIntel)
			{
				int msrTjMax = PawnIO.IntelMsrTjMax.TryRead();
				if (msrTjMax > 0)
				{
					TjMax = msrTjMax;
					Logger.WriteLine("[gcu] TjMax 取 MSR 0x1A2 = " + msrTjMax + "℃");
				}
			}
		// WJ 载荷（Lunar Lake 无界）：Intel 控制字段探测日志（只读，每个不同组合只记一次）
		if (UsesWjGcuPayload || WujieSmuApu)
		{
			try
			{
				string wjxyFields = "variant=" + (GcuIdentity.Variant.Length > 0 ? GcuIdentity.Variant : "(空)")
					+ " · cpu=" + (CpuVendor.IsIntel ? "Intel" : (CpuVendor.IsAmd ? "AMD" : "未知"))
					+ " · CPU_PL1=" + (HasField(o, "CPU_PL1") ? o["CPU_PL1"]?.ToString() : "无")
					+ " · CPU_PL2=" + (HasField(o, "CPU_PL2") ? o["CPU_PL2"]?.ToString() : "无")
					+ " · CPU_TccOffset=" + (HasField(o, "CPU_TccOffset") ? o["CPU_TccOffset"]?.ToString() : "无")
					+ " · CPU_TccOffsetSwitch=" + (HasField(o, "CPU_TccOffsetSwitch") ? o["CPU_TccOffsetSwitch"]?.ToString() : "无")
					+ " · CPU_TccOffsetMaximum=" + (HasField(o, "CPU_TccOffsetMaximum") ? o["CPU_TccOffsetMaximum"]?.ToString() : "无")
					+ " · TjMax=" + (HasField(o, "TjMax") ? o["TjMax"]?.ToString() : "无")
					+ " · CPU_AmdSPL=" + (HasField(o, "CPU_AmdSPL") ? o["CPU_AmdSPL"]?.ToString() : "无")
					+ " · IsAMDPlatform=" + (HasField(o, "IsAMDPlatform") ? o["IsAMDPlatform"]?.ToString() : "无")
					+ " ⇒ 计算值 Pl1=" + Pl1 + " Pl2=" + Pl2 + " TjMax(本地)=" + TjMax
					+ " TccRaw=" + TccRawMinimum + ".." + TccRawMaximum;
				if (Logger.TryMarkChanged("wjxy-intel-fields", wjxyFields))
				{
					Logger.WriteError("[gcu] WJ/LNL Intel 控制字段：" + wjxyFields);
				}
			}
			catch (Exception exWjxy)
			{
				Logger.WriteLine("[gcu] WJ Intel 字段日志失败（已吞掉）：" + exWjxy.Message);
			}
		}

		int num7 = OptionalInt(o, "CPU_AmdTccTarget", -1);
		if (IsAmdPlatformForLimits)
		{
			TccMinimum = 85;
			TccMaximum = ((TccRawMaximum > 0) ? TccRawMaximum : 95);
			if (TccMinimum >= TccMaximum)
			{
				TccMinimum = Math.Max(0, TccMaximum - 10);
			}
			goto IL_066f;
		}
		int num8 = ((TjMax > 0) ? TjMax : 100);
		int num9;
		if (TccRawMinimum == 0)
		{
			num9 = ((TccRawMaximum == 0) ? 1 : 0);
			if (num9 != 0)
			{
				goto IL_060a;
			}
		}
		else
		{
			num9 = 0;
		}
		if (TccRawMaximum < 0)
		{
			goto IL_060a;
		}
		int num10 = num8 - TccRawMaximum;
		goto IL_0617;
		IL_066f:
		int num11;
		if (IsAmdPlatformForLimits && num7 >= 0)
		{
			num11 = num7;
		}
		else
		{
			num11 = ((TccOffset >= 0) ? TccTargetFromRaw(TccOffset) : (-1));
		}
		TccTarget = ((num11 >= 0) ? Math.Clamp(num11, TccMinimum, TccMaximum) : (-1));
		string text5 = o["CPU_PL4_Double_Flag"]?.ToString();
		if (text5 != null)
		{
			Pl4Double = text5 == "1";
		}
		_pl4Raw = OptionalUsablePowerValue(o, "CPU_PL4", _pl4Raw);
		_pl4RawMinimum = FirstUsablePowerValue(o, _pl4RawMinimum, "CPU_PL4Minimum", "CPU_PL4Min", "CPU_PL4_Minimum", "CPU_PL4_Min");
		_pl4RawMaximum = FirstUsablePowerValue(o, _pl4RawMaximum, "CPU_PL4Maximum", "CPU_PL4Max", "CPU_PL4_Maximum", "CPU_PL4_Max");
		int num12 = Pl4ReadScale();
		int num13 = ((_pl4Raw >= 0) ? (_pl4Raw * num12) : (-1));
		Pl4 = ((UsesAmdPowerFields && CpuAmdFppt > 0) ? CpuAmdFppt : num13);
		Pl4Minimum = ((_pl4RawMinimum >= 0) ? (_pl4RawMinimum * num12) : (-1));
		Pl4Maximum = ((_pl4RawMaximum >= 0) ? (_pl4RawMaximum * num12) : (-1));
		bool? flag3 = FirstOptionalBool(o, "FAN_FanSwitchSpeedEnabled", "FanSwitchSpeedEnabled");
		if (flag3.HasValue)
		{
			FanSwitchSpeedEnabled = flag3.Value;
			FanSwitchSpeedSeen = true;
		}
		int num14 = OptionalInt(o, -1, "FAN_FanSwitchSpeed", "FanSwitchSpeed");
		if (num14 >= 0)
		{
			FanSwitchSpeed = num14;
			FanSwitchSpeedSeen = true;
		}
		int num15 = OptionalInt(o, -1, "FAN_FanSwitchSpeedMinimum", "FAN_FanSwitchSpeedMin", "FanSwitchSpeedMinimum");
		int num16 = OptionalInt(o, -1, "FAN_FanSwitchSpeedMaximum", "FAN_FanSwitchSpeedMax", "FanSwitchSpeedMaximum");
		if (num15 >= 0)
		{
			FanSwitchSpeedMinimum = num15;
		}
		if (num16 >= 0)
		{

			FanSwitchSpeedMaximum = Math.Min(num16, 12700);
		}
		bool? flag4 = OptionalBool(o, "GameWhitelistSwitch");
		if (flag4.HasValue)
		{
			bool valueOrDefault = flag4 == true;
			QuickSwitches["gamewhitelist"] = valueOrDefault;
			GameWhitelistSeen = true;
		}
		JToken jToken = FirstField(o, "CPU_PerformanceAndOverClockMenuSwitch", "CPUPerformanceAndOverClockMenuSwitch");
		if (jToken != null)
		{
			QuickSwitches["cpuadvperf"] = ParseFlexibleBool(jToken.ToString()) == true;
			CpuAdvancedPerformanceSeen = true;
		}
		bool? overclockMenuSupport = FirstOptionalBool(o, "OcSupport", "OcSettingsSupport");
		if (overclockMenuSupport.HasValue)
		{
			OverclockMenuSupport = overclockMenuSupport;
		}
		bool? whisperModeSupport = OptionalBool(o, "GPU_WhisperModeSupport");
		if (whisperModeSupport.HasValue)
		{
			WhisperModeSupport = whisperModeSupport;
		}
		if (HasField(o, "GPU_WhisperModeSwitch"))
		{
			WhisperMode = OptionalBool(o, "GPU_WhisperModeSwitch") == true;
			WhisperModeSeen = true;
		}
		WhisperModeLevel = OptionalInt(o, WhisperModeLevel, "GPU_WhisperModeSetting");
		bool? flag5 = FirstOptionalBool(o, "OverClockingSwitch", "OverclockingSwitch", "GPU_OverClockingSwitch", "GPU_OverclockingSwitch");
		if (flag5.HasValue)
		{
			OcSwitch = flag5.Value;
		}
		GpuCoreClockOffset = OptionalInt(o, GpuCoreClockOffset, "GPU_CoreClockOffsetOC", "GPU_CoreClockOffset", "GpuCoreClockOffsetOC", "GpuCoreClockOffset", "GPU_CoreOffsetOC", "GPU_CoreOffset", "GpuCoreOffsetOC", "GpuCoreOffset");
		GpuMemClockOffset = OptionalInt(o, GpuMemClockOffset, "GPU_MemoryClockOffsetOC", "GPU_MemoryClockOffset", "GpuMemoryClockOffsetOC", "GpuMemoryClockOffset", "GPU_MemoryOffsetOC", "GPU_MemoryOffset", "GpuMemoryOffsetOC", "GpuMemoryOffset");
		bool? flag6 = OptionalBool(o, "FanControlRespective");
		if (flag6.HasValue)
		{
			FanRespective = flag6.Value;
			FanRespectiveSeen = true;
		}
		Interlocked.Increment(ref _fanStatusVersion);
		if (num == 3 && num2 >= 0 && num2 < 5)
		{
			Interlocked.Increment(ref _customProfileStatusVersion);
		}
		if (num2Handled.HasValue)
		{
			int valueOrDefault2 = num2Handled.GetValueOrDefault();
			RaiseIsolated(ModeChanged, "ModeChanged", valueOrDefault2);
		}
		RaiseIsolated(CustomModeChanged, "CustomModeChanged");
		return;
		IL_060a:
		num10 = 75;
		goto IL_0617;
		IL_0617:
		int value = num10;
		int value2 = ((num9 == 0 && TccRawMinimum >= 0) ? (num8 - TccRawMinimum) : 95);

		int tjBase = (num8 > 0) ? num8 : 105;

		// Intel TCC 偏移按 0..30 放开 ⇒ 温度墙 [TjMax-30 .. TjMax]（255HX: 75..105℃）。
		TccMinimum = Math.Max(75, tjBase - 30);

		// 墙温超过 100℃ 固件不允许（105℃ 机器上偏移 1/0 被拒 = 墙温 104/105）
		TccMaximum = Math.Min(100, tjBase);
		goto IL_066f;
	}

	private void OnLchwocStatus(JObject o)
	{
		LchwocStatusSeen = true;
		bool? flag = OptionalBool(o, "Support");
		if (flag.HasValue)
		{
			LchwocSupportReported = flag.Value;
			LchwocSupport = flag.Value;
		}
		bool? flag2 = OptionalBool(o, "Enable");
		if (flag2.HasValue)
		{
			LchwocEnable = flag2.Value;
		}
		UpdateGpuOffsetRanges(o);
		GpuCoreClockOffset = OptionalInt(o, GpuCoreClockOffset, "GPU_CoreClockOffsetOC", "GPU_CoreClockOffset", "GpuCoreClockOffsetOC", "GpuCoreClockOffset", "GPU_CoreOffsetOC", "GPU_CoreOffset", "GpuCoreOffsetOC", "GpuCoreOffset");
		GpuMemClockOffset = OptionalInt(o, GpuMemClockOffset, "GPU_MemoryClockOffsetOC", "GPU_MemoryClockOffset", "GpuMemoryClockOffsetOC", "GpuMemoryClockOffset", "GPU_MemoryOffsetOC", "GPU_MemoryOffset", "GpuMemoryOffsetOC", "GpuMemoryOffset");
		bool? flag3 = FirstOptionalBool(o, "OverClockingSwitch", "OverclockingSwitch", "GPU_OverClockingSwitch", "GPU_OverclockingSwitch");
		if (flag3.HasValue)
		{
			OcSwitch = flag3.Value;
		}
		Logger.WriteLineIfChanged("hwoc-status", $"HWOC: support={LchwocSupportReported?.ToString() ?? "unknown"} enable={LchwocEnable}");
		RaiseIsolated(CustomModeChanged, "CustomModeChanged");
	}

	internal async Task<bool> WaitForStateAsync(Func<bool> predicate, TimeSpan timeout, CancellationToken cancellationToken = default(CancellationToken))
	{
		if (SafePredicate(predicate))
		{
			return true;
		}
		TaskCompletionSource<bool> completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
		StateChanged += Check;
		try
		{
			Check(string.Empty);
			try
			{
				return await completed.Task.WaitAsync(timeout, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (TimeoutException)
			{
				return SafePredicate(predicate);
			}
			catch (OperationCanceledException)
			{
				return SafePredicate(predicate);
			}
		}
		finally
		{
			StateChanged -= Check;
		}
		void Check(string _)
		{
			try
			{
				if (predicate())
				{
					completed.TrySetResult(result: true);
				}
			}
			catch (Exception ex3)
			{
				Logger.WriteLineThrottled("wait-predicate", "WaitForStateAsync predicate failed: " + ex3.Message);
				completed.TrySetResult(result: false);
			}
		}
	}

	private static void RaiseIsolated(Action? handlers, string eventName)
	{
		if (handlers == null)
		{
			return;
		}
		foreach (Action item in handlers.GetInvocationList().Cast<Action>())
		{
			try
			{
				item();
			}
			catch (Exception ex)
			{
				Logger.WriteLineThrottled("handler-fail-" + eventName, eventName + " handler failed: " + ex.Message);
			}
		}
	}

	private static void RaiseIsolated(Action<string>? handlers, string eventName, string argument)
	{
		if (handlers == null)
		{
			return;
		}
		foreach (Action<string> item in handlers.GetInvocationList().Cast<Action<string>>())
		{
			try
			{
				item(argument);
			}
			catch (Exception ex)
			{
				Logger.WriteLineThrottled("handler-fail-" + eventName, eventName + " handler failed: " + ex.Message);
			}
		}
	}

	private static void RaiseIsolated(Action<int>? handlers, string eventName, int argument)
	{
		if (handlers == null)
		{
			return;
		}
		foreach (Action<int> item in handlers.GetInvocationList().Cast<Action<int>>())
		{
			try
			{
				item(argument);
			}
			catch (Exception ex)
			{
				Logger.WriteLineThrottled("handler-fail-" + eventName, eventName + " handler failed: " + ex.Message);
			}
		}
	}

	private static bool SafePredicate(Func<bool> predicate)
	{
		try
		{
			return predicate();
		}
		catch (Exception ex)
		{
			Logger.WriteLineThrottled("wait-predicate", "WaitForStateAsync predicate failed: " + ex.Message);
			return false;
		}
	}

	internal void NotifyCustomModeChanged()
	{
		CustomModeChanged?.Invoke();
	}

	public bool SupportsModeProfileConfig
	{
		get
		{

			if (UsesBaolongda)
			{
				return false;
			}
			if (DgpuGeneration == DgpuGenerationKind.Gen30)
			{
				return true;
			}
			return MechrevoService.IsGcu30;
		}
	}

	internal bool IsGenericTongfang30 => BackendRouter.LastDecision?.Identity is { TongfangFamily: true } identity
		&& !UsesBaolongda && !IsNucUmiFamily && identity.IsGenericTongfang30(GcuIdentity.Variant);

	internal bool SupportsSharedModeProfiles =>
		!GcuEcMode.IsEcMode && ActiveRoute == BackendRoute.Gcu && IsGenericTongfang30;

	internal static int ResolveModeProfileIndex(MechrevoHw hw, int visualMode, int consoleMode, bool custom)
	{
		if (custom)
		{
			return Math.Clamp(hw.CustomProfileIndex, 0, 3);
		}
		if (!hw.SupportsSharedModeProfiles && hw.SupportsModeProfileConfig && ModeProfileConfig.IsBindable(visualMode))
		{
			int index = ModeProfileConfig.Get(visualMode);
			Logger.WriteLine($"ModeProfileConfig: visualMode={visualMode} consoleMode={consoleMode} profile={index} count={ModeProfileConfig.Count}");
			return index;
		}
		return 0;
	}

	internal static (Dictionary<string, object> Fan, Dictionary<string, object> Overclock) BuildModeSwitchPayloads(string action, int operatingMode, int profileIndex, bool custom)
	{
		return (Fan: new Dictionary<string, object>
		{
			["Action"] = action,
			["ProfileIndex"] = profileIndex
		}, Overclock: custom ? new Dictionary<string, object> { ["IsCustomRun"] = true } : new Dictionary<string, object> { ["IsNormalRun"] = operatingMode });
	}

	public async Task SetMode(int mode)
	{
		string text = mode switch
		{
			0 => "OPERATING_GAMING_MODE",
			1 => "OPERATING_TURBO_MODE",
			2 => "OPERATING_OFFICE_MODE",
			3 => "OPERATING_CUSTOM_MODE",
			_ => "OPERATING_GAMING_MODE",
		};
		int expectedOpMode = (int)((mode < 0 || mode > 3) ? ConsoleOperatingMode.Gaming : PowerModeMapping.FromVisualMode(mode));
		bool flag = mode == 3;
		Dictionary<string, object> payload;
		Dictionary<string, object> overclockPayload;
		int profileIndex = ResolveModeProfileIndex(this, mode, expectedOpMode, flag);
		(payload, overclockPayload) = BuildModeSwitchPayloads(text, expectedOpMode, profileIndex, flag);

		// 用于从日志直接确认「带/不带 LMECHREVO_FORCE_30PERF 时下发到底有没有这个字段」。

		Logger.WriteLine($"[perf-profile] SetMode 下发 Action={text} ProfileIndex={profileIndex}{Force30Perf.LogSourceSuffix}");
		MarkModeSwitchPending(expectedOpMode);
		Logger.WriteLine($"SetMode({mode}) -> {text}");
		try
		{
			await Publish("Fan/Control", payload);
			await Publish("LCHWOC/Control", overclockPayload);
		}
		catch
		{
			ClearModeSwitchPending();
			throw;
		}
		if (!(await WaitForStateAsync(() => OperatingMode == expectedOpMode, TimeSpan.FromMilliseconds(180L))))
		{
			await Publish("Fan/Control", new Dictionary<string, object> { ["Action"] = "GETSTATUS" });
			await WaitForStateAsync(() => OperatingMode == expectedOpMode, TimeSpan.FromMilliseconds(900L));
		}
		await Publish("Fan/Control", new Dictionary<string, object> { ["Action"] = "GET_FAN_SPEED_CURVE_SETTING" });
	}

	public async Task<bool> SetBatteryProtection(int mode)
	{
		if ((mode < 0 || mode > 2) ? true : false)
		{
			throw new ArgumentOutOfRangeException("mode");
		}
		string action = mode switch
		{
			0 => "PERFORMANCEDMODE",
			1 => "BALANCEDMODE",
			2 => "HEALTHYMODE",
			_ => throw new ArgumentOutOfRangeException("mode"),
		};
		Logger.WriteLine($"SetBatteryProtection({mode}) -> {action}");
		await _controlLock.WaitAsync();
		try
		{
			if (BatteryProtection == mode)
			{
				return true;
			}
			await Publish("BatteryProtection/Control", new Dictionary<string, object> { ["Action"] = action });
			if (await WaitForStateAsync(() => BatteryProtection == mode, TimeSpan.FromMilliseconds(180L)))
			{
				return true;
			}
			for (int attempt = 0; attempt < 3; attempt++)
			{
				await Publish("BatteryProtection/Control", new Dictionary<string, object> { ["Report"] = "GET" });
				if (await WaitForStateAsync(() => BatteryProtection == mode, TimeSpan.FromMilliseconds((attempt == 0) ? 500 : 700)))
				{
					return true;
				}
			}
			Logger.WriteLine($"SetBatteryProtection not confirmed: expected={mode} actual={BatteryProtection}");
			return false;
		}
		finally
		{
			_controlLock.Release();
		}
	}

	public async Task<bool> SetGpuMode(int mode)
	{
		if ((mode < 0 || mode > 3) ? true : false)
		{
			throw new ArgumentOutOfRangeException("mode");
		}
		if (!CanSwitchGpuMode(mode))
		{
			Logger.WriteLine($"SetGpuMode({mode}) rejected: unsupported by this device");
			return false;
		}

		bool umiGpuSwitch = IsUmiMachine && IsGcuConnected;
		bool supportsDgpuDirect = SupportsDgpuDirect || umiGpuSwitch;
		bool useMuxTarget = mode == 0 && supportsDgpuDirect && !SupportsIgpuOnly;
		GpuRouteCommand gpuRouteCommand = GpuRouteCommandLayer.BuildSwitchCommand(mode, supportsDgpuDirect, SupportsIgpuOnly, DgpuGeneration);
		if ((object)gpuRouteCommand == null)
		{
			Logger.WriteLine($"SetGpuMode({mode}) rejected: action not in dGPU generation {DgpuGeneration} vocabulary");
			return false;
		}
		Dictionary<string, object> payload = gpuRouteCommand.Payload;
		string action = gpuRouteCommand.Action;
		Logger.WriteLine($"SetGpuMode({mode}) -> {action}");
		await _controlLock.WaitAsync();
		long gpuModeVersion;
		try
		{
			gpuModeVersion = GpuModeStatusVersion;
			bool leavingDirect = GpuMode == 2 && mode != 2;

			await Publish("Setting/Control", payload);
			if (leavingDirect && !useMuxTarget)
			{
				await Task.Delay(300);
				await Publish("Setting/Control", new Dictionary<string, object> { ["Action"] = ((mode == 0) ? "DGPU_DIRECT_CONNECT_TOGGLE_IGPU" : "DGPU_DIRECT_CONNECT_TOGGLE_OFF") });
			}
			if (await WaitForStateAsync(TargetReached, TimeSpan.FromMilliseconds(1200L)))
			{
				return true;
			}
			for (int attempt = 0; attempt < 7; attempt++)
			{
				await Publish("Setting/Control", new Dictionary<string, object> { ["Action"] = "GETSTATUS" });
				if (await WaitForStateAsync(TargetReached, TimeSpan.FromMilliseconds(1800L)))
				{
					return true;
				}
				bool flag2;
				switch (attempt)
				{
				case 1:
				case 3:
				case 5:
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				if (flag2)
				{
					await Publish("Setting/Control", payload);
				}
			}
			Logger.WriteLine($"SetGpuMode not confirmed: expected={mode} actual={GpuMode}");
			return false;
		}
		finally
		{
			_controlLock.Release();
		}
		bool TargetReached()
		{
			if (GpuMode == mode)
			{
				if (useMuxTarget)
				{
					return GpuModeStatusVersion > gpuModeVersion;
				}
				return true;
			}
			return false;
		}
	}

	internal bool TryGetBuiltInDefaultFanCurve(out byte[] cpuUpT, out byte[] cpuDuty, out byte[] gpuUpT, out byte[] gpuDuty)
	{
		cpuUpT = null;
		cpuDuty = null;
		gpuUpT = null;
		gpuDuty = null;
		int num = TableNameToMode(CurveName);
		if (num < 0)
		{
			num = OperatingMode switch
			{
				0 => 1,
				1 => 0,
				2 => 2,
				_ => 0,
			};
		}
		if (num < 0 || num >= _defaultCpuDuty.Length)
		{
			return false;
		}
		byte[] array = _defaultCpuUpT[num];
		byte[] array2 = _defaultCpuDuty[num];
		byte[] array3 = _defaultGpuUpT[num];
		byte[] array4 = _defaultGpuDuty[num];
		if (array == null || array2 == null || array3 == null || array4 == null)
		{
			return false;
		}
		cpuUpT = (byte[])array.Clone();
		cpuDuty = (byte[])array2.Clone();
		gpuUpT = (byte[])array3.Clone();
		gpuDuty = (byte[])array4.Clone();
		return true;
	}

	public async Task SetFanCurve(int type, int[] duties, byte[]? upTemps = null)
	{

		if (MROToolkit.Hardware.DeclarationRuntime.FeatureBlocked("fanCurve", "ec", "gcu", "wmi-mailbox"))
		{
			return;
		}
		await SetFanCurveCore(type, duties, upTemps).ConfigureAwait(false);
	}

	private async Task SetFanCurveCore(int type, int[] duties, byte[]? upTemps = null)
	{
		if ((type < 0 || type > 1) ? true : false)
		{
			throw new ArgumentOutOfRangeException("type");
		}
		int[] array = NormalizeFanCurve(duties, upTemps ?? ((type == 0) ? CpuCurveUpT : GpuCurveUpT));
		Dictionary<string, object> dictionary = new Dictionary<string, object>
		{
			["Action"] = "SET_FAN_SPEED_CURVE_SETTING",
			["Name"] = ((TableName.Length > 0) ? TableName : CurveName),
			["Type"] = ((type == 0) ? "CPU" : "GPU")
		};
		for (int i = 0; i < 16; i++)
		{
			dictionary[$"T{i}"] = array[i].ToString();
		}
		if (upTemps != null)
		{
			for (int i = 0; i < 16 && i < upTemps.Length; i++)
			{
				dictionary[$"UpT{i}"] = upTemps[i].ToString();
			}
		}
		await Publish("Fan/Control", dictionary);
	}

	public static int[] NormalizeFanCurve(IReadOnlyList<int> duties, IReadOnlyList<byte> temperatures)
	{
		int[] array = new int[16];
		int available = Math.Min(16, Math.Max(2, duties.Count));
		int disabled = Enumerable.Range(0, Math.Min(16, temperatures.Count))
			.FirstOrDefault(i => temperatures[i] == byte.MaxValue, -1);
		int num = disabled >= 2
			? Math.Min(disabled, available)
			: temperatures.Count >= 16 && temperatures[15] is > 0 and <= 120
				? available
				: Math.Min(11, available);
		array[0] = Math.Clamp((duties.Count > 0) ? duties[0] : 0, 0, 100);
		for (int num2 = 1; num2 < num; num2++)
		{
			int value = ((num2 < duties.Count) ? duties[num2] : array[num2 - 1]);
			array[num2] = Math.Max(array[num2 - 1], Math.Clamp(value, 0, 100));
		}
		int num3 = array[num - 1];
		for (int num4 = num; num4 < array.Length; num4++)
		{
			array[num4] = num3;
		}
		return array;
	}

	public async Task<bool> SetPl1Pl2(int pl1, int pl2)
	{
		if (Pl1Minimum < 0 || Pl1Maximum < Pl1Minimum || pl1 < Pl1Minimum || pl1 > Pl1Maximum || Pl2Minimum < 0 || Pl2Maximum < Pl2Minimum || pl2 < Pl2Minimum || pl2 > Pl2Maximum)
		{
			Logger.WriteLine($"SetPl1Pl2 rejected outside capability: PL1={pl1} [{Pl1Minimum},{Pl1Maximum}], PL2={pl2} [{Pl2Minimum},{Pl2Maximum}]");
			return false;
		}
		await _controlLock.WaitAsync();
		try
		{
			string text = (UsesAmdPowerFields ? "CpuAmdSPL" : "PL1");
			string pl2Key = (UsesAmdPowerFields ? "CpuAmdSPPT" : "PL2");
			await Publish("Fan/Control", new Dictionary<string, object>
			{
				["Action"] = "SET_OPERATING_MODE_DETAIL",
				[text] = pl1.ToString()
			});
			await Task.Delay(120);
			await Publish("Fan/Control", new Dictionary<string, object>
			{
				["Action"] = "SET_OPERATING_MODE_DETAIL",
				[pl2Key] = pl2.ToString()
			});
			if (Pl1 == pl1 && Pl2 == pl2)
			{
				return true;
			}
			await Publish("Fan/Control", new Dictionary<string, object> { ["Action"] = "GETSTATUS" });
			return await WaitForStateAsync(() => Pl1 == pl1 && Pl2 == pl2, TimeSpan.FromMilliseconds(700L));
		}
		finally
		{
			_controlLock.Release();
		}
	}

	public async Task<bool> SetPl4(int pl4)
	{
		if (Pl4Minimum < 0 || Pl4Maximum < Pl4Minimum || pl4 < Pl4Minimum || pl4 > Pl4Maximum)
		{
			Logger.WriteLine($"SetPl4 rejected outside capability: PL4={pl4} [{Pl4Minimum},{Pl4Maximum}]");
			return false;
		}
		string key = Pl4WireKey;
		int wire = Pl4ToWire(pl4);
		int effective = Pl4Effective(pl4);
		if (effective != pl4)
		{
			Logger.WriteLine($"SetPl4({pl4}) quantised to {effective} W: this model reports PL4 in half-watt units.");
		}
		await _controlLock.WaitAsync();
		try
		{
			await Publish("Fan/Control", new Dictionary<string, object>
			{
				["Action"] = "SET_OPERATING_MODE_DETAIL",
				[key] = wire.ToString()
			});
			if (Pl4 == effective)
			{
				return true;
			}
			await Publish("Fan/Control", new Dictionary<string, object> { ["Action"] = "GETSTATUS" });
			return await WaitForStateAsync(() => Pl4 == effective, TimeSpan.FromMilliseconds(700L));
		}
		finally
		{
			_controlLock.Release();
		}
	}

	internal int QuantiseFanSwitchSpeed(int milliseconds)
	{
		return Math.Clamp(milliseconds / 100 * 100, FanSwitchSpeedMinimum, FanSwitchSpeedMaximum);
	}

	public Task Publish(string topic, object payload)
	{
		return Publish(topic, payload, MqttQualityOfServiceLevel.ExactlyOnce);
	}

	public async Task Publish(string topic, object payload, MqttQualityOfServiceLevel qos)
	{
		if (_publishOverride != null)
		{
			await _publishOverride(topic, payload).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		if (!IsTongfangFamily || GcuEcMode.IsEcMode)
		{
			string reason = !IsTongfangFamily ? "非同方模具" : "当前为 EC 模式";
			Logger.WriteLineIfChanged("mqtt-route-denied-" + topic,
				"[mqtt-route] 禁止发布 topic=" + topic + "：" + reason);
			throw new MqttPublishFailedException(topic, "MQTT 路由禁止：" + reason);
		}
		IMqttClient client = _client;
		if (client == null || !IsGcuConnected)
		{
			throw new MqttPublishFailedException(topic, "GCU 未连接");
		}
		try
		{
			await client.PublishStringAsync(topic, JsonConvert.SerializeObject(payload), qos).WaitAsync(PublishTimeout).ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (MqttPublishFailedException)
		{
			throw;
		}
		catch (Exception ex2)
		{
			throw new MqttPublishFailedException(topic, ex2.Message, ex2);
		}
	}

	private static int TableNameToMode(string name)
	{
		if (name.StartsWith("M1"))
		{
			return 0;
		}
		if (name.StartsWith("M2"))
		{
			return 1;
		}
		if (name.StartsWith("M3"))
		{
			return 2;
		}
		return -1;
	}

	private static bool IsUninitializedCurve(byte[] duty)
	{
		return duty.Take(8).All((byte value) => value == 0);
	}

	internal static bool IsPathologicalTurboFanCurve(IReadOnlyList<byte> upT, IReadOnlyList<byte> duty)
	{
		int num = Math.Min(upT.Count, duty.Count);
		for (int i = 0; i < num && upT[i] != byte.MaxValue; i++)
		{
			if (upT[i] <= 50 && duty[i] >= 90)
			{
				return true;
			}
		}
		return false;
	}

	internal bool TryGetBuiltInTurboFanDuties(out int[] cpu, out int[] gpu)
	{
		cpu = (gpu = Array.Empty<int>());
		byte[] array = _defaultCpuDuty[2];
		if (array != null)
		{
			byte[] array2 = _defaultGpuDuty[2];
			if (array2 != null)
			{
				cpu = ((IEnumerable<byte>)array).Select((Func<byte, int>)((byte value) => value)).ToArray();
				gpu = ((IEnumerable<byte>)array2).Select((Func<byte, int>)((byte value) => value)).ToArray();
				return true;
			}
		}
		return false;
	}

	internal async Task<bool> RepairPathologicalTurboFanCurveAsync()
	{
		if (!TurboFanCurveIsPathological)
		{
			return false;
		}
		if (!TryGetBuiltInTurboFanDuties(out int[] cpu, out int[] gpu))
		{
			return false;
		}
		if (Interlocked.CompareExchange(ref _turboFanRepair, 1, 0) != 0)
		{
			return false;
		}
		try
		{
			Logger.WriteLine("Repairing pathological turbo fan curve [" + CurveName + "] with built-in DefaultCurve_Turbo");
			await SetFanCurve(0, cpu);
			await SetFanCurve(1, gpu);
			return true;
		}
		finally
		{
			Interlocked.Exchange(ref _turboFanRepair, 0);
		}
	}

	/// <summary>曲线表可信度：至少 4 个点、温度单调不超 120℃、占空比 0..100。</summary>
	private static bool CurveLooksSane(byte[] upT, byte[] duty)
	{
		int points = 0;
		int previous = -1;
		for (int i = 0; i < 16; i++)
		{
			if (upT[i] == byte.MaxValue)
			{
				break;
			}
			if (upT[i] > 120 || duty[i] > 100)
			{
				return false;
			}
			if (upT[i] < previous)
			{
				return false;
			}
			previous = upT[i];
			points++;
		}
		return points >= 4;
	}

	private static (byte[] upT, byte[] duty) ParseCurve(JArray? arr)
	{
		byte[] array = new byte[16];
		byte[] array2 = new byte[16];
		if (arr == null)
		{
			return (upT: array, duty: array2);
		}
		for (int i = 0; i < 16 && i < arr.Count; i++)
		{
			if (arr[i] is JObject o)
			{
				array[i] = (byte)Math.Clamp(Int(o, "UpT"), 0, 255);
				array2[i] = (byte)Math.Clamp(Int(o, "Duty"), 0, 100);
			}
		}
		return (upT: array, duty: array2);
	}

	internal static int Int(JObject o, string key)
	{
		JToken value = o.GetValue(key, StringComparison.OrdinalIgnoreCase);
		if (value == null || value.Type == JTokenType.Null)
		{
			return -1;
		}
		return ParseOptionalInt(value.ToString()) ?? (-1);
	}

	internal static int? ParseOptionalInt(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return null;
		}
		string s = text.Trim();
		if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
		{
			return result;
		}
		if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var result2) && result2 >= -2147483648.0 && result2 <= 2147483647.0)
		{
			return (int)Math.Round(result2);
		}
		return null;
	}

	private static double Double(JObject o, string key, double fallback)
	{
		JToken value = o.GetValue(key, StringComparison.OrdinalIgnoreCase);
		if (value == null || value.Type == JTokenType.Null)
		{
			return fallback;
		}
		if (!double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var result))
		{
			return fallback;
		}
		return result;
	}

	public bool EnsureDirectGpuOverclock()
	{
		lock (_gpuOverclockLock)
		{
			if (_gpuOverclock != null)
			{
				if (!_gpuOverclock.Refresh())
				{
					return false;
				}
				bool valueOrDefault = _directGpuOverclockEnabled == true;
				if (!_directGpuOverclockEnabled.HasValue)
				{
					valueOrDefault = _gpuOverclock.CoreOffset.Current != 0 || _gpuOverclock.MemoryOffset.Current != 0;
					_directGpuOverclockEnabled = valueOrDefault;
				}
				return _gpuOverclock.IsAvailable;
			}
			if (_gpuOverclockFactory == null)
			{
				return false;
			}
			try
			{
				_gpuOverclock = _gpuOverclockFactory();
				if (_gpuOverclock == null || !_gpuOverclock.IsAvailable)
				{
					_gpuOverclock?.Dispose();
					_gpuOverclock = null;
					return false;
				}
				_directGpuOverclockEnabled = _gpuOverclock.CoreOffset.Current != 0 || _gpuOverclock.MemoryOffset.Current != 0;
				Logger.WriteLine($"Direct GPU overclock backend present via {_gpuOverclock.Name}: core={_gpuOverclock.CoreOffset.Minimum}..{_gpuOverclock.CoreOffset.Maximum}, memory={_gpuOverclock.MemoryOffset.Minimum}..{_gpuOverclock.MemoryOffset.Maximum}, elevated={_isProcessElevated()}, writable={_gpuOverclock.IsAvailable && _isProcessElevated()}");
				return true;
			}
			catch (Exception ex)
			{
				Logger.WriteLine("Direct GPU overclock initialization failed: " + ex.Message);
				_gpuOverclock?.Dispose();
				_gpuOverclock = null;
				return false;
			}
		}
	}

	internal bool TryGetDirectGpuOverclockReadback(out int core, out int memory)
	{
		core = (memory = 0);
		lock (_gpuOverclockLock)
		{
			if (_gpuOverclock == null && _gpuOverclockFactory != null)
			{
				try
				{
					_gpuOverclock = _gpuOverclockFactory();
				}
				catch (Exception ex)
				{
					Logger.WriteLine("Direct GPU OC readback initialization failed: " + ex.Message);
					return false;
				}
			}
			if (_gpuOverclock == null)
			{
				return false;
			}
			_gpuOverclock.Refresh();
			core = _gpuOverclock.CoreOffset.Current;
			memory = _gpuOverclock.MemoryOffset.Current;
			return _gpuOverclock.CoreOffset.IsAdjustable || _gpuOverclock.MemoryOffset.IsAdjustable;
		}
	}

	private int GetEffectiveDirectGpuCoreOffset()
	{
		int? elevatedGpuCoreReadback;
		lock (_gpuOverclockLock)
		{
			elevatedGpuCoreReadback = _elevatedGpuCoreReadback;
		}
		if (TryGetDirectGpuOverclockReadback(out var core, out var _) && (!elevatedGpuCoreReadback.HasValue || core == elevatedGpuCoreReadback.Value))
		{
			return core;
		}
		return elevatedGpuCoreReadback ?? GpuCoreClockOffset;
	}

	private int GetEffectiveDirectGpuMemoryOffset()
	{
		int? elevatedGpuMemoryReadback;
		lock (_gpuOverclockLock)
		{
			elevatedGpuMemoryReadback = _elevatedGpuMemoryReadback;
		}
		if (TryGetDirectGpuOverclockReadback(out var _, out var memory) && (!elevatedGpuMemoryReadback.HasValue || memory == elevatedGpuMemoryReadback.Value))
		{
			return memory;
		}
		return elevatedGpuMemoryReadback ?? GpuMemClockOffset;
	}

	private void ClearElevatedGpuReadback(bool core, bool memory)
	{
		lock (_gpuOverclockLock)
		{
			if (core)
			{
				_elevatedGpuCoreReadback = null;
			}
			if (memory)
			{
				_elevatedGpuMemoryReadback = null;
			}
		}
	}

	private static bool ElevatedGpuOverclockFieldMatches(string key, int value, GpuOverclockApplyResult result)
	{
		return key switch
		{
			"GpuCoreClockOffsetOC" => result.CoreOffset == value,
			"GpuMemoryClockOffsetOC" => result.MemoryOffset == value,
			"OverClockingSwitch" => result.Success && IsGpuOverclockEnableConfirmed(value, result.CoreOffset, result.MemoryOffset),
			_ => false,
		};
	}

	internal static bool IsGpuOverclockEnableConfirmed(int requestedSwitch, int coreOffset, int memoryOffset)
	{
		switch (requestedSwitch)
		{
		case 1:

			// 偏移字段（GpuCoreClockOffsetOC/GpuMemoryClockOffsetOC）在开关这一步【之后】才下发，
			// 用偏移回读来判定开关必然恒为假——这就是"GPU 超频假失败"的结构性根因。

			return true;
		default:
			return false;
		case 0:
			if (coreOffset == 0)
			{
				return memoryOffset == 0;
			}
			return false;
		}
	}

	internal bool DriverGpuOverclockFieldMatches(string key, int value)
	{
		if (!TryGetDirectGpuOverclockReadback(out var core, out var memory))
		{
			return false;
		}
		return key switch
		{
			"GpuCoreClockOffsetOC" => core == value,
			"GpuMemoryClockOffsetOC" => memory == value,
			"OverClockingSwitch" => IsGpuOverclockEnableConfirmed(value, core, memory),
			_ => false,
		};
	}

	private bool DirectGpuFieldsMatchDriverReadback(IReadOnlyCollection<KeyValuePair<string, string>> fields)
	{
		foreach (KeyValuePair<string, string> field in fields)
		{
			if (!int.TryParse(field.Value, out var value) || !DriverGpuOverclockFieldMatches(field.Key, value))
			{
				return false;
			}
		}
		return true;
	}

	internal async Task<bool> ApplyGpuOverclockAsync(IReadOnlyCollection<KeyValuePair<string, string>> fields, CancellationToken cancellationToken = default(CancellationToken))
	{
		int? core = null;
		int? memory = null;
		bool? enabled = null;
		foreach (KeyValuePair<string, string> field in fields)
		{
			if (!int.TryParse(field.Value, out var result))
			{
				return false;
			}
			switch (field.Key)
			{
			case "GpuCoreClockOffsetOC":
				core = result;
				break;
			case "GpuMemoryClockOffsetOC":
				memory = result;
				break;
			case "OverClockingSwitch":
				enabled = result == 1;
				break;
			}
		}
		foreach (KeyValuePair<string, string> field2 in fields)
		{
			bool flag = int.TryParse(field2.Value, out var result2);
			if (flag)
			{
				string key = field2.Key;
				bool flag2 = ((key == "GpuCoreClockOffsetOC" || key == "GpuMemoryClockOffsetOC") ? true : false);
				flag = flag2;
			}
			if (flag && !DirectGpuOverclockFieldWithinDriverRange(field2.Key, result2))
			{
				Logger.WriteLine($"GPU OC rejected outside independent driver range: {field2.Key}={result2}");
				return false;
			}
		}
		ClearElevatedGpuReadback(core.HasValue, memory.HasValue);
		if (GpuOverclockRequiresElevation)
		{
			Logger.WriteLine("GPU OC refused: the NVIDIA direct write requires an elevated process (restart as administrator); no write attempted, no UAC prompt raised.");
			return false;
		}
		bool flag3 = true;
		foreach (KeyValuePair<string, string> field3 in fields)
		{
			if (!int.TryParse(field3.Value, out var result3) || !TrySetDirectGpuOverclockField(field3.Key, result3))
			{
				flag3 = false;
				break;
			}
		}

		// 偏移字段判定一行未改，仍是"驱动实时回读 == 目标值"。
		bool flag5 = flag3 && DirectGpuFieldsMatchDriverReadback(fields);
		if (flag5)
		{
			return true;
		}
		if (flag3)
		{

			// ⇒ **不再阻塞 GpuOverclockReadbackRecheckMs 只重读一次**，立刻按"已下发·待确认"返回 true：
			//   ① 上层 PerfModeRunner 会再问一次 VerifyAsync，此刻对不上就是 Sent（"已下发，暂时确认不了"），不再当失败；
			//   ② 多拍重读（300ms/2s/4s + 每次 GCU 状态刷新）由懒验证在后台跑，读到一致后升级为 Confirmed，
			//      并回调 NotifyGpuOverclockReadbackConfirmed() 丢掉滞后快照、刷新界面；
			//   ③ 期限（30s）内一直读到"对不上"才标"可能没生效"（仍不算失败，可再点一次『应用』）。

			//    原先 300ms 重读失败后走到的那条"提升助手"分支本来就只记一行日志然后 return false；
			//    这里提前返回**没有功能损失**，还少一次无意义的硬件写与一次 300ms 阻塞。
			Logger.WriteLine($"GPU OC direct write accepted but the driver readback has not caught up yet (immediate match={flag5}); returning 'sent, awaiting confirmation' without blocking (first recheck delay {GpuOverclockReadbackRecheckMs}ms; multi-shot 300ms/2s/4s is owned by the lazy verifier).");
			return true;
		}
		// 写调用真的没被接受（flag3=false）⇒ 维持既有失败判据：回滚内存里的开关标志、如实返回失败。
		MarkEnableUnconfirmed();
		if (_elevatedGpuOverclockApplier == null)
		{
			Logger.WriteLine("GPU OC direct write was rejected and no elevated helper is available.");
			return false;
		}
		GpuOverclockApplyResult result4 = await _elevatedGpuOverclockApplier.ApplyAsync(new GpuOverclockApplyRequest(core, memory, enabled), cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		if (!result4.Success)
		{
			MarkEnableUnconfirmed();
			Logger.WriteLine("GPU OC elevated write failed: " + result4.Error);
			return false;
		}
		lock (_gpuOverclockLock)
		{
			_directGpuOverclockEnabled = enabled ?? (result4.CoreOffset != 0 || result4.MemoryOffset != 0);
			_elevatedGpuCoreReadback = result4.CoreOffset;
			_elevatedGpuMemoryReadback = result4.MemoryOffset;
			if (core.HasValue)
			{
				SaveDirectGpuOverclockValue("GpuCoreClockOffsetOC", core.Value);
			}
			if (memory.HasValue)
			{
				SaveDirectGpuOverclockValue("GpuMemoryClockOffsetOC", memory.Value);
			}
			if (enabled.HasValue)
			{
				SaveDirectGpuOverclockValue("OverClockingSwitch", enabled.Value ? 1 : 0);
			}
		}
		bool flag4 = fields.All((KeyValuePair<string, string> field) => int.TryParse(field.Value, out var result5) && ElevatedGpuOverclockFieldMatches(field.Key, result5, result4));
		if (!flag4)
		{

			//（能走到这里说明 result4.Success 已为真）⇒ 不再阻塞 GpuOverclockReadbackRecheckMs 重读，
			// 一律按"已下发·待确认"返回 true：上层 Runner 的 VerifyAsync 此刻对不上就是 Sent（不是失败），
			// 多拍重读（300ms/2s/4s + 每次 GCU 状态刷新）由懒验证在后台跑，读到一致后升级为 Confirmed。
			Logger.WriteLine($"GPU OC elevated write accepted by the helper but its snapshot has not caught up yet (first match={flag4}); returning 'sent, awaiting confirmation' without blocking (first recheck delay {GpuOverclockReadbackRecheckMs}ms; multi-shot 300ms/2s/4s is owned by the lazy verifier).");
			return true;
		}
		Logger.WriteLine($"GPU OC elevated readback: core={result4.CoreOffset}, memory={result4.MemoryOffset}, confirmed={flag4}");
		CustomModeChanged?.Invoke();
		return true;
		void MarkEnableUnconfirmed()
		{
			if (enabled != true)
			{
				return;
			}
			lock (_gpuOverclockLock)
			{
				_directGpuOverclockEnabled = false;
			}
		}
	}

	internal bool? DriverGpuOverclockFieldVerdict(string key, int value)
	{
		if (!TryGetDirectGpuOverclockReadback(out var core, out var memory))
		{
			return null;
		}
		return key switch
		{
			"GpuCoreClockOffsetOC" => new bool?(core == value),
			"GpuMemoryClockOffsetOC" => new bool?(memory == value),
			"OverClockingSwitch" => new bool?(IsGpuOverclockEnableConfirmed(value, core, memory)),
			_ => null,
		};
	}

	/// <summary>(b)：同上，给 <see cref="PerfApplyStepKind.ApplyGpuOverclock"/> 那种"整组偏移"用的三值判据。</summary>
	internal bool? DriverGpuOverclockOffsetsVerdict(int core, int memory)
	{
		if (!TryGetDirectGpuOverclockReadback(out var core2, out var memory2))
		{
			return null;
		}
		return new bool?(core2 == core && memory2 == memory);
	}

	internal void NotifyGpuOverclockReadbackConfirmed()
	{
		ClearElevatedGpuReadback(true, true);
		RaiseIsolated(CustomModeChanged, "CustomModeChanged");
	}

	internal bool CanSetGpuOverclockThroughGcu(string key, int value)
	{
		if (!GcuGpuOverclockAvailable)
		{
			return false;
		}
		return key switch
		{
			"OverClockingSwitch" => (uint)value <= 1u,
			"GpuCoreClockOffsetOC" => CanSetGcuOffset(value, GpuCoreOffsetMinimum, GpuCoreOffsetMaximum, GpuCoreOffsetUserMinimum, GpuCoreOffsetUserMaximum, key),
			"GpuMemoryClockOffsetOC" => CanSetGcuOffset(value, GpuMemoryOffsetMinimum, GpuMemoryOffsetMaximum, GpuMemoryOffsetUserMinimum, GpuMemoryOffsetUserMaximum, key),
			_ => false,
		};
	}

	private bool CanSetGcuOffset(int value, int gcuMinimum, int gcuMaximum, int userMinimum, int userMaximum, string key)
	{
		if (value >= gcuMinimum && value <= gcuMaximum)
		{
			return true;
		}
		if (LchwocSupportReported == true && !CanSetGpuOverclockThroughDriver(key, value) && value >= userMinimum)
		{
			return value <= userMaximum;
		}
		return false;
	}

	internal void SelectGcuGpuOverclockBackend()
	{
		lock (_gpuOverclockLock)
		{
			_directGpuOverclockEnabled = false;
			_elevatedGpuCoreReadback = null;
			_elevatedGpuMemoryReadback = null;
		}
		if (_persistDirectGpuOverclock)
		{
			int customProfileIndex = CustomProfileIndex;
			int profileIndex = ((customProfileIndex >= 0 && customProfileIndex <= 3) ? CustomProfileIndex : 0);
			AppConfig.Set(DirectGpuProfileKey("enabled", profileIndex), 0);
			AppConfig.Set(DirectGpuProfileKey("core", profileIndex), 0);
			AppConfig.Set(DirectGpuProfileKey("memory", profileIndex), 0);
		}
	}

	internal void MarkGcuGpuOverclockActive()
	{
		lock (_gpuOverclockLock)
		{
			_directGpuOverclockEnabled = null;
			_elevatedGpuCoreReadback = null;
			_elevatedGpuMemoryReadback = null;
		}
		CustomModeChanged?.Invoke();
	}

	internal bool CanSetGpuOverclockThroughDriver(string key, int value)
	{
		lock (_gpuOverclockLock)
		{
			if (_gpuOverclock == null || !_gpuOverclock.IsAvailable)
			{
				return false;
			}
			bool result;
			switch (key)
			{
			case "OverClockingSwitch":
			{
				bool flag = (uint)value <= 1u;
				result = flag;
				break;
			}
			case "GpuCoreClockOffsetOC":
				result = _gpuOverclock.CoreOffset.IsAdjustable && _gpuOverclock.CoreOffset.Contains(value);
				break;
			case "GpuMemoryClockOffsetOC":
				result = _gpuOverclock.MemoryOffset.IsAdjustable && _gpuOverclock.MemoryOffset.Contains(value);
				break;
			default:
				result = false;
				break;
			}
			return result;
		}
	}

	internal bool DirectGpuOverclockFieldWithinDriverRange(string key, int value)
	{
		lock (_gpuOverclockLock)
		{
			if (_gpuOverclock == null)
			{
				return true;
			}
			bool result;
			switch (key)
			{
			case "OverClockingSwitch":
			{
				bool flag = (uint)value <= 1u;
				result = flag;
				break;
			}
			case "GpuCoreClockOffsetOC":
				result = _gpuOverclock.CoreOffset.IsAdjustable && _gpuOverclock.CoreOffset.Contains(value);
				break;
			case "GpuMemoryClockOffsetOC":
				result = _gpuOverclock.MemoryOffset.IsAdjustable && _gpuOverclock.MemoryOffset.Contains(value);
				break;
			default:
				result = false;
				break;
			}
			return result;
		}
	}

	internal bool TrySetDirectGpuOverclockField(string key, int value)
	{
		if (!EnsureDirectGpuOverclock())
		{
			return false;
		}
		bool flag;
		lock (_gpuOverclockLock)
		{
			if (_gpuOverclock == null)
			{
				return false;
			}
			flag = key switch
			{
				"OverClockingSwitch" => SetDirectGpuOverclockEnabled(value == 1),
				"GpuCoreClockOffsetOC" => CanSetGpuOverclockThroughDriver(key, value) && _gpuOverclock.SetCoreOffset(value),
				"GpuMemoryClockOffsetOC" => CanSetGpuOverclockThroughDriver(key, value) && _gpuOverclock.SetMemoryOffset(value),
				_ => false,
			};
			bool flag2 = flag;
			if (flag2)
			{
				bool flag3 = ((key == "GpuCoreClockOffsetOC" || key == "GpuMemoryClockOffsetOC") ? true : false);
				flag2 = flag3;
			}
			if (flag2)
			{
				_directGpuOverclockEnabled = true;
			}
			if (flag && key == "OverClockingSwitch")
			{
				_elevatedGpuCoreReadback = null;
				_elevatedGpuMemoryReadback = null;
			}
			if (flag && key == "GpuCoreClockOffsetOC")
			{
				_elevatedGpuCoreReadback = null;
			}
			if (flag && key == "GpuMemoryClockOffsetOC")
			{
				_elevatedGpuMemoryReadback = null;
			}
			if (flag)
			{
				SaveDirectGpuOverclockValue(key, value);
			}
		}
		if (flag)
		{
			CustomModeChanged?.Invoke();
		}
		return flag;
	}

	private bool SetDirectGpuOverclockEnabled(bool enabled)
	{
		if (_gpuOverclock == null)
		{
			return false;
		}
		if (!enabled)
		{
			bool num = !_gpuOverclock.CoreOffset.IsAdjustable || _gpuOverclock.CoreOffset.Current == 0 || _gpuOverclock.SetCoreOffset(0);
			bool flag = !_gpuOverclock.MemoryOffset.IsAdjustable || _gpuOverclock.MemoryOffset.Current == 0 || _gpuOverclock.SetMemoryOffset(0);
			if (!num || !flag)
			{
				return false;
			}
		}
		_directGpuOverclockEnabled = enabled;
		if (!enabled)
		{
			_elevatedGpuCoreReadback = null;
			_elevatedGpuMemoryReadback = null;
		}
		return true;
	}

	public bool RestoreDirectGpuOverclockProfile(int profileIndex)
	{
		bool flag = !_persistDirectGpuOverclock;
		if (!flag)
		{
			bool flag2 = ((profileIndex < 0 || profileIndex > 3) ? true : false);
			flag = flag2;
		}
		if (flag || !AppConfig.Is(DirectGpuProfileKey("enabled", profileIndex)))
		{
			return false;
		}
		if (!EnsureDirectGpuOverclock())
		{
			return false;
		}
		if (GpuOverclockRequiresElevation)
		{
			Logger.WriteLine($"Restore direct GPU OC profile {profileIndex + 1} skipped: " + "the NVIDIA direct write requires an elevated process (restart as administrator).");
			return false;
		}
		int num = AppConfig.Get(DirectGpuProfileKey("core", profileIndex), 0);
		int num2 = AppConfig.Get(DirectGpuProfileKey("memory", profileIndex), 0);
		bool gpuCoreOffsetAdjustable = GpuCoreOffsetAdjustable;
		bool gpuMemoryOffsetAdjustable = GpuMemoryOffsetAdjustable;
		bool num3 = !gpuCoreOffsetAdjustable || (num >= GpuCoreOffsetUserMinimum && num <= GpuCoreOffsetUserMaximum);
		bool flag3 = !gpuMemoryOffsetAdjustable || (num2 >= GpuMemoryOffsetUserMinimum && num2 <= GpuMemoryOffsetUserMaximum);
		if (!num3 || !flag3)
		{
			Logger.WriteLine($"Restore direct GPU OC profile {profileIndex + 1} rejected: core={num}, memory={num2}");
			return false;
		}
		bool flag4;
		bool flag5;
		lock (_gpuOverclockLock)
		{
			if (_gpuOverclock == null)
			{
				return false;
			}
			_elevatedGpuCoreReadback = null;
			_elevatedGpuMemoryReadback = null;
			flag4 = !gpuCoreOffsetAdjustable || _gpuOverclock.CoreOffset.Current == num || _gpuOverclock.SetCoreOffset(num);
			flag5 = !gpuMemoryOffsetAdjustable || _gpuOverclock.MemoryOffset.Current == num2 || _gpuOverclock.SetMemoryOffset(num2);
			_directGpuOverclockEnabled = flag4 & flag5;
		}
		Logger.WriteLine($"Restore direct GPU OC profile {profileIndex + 1}: core={num}/{flag4}, memory={num2}/{flag5}");
		if (_directGpuOverclockEnabled == true)
		{
			CustomModeChanged?.Invoke();
		}
		return _directGpuOverclockEnabled == true;
	}

	public void SuspendDirectGpuOverclock()
	{
		lock (_gpuOverclockLock)
		{
			if (_gpuOverclock == null || _directGpuOverclockEnabled != true)
			{
				return;
			}
			SetDirectGpuOverclockEnabled(enabled: false);
			Logger.WriteLine("Direct GPU overclock suspended outside custom mode.");
		}
		CustomModeChanged?.Invoke();
	}

	/// <summary>休眠/显卡驱动重启前丢弃 NVAPI 控制对象，唤醒后重新创建，避免调用失效函数指针。</summary>
	public void ResetDirectGpuOverclockForSleep()
	{
		lock (_gpuOverclockLock)
		{
			try
			{
				_gpuOverclock?.Dispose();
			}
			catch
			{
			}
			_gpuOverclock = null;
			_directGpuOverclockEnabled = null;
			_elevatedGpuCoreReadback = null;
			_elevatedGpuMemoryReadback = null;
		}
	}

	private void SaveDirectGpuOverclockValue(string key, int value)
	{
		if (!_persistDirectGpuOverclock)
		{
			return;
		}
		int customProfileIndex = CustomProfileIndex;
		int profileIndex = ((customProfileIndex >= 0 && customProfileIndex <= 3) ? CustomProfileIndex : 0);
		switch (key)
		{
		case "OverClockingSwitch":
			AppConfig.Set(DirectGpuProfileKey("enabled", profileIndex), (value == 1) ? 1 : 0);
			if (value == 0)
			{
				AppConfig.Set(DirectGpuProfileKey("core", profileIndex), 0);
				AppConfig.Set(DirectGpuProfileKey("memory", profileIndex), 0);
			}
			break;
		case "GpuCoreClockOffsetOC":
			AppConfig.Set(DirectGpuProfileKey("core", profileIndex), value);
			AppConfig.Set(DirectGpuProfileKey("enabled", profileIndex), 1);
			break;
		case "GpuMemoryClockOffsetOC":
			AppConfig.Set(DirectGpuProfileKey("memory", profileIndex), value);
			AppConfig.Set(DirectGpuProfileKey("enabled", profileIndex), 1);
			break;
		}
	}

	private static string DirectGpuProfileKey(string field, int profileIndex)
	{
		return $"direct_gpu_oc_{field}_{profileIndex}";
	}

	public void Dispose()
	{
		if (Interlocked.Exchange(ref _disposedFlag, 1) != 0)
		{
			return;
		}

		StopKeyboardRainbow();
		_disposed = true;
		_subscriptionsReady = false;
		bool flag = false;
		try
		{
			flag = _connectLock.Wait(DisposeDrainTimeout);
		}
		catch (Exception ex)
		{
			Logger.WriteLine("Dispose: can't drain _connectLock: " + ex.Message);
		}
		if (!flag)
		{
			Logger.WriteLine($"Dispose: ConnectAsync still running after {DisposeDrainTimeout.TotalSeconds:0}s; disposing anyway");
		}
		try
		{
			IMqttClient? client = _client;
			if (client != null && client.IsConnected)
			{
				_client.DisconnectAsync().WaitAsync(DisposeDrainTimeout).GetAwaiter()
					.GetResult();
			}
		}
		catch (Exception ex2)
		{
			Logger.WriteLine("MQTT disconnect failed: " + ex2.Message);
		}
		lock (_gpuOverclockLock)
		{
			_gpuOverclock?.Dispose();
			_gpuOverclock = null;
		}
		if (_elevatedGpuOverclockApplier is IDisposable disposable)
		{
			try
			{
				disposable.Dispose();
			}
			catch (Exception ex3)
			{
				Logger.WriteLine("Elevated GPU applier dispose failed: " + ex3.Message);
			}
		}
		_client?.Dispose();

		// （否则可能在释放之后还来一次读）。
		_legacyTimer?.Dispose();
		_legacyTimer = null;
		_legacyMifs?.Dispose();
		_legacyMifs = null;
		_ip3Wmi?.Dispose();
		_ip3Wmi = null;

		RestoreBaolongdaFanFirmwareControl();
		_baolongda?.Dispose();
		_baolongda = null;
		DataChanged = null;
		ConnectionReady = null;
		StateChanged = null;
		ModeChanged = null;
		CurveUpdated = null;
		GpuModeChanged = null;
		CustomModeChanged = null;
		CloseTimerChanged = null;
		LcChanged = null;
		CapabilitiesChanged = null;
		RawMessageObserved = null;
		if (flag)
		{
			try
			{
				_connectLock.Dispose();
			}
			catch (Exception ex4)
			{
				Logger.WriteLine("Dispose: _connectLock: " + ex4.Message);
			}
		}
		TryDisposeGate(_controlLock, "_controlLock");
	}

	private static void TryDisposeGate(SemaphoreSlim gate, string name)
	{
		try
		{
			if (gate.Wait(DisposeDrainTimeout))
			{
				gate.Dispose();
				return;
			}
			Logger.WriteLine($"Dispose: {name} is still held after {DisposeDrainTimeout.TotalSeconds:0}s; leaving it undisposed");
		}
		catch (Exception ex)
		{
			Logger.WriteLine("Dispose: can't drain " + name + ": " + ex.Message);
		}
	}

	private static int OptionalInt(JObject o, string key, int fallback)
	{
		JToken value = o.GetValue(key, StringComparison.OrdinalIgnoreCase);
		if (value == null || value.Type == JTokenType.Null)
		{
			return fallback;
		}
		return ParseOptionalInt(value.ToString()) ?? fallback;
	}

	private static float OptionalFloat(JObject o, string key, float fallback)
	{
		JToken value = o.GetValue(key, StringComparison.OrdinalIgnoreCase);
		if (value == null || value.Type == JTokenType.Null)
		{
			return fallback;
		}
		return float.TryParse(value.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float r) ? r : fallback;
	}

	private static string[] TryParseMacArray(string text)
	{
		try
		{
			return (from token in JArray.Parse(text)
				select token?.ToString() into mac
				where !string.IsNullOrWhiteSpace(mac)
				select mac).Cast<string>().ToArray();
		}
		catch (JsonException)
		{
			return Array.Empty<string>();
		}
	}

	private void UpdateGpuOffsetRanges(JObject o)
	{
		GpuCoreOffsetMinimum = OptionalInt(o, GpuCoreOffsetMinimum, "GPU_CoreClockOffsetMinimumHWOC", "GPU_CoreClockOffsetMinimum", "GpuCoreClockOffsetMinimum", "GpuCoreClockOffsetMin");
		GpuCoreOffsetMaximum = OptionalInt(o, GpuCoreOffsetMaximum, "GPU_CoreClockOffsetMaximumHWOC", "GPU_CoreClockOffsetMaximum", "GpuCoreClockOffsetMaximum", "GpuCoreClockOffsetMax");
		GpuMemoryOffsetMinimum = OptionalInt(o, GpuMemoryOffsetMinimum, "GPU_MemoryClockOffsetMinimumHWOC", "GPU_MemoryClockOffsetMinimum", "GpuMemoryClockOffsetMinimum", "GpuMemoryClockOffsetMin");
		GpuMemoryOffsetMaximum = OptionalInt(o, GpuMemoryOffsetMaximum, "GPU_MemoryClockOffsetMaximumHWOC", "GPU_MemoryClockOffsetMaximum", "GpuMemoryClockOffsetMaximum", "GpuMemoryClockOffsetMax");
	}

	private static int OptionalInt(JObject o, int fallback, params string[] keys)
	{
		foreach (string propertyName in keys)
		{
			JToken value = o.GetValue(propertyName, StringComparison.OrdinalIgnoreCase);
			if (value != null && value.Type != JTokenType.Null)
			{
				int? num = ParseOptionalInt(value.ToString());
				if (num.HasValue)
				{
					return num.Value;
				}
			}
		}
		return fallback;
	}

	public int TccTargetToRaw(int target)
	{
		return ModeDetailEncoding.TccOffset(TjMax, target);
	}

	public int TccTargetFromRaw(int offset)
	{
		return ModeDetailEncoding.TccOffset(TjMax, offset);
	}

	private static bool HasField(JObject o, string key)
	{
		return o.GetValue(key, StringComparison.OrdinalIgnoreCase) != null;
	}

	internal static bool HasUsablePowerValue(JObject o, string key)
	{
		return OptionalUsablePowerValue(o, key, -1) > 0;
	}

	internal static int OptionalUsablePowerValue(JObject o, string key, int fallback)
	{
		JToken value = o.GetValue(key, StringComparison.OrdinalIgnoreCase);
		if (value == null || value.Type == JTokenType.Null)
		{
			return fallback;
		}
		int? num = ParseOptionalInt(value.ToString());
		if (!num.HasValue || num.GetValueOrDefault() <= 0)
		{
			return fallback;
		}
		return num.Value;
	}

	internal static int FirstUsablePowerValue(JObject o, int fallback, params string[] keys)
	{
		foreach (string key in keys)
		{
			int num = OptionalUsablePowerValue(o, key, -1);
			if (num > 0)
			{
				return num;
			}
		}
		return fallback;
	}

	private static JToken? FirstField(JObject o, params string[] keys)
	{
		foreach (string propertyName in keys)
		{
			JToken value = o.GetValue(propertyName, StringComparison.OrdinalIgnoreCase);
			if (value != null && value.Type != JTokenType.Null)
			{
				return value;
			}
		}
		return null;
	}

	private static bool? FirstOptionalBool(JObject o, params string[] keys)
	{
		foreach (string key in keys)
		{
			bool? result = OptionalBool(o, key);
			if (result.HasValue)
			{
				return result;
			}
		}
		return null;
	}

	private static bool? ParseColorCalibrationSwitch(JToken? token)
	{
		if (token == null)
		{
			return null;
		}
		bool? result = ParseFlexibleBool(token.ToString());
		if (result.HasValue)
		{
			return result;
		}
		string text = token.ToString() ?? "";
		if (text.Contains("OFF", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		if (text.Contains("ON", StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		return null;
	}

	private static int ParseColorCalibrationMode(JToken? token)
	{
		if (token == null)
		{
			return 0;
		}
		if (int.TryParse(token.ToString(), out var result))
		{
			return result;
		}
		string text = token.ToString() ?? "";
		if (text.Contains("sRGB", StringComparison.OrdinalIgnoreCase))
		{
			return 2;
		}
		if (text.Contains("P3", StringComparison.OrdinalIgnoreCase))
		{
			return 3;
		}
		if (text.Contains("Adobe", StringComparison.OrdinalIgnoreCase))
		{
			return 4;
		}
		return text.Contains("Default", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
	}

	private static bool? OptionalBool(JObject o, string key)
	{
		JToken value = o.GetValue(key, StringComparison.OrdinalIgnoreCase);
		if (value == null || value.Type == JTokenType.Null)
		{
			return null;
		}
		return ParseFlexibleBool(value.ToString());
	}

	internal static bool? ParseFlexibleBool(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return null;
		}
		string text2 = text.Trim();
		if (bool.TryParse(text2, out var result))
		{
			return result;
		}
		if (int.TryParse(text2, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result2))
		{
			return result2 != 0;
		}
		StringBuilder stringBuilder = new StringBuilder(text2.Length);
		string text3 = text2;
		foreach (char c in text3)
		{
			bool flag;
			switch (c)
			{
			case ' ':
			case '-':
			case '.':
			case '_':
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (!flag)
			{
				stringBuilder.Append(char.ToUpperInvariant(c));
			}
		}
		switch (stringBuilder.ToString())
		{
		case "OPEN":
		case "TRUE":
		case "YES":
		case "Y":
		case "ON":
		case "ENABLE":
		case "ENABLED":
		case "SUPPORT":
		case "AVAILABLE":
		case "SUPPORTED":
		case "SUPPORTS":
			return true;
		case "NONE":
		case "OFF":
		case "N":
		case "NO":
		case "CLOSED":
		case "DISABLE":
		case "UNSUPPORT":
		case "DISABLED":
		case "CLOSE":
		case "FALSE":
		case "NONSUPPORT":
		case "NOTSUPPORT":
		case "UNAVAILABLE":
		case "UNSUPPORTED":
		case "NOTSUPPORTS":
		case "NOTSUPPORTED":
			return false;
		default:
			return null;
		}
	}

	private static bool IsAdjustable(int minimum, int maximum)
	{
		if (minimum >= 0)
		{
			return maximum > minimum;
		}
		return false;
	}

	private static bool IsOffsetAdjustable(int minimum, int maximum)
	{
		return maximum > minimum;
	}

	private (int Minimum, int Maximum) GetMergedGpuOffsetRange(bool core)
	{
		int num = ((!core) ? (-1000) : 0);
		int num2 = (core ? 250 : 2000);
		if (!GcuOffsetChannelUsable)
		{
			if (!TryGetDirectOffsetRange(core, out GpuClockOffsetRange range))
			{
				return (Minimum: -1, Maximum: -1);
			}
			return (Minimum: range.Minimum, Maximum: range.Maximum);
		}
		if (!_isProcessElevated())
		{
			return (Minimum: num, Maximum: num2);
		}
		if (!TryGetDirectOffsetRange(core, out GpuClockOffsetRange range2))
		{
			return (Minimum: num, Maximum: num2);
		}
		return (Minimum: Math.Min(range2.Minimum, num), Maximum: Math.Max(range2.Maximum, num2));
	}

	private static bool IsTelemetryTopic(string topic)
	{
		switch (topic)
		{
		case "System/CpuInfo":
		case "System/GpuInfo":
		case "System/MemoryInfo":
		case "System/FanInfo":
		case "System/BatteryInfo":
			return true;
		default:
			return false;
		}
	}

	private static bool IsCapabilityStatusTopic(string topic)
	{
		switch (topic)
		{
		case "HidLightbar/Status":
		case "HidLightbar_Logo/Status":
		case "Keyboard/Status":
		case "BT_LC/Status":
		case "Fan/Table":
		case "GPUDevice/Status":
		case "Settings/DeviceSwitchItemStatus":
		case "Setting/Status":
		case "Fan/Status":
		case "LCHWOC/Status":
			return true;
		default:
			return false;
		}
	}
}
