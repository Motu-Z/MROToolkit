//

//      <c>busy = (kernel + user) − idle</c>，<c>usage% = busy / (kernel + user) × 100</c>

//

//

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace MROToolkit.Hardware;

internal sealed class CpuUsageSampler : IDisposable
{
	private const string CategoryName = "Processor Information";

	private const string UtilityCounterName = "% Processor Utility";

	private const string TimeCounterName = "% Processor Time";

	private const string InstanceName = "_Total";

	internal const int MinSampleIntervalMs = 900;

	private readonly object _sync = new object();

	private PerformanceCounter _counter;

	private string _counterName = "";

	private int _initializing;

	private long _nextInitializationTick;

	private long _nextSystemTimesRetryTick;

	private bool _disposed;

	private int? _lastUsage;

	private long _lastRealSampleTicks;

	private int _lastIntervalMs;

	private string _source = "未就绪";

	private bool _systemTimesPrimed;

	private ulong _prevIdle;

	private ulong _prevKernel;

	private ulong _prevUser;

	internal string Source
	{
		get
		{
			lock (_sync)
			{
				return _source;
			}
		}
	}

	internal int LastIntervalMs
	{
		get
		{
			lock (_sync)
			{
				return _lastIntervalMs;
			}
		}
	}

	internal bool UsingSystemTimesFallback
	{
		get
		{
			lock (_sync)
			{
				return _counter == null && _systemTimesPrimed;
			}
		}
	}

	internal int? Sample()
	{
		lock (_sync)
		{
			if (_disposed)
			{
				return null;
			}
			long now = Environment.TickCount64;

			if (_lastUsage.HasValue && _lastRealSampleTicks != 0L && now - _lastRealSampleTicks < MinSampleIntervalMs)
			{
				return _lastUsage;
			}
			int? value = null;
			string source = null;
			if (_counter != null)
			{
				try
				{
					float pct = _counter.NextValue();

					if (float.IsFinite(pct) && pct >= 0f)
					{
						value = (int)Math.Round(Math.Clamp(pct, 0f, 100f));
						source = "性能计数器 " + CategoryName + "/" + InstanceName + "/" + _counterName;
					}
				}
				catch (Exception ex)
				{
					InvalidateCounterLocked("CPU 占用计数器读取失败：" + ex.Message);
				}
			}
			if (!value.HasValue)
			{
				if (_counter == null)
				{

					StartInitializationLocked(now);
				}
				int? fallback = SampleSystemTimesLocked(now);
				if (fallback.HasValue)
				{
					value = fallback;
					source = "GetSystemTimes 差值（系统总时间判据）";
				}
			}
			if (value.HasValue)
			{
				_lastIntervalMs = (_lastRealSampleTicks == 0L) ? 0 : (int)(now - _lastRealSampleTicks);
				_lastRealSampleTicks = now;
				_lastUsage = value;
				_source = source;
				return value;
			}
			return null;
		}
	}

	private void StartInitializationLocked(long now)
	{
		if (_disposed || _counter != null || now < _nextInitializationTick || Interlocked.CompareExchange(ref _initializing, 1, 0) != 0)
		{
			return;
		}
		Task.Run((Action)Initialize);
	}

	private void Initialize()
	{
		PerformanceCounter created = null;
		string createdName = "";
		try
		{
			created = new PerformanceCounter(CategoryName, UtilityCounterName, InstanceName, readOnly: true);

			created.NextValue();
			createdName = UtilityCounterName;
			Logger.WriteLine("CPU usage source: 性能计数器 " + CategoryName + "/" + InstanceName + "/" + UtilityCounterName + "（任务管理器同源）");
		}
		catch (Exception ex)
		{
			created?.Dispose();
			created = null;
			Logger.WriteLineThrottled("cpu-usage", "CPU 占用：% Processor Utility 不可用（" + ex.Message + "）⇒ 改试 % Processor Time", 60000);
			try
			{
				created = new PerformanceCounter(CategoryName, TimeCounterName, InstanceName, readOnly: true);
				created.NextValue();
				createdName = TimeCounterName;
				Logger.WriteLine("CPU usage source: 性能计数器 " + CategoryName + "/" + InstanceName + "/" + TimeCounterName);
			}
			catch (Exception ex2)
			{
				created?.Dispose();
				created = null;
				Logger.WriteLineThrottled("cpu-usage",
					"CPU 占用：性能计数器都不可用（" + ex2.Message + "）⇒ 回退 GetSystemTimes 差值（系统总时间判据）", 60000);
			}
		}
		lock (_sync)
		{
			if (!_disposed && created != null)
			{
				_counter = created;
				_counterName = createdName;
				created = null;
				_nextInitializationTick = 0L;
			}
			Interlocked.Exchange(ref _initializing, 0);
			if (_counter == null)
			{

				_nextInitializationTick = Environment.TickCount64 + 60000;
			}
		}
		created?.Dispose();
	}

	private int? SampleSystemTimesLocked(long now)
	{
		if (now < _nextSystemTimesRetryTick)
		{
			return null;
		}
		if (!GetSystemTimes(out FileTime idleTime, out FileTime kernelTime, out FileTime userTime))
		{
			_nextSystemTimesRetryTick = now + 30000;
			Logger.WriteLineThrottled("cpu-usage", "CPU 占用：GetSystemTimes 调用失败 ⇒ 30 s 后重试", 60000);
			return null;
		}
		ulong idle = idleTime.ToUInt64();
		ulong kernel = kernelTime.ToUInt64();
		ulong user = userTime.ToUInt64();
		if (!_systemTimesPrimed)
		{
			_prevIdle = idle;
			_prevKernel = kernel;
			_prevUser = user;
			_systemTimesPrimed = true;
			return null;
		}
		ulong idleDelta = idle - _prevIdle;
		ulong kernelDelta = kernel - _prevKernel;
		ulong userDelta = user - _prevUser;
		_prevIdle = idle;
		_prevKernel = kernel;
		_prevUser = user;
		ulong total = kernelDelta + userDelta;
		if (total == 0L)
		{
			return null;
		}
		ulong busy = (total > idleDelta) ? (total - idleDelta) : 0L;
		double pct = busy * 100.0 / total;
		if (!double.IsFinite(pct))
		{
			return null;
		}
		return (int)Math.Round(Math.Clamp(pct, 0.0, 100.0));
	}

	private void InvalidateCounterLocked(string reason)
	{
		PerformanceCounter counter = _counter;
		_counter = null;
		_counterName = "";
		_nextInitializationTick = Environment.TickCount64 + 5000;
		Logger.WriteLineThrottled("cpu-usage", "CPU 占用：" + reason + " ⇒ 暂时改用 GetSystemTimes 差值，5 s 后重试计数器", 30000);
		counter?.Dispose();
	}

	public void Dispose()
	{
		PerformanceCounter counter;
		lock (_sync)
		{
			_disposed = true;
			counter = _counter;
			_counter = null;
		}
		counter?.Dispose();
	}

	// ══════════════════════════════════════════════════════════════════

	// ══════════════════════════════════════════════════════════════════

	[StructLayout(LayoutKind.Sequential)]
	private struct FileTime
	{
		public uint Low;

		public uint High;

		public ulong ToUInt64()
		{
			return ((ulong)High << 32) | Low;
		}
	}

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern bool GetSystemTimes(out FileTime idleTime, out FileTime kernelTime, out FileTime userTime);
}
