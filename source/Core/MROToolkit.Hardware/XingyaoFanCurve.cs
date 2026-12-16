using System;
using System.Text.Json;
using System.Threading;
using Microsoft.Win32;
using MROToolkit.Mode;
using static MROToolkit.Hardware.XingyaoPmc2.FanConnection;

namespace MROToolkit.Hardware;

internal static class XingyaoFanCurve
{
	private static readonly object Gate = new object();
	private static XingyaoFanProfile? _runtimeProfile;

	internal sealed record Settings(bool Enabled, byte[] MainTemps, int[] MainPercent,
		byte[] SecondaryTemps, int[] SecondaryPercent);

	private static Timer? _timer;
    internal static bool SoftwareFanActive => _manual || (_timer != null && _current?.Enabled == true);
	private static Action<bool>? _requestSensors;
	private static XingyaoPmc2.FanConnection? _connection;
	private static bool _manual;
	private static bool _suspended;
	private static bool _reloadRequested;
	private static bool _overheated;
	private static string? _currentMode;
	private static Settings? _current;
	private static string? _fault;
	private static long _temperatureAfter;
	private static int _stalledSamples;
	private static int _previousMain;
	private static int _previousSecondary;
	private static long _lastWriteAt;

	internal static Settings Load(string modeId)
	{
		XingyaoFanProfile? profile = XingyaoFanProfile.Current;
		if (profile == null)
			return new Settings(false, Array.Empty<byte>(), Array.Empty<int>(), Array.Empty<byte>(), Array.Empty<int>());
		try
		{
			string? stored = AppConfig.GetString(ConfigKey(modeId));
			if (!string.IsNullOrEmpty(stored) && JsonSerializer.Deserialize<Settings>(stored) is { } settings
				&& XingyaoFanProfile.ValidPoints(settings.MainTemps, settings.MainPercent)
				&& XingyaoFanProfile.ValidPoints(settings.SecondaryTemps, settings.SecondaryPercent))
				return settings;
		}
		catch (JsonException)
		{
		}
		return new Settings(false, (byte[])profile.Temperatures.Clone(), (int[])profile.Percentages.Clone(),
			(byte[])profile.Temperatures.Clone(), (int[])profile.Percentages.Clone());
	}

	internal static (bool Success, string Detail) Save(string modeId, Settings settings)
	{
		XingyaoFanProfile? profile = XingyaoFanProfile.Current;
		if (profile == null || string.IsNullOrWhiteSpace(modeId)
			|| !XingyaoFanProfile.ValidPoints(settings.MainTemps, settings.MainPercent)
			|| !XingyaoFanProfile.ValidPoints(settings.SecondaryTemps, settings.SecondaryPercent))
			return (false, "星耀风扇曲线参数或机型不受支持");

		try
		{
			if (settings.Enabled)
			{
				using var connection = Open(downloadIfMissing: true);
				if (!connection.TryReadRpm(out _, out _, out string detail))
					return (false, "星耀 PMC2 预检失败 · " + detail);
			}
			lock (Gate)
			{
				if (_timer == null)
					return (false, "星耀风扇控制未启动或正在退出");
				if (!settings.Enabled && modeId == _currentMode && !Release("停用曲线"))
				{
					_fault = "停用曲线时交回固件未确认";
					return (false, _fault);
				}
				AppConfig.Set(ConfigKey(modeId), JsonSerializer.Serialize(settings));
				AppConfig.Flush();
				if (modeId == _currentMode)
					_reloadRequested = true;
				_timer.Change(0, profile.IntervalMs);
			}
			return (true, settings.Enabled
				? "星耀曲线已保存，档位生效后按 CPU 温度控制双扇"
				: "星耀曲线已保存，风扇由固件控制");
		}
		catch (Exception ex)
		{
			return (false, "星耀风扇曲线保存失败 · " + ex.Message);
		}
	}

	internal static (bool Success, string Detail) Reset(string modeId)
	{
		XingyaoFanProfile? profile = XingyaoFanProfile.Current;
		if (profile == null)
			return (false, "当前机型没有可用的星耀风扇曲线配置");
		lock (Gate)
		{
			if (modeId == _currentMode && !Release("恢复默认"))
			{
				_fault = "恢复默认时交回固件未确认";
				return (false, _fault);
			}
			AppConfig.Remove(ConfigKey(modeId));
			AppConfig.Flush();
			if (modeId == _currentMode)
				_reloadRequested = true;
			_timer?.Change(0, profile.IntervalMs);
			return (true, "已清除该档星耀曲线，使用固件自动风扇控制");
		}
	}

	internal static void Start(Action<bool> requestSensors)
	{
		XingyaoFanProfile? profile = XingyaoFanProfile.Current;
		if (profile == null)
			return;
		lock (Gate)
		{
			if (_timer != null)
				return;
			_requestSensors = requestSensors;
			_runtimeProfile = profile;
			SystemEvents.PowerModeChanged += OnPowerModeChanged;
			_timer = new Timer(Tick, null, profile.IntervalMs, profile.IntervalMs);
		}
	}

	internal static void Stop()
	{
		lock (Gate)
		{
			if (_timer != null)
			{
				_timer.Dispose();
				_timer = null;
				SystemEvents.PowerModeChanged -= OnPowerModeChanged;
			}
			Release("程序退出", attempts: 3);
			_requestSensors?.Invoke(false);
			_requestSensors = null;
		}
	}

	internal static bool ReleaseForOfficialConsole()
	{
		lock (Gate) return Release("交回官方控制台", attempts: 3);
	}

