using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MROToolkit.Battery;
using MROToolkit.Diagnostics;
using MROToolkit.Gpu;
using MROToolkit.Hardware;

namespace MROToolkit;

public static class HardwareControl
{
	[StructLayout(LayoutKind.Sequential)]
	private struct MemoryStatusEx
	{
		public uint Length;
		public uint MemoryLoad;
		public ulong TotalPhys;
		public ulong AvailPhys;
		public ulong TotalPageFile;
		public ulong AvailPageFile;
		public ulong TotalVirtual;
		public ulong AvailVirtual;
		public ulong AvailExtendedVirtual;
	}

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

	/// <summary>本地系统内存（WUJIE 这类 GCU 不推内存字段时兜底）。</summary>
	internal static bool TryGetLocalRam(out int usagePercent, out int usedMb)
	{
		usagePercent = -1;
		usedMb = -1;
		try
		{
			MemoryStatusEx status = new() { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
			if (!GlobalMemoryStatusEx(ref status) || status.TotalPhys == 0)
			{
				return false;
			}
			ulong used = status.TotalPhys - Math.Min(status.TotalPhys, status.AvailPhys);
			usagePercent = (int)Math.Clamp((long)(used * 100 / status.TotalPhys), 0, 100);
			usedMb = (int)Math.Min(used / 1048576UL, int.MaxValue);
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static int _lhmCpuTempLogged;

	private static int _acpiCpuTempLogged;

	private static readonly ThermalZoneSampler ThermalZone = new();
	private static int _thermalZoneCelsius;

	internal static int ThermalZoneCelsius => Volatile.Read(ref _thermalZoneCelsius);

	private static int _gpuTempNoneLogged;

	private static long _gpuTempExternalGoodTick;

	private const int GpuTempKeepAliveLimitMs = 30000;

	private static int _gpuTempKeepAliveState;

	private static int _gpuTempFacadeWritten;
	private static bool _preferIntegratedGpu;
	private static IntegratedGpuUsageSampler? _integratedGpuUsageSampler;

	public static int cpuTemp;

	private static long _cpuTempUpdatedTick;

	internal static readonly TimeSpan CpuTempFreshAge = TimeSpan.FromMilliseconds(10000.0);

	internal static long CpuTempAgeMs
	{
		get
		{
			long tick = Interlocked.Read(in _cpuTempUpdatedTick);
			if (tick == 0L)
			{
				return -1L;
			}
			return Environment.TickCount64 - tick;
		}
	}

	internal static bool CpuTempIsFresh(TimeSpan maximumAge)
	{
		long tick = Interlocked.Read(in _cpuTempUpdatedTick);
		if (tick == 0L)
		{
			return false;
		}
		return Environment.TickCount64 - tick <= (long)maximumAge.TotalMilliseconds;
	}

	private static int _cpuTempNoneLogged;

	private static string _cpuTempSourceLogged = "";

	private static int _cpuTempLastLoggedValue = -1;

	private static int _cpuTempLastFunc22Celsius = -1;
	private static int _cpuTempVendorWatchValue = -1;
	private static long _cpuTempVendorWatchSinceTick;

	private static int _cpuTempLhmWatchValue = -1;

	private static long _cpuTempLhmWatchSinceTick;

	private static int _cpuTempLhmWatchAcpi = -1;

	private static int _cpuTempLhmSuspect;

	private static int _cpuTempCrossPrevAcpi = -1;

	private static int _cpuTempCrossPrevLhm = -1;

	private static string _cpuTempLhmRawKey = "";

	internal const long CpuTempLhmWatchMinUnchangedMs = 180000L;

	internal const int CpuTempLhmWatchAcpiDeltaCelsius = 2;

	internal static string CpuTempSourceName => _cpuTempSourceLogged;

	internal static bool CpuTempLhmSuspect => Volatile.Read(ref _cpuTempLhmSuspect) == 1;

	internal static int CpuTempLastFunc22Celsius => Volatile.Read(ref _cpuTempLastFunc22Celsius);

	public static int? cpuUsage;

	public static int? cpuFan;

	public static int cpuFanRPM;

	public static int gpuTemp;

	public static int? gpuUsage;

	private static long _cpuUsageUpdatedTick;

	private static long _gpuUsageUpdatedTick;

	private static string _cpuUsageSource = "";

	private static string _gpuUsageSource = "";

	private static string _gpuUsageEngine = "";

	private static int _cpuUsageIntervalMs;

	private static int _gpuUsageIntervalMs;

	internal static readonly TimeSpan UsageFreshAge = TimeSpan.FromMilliseconds(10000.0);

	internal static string CpuUsageSource => _cpuUsageSource;

	internal static string GpuUsageSource => _gpuUsageSource;

	internal static string GpuUsageEngine => _gpuUsageEngine;

	internal static int CpuUsageIntervalMs => _cpuUsageIntervalMs;

	internal static int GpuUsageIntervalMs => _gpuUsageIntervalMs;

	internal static long CpuUsageAgeMs => UsageAgeMs(Interlocked.Read(in _cpuUsageUpdatedTick));

	internal static long GpuUsageAgeMs => UsageAgeMs(Interlocked.Read(in _gpuUsageUpdatedTick));

	internal static bool CpuUsageIsFresh(TimeSpan maximumAge)
	{
		return UsageIsFresh(Interlocked.Read(in _cpuUsageUpdatedTick), maximumAge);
	}

	internal static bool GpuUsageIsFresh(TimeSpan maximumAge)
	{
		return UsageIsFresh(Interlocked.Read(in _gpuUsageUpdatedTick), maximumAge);
	}

	private static long UsageAgeMs(long tick)
	{
		return (tick == 0L) ? (-1L) : (Environment.TickCount64 - tick);
	}

	private static bool UsageIsFresh(long tick, TimeSpan maximumAge)
	{
		if (tick == 0L)
		{
			return false;
		}
		return Environment.TickCount64 - tick <= (long)maximumAge.TotalMilliseconds;
	}

	internal static bool CpuUsageUsingSystemTimesFallback
	{
		get
		{
			CpuUsageSampler sampler = Volatile.Read(ref cpuUsageSampler);
			return sampler != null && sampler.UsingSystemTimesFallback;
		}
	}

	public static int? gpuFan;

	public static int gpuFanRPM;

	public static int? midFan;

	public static int cpuFrequency;

	/// <summary>本轮采样是否已由性能计数器给出实时频率（厂商报文不该覆盖它）。</summary>
	private static bool cpuFreqLiveThisRound;

	/// <summary>上次记录的频率来源，用于"换源才写日志"。</summary>
	private static string _cpuFreqSource = "";

	/// <summary>频率来源/数值日志：换源立刻写，同源同值时每分钟一条，避免每秒刷屏。</summary>
	private static void NoteCpuFreqSource(string source, int mhz)
	{
		string line = "[cpu-freq] 源=" + source + " " + mhz + "MHz";
		if (!string.Equals(_cpuFreqSource, source, StringComparison.Ordinal))
		{
			_cpuFreqSource = source;
			Logger.WriteLine(line);
			return;
		}
		Logger.WriteLineThrottled("cpu-freq", line, 60000);
	}

	public static int gpuCoreFreq;

	/// <summary>显存频率（MHz；0 = 未知）。由本地采样泵刷新，界面只读快照。</summary>
	public static int gpuMemoryClockMhz;

	public static float? cpuPower;

	public static float? gpuPower;

	public static int? ramUsage;

	public static int? ramUsedMb;

	public static int? vramUsage;

	public static int? vramUsedMb;

	public static int batteryCapacity;

	public static int batteryCharge;

	public static decimal batteryHealth = -1m;

	private static object? _batteryRateSnapshot;
	private static int _batteryRateReading;
	public static decimal? batteryRate => (decimal?)System.Threading.Volatile.Read(ref _batteryRateSnapshot);

	public static bool chargeWatt;

	internal static Func<decimal?> batteryRateReader = ReadBatteryStatusWatts;

	internal const int BatteryRateRefreshIntervalMs = 5000;

	private static long _lastBatteryRateRead;

	public static LhmMonitor? lhm;

	private static bool DutyMatchesRpm(int percent, int rpm)
	{
		if (percent < 0 || rpm < 0)
		{
			return true;
		}
		// 0% 是有效读数（风扇降速/停转瞬间也会短暂出现），不再因此判为不可信。
		if (percent >= 40 && rpm == 0)
		{
			return false;
		}
		return true;
	}
	internal static void ApplyWujieFanDuty(MechrevoHw hw, int mainRpm, int secondaryRpm)
	{
		// 这一路失败时会退到更贵的多字节读取：反复失败同样走阶梯退避。
		if (MROToolkit.Hardware.ReadFailureBackoff.ShouldSkip("wujie-ec-duty"))
		{
			return;
		}
		try
		{
			// 同一句柄内一次读两个地址，避免两次独立打开之间被固件改写（撕裂）。
			bool dutyRead = AcpiDriverEc.TryReadMany(new[] { 0x75B, 0x75C }, out byte[] dutyPair);
			byte rawCpu = dutyRead ? dutyPair[0] : (byte)0xFF;
			byte rawGpu = dutyRead ? dutyPair[1] : (byte)0xFF;
			if (dutyRead)
			{
				if (rawCpu != 0xFF && rawGpu != 0xFF && rawCpu <= 200 && rawGpu <= 200)
				{
					int cpuPercent = Math.Clamp(rawCpu / 2, 0, 100);
					int gpuPercent = Math.Clamp(rawGpu / 2, 0, 100);

					// 保留上一次的有效值，否则界面会出现「4800 RPM · 0%」。
					if (cpuPercent == 0 && mainRpm > 1500)
					{
						cpuPercent = -1;
					}
					if (gpuPercent == 0 && secondaryRpm > 1500)
					{
						gpuPercent = -1;
					}
					// 合理性校验：占空比与转速互相矛盾时不采信（该值的探测曾出现"0% 但 1870rpm"）。
					if (!DutyMatchesRpm(cpuPercent, mainRpm))
					{
						cpuPercent = -1;
					}
					if (!DutyMatchesRpm(gpuPercent, secondaryRpm))
					{
						gpuPercent = -1;
					}
					if (cpuPercent >= 0 || gpuPercent >= 0)
					{
						hw.ApplyWujieFanDuty(cpuPercent, gpuPercent);
					}
					Logger.WriteLineIfChanged("wujie-ec-duty",
						"[fan] 无界 EC 占空比（0x75B/0x75C）：主扇(CPU)=" + rawCpu + "/200 ⇒ " + (rawCpu / 2) + "%"
						+ " · 副扇(GPU)=" + rawGpu + "/200 ⇒ " + (rawGpu / 2) + "%");
					MROToolkit.Hardware.ReadFailureBackoff.NoteSuccess("wujie-ec-duty");
					return;
				}
				Logger.WriteLineIfChanged("wujie-ec-duty-bad",
					"[fan] 无界 EC 占空比不可用：0x75B=0x" + rawCpu.ToString("X2") + " · 0x75C=0x" + rawGpu.ToString("X2") + "（填充值/越界，不显示百分比）");
				return;
			}
		}
		catch
		{
		}
		if (MROToolkit.Hardware.WujieFanEc.TryReadState(out _, out int wjDuty1, out int wjDuty2,
			out _, out _, out _, out _))
		{
			MROToolkit.Hardware.ReadFailureBackoff.NoteSuccess("wujie-ec-duty");
			int wjCpuDuty = wjDuty1 >= 0 ? Math.Clamp(wjDuty1 * 100 / 200, 0, 100) : -1;
			int wjGpuDuty = wjDuty2 >= 0 ? Math.Clamp(wjDuty2 * 100 / 200, 0, 100) : -1;
			hw.ApplyWujieFanDuty(wjCpuDuty, wjGpuDuty);
		}
		else
		{
			MROToolkit.Hardware.ReadFailureBackoff.NoteFailure("wujie-ec-duty");
		}
	}
	private static readonly object lhmLock = new object();

	private static CpuPowerSampler? cpuPowerSampler;

	// CPU 功耗：LHM 的 Package 传感器在部分机型上会固定不刷新；用 Energy Meter 交叉校验。
	private static float? _cpuPowerLastLhm;
	private static int _cpuPowerLhmSameCount;
	private static bool _cpuPowerUseEnergyMeter;
	private static int _cpuPowerEnergyMissing;

	private static CpuFrequencySampler? cpuFreqSampler;

	private static CpuUsageSampler cpuUsageSampler;

	// 事故依据：.NET Runtime 事件 1026 + Application Error 1000 的堆栈为
	//   LibreHardwareMonitor.Interop.NvidiaML.NvmlDeviceGetPowerUsage(NvmlDevice)   ← 出错模块 coreclr.dll，异常代码 0xc0000005
	//   ← LibreHardwareMonitor.Hardware.Gpu.NvidiaGpu.Update() ← LhmMonitor.Update()
	//   ← HardwareControl.RefreshLocalMonitoring() ← SampleLocalPower()
	//   ← CustomModeForm.UpdatePowerWallVerdict() ← 构造函数里挂的 2s Timer（消息循环）
	// 即：崩在「自定义窗功耗墙判定 → 本地功耗采样 → LHM/NVML」这条链上，与 NVAPI/OC 无关。
	// 本文件提供 (a) 异常防护 (b) 句柄自愈 (c) 降级不致命 (d) 生命周期 (e) 降频 的调用侧实现。

	/// <summary>(a) 采样步骤连续失败到该阈值就视为硬失败。</summary>
	internal const int SamplingFailureThreshold = 3;

	/// <summary>(b) 最多重建几次（NVML 重置 + LHM 监控对象重建），之后进入隔离降级。</summary>
	internal const int MaxRebuildAttempts = 4;

	/// <summary>(c) 降级隔离后自动重试的起始间隔（翻倍退避，上限 10 分钟）。</summary>
	internal const long QuarantineBaseMs = 120000L;

	internal const long QuarantineMaxMs = 600000L;

	private static int _samplingFailures;

	private static int _rebuildAttempts;

	private static long _nextRebuildAtTicks;

	private static int _lhmRebuildInFlight;

	private static bool _localSamplingQuarantined;

	private static long _quarantineUntilTicks;

	private static long _quarantineMs = 120000L;

	private static string _quarantineReason = "";

	//   20:36:25.934 最后一条「GPU 温度（非 GCU 来源）… 45℃」（NVML）
	//   20:36:38.495 遥测行 GPU 温度第一次变成「—」
	//   20:36:29 → 20:40:32 的每一帧遥测：CPU 功率恒 29 W、GPU 功率恒 10 W（4 分钟一位小数都没动），
	//     而同一行的 CPU 温度（60→62）与风扇转速一直在变
	// ⇒ 不是读数错了，是**本地采样链停了**：`RefreshLocalMonitoringCore` 以前只有两个驱动 ——
	//   ① `CustomModeForm._powerWallTimer`（2 s · `Enabled = Visible` ⇒ **页面一关就停**）
	//   ② 悬浮窗 1 s Timer（默认不开）
	//   主界面那个常驻 2 s 遥测定时器（`SettingsForm.RefreshSensors`）**只读不采**
	// ⇒ ① `_gpuInfoReceivedAt` 不再刷新 ⇒ 6 s 后 `TelemetryTemp` 按新鲜度判据把它画成「—」；
	//   ② `cpuPower`/`gpuPower` 是静态字段、**没有任何新鲜度闸门** ⇒ 冻结值被当实时值一直显示。
	// 修法：① 加**与界面无关**的常驻采样泵（本组字段）；② 给功耗加**新鲜度闸门**（见 `LocalPowerIsFresh`）。

	private static bool _localMonitoringEnabled;
	private static bool _localTemperatureOnly;
	private static bool _localSamplingSuspended;
	private static int _localSamplingResumeRevision;
	private static int _localMonitoringRevision;

	private static System.Threading.Timer _localSamplingPump;

	private static int _localSamplingPumpInFlight;

	// 记开始时刻，超过 15s 判卡死并强制放闸（旧线程可能仍阻塞，但至少泵能活过来并留证据）。
	private static long _localSamplingPumpStartedTick;

	// 因此首次判定卡死就隔离 NVML 并停用采样泵（CPU 温度仍有 SettingsForm 的传感器定时器）。
	private static int _localSamplingPumpQuarantined;

	private static long _lastLocalSampleTick;

	private static long _lastPowerRefreshTick;

	private const int LocalSamplingPumpIntervalMs = 2500;

	/// <summary>没有配置时的采样/刷新默认间隔（ms）。设置界面与悬浮窗的默认值必须与这里一致。</summary>
	internal const int DefaultSampleIntervalMs = 2000;

	/// <summary>采样泵周期的安全下限（ms）：0.5 s 已到「够用但不再往下」的边界。</summary>
	internal const int LocalSampleIntervalMinMs = 500;

	/// <summary>采样泵周期的安全上限（ms）：必须小于 <see cref="MechrevoHw.FanInfoMaximumAge"/>（6 s）。</summary>
	internal const int LocalSampleIntervalMaxMs = 4500;

	private static int _localSampleIntervalMs = LocalSamplingPumpIntervalMs;

	/// <summary>采样泵当前周期（ms）。</summary>
	internal static int LocalSampleIntervalMs => Volatile.Read(in _localSampleIntervalMs);

	/// <summary>
	/// 按界面「刷新间隔」设置调整采样泵周期（夹在安全范围内）。
	/// <para>界面读数本身只跟快照变化走，这里改的是"多久真去采一次硬件"。</para>
	/// </summary>
	internal static void SetLocalSampleInterval(int milliseconds)
	{
		int clamped = Math.Clamp(milliseconds, LocalSampleIntervalMinMs, LocalSampleIntervalMaxMs);
		Volatile.Write(ref _localSampleIntervalMs, clamped);
		try
		{
			_localSamplingPump?.Change(clamped, clamped);
		}
		catch (ObjectDisposedException)
		{
			// 泵已停（息屏/退出）⇒ 下次启动会按新值建。
		}
		Logger.WriteLine("[sample] 采样周期 ⇒ " + clamped + " ms"
			+ (clamped == milliseconds ? "" : "（请求 " + milliseconds + " ms，已按 " + LocalSampleIntervalMinMs + "-" + LocalSampleIntervalMaxMs + " ms 夹取）"));
	}

	private const int LocalSamplingPumpIdleGuardMs = 2000;

	internal static readonly TimeSpan LocalPowerFreshAge = TimeSpan.FromMilliseconds(10000.0);

	internal static readonly PowerWallVerifier powerWall = new PowerWallVerifier();

	public static bool readFans;

	public static bool readUsage;

	public static bool readMemory;

	public static bool readPower;

	public static bool readBattery;

	public static IGpuControl? GpuControl => null;

	private static BatteryStatusReading? _batteryStatus;

	internal const int PowerInputReadTimeoutMs = 250;

	private static PowerInputSampler _powerInputSampler = CreatePowerInputSampler();

	private static int _powerInputRefreshing;

	internal static BatteryStatusReading? BatteryStatus => Volatile.Read(in _batteryStatus);

	internal static PowerInputSample? PowerInput => Volatile.Read(in _powerInputSampler).Current;

	private static decimal? ReadBatteryStatusWatts()
	{
		BatteryStatusReading? reading = BatteryRateReader.ReadStatus();
		Volatile.Write(ref _batteryStatus, reading);
		return BatteryRateReader.FromMilliwatts(reading?.RateMilliwatts);
	}

	private static PowerInputSampler CreatePowerInputSampler()
	{
		return new PowerInputSampler(() => MechrevoService.EcReadTransportFactory(), () => SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online, PowerInputDecodeEnabled);
	}

	internal static bool PowerInputDecodeEnabled()
	{

		// 读取失败由采样器回退为 ExternalUnknown，不误报具体供电方式。
		return true;
	}

	internal static void RefreshPowerInput(bool force = false)
	{
		PowerInputSampler sampler = Volatile.Read(in _powerInputSampler);
		if (!sampler.NeedsRefresh(force) || Interlocked.CompareExchange(ref _powerInputRefreshing, 1, 0) != 0)
		{
			return;
		}
		Task task;
		try
		{
			task = Task.Run(() =>
			{
				try
				{
					sampler.Refresh(force);
				}
				catch (Exception ex)
				{
					Logger.WriteLineIfChanged("power-input", "Power input refresh failed: " + ex.Message);
				}
				finally
				{
					Interlocked.Exchange(ref _powerInputRefreshing, 0);
				}
			});
		}
		catch
		{
			Interlocked.Exchange(ref _powerInputRefreshing, 0);
			return;
		}
		try
		{
			task.Wait(250);
		}
		catch
		{
		}
	}

	internal static void RefreshBatteryRate(bool force = false)
	{
		if (System.Threading.Interlocked.CompareExchange(ref _batteryRateReading, 1, 0) != 0) return;
		try
		{
			long now = Environment.TickCount64;
			if (!force && now - _lastBatteryRateRead < 5000) return;
			_lastBatteryRateRead = now;
			object? sample = batteryRateReader();
			System.Threading.Volatile.Write(ref _batteryRateSnapshot, sample);
		}
		finally
		{
			System.Threading.Volatile.Write(ref _batteryRateReading, 0);
		}
	}

	public static void EnableLocalMonitoring() => SetLocalMonitoringDemand(display: true, temperature: false);

	internal static void SetLocalMonitoringDemand(bool display, bool temperature)
	{
		lock (lhmLock)
		{
			if (!display && !temperature)
			{
				DisableLocalMonitoring();
				return;
			}
			bool temperatureOnly = !display;
			if (_localMonitoringEnabled && _localTemperatureOnly == temperatureOnly)
				return;
			if (_localMonitoringEnabled)
				DisableLocalMonitoring();
			_localTemperatureOnly = temperatureOnly;
			if (lhm == null)
			{
				lhm = new LhmMonitor(temperatureOnly);
			}
			if (display && cpuPowerSampler == null)
			{
				cpuPowerSampler = new CpuPowerSampler();
			}
			if (display && cpuFreqSampler == null)
			{
				cpuFreqSampler = new CpuFrequencySampler();
			}

			if (display && cpuUsageSampler == null)
			{
				cpuUsageSampler = new CpuUsageSampler();
			}
			// 重新启用监控时清掉上一次的降级状态。
			_localSamplingQuarantined = false;
			_quarantineUntilTicks = 0L;
			_quarantineMs = QuarantineBaseMs;
			_rebuildAttempts = 0;
			_nextRebuildAtTicks = 0L;
			Interlocked.Exchange(ref _samplingFailures, 0);

			_localMonitoringEnabled = true;
			StartLocalSamplingPumpLocked();
		}
	}

	public static void DisableLocalMonitoring()
	{
		lock (lhmLock)
		{

			_localMonitoringEnabled = false;
			_localMonitoringRevision++;
			StopLocalSamplingPumpLocked();
			ThermalZone.Dispose();
			Volatile.Write(ref _thermalZoneCelsius, 0);

			// 之后即便还有残留的定时器 tick 落到 RefreshLocalMonitoring，也只会看到 lhm == null 直接早退，
			// 绝不会在监控对象已释放后继续采样。
			LhmMonitor? lhmMonitor = lhm;
			lhm = null;
			lhmMonitor?.Dispose();
			cpuPowerSampler?.Dispose();
			cpuPowerSampler = null;
			cpuFreqSampler?.Dispose();
			cpuFreqSampler = null;

			cpuUsageSampler?.Dispose();
			cpuUsageSampler = null;
			_integratedGpuUsageSampler = null;
			cpuPower = (gpuPower = null);
			vramUsedMb = (vramUsage = null);
			Volatile.Write(ref _displaySensorSnapshot, EmptyLocalSnapshot);
		}
	}

	private static void StartLocalSamplingPumpLocked()
	{
		if (Program.UiAuditMode || _localSamplingSuspended || _localSamplingPump != null)
		{
			return;
		}
		Interlocked.Exchange(ref _lastLocalSampleTick, 0L);
		// 启动周期跟随界面设置；没有配置时默认 2 s（界面那三处默认值必须一致）。
		int interval = Math.Clamp(AppConfig.Get("overlay_interval_ms", DefaultSampleIntervalMs),
			LocalSampleIntervalMinMs, LocalSampleIntervalMaxMs);
		Volatile.Write(ref _localSampleIntervalMs, interval);
		_localSamplingPump = new System.Threading.Timer(LocalSamplingPumpTick, null, 0, interval);
		Logger.WriteLine($"[pump] 本地采样已启动 · 间隔={interval}ms · 仅 CPU 温度={_localTemperatureOnly}");
	}

	internal static void SuspendLocalSamplingForDisplayOff()
	{
		lock (lhmLock)
		{
			_localSamplingSuspended = true;
			_localSamplingResumeRevision++;
			StopLocalSamplingPumpLocked();
		}
		Logger.WriteLine("[pump] 显示器关闭 ⇒ 暂停本地采样泵（避免 GPU 进 D3/驱动重置期原生调用）");
	}

	internal static void ResumeLocalSamplingAfterDisplayOn()
	{
		if (Volatile.Read(in _localSamplingPumpQuarantined) != 0)
		{
			Logger.WriteLine("[pump] 采样泵已被隔离（本进程曾检测到卡死）⇒ 显示器打开后不重建");
			return;
		}
		int revision;
		lock (lhmLock)
		{
			revision = ++_localSamplingResumeRevision;
		}
		_ = Task.Run(async delegate
		{
			await Task.Delay(15000).ConfigureAwait(continueOnCapturedContext: false);
			if (Volatile.Read(in _localSamplingPumpQuarantined) != 0)
			{
				return;
			}
			lock (lhmLock)
			{
				if (revision != _localSamplingResumeRevision)
					return;
				_localSamplingSuspended = false;
				if (Volatile.Read(in _localMonitoringEnabled))
				{
					StartLocalSamplingPumpLocked();
				}
			}
		});
	}

	private static void StopLocalSamplingPumpLocked()
	{
		System.Threading.Timer pump = _localSamplingPump;
		_localSamplingPump = null;

		pump?.Dispose();
	}

	private static void LocalSamplingPumpTick(object state)
	{
		if (Interlocked.CompareExchange(ref _localSamplingPumpInFlight, 1, 0) != 0)
		{
			SensorPollingCounters.Increment(SensorPollingMetric.PumpBusySkips);

			// 原样 return 会让泵永久静默。15s 还没回来 ⇒ 判定卡死，强制放闸重试并留一行证据。
			long stuckSince = Interlocked.Read(in _localSamplingPumpStartedTick);
			if (stuckSince != 0L && Environment.TickCount64 - stuckSince > 15000L)
			{

				// 最终仍在 21:12 以 0xc0000005 终止。⇒ 首次卡死就隔离 NVML + 停泵，不再产生新原生调用。
				Interlocked.Exchange(ref _localSamplingPumpInFlight, 0);
				Interlocked.Exchange(ref _localSamplingPumpStartedTick, 0L);
				Interlocked.Exchange(ref _localSamplingPumpQuarantined, 1);
				System.Threading.Timer stuckPump = _localSamplingPump;
				stuckPump?.Change(Timeout.Infinite, Timeout.Infinite);
				Logger.WriteError("[pump] 采样泵回调超过 15 s 未返回 ⇒ 判定原生调用卡死；已隔离 NVML 并停用采样泵（本进程不再重试）");
				NvmlHelper.QuarantineAfterNativeHang("采样泵回调卡死（>15s 未返回）");
				return;
			}
			return;
		}
		Interlocked.Exchange(ref _localSamplingPumpStartedTick, Environment.TickCount64);
		try
		{
			if (!Volatile.Read(in _localMonitoringEnabled))
			{
				return;
			}
			long lastTick = Interlocked.Read(in _lastLocalSampleTick);
			if (lastTick != 0L && Environment.TickCount64 - lastTick < Math.Min(LocalSamplingPumpIdleGuardMs, LocalSampleIntervalMs))
			{
				SensorPollingCounters.Increment(SensorPollingMetric.PumpRecentSampleSkips);
				return;
			}

			SensorPollingCounters.Increment(SensorPollingMetric.PumpRounds);

			SampleLocalPowerCore(includeAuxiliary: false, fromSamplingPump: true);
		}
		catch
		{

		}
		finally
		{
			Interlocked.Exchange(ref _localSamplingPumpStartedTick, 0L);
			Interlocked.Exchange(ref _localSamplingPumpInFlight, 0);
		}
	}

	internal static bool LocalPowerIsFresh(TimeSpan maximumAge)
	{
		long tick = Interlocked.Read(in _lastPowerRefreshTick);
		if (tick == 0L)
		{
			return false;
		}
		return Environment.TickCount64 - tick <= (long)maximumAge.TotalMilliseconds;
	}

	private static bool UsesLocalTongfangCpuTemperature(MechrevoHw hw) =>
		hw.IsTongfangFamily && !hw.IsNucUmiFamily && GcuEcMode.IsEcMode;

	private static void RefreshCpuTempFromLocalSources()
	{
		MechrevoHw hw;
		try
		{
			hw = Program.hw;
		}
		catch
		{
			return;
		}
		if (hw == null)
		{
			return;
		}

		LhmMonitor lhmMonitor = lhm;
		LhmMonitor.CpuTemperatureTier lhmTier = LhmMonitor.CpuTemperatureTier.None;
		int lhmCelsius = 0;
		string lhmSensor = "";
		string lhmUpdateKind = "无";
		if (lhmMonitor != null && !lhmMonitor.IsDisposed)
		{
			long beforeUpdateTicks = lhmMonitor.LastUpdateTicks;
			if (_localMonitoringEnabled && !_localSamplingQuarantined)
			{

				TryStep(lhmMonitor.Update, "lhm-update-cpu-temp", countsAsHealthFailure: false);
			}
			bool updatedThisCall = lhmMonitor.LastUpdateTicks != beforeUpdateTicks;
			lhmUpdateKind = (updatedThisCall ? "Update" : ("缓存(" + FormatAgeSeconds(lhmMonitor.LastUpdateAgeMs) + "前)"));
			float? fromLhm = lhmMonitor.CpuTemperature;
			if (fromLhm.HasValue && fromLhm.Value > 0f && fromLhm.Value < 120f)
			{
				lhmCelsius = (int)Math.Round(fromLhm.Value);
				lhmTier = lhmMonitor.CpuTemperatureSelectedTier;
				lhmSensor = lhmMonitor.CpuTemperatureSensorName;
			}

			LogLhmCpuTemperatureRaw(lhmMonitor, lhmUpdateKind, lhmCelsius, lhmSensor);
		}

		int vendorCelsius = 0;
		int func22Raw = -1;
		string func22Text;
		if (hw.UsesBaolongda)
		{
			if (BaolongdaWmi.VendorTemperatureUnsupported)
			{
				func22Raw = 0;
				func22Text = "22=不可用(30系已知)";
			}
			else
			{
				BaolongdaWmi wmi = hw.BaolongdaWmi;
				if (wmi != null)
				{
					try
					{
						if (wmi.TryReadCpuTemperature(out int vendor) && vendor > 0 && vendor < 120)
						{
							vendorCelsius = vendor;
							func22Raw = vendor;
							func22Text = $"22={vendor}℃";
						}
						else
						{
							func22Raw = 0;
							func22Text = "22=读不到/无效";
						}
					}
					catch (Exception ex)
					{
						func22Text = "22=异常";
						Logger.WriteLineIfChanged("cpu-temp-vendor-fail", "[cpu-temp] 厂商功能号 22 读取异常（转 LHM/ACPI）：" + ex.Message);
					}
				}
				else
				{
					func22Text = "22=无WMI对象";
				}
			}
		}
		else
		{
			func22Text = "22=不适用(非宝龙达)";
			// EC mode stores the selected local reading in CpuTemp for display.
			// Feeding it back into source selection would keep the first valid reading forever.
			vendorCelsius = !UsesLocalTongfangCpuTemperature(hw) && hw.CpuTemp > 0 ? hw.CpuTemp : 0;
		}
		Interlocked.Exchange(ref _cpuTempLastFunc22Celsius, func22Raw);
		int acpi = ThermalZone.Sample();
		Volatile.Write(ref _thermalZoneCelsius, acpi);

		NoteCpuTempCrossCheck(lhmCelsius, acpi);
		bool lhmSuspect = NoteCpuTempLhmRefreshWatch(lhmCelsius, acpi, lhmSensor);
		// ── ⑤ 取源优先级：厂商(func22/GCU) ＞ LHM Tctl/Tdie ＞ LHM Package ＞ ACPI ＞ LHM 其余 ──

		int celsius = 0;
		string source = "";
		// NUC/UMI 的 GCU 厂商温度可能长期停在一个值（风扇却按真实温度转），
		// 这两类机型改为 LHM 优先；其它机型仍保持厂商优先。
		// 无界 APU / 耀世的 GCU 厂商温度可能长期停在固定值；优先 LHM。
		// 同方 GCU 的部分 Intel 机型会把“另一个温度点”当 CPU 温度上报，
		// 与 LHM Package 长期相差 10℃ 以上（本次 GM6AQ7C：厂商 61℃ / LHM 39℃）。
		// 这种明显分叉时以 LHM 为准，避免主界面显示错误温度。
		bool vendorDivergesFromLhm = !lhmSuspect
			&& vendorCelsius > 0
			&& lhmCelsius > 0
			&& vendorCelsius - lhmCelsius >= 10
			&& MROToolkit.Hardware.CpuVendor.IsIntel
			&& hw.IsTongfangFamily;
		// 厂商温度长期卡在同一个值、而 LHM 在变化 ⇒ 厂商源已失效，改跟 LHM。

		long vendorNow = Environment.TickCount64;
		bool vendorStuck = false;
		if (vendorCelsius > 0 && lhmCelsius > 0)
		{
			if (vendorCelsius == _cpuTempVendorWatchValue)
			{
				if (_cpuTempVendorWatchSinceTick != 0L
					&& vendorNow - _cpuTempVendorWatchSinceTick >= 10000L
					&& Math.Abs(lhmCelsius - vendorCelsius) >= 3)
				{
					vendorStuck = true;
				}
			}
			else
			{
				_cpuTempVendorWatchValue = vendorCelsius;
				_cpuTempVendorWatchSinceTick = vendorNow;
			}
		}
		bool preferLhmCpu = ((hw.IsNucUmiFamily || hw.WujieSmuApu || hw.IsYaoshiMachine)
			|| vendorDivergesFromLhm || vendorStuck)
			&& !lhmSuspect && lhmCelsius > 0;
		if (preferLhmCpu)
		{
			celsius = lhmCelsius;
			source = lhmTier switch
			{
				LhmMonitor.CpuTemperatureTier.TctlTdie => "LHM/TctlTdie",
				LhmMonitor.CpuTemperatureTier.Package => "LHM/Package",
				LhmMonitor.CpuTemperatureTier.CoreMax => "LHM/CoreMax",
				_ => "LHM/Other",
			};
		}
		else if (vendorCelsius > 0)
		{
			celsius = vendorCelsius;
			source = (hw.UsesBaolongda ? "func22" : "vendor");
		}
		else if (lhmSuspect && acpi > 0)
		{
			celsius = acpi;
			source = "ACPI(主源·LHM未刷新)";
		}
		else if (lhmCelsius > 0 && lhmTier == LhmMonitor.CpuTemperatureTier.TctlTdie)
		{
			celsius = lhmCelsius;
			source = "LHM/TctlTdie";
		}
		else if (lhmCelsius > 0 && lhmTier == LhmMonitor.CpuTemperatureTier.Package)
		{
			celsius = lhmCelsius;
			source = "LHM/Package";
		}
		else if (lhmCelsius > 0 && lhmTier == LhmMonitor.CpuTemperatureTier.CoreMax)
		{
			celsius = lhmCelsius;
			source = "LHM/CoreMax";
		}
		else if (acpi > 0)
		{
			celsius = acpi;
			source = "ACPI";
		}
		else if (lhmCelsius > 0)
		{
			celsius = lhmCelsius;
			source = "LHM/Other";
		}
		if (celsius <= 0)
		{

			if (Interlocked.Exchange(ref _cpuTempNoneLogged, 1) == 0)
			{
				Logger.WriteError("[cpu-temp] ⚠️ 三个来源都没值（厂商 func22 / LHM / ACPI 热区）"
					+ $"（⭐ LHM={lhmUpdateKind} · LHM传感器值={(lhmCelsius > 0 ? lhmCelsius + "℃" : "无")} · "
					+ $"{func22Text} · ACPI={(acpi > 0 ? acpi + "℃" : "读不到")}）"
					+ " ⇒ 保持原值且**不更新时间戳** ⇒ 悬浮窗超过 "
					+ CpuTempFreshAge.TotalSeconds.ToString("F0")
					+ " s 会显示「—」（⛔ 不再显示陈旧值）；⭐ 本条只在「开始取不到」的那一刻记一次");
			}
			return;
		}
		cpuTemp = celsius;

		if (!string.Equals(source, "vendor", StringComparison.Ordinal))
		{
			hw.MarkExternalCpuTemp(celsius);
		}
		long updated = Environment.TickCount64;
		long previous = Interlocked.Exchange(ref _cpuTempUpdatedTick, updated);
		bool recovered = Interlocked.Exchange(ref _cpuTempNoneLogged, 0) == 1;
		double ageSeconds = ((previous == 0L) ? 0.0 : (updated - previous) / 1000.0);
		string sensorTag = ((lhmSensor.Length > 0 && source.StartsWith("LHM", StringComparison.Ordinal)) ? ("(" + lhmSensor + ")") : "");

		string line = $"[cpu-temp] 来源={source}{sensorTag} · 值={celsius}℃ · ACPI={acpi}℃ · {func22Text} · LHM={lhmUpdateKind} · age={ageSeconds:F1}s";
		bool sourceChanged = !string.Equals(_cpuTempSourceLogged, source, StringComparison.Ordinal);
		_cpuTempSourceLogged = source;
		bool valueChanged = _cpuTempLastLoggedValue != celsius;
		_cpuTempLastLoggedValue = celsius;
		if (recovered)
		{

			Logger.WriteError("[cpu-temp] ⭐ 已恢复 ✅ —— " + line);
		}
		else if (sourceChanged || valueChanged || previous == 0L)
		{

			Logger.WriteLine(line);
		}
		else
		{

			Logger.WriteLineThrottled("cpu-temp", line, 60000);
		}
	}

	private static string FormatAgeSeconds(long ageMs)
	{
		return (ageMs < 0L) ? "从未" : ((ageMs / 1000.0).ToString("F1") + "s");
	}

	private static string FormatTickAsClock(long tick)
	{
		if (tick <= 0L)
		{
			return "未知";
		}
		return DateTime.Now.AddMilliseconds(-(Environment.TickCount64 - tick)).ToString("HH:mm:ss");
	}

	private static string CpuTempTierLabel(LhmMonitor.CpuTemperatureTier tier)
	{
		switch (tier)
		{
		case LhmMonitor.CpuTemperatureTier.TctlTdie:
			return "Tctl/Tdie";
		case LhmMonitor.CpuTemperatureTier.Package:
			return "Package";
		case LhmMonitor.CpuTemperatureTier.CoreMax:
			return "CoreMax";
		case LhmMonitor.CpuTemperatureTier.Other:
			return "其余";
		case LhmMonitor.CpuTemperatureTier.Excluded:
			return "不参与选源";
		default:
			return "无";
		}
	}

	private static void LogLhmCpuTemperatureRaw(LhmMonitor monitor, string updateKind, int selectedCelsius, string selectedSensor)
	{
		IReadOnlyList<LhmMonitor.CpuTemperatureSensorReading> sensors = monitor.CpuTemperatureSensors;
		string all = "";
		long selectedLastChange = 0L;
		foreach (LhmMonitor.CpuTemperatureSensorReading sensor in sensors)
		{
			if (all.Length > 0)
			{
				all += " · ";
			}
			all += $"{sensor.Name}={sensor.Value:F1}℃(updatedAt={FormatTickAsClock(sensor.LastChangeTicks)}, {CpuTempTierLabel(sensor.Tier)})";
			if (selectedSensor.Length > 0 && string.Equals(sensor.Name, selectedSensor, StringComparison.Ordinal))
			{
				selectedLastChange = sensor.LastChangeTicks;
			}
		}
		if (all.Length == 0)
		{
			all = "（LHM 没给出 CPU 温度传感器）";
		}
		string selectedText = (selectedCelsius > 0)
			? ($"sensor={selectedSensor} value={selectedCelsius}℃ updatedAt={FormatTickAsClock(selectedLastChange)}")
			: "sensor=（无有效值）";
		string line = $"[cpu-temp] LHM 原始：{selectedText} · 来源={updateKind} · CPU硬件={monitor.CpuHardwareCount}"
			+ $" · LHM更新={FormatAgeSeconds(monitor.LastUpdateAgeMs)}前 · 全部=[{all}]";
		string dedupKey = selectedText + "|" + monitor.CpuHardwareCount + "|[" + all + "]";
		if (!string.Equals(_cpuTempLhmRawKey, dedupKey, StringComparison.Ordinal))
		{
			_cpuTempLhmRawKey = dedupKey;
			Logger.WriteLine(line);
		}
		else
		{

			Logger.WriteLineThrottled("cpu-temp-lhm-raw", line, 30000);
		}
	}

	private static void NoteCpuTempCrossCheck(int lhmCelsius, int acpi)
	{
		if (_cpuTempCrossPrevAcpi > 0 && acpi > 0 && acpi != _cpuTempCrossPrevAcpi
			&& _cpuTempCrossPrevLhm > 0 && lhmCelsius > 0 && lhmCelsius == _cpuTempCrossPrevLhm)
		{
			Logger.WriteLineThrottled("cpu-temp-cross",
				$"[cpu-temp] ⚠️ 交叉校验：ACPI {_cpuTempCrossPrevAcpi}℃ → {acpi}℃ 变了，而 LHM 仍 {lhmCelsius}℃"
				+ " ⇒ ⭐ 本轮 LHM 缓存没更新（⭐ 若持续出现，会按「LHM 未刷新」判据自动改以 ACPI 为主源 ✅）", 30000);
		}
		if (acpi > 0)
		{
			_cpuTempCrossPrevAcpi = acpi;
		}
		if (lhmCelsius > 0)
		{
			_cpuTempCrossPrevLhm = lhmCelsius;
		}
	}

	private static bool NoteCpuTempLhmRefreshWatch(int lhmCelsius, int acpi, string sensorName)
	{
		long now = Environment.TickCount64;
		if (lhmCelsius <= 0)
		{
			_cpuTempLhmWatchValue = -1;
			return Volatile.Read(ref _cpuTempLhmSuspect) == 1;
		}
		if (lhmCelsius != _cpuTempLhmWatchValue)
		{
			_cpuTempLhmWatchValue = lhmCelsius;
			_cpuTempLhmWatchSinceTick = now;
			_cpuTempLhmWatchAcpi = acpi;
			if (Interlocked.Exchange(ref _cpuTempLhmSuspect, 0) == 1)
			{
				Logger.WriteError($"[cpu-temp] ⭐ LHM 值已恢复变化（={lhmCelsius}℃）⇒ 解除「LHM 未刷新」判定，恢复 **LHM 主源** ✅");
			}
			return false;
		}
		long unchangedMs = now - _cpuTempLhmWatchSinceTick;
		if (unchangedMs >= CpuTempLhmWatchMinUnchangedMs
			&& acpi > 0 && _cpuTempLhmWatchAcpi > 0
			&& Math.Abs(acpi - _cpuTempLhmWatchAcpi) >= CpuTempLhmWatchAcpiDeltaCelsius
			&& Interlocked.Exchange(ref _cpuTempLhmSuspect, 1) == 0)
		{
			Logger.WriteError($"[cpu-temp] ⚠️ 判定 **LHM 未刷新**：sensor={sensorName} · 值={lhmCelsius}℃ 已 "
				+ $"{unchangedMs / 60000.0:F1} 分钟完全不变，而同一窗口 ACPI 热区 {_cpuTempLhmWatchAcpi}℃ → {acpi}℃ 在变化"
				+ " ⇒ ⭐ 本机改以 **ACPI 热区**为主源（LHM 次源）；⭐ 一旦 LHM 值再次变化就自动恢复 ✅"
				+ "（⭐ 依据：先由日志证明 ACPI 会随负载/节电变化；⛔ 未改任何数值、⛔ 未做偏移补偿）");
		}
		return Volatile.Read(ref _cpuTempLhmSuspect) == 1;
	}

	private static void ApplySensorPriority(LhmMonitor lhmMonitor, AdlPowerReader.ApuTelemetry ip3Telemetry, NvmlHelper.TelemetrySnapshot nvidia)
	{
		MechrevoHw hw;
		try
		{
			hw = Program.hw;
		}
		catch
		{
			return;
		}
		if (hw == null)
		{
			return;
		}

		try
		{
			if (!UsesLocalTongfangCpuTemperature(hw))
			{
				int cpuFromVendor = (hw.BaolongdaCpuTemp > 0) ? hw.BaolongdaCpuTemp : hw.CpuTemp;
				// 无界/星耀 AMD：厂商通道给的是热区/封装判据，和 HWiNFO 的 CPU Package 差很多，
				// 这两类机型改为 LHM 优先，LHM 无值才回退厂商/ACPI。

				// HWiNFO 的 Tctl/Tdie 才是 CPU 真实温度（38℃）；这两种 APU 都优先 LHM。
				bool preferLhm = hw.UsesIp3Wmi || hw.SmuCustomApu || hw.WujieSmuApu;
				float? fromLhm = lhmMonitor.CpuTemperature;
				if (preferLhm && fromLhm.HasValue && fromLhm.Value > 0f)
				{
					cpuTemp = (int)Math.Round(fromLhm.Value);
					hw.MarkCpuInfoReceived();
				}
				else if (ip3Telemetry.CpuTemperature > 0)
				{
					cpuTemp = ip3Telemetry.CpuTemperature;
					hw.MarkExternalCpuTemp(cpuTemp);
				}
				else if (cpuFromVendor > 0)
				{

					cpuTemp = cpuFromVendor;
				}
				else
				{

					if (fromLhm.HasValue && fromLhm.Value > 0f)
					{
						cpuTemp = (int)Math.Round(fromLhm.Value);

						//   否则 `IsSensorInfoFresh(cpu:true)` 恒 false ⇒ 界面永远显示「—」❌
						hw.MarkCpuInfoReceived();
						if (Interlocked.Exchange(ref _lhmCpuTempLogged, 1) == 0)
						{
							Logger.WriteLine($"传感器兜底：⭐ 厂商未提供 CPU 温度 ⇒ 改用 **MRT 自带的 LHM**"
								+ $"（传感器={lhmMonitor.CpuTemperatureSensorName}，值={cpuTemp}℃）✅");
						}
					}
					else
					{

						int acpiTemp = ThermalZoneCelsius;
						if (acpiTemp > 0)
						{
							cpuTemp = acpiTemp;
							if (Interlocked.Exchange(ref _acpiCpuTempLogged, 1) == 0)
							{
								Logger.WriteLine($"传感器兜底：⭐ 厂商与 LHM 都没给 CPU 温度 ⇒ 改用 **ACPI 热区**"
									+ $"（值={acpiTemp}℃ ⚠️ 封装温度判据，非核心温度）✅");
							}
						}
					}
				}
			}
		}
		catch
		{
		}

		try
		{
			bool gpuTempFilled = false;

			bool gpuTempFromVendor = false;

			bool facadeIsOurs = IsGpuTempFacadeWrittenByUs(hw);

			bool isBaolongdaGpu = Program.hw?.UsesBaolongda ?? false;
			if (hw.GpuTemp > 0 && !facadeIsOurs && !isBaolongdaGpu && !hw.UsesIp3Wmi && !_preferIntegratedGpu)
			{
				gpuTemp = hw.GpuTemp;
				gpuTempFilled = true;
				gpuTempFromVendor = true;
			}
			else
			{

				if (isBaolongdaGpu)
				{
					Logger.WriteLineThrottled("bd-gpu-temp-probe",
						$"GPU 温度探路（宝龙达）：门面值={hw.GpuTemp} · facadeIsOurs={facadeIsOurs}"
						+ $" · LHM={(lhmMonitor.GpuTemperature.HasValue ? lhmMonitor.GpuTemperature.Value.ToString("F0") + "℃" : "无")}"
						+ $" · NVML已隔离={NvmlHelper.Unavailable} · 将依次试 LHM ⇒ NVML ⇒ nvidia-smi 早期值", 60000);
				}
				float? lhmGpu = lhmMonitor.GpuTemperature;
				if (lhmGpu.HasValue && lhmGpu.Value > 0f)
				{
					gpuTemp = (int)Math.Round(lhmGpu.Value);
					gpuTempFilled = true;
				}
				else if (ip3Telemetry.GpuTemperature > 0)
				{
					gpuTemp = ip3Telemetry.GpuTemperature;
					gpuTempFilled = true;
				}
				if (!gpuTempFilled)
				{
					float? fromNvml = nvidia.Temperature;
					if (fromNvml.HasValue && fromNvml.Value > 0f)
					{
						gpuTemp = (int)Math.Round(fromNvml.Value);
						gpuTempFilled = true;
					}
				}
				if (!gpuTempFilled && nvidia.Awake && facadeIsOurs && hw.GpuTemp > 0
					&& Environment.TickCount64 - _gpuTempExternalGoodTick <= GpuTempKeepAliveLimitMs)
				{

					gpuTemp = hw.GpuTemp;
					gpuTempFilled = true;
				}
			}

			if (gpuTempFilled)
			{
				if (gpuTempFromVendor)
				{

					hw.MarkGpuInfoReceived();

					Interlocked.Exchange(ref _gpuTempFacadeWritten, 0);
				}
				else
				{

					hw.MarkExternalGpuTemp(gpuTemp);

					Interlocked.Exchange(ref _gpuTempFacadeWritten, gpuTemp);

					Interlocked.Exchange(ref _gpuTempExternalGoodTick, Environment.TickCount64);
					Interlocked.Exchange(ref _gpuTempKeepAliveState, 0);
					Logger.WriteLineIfChanged("bd-gpu-temp-ext",
						$"GPU 温度（⭐ 非 GCU 来源）：⭐ 厂商未提供 ⇒ ⭐ 由 LHM/NVML 取到 {gpuTemp}℃"
						+ " ⇒ ⭐ 已写回 hw.GpuTemp ＋ ⭐ 打时间戳 ✅（⭐ 主界面那行读的就是它 ✅）");

					if (Interlocked.Exchange(ref _gpuTempNoneLogged, 0) == 1)
					{
						Logger.WriteError($"GPU 温度：⭐ 已恢复 ✅ —— 现在能取到 {gpuTemp}℃"
							+ "（⭐ 由 LHM/NVML 提供 ✅；⭐ 之前有一段三个来源都没给 ⚠️）");
					}
				}
			}
			else
			{

				if (Interlocked.Exchange(ref _gpuTempNoneLogged, 1) == 0)
				{

					bool nvmlAliveNoTemp = NvmlHelper.TempUnavailableWhileDeviceAlive;
					string verdict = nvmlAliveNoTemp
						? "⇒ ⭐ 判定为**待机/低功耗态** ✅（⭐ 设备句柄有效、⭐ 只是温度这个查询没给值 ✅）"
						: "⇒ ⭐ 未能判定为待机 ⚠️（⭐ 句柄也拿不到、⭐ 或 NVML 已隔离）⇒ ⭐ 维持「—」✅";
					Logger.WriteError($"GPU 温度：⚠️ 厂商/LHM/NVML **三个来源都没给值** ⇒ 界面会显示「—」"
						+ $"（⭐ 厂商值={hw.GpuTemp} · ⭐ LHM={(lhmMonitor.GpuTemperature.HasValue ? lhmMonitor.GpuTemperature.Value.ToString("F0") : "无")}"
						+ $" · ⭐ NVML已隔离={NvmlHelper.Unavailable}"
						+ $" · ⭐ 句柄有效={nvmlAliveNoTemp}"
						+ $" · ⭐ 温度专属返回码={NvmlHelper.LastTempError}"
						+ $"（⭐ -1=没查过 · ⭐ -2=返回成功但值无效/常见于低功耗 · ⭐ 0=成功 · ⭐ 其他=NVML 原始码））"
						+ verdict
						+ "；⭐ 本条只在开始取不到的那一刻记一次 ✅");
				}
			}
		}
		catch
		{
		}

		try
		{
			if (cpuFanRPM <= 0)
			{
				int cpuFanFromHw = hw.CpuFanRpm;
				if (cpuFanFromHw > 0)
				{
					cpuFanRPM = cpuFanFromHw;
				}
			}
			if (gpuFanRPM <= 0)
			{
				int gpuFanFromHw = hw.GpuFanRpm;
				if (gpuFanFromHw > 0)
				{
					gpuFanRPM = gpuFanFromHw;
				}
			}

			// 无界机型**以 EC 为准**覆盖 GCU FanInfo：主扇 0x0464 = CPU、副扇 0x046C = GPU。

			// 与 OpenRevo 的 EC 轮询同理：Fan RPM 直接走 EC，不依赖 GCU 是否已 ready。
			// Fan RPM 直接轮询 EC（CPU 0x0464/0x0465，GPU 0x046C/0x046D，均大端），
			// GCU FanInfo 缺失或超过 5 秒没更新时作为只读备路，避免界面停在旧转速。
			bool fanInfoStale = !hw.IsFanInfoFresh(TimeSpan.FromSeconds(5));
			// 反复读失败（设备缺失/驱动未就绪）时每拍重试会让一次失败付几百毫秒代价：
			// 走阶梯退避，退避期内直接跳过这一路读取（成功一次即复位）。
			// 家族分派收在 FanChannel 里：这里只问"这条路是否由 GCU/EC 直读负责"。
			// 无界有自己的本地表通道、宝龙达走 WMI，都不进这一支。
			Logger.WriteLineIfChanged("fan-ec-branch", "[fan] EC 兜底判据：Family=" + MROToolkit.Hardware.FanChannel.FamilyOf(hw) + " · FanInfo新鲜=" + !fanInfoStale + " · CPU=" + cpuFanRPM + "rpm/GPU=" + gpuFanRPM + "rpm · duty=" + hw.CpuFanDuty + "%/" + hw.GpuFanDuty + "% · 退避跳过=" + MROToolkit.Hardware.ReadFailureBackoff.ShouldSkip("acpi-ec-fan"));
			if (MROToolkit.Hardware.FanChannel.FamilyOf(hw) is MROToolkit.Hardware.FanChannel.Family.Gcu
					or MROToolkit.Hardware.FanChannel.Family.TongfangEc
					or MROToolkit.Hardware.FanChannel.Family.NucUmiLocal
				// 占空比为 0 时也要补读一次：FanInfo 新鲜但没有占空比，否则界面会一直是 0%。
				&& (fanInfoStale || cpuFanRPM <= 0 || gpuFanRPM <= 0 || hw.CpuFanDuty <= 0 || hw.GpuFanDuty <= 0)
				&& !MROToolkit.Hardware.ReadFailureBackoff.ShouldSkip("acpi-ec-fan"))
			{
				if (hw.TryReadGcuEcFanSpeeds(out int gcuCpuFanRpm, out int gcuGpuFanRpm))
				{
					MROToolkit.Hardware.ReadFailureBackoff.NoteSuccess("acpi-ec-fan");
					if (gcuCpuFanRpm > 0) cpuFanRPM = gcuCpuFanRpm;
					if (gcuGpuFanRpm > 0) gpuFanRPM = gcuGpuFanRpm;
					hw.ApplyGcuEcFanSpeeds(gcuCpuFanRpm, gcuGpuFanRpm);
					// EC-only 机型（GCU 离线 ⇒ IsConnected=false）主界面读的是本地快照，
					// 占空比也要回写，否则宽屏/原版界面都恒显示 0%。
					cpuFan = hw.CpuFanDuty;
					gpuFan = hw.GpuFanDuty;
					// 默认日志级别是「仅错误」⇒ 占空比这条证据必须用错误级、只在 0 与有值之间翻转时落一行。
					string dutyState = (hw.CpuFanDuty > 0 || hw.GpuFanDuty > 0) ? "有值" : "为 0";
					if (Logger.TryMarkChanged("gcu-ec-duty-state", dutyState))
					{
						Logger.WriteError("[fan] 主界面占空比状态=" + dutyState + " · CPU=" + hw.CpuFanDuty + "%/GPU=" + hw.GpuFanDuty + "%（来源=EC 0x75B/0x75C）");
					}
					Logger.WriteLineIfChanged("gcu-ec-fan",
						"[fan] GCU FanInfo 缺失 ⇒ EC 只读兜底：CPU=" + gcuCpuFanRpm + "rpm/" + hw.CpuFanDuty + "% · GPU=" + gcuGpuFanRpm + "rpm/" + hw.GpuFanDuty + "%");
				}
				else
				{
					MROToolkit.Hardware.ReadFailureBackoff.NoteFailure("acpi-ec-fan");
				}
			}
			if (MROToolkit.Hardware.FanChannel.FamilyOf(hw) == MROToolkit.Hardware.FanChannel.Family.WujieTable
				&& !MROToolkit.Hardware.ReadFailureBackoff.ShouldSkip("wujie-ec-fan"))
			{
				bool wujieFanOk = hw.TryReadWujieEcFanSpeeds(out int mainFanRpm, out int secondaryFanRpm);
				if (wujieFanOk)
				{
					MROToolkit.Hardware.ReadFailureBackoff.NoteSuccess("wujie-ec-fan");
					if (mainFanRpm >= 0)
					{
						cpuFanRPM = mainFanRpm;
					}
					if (secondaryFanRpm >= 0)
					{
						gpuFanRPM = secondaryFanRpm;
					}
					Logger.WriteLineIfChanged("wujie-ec-fan",
						"[fan] 无界 EC 风扇转速：主扇(CPU)=" + (mainFanRpm >= 0 ? mainFanRpm + "rpm" : "读不到")
						+ " · 副扇(GPU)=" + (secondaryFanRpm >= 0 ? secondaryFanRpm + "rpm" : "读不到")
						+ "（EC 为准，覆盖 GCU FanInfo）");
					ApplyWujieFanDuty(hw, mainFanRpm, secondaryFanRpm);
					// 悬浮窗读的是本地快照里的静态占空比：这里同步一次，否则只有主界面有百分比。
					if (hw.CpuFanDuty >= 0)
					{
					    cpuFan = hw.CpuFanDuty;
					}
					if (hw.GpuFanDuty >= 0)
					{
					    gpuFan = hw.GpuFanDuty;
					}
				}
				else
				{
					MROToolkit.Hardware.ReadFailureBackoff.NoteFailure("wujie-ec-fan");
				}

				hw.MarkFanInfoReceived();
			}
		}
		catch
		{
		}

		try
		{
			bool gpuClockFilled = false;
			float? lhmGpuClock = lhmMonitor.GpuClockMhz;
			if (lhmGpuClock.HasValue && lhmGpuClock.Value > 0f)
			{
				gpuCoreFreq = (int)Math.Round(lhmGpuClock.Value);
				gpuClockFilled = true;
			}
			else if (ip3Telemetry.GpuClockMhz > 0)
			{
				gpuCoreFreq = ip3Telemetry.GpuClockMhz;
				gpuClockFilled = true;
			}
			if (!gpuClockFilled)
			{
				float? fromNvmlClock = nvidia.CoreClockMhz;
				if (fromNvmlClock.HasValue && fromNvmlClock.Value > 0f)
				{
					gpuCoreFreq = (int)Math.Round(fromNvmlClock.Value);
					gpuClockFilled = true;
				}
			}
			if (!gpuClockFilled && !_preferIntegratedGpu && hw.GpuCoreFreq > 0)
			{

				gpuCoreFreq = hw.GpuCoreFreq;
			}
		}
		catch
		{
		}

		try
		{
			float? lhmCpuClock = lhmMonitor.CpuClockMhz;
			if (cpuFreqLiveThisRound)
			{

				//   LHM 的 CPU 时钟在部分平台上是个不跟着负载走的固定值，盖上去就"卡住"了。
			}
			else if (lhmCpuClock.HasValue && lhmCpuClock.Value > 0f)
			{
				cpuFrequency = (int)Math.Round(lhmCpuClock.Value);
				NoteCpuFreqSource("LHM", cpuFrequency);
			}
			else if (hw.CpuFrequency > 0)
			{
				cpuFrequency = hw.CpuFrequency;
				NoteCpuFreqSource("厂商报文", cpuFrequency);
			}
		}
		catch
		{
		}
	}

	public static void AttachMechrevoHw(MechrevoHw hw)
	{		hw.DataChanged += () =>
		{
			if (!UsesLocalTongfangCpuTemperature(hw))
			{
				cpuTemp = hw.CpuTemp;
			}
			cpuUsage = hw.CpuUsage;
			cpuFan = hw.CpuFanDuty;
			cpuFanRPM = hw.CpuFanRpm;
			midFan = null;

			// 见 RefreshLocalMonitoringCore 顶部的 cpu-freq-sample 步骤。
			gpuTemp = hw.GpuTemp;
			gpuUsage = hw.GpuUsage;
			gpuFan = hw.GpuFanDuty;
			gpuFanRPM = hw.GpuFanRpm;
			gpuCoreFreq = hw.GpuCoreFreq;
			if (hw.RamUsage > 0)
			{
				ramUsage = hw.RamUsage;
			}
			if (hw.RamUsedGb > 0)
			{
				ramUsedMb = (int)(hw.RamUsedGb * 1024.0);
			}

			int winBattery = (int)Math.Round(System.Windows.Forms.SystemInformation.PowerStatus.BatteryLifePercent * 100.0);
			batteryCapacity = ((winBattery >= 0 && winBattery <= 100) ? winBattery : hw.BatteryPercent);
			batteryCharge = batteryCapacity;
		};
	}

	internal static bool TryStep(Action step, string key)
	{
		return TryStep(step, key, countsAsHealthFailure: true);
	}

	internal static bool TryStep(Action step, string key, bool countsAsHealthFailure)
	{
		try
		{
			step();
			return true;
		}
		catch (SEHException ex)
		{
			LogStepFailure(key, ex, countsAsHealthFailure);
			return false;
		}
		catch (AccessViolationException ex)
		{
			LogStepFailure(key, ex, countsAsHealthFailure);
			return false;
		}
		catch (Exception ex)
		{
			LogStepFailure(key, ex, countsAsHealthFailure);
			return false;
		}
	}

	private static void LogStepFailure(string key, Exception ex)
	{
		LogStepFailure(key, ex, countsAsHealthFailure: true);
	}

	private static void LogStepFailure(string key, Exception ex, bool countsAsHealthFailure)
	{
		if (countsAsHealthFailure)
		{
			Interlocked.Increment(ref _samplingFailures);
		}
		Logger.WriteLineThrottled("local-sample-" + key, $"本地采样步骤失败（已跳过本次采样，不影响 UI 线程）：{key} {ex.GetType().Name} {ex.Message}", 30000);
	}

	private static void RefreshLocalMonitoring()
	{
		lock (lhmLock)
		{
			// (a) 本方法整体再兜一层：任何漏出的异常都不许冒泡到 UI 线程（只记日志、跳过本次采样）。

			// 缺失、被删除、权限不足等情况下会抛 InvalidOperationException / FileNotFoundException，

			try
			{
				if (!_localMonitoringEnabled || _localSamplingSuspended)
					return;
				if (_localTemperatureOnly)
				{
					RefreshCpuTempFromLocalSources();
					return;
				}
				RefreshLocalMonitoringCore();
				Volatile.Write(ref _displaySensorSnapshot, CaptureLocalSnapshot());
			}
			catch (SEHException ex)
			{
				LogStepFailure("refresh-local", ex);
			}
			catch (AccessViolationException ex)
			{
				LogStepFailure("refresh-local", ex);
			}
			catch (Exception ex)
			{
				LogStepFailure("refresh-local", ex);
			}
		}
	}

	private static void KeepAliveGpuTempOnSampleFailure()
	{
		// (a) 本方法整体再兜一层：只碰托管状态 ⇒ 理论上不会抛，但绝不冒泡到 UI 线程。
		try
		{
			long lastGoodTick = Interlocked.Read(in _gpuTempExternalGoodTick);
			if (lastGoodTick == 0L)
			{

				return;
			}
			MechrevoHw hw;
			try
			{
				hw = Program.hw;
			}
			catch
			{
				return;
			}
			if (hw == null || hw.GpuTemp <= 0)
			{

				return;
			}
			long ageMs = Environment.TickCount64 - lastGoodTick;
			if (ageMs > GpuTempKeepAliveLimitMs)
			{
				// ── 超过上限 ⇒ 停止续命 ⇒ 界面照旧显示「—」⇒ 只记一次（状态翻转）──
				if (Interlocked.Exchange(ref _gpuTempKeepAliveState, 0) == 1)
				{
					Logger.WriteError($"GPU 温度：⚠️ **续命已到期**（⭐ 最近一次【外部来源】的有效读数是 {ageMs / 1000} 秒前 ⚠️）"
						+ $" ⇒ ⭐ **不再沿用旧值**（⛔ 不再无限期显示它 ⚠️，⭐ 上限 {GpuTempKeepAliveLimitMs / 1000} 秒）；"
						+ "⭐ 若此刻没有别的来源，界面就显示「—」✅（⭐ 下次一取到新的有效值就恢复 ✅）");
				}
				return;
			}

			hw.MarkGpuInfoReceived();
			if (Interlocked.Exchange(ref _gpuTempKeepAliveState, 1) == 0)
			{
				Logger.WriteError($"GPU 温度：⭐ 本次采样失败（⭐ lhm-read 闸门 ⚠️）⇒ **暂用上一次的好值"
					+ $" {hw.GpuTemp}℃ 继续显示** ✅（⭐ 已续命 {ageMs / 1000} 秒，"
					+ $"⭐ 上限 {GpuTempKeepAliveLimitMs / 1000} 秒 ⚠️；"
					+ "⛔ 未进入 LHM/NVML/EC/WMI 等原生层 ✅）；⭐ 本条只记一次 ✅");
			}
		}
		catch
		{
		}
	}

	private static void RefreshGpuTempFromNvmlWhenNoVendor(NvmlHelper.TelemetrySnapshot nvidia)
	{
		MechrevoHw hw;
		try
		{
			hw = Program.hw;
		}
		catch
		{
			return;
		}
		if (hw == null)
		{
			return;
		}

		if (hw.GpuTemp > 0 && !IsGpuTempFacadeWrittenByUs(hw) && !hw.UsesBaolongda)
		{
			return;
		}
		int? temp = nvidia.Temperature;
		if (!temp.HasValue || temp.Value <= 0f)
		{
			return;
		}
		int celsius = temp.Value;
		gpuTemp = celsius;
		hw.MarkExternalGpuTemp(celsius);

		Interlocked.Exchange(ref _gpuTempFacadeWritten, celsius);
		Interlocked.Exchange(ref _gpuTempExternalGoodTick, Environment.TickCount64);
		Interlocked.Exchange(ref _gpuTempKeepAliveState, 0);
	}

	internal static bool GpuTempIdle => NvmlHelper.TempUnavailableWhileDeviceAlive;

	private static bool IsGpuTempFacadeWrittenByUs(MechrevoHw hw)
	{
		if (hw == null)
		{
			return false;
		}
		int written = Volatile.Read(ref _gpuTempFacadeWritten);
		return written > 0 && hw.GpuTemp == written;
	}

	private static void SampleLocalCpuUsage()
	{
		int? usage = null;
		string source = "";
		int intervalMs = 0;
		CpuUsageSampler sampler = Volatile.Read(ref cpuUsageSampler);
		if (sampler != null)
		{
			int? sampled = sampler.Sample();
			if (sampled.HasValue && sampled.Value >= 0 && sampled.Value <= 100)
			{
				usage = sampled.Value;
				source = sampler.Source;
				intervalMs = sampler.LastIntervalMs;
			}
		}
		if (!usage.HasValue)
		{

			MechrevoHw hw = TryGetHw();
			if (hw != null && hw.IsGcuConnected)
			{
				usage = Math.Clamp(hw.CpuUsage, 0, 100);
				source = "GCU 推送（兜底）";
				intervalMs = 0;
			}
		}
		if (!usage.HasValue)
		{
			return;
		}
		cpuUsage = usage;
		_cpuUsageSource = source;
		_cpuUsageIntervalMs = intervalMs;
		Interlocked.Exchange(ref _cpuUsageUpdatedTick, Environment.TickCount64);
	}

	private static void SampleLocalGpuUsage(NvmlHelper.TelemetrySnapshot nvidia, int? integratedLoad = null)
	{
		int? usage = null;
		string source = "";
		string engine = "";
		int intervalMs = 0;
		if (nvidia.Utilization is int utilization)
		{
			usage = utilization;
			source = "nvidia-smi";
			engine = "graphics(core)";
			intervalMs = NvmlHelper.SnapshotTtlMs;
		}
		if (!usage.HasValue)
		{
			LhmMonitor lhmMonitor = lhm;
			if (lhmMonitor != null && !lhmMonitor.IsDisposed && lhmMonitor.GpuLoadPercent.HasValue)
			{
				usage = Math.Clamp(lhmMonitor.GpuLoadPercent.Value, 0, 100);
				source = "LHM Load 传感器";
				engine = (lhmMonitor.GpuLoadSensorName ?? "(未知)");
				intervalMs = 0;
			}
		}
		if (!usage.HasValue && integratedLoad.HasValue)
		{
			usage = integratedLoad;
			source = "AMD PMLog";
			engine = "graphics(core)";
		}
		if (!usage.HasValue && _preferIntegratedGpu)
		{
			TryStep(() => usage = (_integratedGpuUsageSampler ??= new IntegratedGpuUsageSampler()).Sample(),
				"igpu-engine", countsAsHealthFailure: false);
			if (usage.HasValue)
			{
				source = "Windows GPU Engine";
				engine = "3D";
			}
		}
		if (!usage.HasValue)
		{
			MechrevoHw hw = TryGetHw();
			if (!_preferIntegratedGpu && hw != null && hw.IsGcuConnected)
			{
				usage = Math.Clamp(hw.GpuUsage, 0, 100);
				source = "GCU 推送（兜底）";
				engine = "(厂商判据)";
			}
		}
		if (!usage.HasValue)
		{
			if (_preferIntegratedGpu)
				gpuUsage = null;
			return;
		}
		gpuUsage = usage;
		_gpuUsageSource = source;
		_gpuUsageEngine = engine;
		_gpuUsageIntervalMs = intervalMs;
		Interlocked.Exchange(ref _gpuUsageUpdatedTick, Environment.TickCount64);
	}

	private static MechrevoHw TryGetHw()
	{
		try
		{
			return Program.hw;
		}
		catch
		{
			return null;
		}
	}

	private static int _usageLastLoggedCpu = -1;

	private static int _usageLastLoggedGpu = -1;

	private static string _usageLastLoggedCpuSource = "";

	private static string _usageLastLoggedGpuSource = "";

	private static string FormatUsageInterval(int intervalMs)
	{
		return (intervalMs <= 0) ? "未知" : (intervalMs + "ms");
	}

	private static void LogUsageIfChanged()
	{
		bool cpuFresh = CpuUsageIsFresh(UsageFreshAge);
		bool gpuFresh = GpuUsageIsFresh(UsageFreshAge);
		int cpuVal = cpuFresh ? cpuUsage.GetValueOrDefault() : -1;
		int gpuVal = gpuFresh ? gpuUsage.GetValueOrDefault() : -1;
		string cpuPart = cpuFresh
			? ($"{cpuVal}%（来源={_cpuUsageSource} · 采样间隔={FormatUsageInterval(_cpuUsageIntervalMs)}）")
			: "—（没有新鲜值）";
		string gpuPart = gpuFresh
			? ($"{gpuVal}%（来源={_gpuUsageSource} · engine={_gpuUsageEngine} · 采样间隔={FormatUsageInterval(_gpuUsageIntervalMs)}）")
			: "—（没有新鲜值）";
		string line = $"[usage] cpu={cpuPart} · gpu={gpuPart}";
		bool significant = false;
		if (cpuFresh || gpuFresh)
		{
			significant = (cpuVal < 0 || gpuVal < 0)
				|| Math.Abs(cpuVal - _usageLastLoggedCpu) >= 5
				|| Math.Abs(gpuVal - _usageLastLoggedGpu) >= 5
				|| !string.Equals(_usageLastLoggedCpuSource, _cpuUsageSource, StringComparison.Ordinal)
				|| !string.Equals(_usageLastLoggedGpuSource, _gpuUsageSource, StringComparison.Ordinal);
		}
		_usageLastLoggedCpu = cpuVal;
		_usageLastLoggedGpu = gpuVal;
		_usageLastLoggedCpuSource = _cpuUsageSource;
		_usageLastLoggedGpuSource = _gpuUsageSource;
		if (significant)
		{
			Logger.WriteLine(line);
		}
		else
		{
			Logger.WriteLineThrottled("usage", line, 60000);
		}
	}

	private static void RefreshLocalMonitoringCore()
	{
		if (_localMonitoringEnabled && Program.hw is { UsesIp3Wmi: true } ip3)
			TryStep(ip3.RefreshIp3FanSpeeds, "ip3-fan-rpm", countsAsHealthFailure: false);

		// 由 Overlay 的 1000ms Timer 驱动（每次 Tick 都经 ReadSensorsOverlay → SampleLocalPower）。
		TryStep(delegate
		{
			cpuFreqLiveThisRound = false;
			int? perfFreq = cpuFreqSampler?.Sample();
			if (perfFreq.HasValue && perfFreq.Value > 0)
			{
				cpuFrequency = perfFreq.Value;
				cpuFreqLiveThisRound = true;
				NoteCpuFreqSource("性能计数器", cpuFrequency);
			}
		}, "cpu-freq-sample");

		if (_localMonitoringEnabled)
		{
			TryStep(SampleLocalCpuUsage, "cpu-usage-local", countsAsHealthFailure: false);
		}

		if (_localMonitoringEnabled)
		{
			TryStep(RefreshCpuTempFromLocalSources, "cpu-temp-local", countsAsHealthFailure: false);
		}

		// JIGUANG/极光这类 NVML 初始化失败的机型也能继续显示 CPU 功耗。
		float? earlyCpuPower = null;
		if (_localMonitoringEnabled)
		{
			TryStep(delegate
			{
				float? sampled = cpuPowerSampler?.Sample();
				earlyCpuPower = sampled;
				if (IsUsablePower(sampled))
				{
					cpuPower = ResolveCpuPower(sampled, cpuPower);
					Interlocked.Exchange(ref _lastPowerRefreshTick, Environment.TickCount64);
				}
			}, "cpu-power-perfcounter-early", countsAsHealthFailure: false);
		}
		NvmlHelper.TelemetrySnapshot nvidia = NvmlHelper.ReadTelemetry();
		bool preferIntegrated = !nvidia.Awake && (nvidia.Presence is DgpuPresence.Present or DgpuPresence.Disabled
			|| Program.hw?.DgpuEverPresent == true);
		if (preferIntegrated != _preferIntegratedGpu)
		{
			gpuTemp = 0;
			gpuCoreFreq = gpuMemoryClockMhz = 0;
			gpuUsage = null;
			gpuPower = null;
			vramUsedMb = vramUsage = null;
			_integratedGpuUsageSampler = null;
			Interlocked.Exchange(ref _gpuTempExternalGoodTick, 0L);
			_preferIntegratedGpu = preferIntegrated;
		}
		if (_preferIntegratedGpu)
			gpuTemp = gpuCoreFreq = 0;

		RefreshGpuTempFromNvmlWhenNoVendor(nvidia);
		if (_localSamplingQuarantined)
			return;

		LhmMonitor? lhmMonitor = lhm;
		if (lhmMonitor == null || lhmMonitor.IsDisposed || !TryStep(lhmMonitor.Update, "lhm-update"))
		{
			SampleLocalGpuUsage(nvidia);
			return;
		}
		float? num5 = null;
		float? num = null;
		float? num2 = null;
		int num6 = 0;
		int num7 = 0;
		if (!TryStep(delegate
		{
			num5 = lhmMonitor.CpuClockMhz;
			num = lhmMonitor.CpuPower;
			num2 = lhmMonitor.GpuPower;
			num6 = lhmMonitor.GpuMemoryUsedMb;
			num7 = lhmMonitor.GpuMemoryTotalMb;
		}, "lhm-read"))
		{

			KeepAliveGpuTempOnSampleFailure();
			return;
		}

		bool ip3Apu = Program.hw is { UsesIp3Wmi: true, DgpuGeneration: DgpuGenerationKind.NoDgpu }
			&& CpuVendor.IsAmd;
		AdlPowerReader.ApuTelemetry ip3Telemetry = default;
		if (ip3Apu || (_preferIntegratedGpu && CpuVendor.IsAmd))
		{
			TryStep(() => ip3Telemetry = AdlPowerReader.ReadApuTelemetry(requireApu: !ip3Apu),
				"amd-apu-telemetry", countsAsHealthFailure: false);
		}
		SampleLocalGpuUsage(nvidia, ip3Telemetry.GpuLoad);
		ApplySensorPriority(lhmMonitor, ip3Telemetry, nvidia);
		// 同上：性能计数器已给实时值就不再让 LHM 覆盖（调顺序会绕开上面的优先级判断）。
		if (!cpuFreqLiveThisRound && num5.HasValue && num5.Value > 0f)
		{
			cpuFrequency = (int)num5.Value;
			NoteCpuFreqSource("LHM", cpuFrequency);
		}
		float? gpuPowerViaNvml = nvidia.Power;
		(long, long)? memoryViaNvml = nvidia.MemoryUsedMb is long used && nvidia.MemoryTotalMb is long total
			? (used, total) : null;
		// (a) 性能计数器回退也单独兜底：它同样会抛（计数器缺失/被删/权限不足），不能让它穿出去。
		// 早段已经采过 Energy Meter 时直接复用，避免同一轮重复 NextValue 把差分打成 0。
		float? fallbackCpuPower = earlyCpuPower;
		if (!IsUsablePower(num) && !IsUsablePower(fallbackCpuPower))
		{
			TryStep(delegate
			{
				fallbackCpuPower = cpuPowerSampler?.Sample();
			}, "cpu-perfcounter-sample");
		}
		cpuPower = PreferLiveCpuPower(num, fallbackCpuPower, ResolveCpuPower(num, fallbackCpuPower));
		if (ip3Apu)
			cpuPower ??= ip3Telemetry.CpuPower;
		gpuPower = ResolveGpuPower(num2, gpuPowerViaNvml, nvidia.MaxPowerWatts);
		gpuPower ??= ip3Telemetry.GpuPower;
		// Intel iGPU（尤其星耀 PTL）：LHM 多数只给 D3D 负载；频率/功耗/温度缺失时
		// 尝试 Level Zero Sysman（只读），读到才覆盖，读不到保持「—」。
		// Level Zero Sysman 只在已验证的星耀平台启用；其它 Intel 平台（如 ARL Ultra 9）
		// 加载 ze_loader 时可能触发 CFG 间接调用 Fail Fast（0xc0000409 subcode 0xa）。
		// 需要现场调试时可用 config intel_l0_telemetry=1 显式打开。
		bool intelL0Allowed = MROToolkit.Hardware.XingyaoPmc2.IsXingyaoPlatform()
			|| MROToolkit.AppConfig.Is("intel_l0_telemetry");
		if (CpuVendor.IsIntel && intelL0Allowed)
		{
			try
			{
				if (IntelLevelZeroTelemetry.TryRead(out double? l0Freq, out double? l0Power, out double? l0Temp, out string l0Detail))
				{
					bool changed = false;
					if (l0Freq.HasValue && gpuCoreFreq <= 0)
					{
						gpuCoreFreq = (int)Math.Round(l0Freq.Value);
						changed = true;
					}
					if (l0Temp.HasValue && gpuTemp <= 0)
					{
						gpuTemp = (int)Math.Round(l0Temp.Value);
						changed = true;
					}
					if (l0Power.HasValue && !gpuPower.HasValue)
					{
						gpuPower = (float)l0Power.Value;
						changed = true;
					}
					if (Logger.TryMarkChanged("intel-l0-values", l0Detail))
					{
						Logger.WriteError("[intel-l0] " + l0Detail);
					}
					_ = changed;
				}
			}
			catch
			{
			}
		}
		// AMD 核显（无 NVIDIA 独显）⇒ **ADL PMLog 优先于 LHM**（只读；NVIDIA 机型一律不进）
		bool amdIgpu = CpuVendor.IsAmd && Program.hw != null && Program.hw.DgpuGeneration == DgpuGenerationKind.NoDgpu;

		if (amdIgpu && !ip3Apu && !gpuPower.HasValue && AdlPowerReader.Available)
		{
			if (AdlPowerReader.TryRead(out float adlPower, out string adlSource))
			{
				// 上限只用来挡「明显不是功耗」的读数（如 400/975 这类原始值），不是核显功耗上限：
				// 核显短时冲高是正常的（780M 一类可短暂到 ~65W），留足余量到 150W。

				bool adlDiscarded = false;
				if (adlPower > 150f)
				{
					Logger.WriteLine("[gpu-power] ⛔ ADL 核显功耗读数不可信（" + adlPower.ToString("F1") + "W，超出核显合理上限）⇒ 丢弃，不参与显示");
					adlDiscarded = true;
					adlPower = 0f;
				}
				if (adlPower > 0f)
				{
					gpuPower = adlPower;
				}
				// 丢弃时不要打「⇒ 0.0W」，那看起来像一个读数；直接写明没被采用。
				string adlSelected = adlDiscarded
					? "[gpu-power] AMD 核显功耗：ADL 读数未采用（" + adlSource + "，超出核显合理上限）⇒ 功耗显示「—」"
					: "[gpu-power] AMD 核显功耗来源=" + adlSource + " ⇒ " + adlPower.ToString("F1") + "W（LHM 无值时的兜底）";
				if (Logger.TryMarkChanged("gpu-power-adl-selected", adlSelected))
				{
					Logger.WriteError(adlSelected);
				}
			}
			else if (AdlPowerReader.Frozen)
			{

				gpuPower = null;
			}
		}

		Logger.WriteLineIfChanged("gpu-power-raw",
			$"[gpu-power] vendor={num2:F1}W · nvml={(gpuPowerViaNvml.HasValue ? gpuPowerViaNvml.Value.ToString("F1") : "null")}W · resolved={(gpuPower.HasValue ? gpuPower.Value.ToString("F1") : "null")}W");

		Interlocked.Exchange(ref _lastPowerRefreshTick, Environment.TickCount64);
		// 无界核显按 25.5.1 判据：只认 LHM 的 GPU Memory / Dedicated Memory，
		// 不使用 D3D Shared Memory（那是系统内存，不是核显专用显存）。
		int lhmUsed = num6;
		int lhmTotal = num7;
		(long, long)? tuple = ((lhmUsed > 0 && lhmTotal > 0) ? ((long, long)?)null : memoryViaNvml);
		long num3 = ((lhmUsed > 0) ? lhmUsed : (tuple?.Item1 ?? 0));
		long num4 = ((lhmTotal > 0) ? lhmTotal : (tuple?.Item2 ?? 0));
		vramUsedMb = ((num3 > 0) ? new int?((int)Math.Min(num3, 2147483647L)) : ((int?)null));
		vramUsage = ((num3 > 0 && num4 > 0) ? new int?((int)Math.Clamp(num3 * 100 / num4, 0L, 100L)) : ((int?)null));
		gpuMemoryClockMhz = nvidia.MemoryClockMhz is float memoryClock
			? (int)Math.Round(memoryClock)
			: ip3Apu || _preferIntegratedGpu
				? lhmMonitor.AmdGpuMemoryClockMhz is float lhmClock && lhmClock is > 0f and <= 5000f
					? (int)Math.Round(lhmClock) : ip3Telemetry.GpuMemoryClockMhz
				: 0;
		// NUC/UMI 与星耀机型的本地风扇读取：由采样泵统一负责，界面只取快照，不直接读硬件。
		MechrevoHw fanHw = Program.hw;
		if (fanHw != null && fanHw.IsIntelNucMachine)
		{
			try
			{
				if (MROToolkit.Hardware.UmiFanReader.TryReadFanRpm(out int umiMain, out int umiSecond))
				{
					fanHw.ApplyIntelNucFanSpeeds(umiMain, umiSecond);
				}
				if (MROToolkit.Hardware.UmiFanReader.TryReadFanDuty(out int umiMainDuty, out int umiSecondDuty))
				{
					fanHw.ApplyIntelNucFanDuty(umiMainDuty, umiSecondDuty);
				}
			}
			catch
			{
			}
		}
		if (cpuFanRPM <= 0 || gpuFanRPM <= 0)
		{
			try
			{
				if (MROToolkit.Hardware.XingyaoFanReader.TryReadFanRpm(out int xingyaoMain, out int xingyaoSecond))
				{
					fanHw?.ApplyXingyaoFanSpeeds(xingyaoMain, xingyaoSecond);
					if (cpuFanRPM <= 0 && xingyaoMain > 0)
					{
						cpuFanRPM = xingyaoMain;
					}
					if (gpuFanRPM <= 0 && xingyaoSecond > 0)
					{
						gpuFanRPM = xingyaoSecond;
					}
				}
			}
			catch
			{
			}
		}
	}

	/// <summary>
	/// 本地采样步骤或 LHM 连续失败时按退避恢复。独显子进程由 NvmlHelper 自行退避。
	/// </summary>
	private static void MaintainSamplingHealth()
	{
		LhmMonitor? lhmMonitor = lhm;
		bool lhmFailed = lhmMonitor != null && lhmMonitor.ConsecutiveFailures >= LhmMonitor.FailureThreshold;
		bool samplingFailed = Volatile.Read(ref _samplingFailures) >= SamplingFailureThreshold;
		if (!lhmFailed && !samplingFailed)
		{
			Interlocked.Exchange(ref _samplingFailures, 0);
			_rebuildAttempts = 0;
			_nextRebuildAtTicks = 0L;
			return;
		}
		string text = samplingFailed ? "采样步骤连续异常" : "LHM 传感器更新连续失败";
		if (_rebuildAttempts >= MaxRebuildAttempts)
		{
			EnterQuarantine(text);
			return;
		}
		long tickCount = Environment.TickCount64;
		if (_nextRebuildAtTicks != 0 && tickCount < _nextRebuildAtTicks)
		{
			return;
		}
		long num = RebuildCooldownMs(_rebuildAttempts);
		_rebuildAttempts++;
		_nextRebuildAtTicks = tickCount + num;
		Logger.WriteLine($"本地功耗采样硬失败（{text}）：第 {_rebuildAttempts}/{MaxRebuildAttempts} 次恢复尝试，冷却 {num / 1000}s");
		Interlocked.Exchange(ref _samplingFailures, 0);
		if (lhmFailed)
		{
			ScheduleLhmRebuild();
		}
	}

	internal static long RebuildCooldownMs(int attempt)
	{
		return Math.Min(5000L << Math.Clamp(attempt, 0, 4), 60000L);
	}

	/// <summary>(b) Dispose 旧的监控对象 → 后台延迟重建 → 重新枚举；重建期间采样返回 null（不显示假数字）。</summary>
	private static void ScheduleLhmRebuild()
	{
		int revision = Volatile.Read(ref _localMonitoringRevision);
		bool temperatureOnly = Volatile.Read(ref _localTemperatureOnly);
		if (Interlocked.CompareExchange(ref _lhmRebuildInFlight, 1, 0) != 0)
		{
			return;
		}
		Task.Run(delegate
		{
			try
			{
				LhmMonitor lhmMonitor = null;
				try
				{
					lhmMonitor = new LhmMonitor(temperatureOnly);
				}
				catch (SEHException ex)
				{
					Logger.WriteLineThrottled("lhm-rebuild", "LHM 重建原生异常：" + ex.GetType().Name + " " + ex.Message, 60000);
				}
				catch (AccessViolationException ex)
				{
					Logger.WriteLineThrottled("lhm-rebuild", "LHM 重建原生异常：" + ex.GetType().Name + " " + ex.Message, 60000);
				}
				catch (Exception ex)
				{
					Logger.WriteLineThrottled("lhm-rebuild", "LHM 重建失败：" + ex.GetType().Name + " " + ex.Message, 60000);
				}
				LhmMonitor lhmMonitor2;
				lock (lhmLock)
				{
					if (!_localMonitoringEnabled || revision != _localMonitoringRevision)
					{
						lhmMonitor?.Dispose();
						return;
					}
					lhmMonitor2 = lhm;
					lhm = lhmMonitor;
				}
				lhmMonitor2?.Dispose();
				if (lhmMonitor == null)
				{
					Logger.WriteLineThrottled("lhm-rebuild", "LHM 重建未成功，本地功耗采样继续降级（下一轮再试）", 60000);
				}
			}
			finally
			{
				Interlocked.Exchange(ref _lhmRebuildInFlight, 0);
			}
		});
	}

	private static void EnterQuarantine(string reason)
	{
		_localSamplingQuarantined = true;
		_quarantineReason = reason;
		_rebuildAttempts = 0;
		_nextRebuildAtTicks = 0L;
		_quarantineUntilTicks = Environment.TickCount64 + _quarantineMs;
		// 不显示假数字：立即清掉上一次的本地功耗/显存读数（UI 会显示「不可用」）。
		cpuPower = null;
		gpuPower = null;
		vramUsedMb = null;
		vramUsage = null;
		Logger.WriteLine($"本地功耗采样已降级（{reason}）：暂停 LHM {_quarantineMs / 1000}s，功耗墙判定不可用，到期重试");
		_quarantineMs = Math.Min(_quarantineMs * 2, QuarantineMaxMs);
	}

	/// <summary>本地采样降级期结束后重新启动 LHM。</summary>
	private static void MaybeRetryQuarantinedSampling()
	{
		if (!_localSamplingQuarantined)
		{
			return;
		}
		if (_quarantineUntilTicks != 0L && Environment.TickCount64 < _quarantineUntilTicks)
		{
			return;
		}
		_localSamplingQuarantined = false;
		_quarantineUntilTicks = 0L;
		_rebuildAttempts = 0;
		Interlocked.Exchange(ref _samplingFailures, 0);
		ScheduleLhmRebuild();
		Logger.WriteLine("本地功耗采样降级期结束：尝试重建 LHM 监控对象");
	}

	/// <summary>供设置界面/自动化调用的手动恢复入口。</summary>
	public static void ResetLocalSampling()
	{
		_localSamplingQuarantined = false;
		_quarantineUntilTicks = 0L;
		_quarantineMs = QuarantineBaseMs;
		_rebuildAttempts = 0;
		_nextRebuildAtTicks = 0L;
		Interlocked.Exchange(ref _samplingFailures, 0);
		NvmlHelper.Reset();
		// 手动恢复也清掉各通道的读取失败退避（含"本进程停用"）：这是唯一的人工自愈入口。
		MROToolkit.Hardware.ReadFailureBackoff.ResetAll();
		MROToolkit.Hardware.BaolongdaVendorEc.ResetAvailability();
		Logger.WriteLine("本地功耗采样：手动重置（恢复尝试）");
	}

	/// <summary>(c) 降级中：UI（功耗墙判定）必须显示「不可用」，不显示任何旧瓦数。</summary>
	internal static bool LocalPowerSamplingUnavailable => _localSamplingQuarantined;

	internal static string LocalPowerSamplingStateText => (_localSamplingQuarantined ? ("本地功耗采样不可用（" + _quarantineReason + "）") : "");

	internal static void ObservePowerWall()
	{
		float? num = cpuPower;
		int num2 = Program.hw?.Pl1 ?? (-1);
		if (num.HasValue && num2 > 0)
		{
			powerWall.Observe(num.Value, num2, DateTime.Now);
		}
	}

	/// <summary>
	/// 部分机型 LHM 的 CPU Package 功耗传感器会长期固定，Energy Meter 仍在变化。
	/// 连续两轮 LHM 值完全相同而 Energy Meter 有值时，改用 Energy Meter。
	/// </summary>
	private static float? PreferLiveCpuPower(float? lhmPower, float? energyMeterPower, float? resolved)
	{
		bool lhmValid = IsUsablePower(lhmPower);
		bool energyValid = IsUsablePower(energyMeterPower);
		if (lhmValid && energyValid)
		{
			if (_cpuPowerLastLhm == lhmPower)
			{
				_cpuPowerLhmSameCount++;
			}
			else
			{
				_cpuPowerLastLhm = lhmPower;
				_cpuPowerLhmSameCount = 0;
			}
			if (_cpuPowerLhmSameCount >= 2 || _cpuPowerUseEnergyMeter)
			{
				if (!_cpuPowerUseEnergyMeter)
				{
					Logger.WriteError("[cpu-power] LHM CPU 功耗固定 " + lhmPower + "W ⇒ 改用 Energy Meter " + energyMeterPower + "W");
					_cpuPowerUseEnergyMeter = true;
				}
				_cpuPowerEnergyMissing = 0;
				return energyMeterPower;
			}
		}
		else if (_cpuPowerUseEnergyMeter && !energyValid)
		{
			_cpuPowerEnergyMissing++;
			if (_cpuPowerEnergyMissing >= 2)
			{
				_cpuPowerUseEnergyMeter = false;
				_cpuPowerLastLhm = null;
				_cpuPowerLhmSameCount = 0;
			}
		}
		return resolved;
	}

	internal static float? ResolveCpuPower(float? localPower, float? fallbackPower)
	{
		return SelectUsablePower(localPower, fallbackPower);
	}

	internal static float? ResolveGpuPower(float? localPower, float? fallbackPower, int? nvidiaMaxWatts = null)
	{
		int tgpMax = nvidiaMaxWatts is > 0 ? 0 : Program.hw?.GpuTgpMaximum ?? -1;
		float upperBound = nvidiaMaxWatts is > 0 ? nvidiaMaxWatts.Value + 50f
			: tgpMax > 0 ? tgpMax + 100f : 350f;
		return SelectUsablePower(localPower, fallbackPower, upperBound);
	}

	private static float? SelectUsablePower(float? localPower, float? fallbackPower, float upperBound = float.MaxValue)
	{
		if (!IsUsablePower(localPower, upperBound))
		{
			if (!IsUsablePower(fallbackPower, upperBound))
			{
				return null;
			}
			return fallbackPower;
		}
		return localPower;
	}

	private static bool IsUsablePower(float? power, float upperBound = float.MaxValue)
	{
		if (power.HasValue && power.GetValueOrDefault() > 0f && power.GetValueOrDefault() <= upperBound)
		{
			return float.IsFinite(power.Value);
		}
		return false;
	}

	public static void ReadSensors()
	{
		RefreshPowerInput();
		RefreshBatteryRate();
	}

	public static void ReadSensorsOverlay()
	{
		SampleLocalPower();
	}

	/// <summary>
	/// 本地传感器快照：界面只取这一份，自身不做任何硬件 I/O。
	/// <para>数值由 2.5 s 常驻采样泵刷新；本类型只负责搬运，不触发采样。</para>
	/// </summary>
	public sealed record LocalSensorSnapshot(
		int CpuTemp,
		int GpuTemp,
		int CpuFanRpm,
		int GpuFanRpm,
		int? CpuFanDuty,
		int? GpuFanDuty,
		int? CpuUsage,
		int? GpuUsage,
		int CpuFrequency,
		int GpuCoreFreq,
		float? CpuPower,
		float? GpuPower,
		int GpuMemoryClockMhz,
		int? VramUsage,
		int? VramUsedMb,
		int RamUsage,
		int RamUsedMb,
		bool PreferIntegratedGpu);

	private static readonly LocalSensorSnapshot EmptyLocalSnapshot = new(
		0, 0, -1, -1, null, null, null, null, 0, 0, null, null, 0, null, null, -1, -1, false);
	private static LocalSensorSnapshot _displaySensorSnapshot = EmptyLocalSnapshot;

	/// <summary>读取采样泵发布的最新显示快照。</summary>
	public static LocalSensorSnapshot CurrentLocalSnapshot() => Volatile.Read(ref _displaySensorSnapshot);

	private static LocalSensorSnapshot CaptureLocalSnapshot()
	{
		TryGetLocalRam(out int ramUsage, out int ramUsedMb);
		var ip3 = Program.hw is { UsesIp3Wmi: true } hw ? hw : null;
		return new LocalSensorSnapshot(
			cpuTemp,
			gpuTemp,
			ip3?.CpuFanRpm ?? cpuFanRPM,
			ip3?.GpuFanRpm ?? gpuFanRPM,
			ip3 != null ? null : cpuFan,
			ip3 != null ? null : gpuFan,
			cpuUsage,
			gpuUsage,
			cpuFrequency,
			gpuCoreFreq,
			cpuPower,
			gpuPower,
			gpuMemoryClockMhz,
			vramUsage,
			vramUsedMb,
			ramUsage,
			ramUsedMb,
			_preferIntegratedGpu);
	}

	internal static void SampleLocalPower()
	{
		SensorPollingCounters.Increment(SensorPollingMetric.RequestedRounds);
		SampleLocalPowerCore(includeAuxiliary: true);
	}

	private static void SampleLocalPowerCore(bool includeAuxiliary, bool fromSamplingPump = false)
	{
		// (a) 异常防护：整条采样链在这里兜底（SampleLocalPower 会被 UI 线程的 2s Timer 直接调用，
		// 任何漏出来的异常都会穿过消息循环把进程带走）。
		try
		{

			if (!fromSamplingPump)
			{
				Interlocked.Exchange(ref _lastLocalSampleTick, Environment.TickCount64);
			}
			RefreshLocalMonitoring();

			TryStep(LogUsageIfChanged, "usage-log", countsAsHealthFailure: false);
			if (includeAuxiliary)
			{
				// 供电/电池刷新失败不影响「本地功耗采样链」的健康判定（见 TryStep 的 countsAsHealthFailure）。
				TryStep(ObservePowerWall, "powerwall", countsAsHealthFailure: false);
				TryStep(() => RefreshPowerInput(), "power-input", countsAsHealthFailure: false);
				TryStep(() => RefreshBatteryRate(), "battery-rate", countsAsHealthFailure: false);
			}
			if (_localSamplingQuarantined)
			{
				// (c) 降级中：只做上面的轻量刷新，并检查是否到了自动重试的时间点。
				MaybeRetryQuarantinedSampling();
				return;
			}
			MaintainSamplingHealth();
		}
		catch (SEHException ex)
		{
			LogStepFailure("sample-local", ex);
		}
		catch (AccessViolationException ex)
		{
			LogStepFailure("sample-local", ex);
		}
		catch (Exception ex)
		{
			LogStepFailure("sample-local", ex);
		}
	}

	public static int GetBatteryChargePercentage()
	{
		return batteryCharge;
	}

	public static int GetCPUTemp()
	{
		return cpuTemp;
	}

	public static void KillGPUApps()
	{
	}

	public static void ResetCPUPowerCounter()
	{
		cpuPowerSampler?.Reset();
	}

	public static void DisposeGpuControl()
	{
	}

	public static void RecreateGpuControl()
	{
	}
}