	private static void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
	{
		lock (Gate)
		{
			if (_timer == null)
				return;
			if (e.Mode == PowerModes.Suspend)
			{
				_suspended = true;
				Release("系统休眠", attempts: 3);
				_requestSensors?.Invoke(false);
			}
			else if (e.Mode == PowerModes.Resume)
			{
				_suspended = false;
				_temperatureAfter = Environment.TickCount64;
				_reloadRequested = true;
			}
		}
	}

	private static void Tick(object? state)
	{
		if (!Monitor.TryEnter(Gate))
			return;
		try
		{
			if (_timer == null || _suspended || _runtimeProfile is not { } profile)
				return;
			if (Helpers.OfficialConsoleIsolation.EcReadOnly)
			{
				_requestSensors?.Invoke(false);
				return;
			}

			PerfModeService? perf = PerfModeService.Instance;
			if (perf?.PendingModeId != null)
			{
				Release("性能档正在切换");
				return;
			}
			string? mode = perf?.ActiveModeId;
			if (_reloadRequested || mode != _currentMode)
			{
				if (!Release("切换档位或曲线"))
					return;
				_currentMode = mode;
				_current = string.IsNullOrEmpty(mode) ? null : Load(mode);
				_fault = null;
				_reloadRequested = false;
			}
			bool enabled = _current?.Enabled == true && _fault == null;
			_requestSensors?.Invoke(enabled);
			if (!enabled)
			{
				Release("软件曲线停用");
				return;
			}

			long age = HardwareControl.CpuTempAgeMs;
			int temperature = Volatile.Read(ref HardwareControl.cpuTemp);
			_overheated = temperature >= (_overheated ? profile.ResumeTempC : profile.CriticalTempC);
			if (age < 0 || age > profile.TemperatureMaxAgeMs
				|| Environment.TickCount64 - age < _temperatureAfter
				|| temperature <= 0 || _overheated)
			{
				Release("CPU 温度过期、无效或过高");
				return;
			}

			ApplyStep(profile, _current!, temperature);
		}
		catch (Exception ex)
		{
			Fault(ex.Message);
		}
		finally
		{
			Monitor.Exit(Gate);
		}
	}

	private static void ApplyStep(XingyaoFanProfile profile, Settings settings, int temperature)
	{
		_connection ??= Open(downloadIfMissing: false);
		if (!_connection.TryReadRpm(out int main, out int second, out string detail))
		{
			Fault(detail);
			return;
		}
		bool stalled = main < profile.StallRpm || second < profile.StallRpm;
		_stalledSamples = _manual && stalled ? _stalledSamples + 1 : 0;
		if (_stalledSamples >= profile.StallSamples)
		{
			Fault("风扇转速持续低于最低运行值");
			return;
		}

		int mainTarget = ResolveTarget(settings.MainTemps, settings.MainPercent, temperature, profile.MainMinRpm, profile.MainMaxRpm, main, profile.StartRpm);
		int secondTarget = ResolveTarget(settings.SecondaryTemps, settings.SecondaryPercent, temperature,
			profile.SecondaryMinRpm, profile.SecondaryMaxRpm, second, profile.StartRpm);
		long now = Environment.TickCount64;
		if (_manual && mainTarget == _previousMain && secondTarget == _previousSecondary && now - _lastWriteAt < profile.RefreshMs)
			return;

		// 任一路写入失败也可能已接管，先标记所有权以保证交回。
		bool takingOver = !_manual;
		_manual = true;
		if (!_connection.TrySetRpm(mainTarget, secondTarget, out detail))
		{
			Fault(detail);
			return;
		}
		_previousMain = mainTarget;
		_previousSecondary = secondTarget;
		_lastWriteAt = now;
		if (takingOver)
			Logger.WriteLine($"[xingyao-fan] 软件曲线已下发 · {_connection.Channel} · CPU {temperature}°C · 目标 {mainTarget}/{secondTarget} RPM");
	}

	internal static int ResolveTarget(byte[] temps, int[] percent, int temperature, int min, int max, int actual, int startRpm)
	{
		var points = new FanCurvePoint[temps.Length];
		for (int i = 0; i < points.Length; i++)
			points[i] = new FanCurvePoint(temps[i], percent[i] * max / 100);
		int minimum = actual < min ? startRpm : min;
		int rpm = FanCurveEngine.InterpolateRpm(points, temperature, minimum, max);
		int step = XingyaoFanProfile.RpmStep;
		return Math.Clamp((rpm + step / 2) / step * step, minimum, max);
	}

	private static bool Release(string reason, int attempts = 1)
	{
		if (_connection == null)
			return true;
		if (_manual)
		{
			string detail = "";
			bool released = false;
			for (int i = 0; i < attempts && !released; i++)
				released = _connection.TryRestoreAuto(out detail);
			if (!released)
			{
				Logger.WriteErrorIfChanged("xingyao-fan-release", "[xingyao-fan] 交回未确认 · " + reason + " · " + detail);
				return false;
			}
			Logger.WriteLine("[xingyao-fan] 已发送固件自动控制命令 · " + reason);
		}
		_manual = false;
		_stalledSamples = 0;
		_connection.Dispose();
		_connection = null;
		return true;
	}

	private static void Fault(string reason)
	{
		_fault = reason;
		Logger.WriteError("[xingyao-fan] 软件曲线停止 · " + reason);
		Release("控制失败", attempts: 3);
	}

	private static string ConfigKey(string modeId) => "xingyao_fan_curve_" + modeId;
}
