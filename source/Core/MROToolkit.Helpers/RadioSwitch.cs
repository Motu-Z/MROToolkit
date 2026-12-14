//     都 `using Windows.Devices.Radios;` ⇒ 厂商自己就是用 **Windows Radio API** 切这两个开关，

//

//

//

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace MROToolkit.Helpers;

internal enum RadioSwitchKind
{
	Wifi,
	Bluetooth
}

internal static class RadioSwitch
{
	private sealed class Entry
	{
		internal bool Available;
		internal bool On;
		internal string StateText = "未知";
		internal string Note = string.Empty;
	}

	private static readonly object Gate = new object();

	private static readonly Dictionary<RadioSwitchKind, Entry> Cache = new Dictionary<RadioSwitchKind, Entry>
	{
		[RadioSwitchKind.Wifi] = new Entry(),
		[RadioSwitchKind.Bluetooth] = new Entry()
	};

	private static int _started;

	// 缓存 Radio 对象：600ms 轮询时不再每次 FindAll/FromId（那两次 WinRT 枚举才是主要开销），
	// 只读缓存的 Radio.State；15s 或读失败时才重新枚举。
	private static readonly Dictionary<RadioSwitchKind, Radio> CachedRadios = new();
	private static long _lastRadioEnumerationTick;

	private static RadioAccessStatus? _access;

	internal static Action AvailabilityChanged;

	/// <summary>系统/硬件 Radio 状态变化（key=WiFi/蓝牙，on=当前状态）。</summary>
	internal static event Action<RadioSwitchKind, bool>? StateChanged;

	internal static void Start()
	{
		if (Interlocked.Exchange(ref _started, 1) != 0)
		{
			return;
		}
		// 首扫稍等启动，之后 600ms 一次。
		// 这个节拍和 OpenRevo 的 slow track 一致（50ms 主循环 × 12 tick）：
		// WinRT Radio 读取约 0.5ms，不会造成 CPU 负担；3s 一次会让系统开关看起来“没反应”。
		_ = Task.Run(async delegate
		{
			await Task.Delay(200).ConfigureAwait(continueOnCapturedContext: false);
			while (true)
			{
				await PollOnceAsync().ConfigureAwait(continueOnCapturedContext: false);
				await Task.Delay(600).ConfigureAwait(continueOnCapturedContext: false);
			}
		});
	}

	internal static bool Available(RadioSwitchKind kind)
	{
		lock (Gate)
		{
			return Cache.TryGetValue(kind, out Entry entry) && entry.Available;
		}
	}

	internal static bool TryGet(RadioSwitchKind kind, out bool on, out string note)
	{
		lock (Gate)
		{
			if (Cache.TryGetValue(kind, out Entry entry) && entry.Available)
			{
				on = entry.On;
				note = entry.StateText;
				return true;
			}
		}
		on = false;
		note = "不可用（未探测到或无访问权限）";
		return false;
	}

	internal static async Task<(bool ok, string note)> SetAsync(RadioSwitchKind kind, bool on)
	{
		try
		{
			RadioAccessStatus access = await EnsureAccessAsync().ConfigureAwait(continueOnCapturedContext: false);
			if (access != RadioAccessStatus.Allowed)
			{
				return (false, $"无 Radio 访问权限（{access}）");
			}
			DeviceInformationCollection devices = await DeviceInformation.FindAllAsync(Radio.GetDeviceSelector())
				.AsTask().ConfigureAwait(continueOnCapturedContext: false);
			foreach (DeviceInformation device in devices)
			{
				Radio radio = await Radio.FromIdAsync(device.Id).AsTask().ConfigureAwait(continueOnCapturedContext: false);
				if (radio == null || MapKind(radio.Kind) != kind)
				{
					continue;
				}

				if (on && radio.State != RadioState.Off && radio.State != RadioState.On)
				{
					UpdateCache(kind, radio.State);
					return (false, $"当前状态为 {radio.State}（硬件开关 / 飞行模式 / 被禁用）⇒ 软件打不开");
				}
				RadioAccessStatus setResult = await radio.SetStateAsync(on ? RadioState.On : RadioState.Off)
					.AsTask().ConfigureAwait(continueOnCapturedContext: false);
				if (setResult != RadioAccessStatus.Allowed)
				{
					UpdateCache(kind, radio.State);
					return (false, $"SetState 被拒绝（{setResult}）");
				}
				await Task.Delay(400).ConfigureAwait(continueOnCapturedContext: false);
				Radio after = await Radio.FromIdAsync(device.Id).AsTask().ConfigureAwait(continueOnCapturedContext: false);
				RadioState state = after?.State ?? RadioState.Unknown;
				UpdateCache(kind, state);
				bool ok = on ? state == RadioState.On : state == RadioState.Off;
				return (ok, ok
					? $"已{(on ? "打开" : "关闭")}（回读 {state} ✅）"
					: $"写后回读不一致（{state}）⚠️");
			}
			return (false, "未找到对应的 Radio 设备");
		}
		catch (Exception ex)
		{
			return (false, ex.GetType().Name + " " + ex.Message);
		}
	}

	private static async Task PollOnceAsync()
	{
		try
		{
			RadioAccessStatus access = await EnsureAccessAsync().ConfigureAwait(continueOnCapturedContext: false);
			if (access != RadioAccessStatus.Allowed)
			{
				SetUnavailableAll($"无 Radio 访问权限（{access}）");
				return;
			}
			bool wasWifi = Available(RadioSwitchKind.Wifi);
			bool wasBt = Available(RadioSwitchKind.Bluetooth);
			long now = Environment.TickCount64;
			if (CachedRadios.Count == 0 || now - _lastRadioEnumerationTick > 15000)
			{
				CachedRadios.Clear();
				DeviceInformationCollection devices = await DeviceInformation.FindAllAsync(Radio.GetDeviceSelector())
					.AsTask().ConfigureAwait(continueOnCapturedContext: false);
				foreach (DeviceInformation device in devices)
				{
					Radio radio = await Radio.FromIdAsync(device.Id).AsTask().ConfigureAwait(continueOnCapturedContext: false);
					if (radio == null)
					{
						continue;
					}
					RadioSwitchKind? kind = MapKind(radio.Kind);
					if (kind.HasValue)
					{
						CachedRadios[kind.Value] = radio;
					}
				}
				_lastRadioEnumerationTick = now;
			}
			bool sawWifi = false;
			bool sawBt = false;
			foreach (KeyValuePair<RadioSwitchKind, Radio> pair in CachedRadios)
			{
				try
				{
					UpdateCache(pair.Key, pair.Value.State);
					if (pair.Key == RadioSwitchKind.Wifi) sawWifi = true;
					else sawBt = true;
				}
				catch
				{
					CachedRadios.Remove(pair.Key);
					break;
				}
			}
			if (!sawWifi)
			{
				SetUnavailable(RadioSwitchKind.Wifi, "本机没有 WiFi 无线电（或已禁用）");
			}
			if (!sawBt)
			{
				SetUnavailable(RadioSwitchKind.Bluetooth, "本机没有蓝牙无线电（或已禁用）");
			}
			if (wasWifi != Available(RadioSwitchKind.Wifi) || wasBt != Available(RadioSwitchKind.Bluetooth))
			{
				try
				{
					AvailabilityChanged?.Invoke();
				}
				catch
				{
				}
			}
		}
		catch (Exception ex)
		{
			CachedRadios.Clear();
			SetUnavailableAll(ex.GetType().Name + " " + ex.Message);
		}
	}

	private static async Task<RadioAccessStatus> EnsureAccessAsync()
	{
		RadioAccessStatus? cached = _access;
		if (cached.HasValue)
		{
			return cached.Value;
		}
		try
		{
			RadioAccessStatus status = await Radio.RequestAccessAsync().AsTask().ConfigureAwait(continueOnCapturedContext: false);
			_access = status;
			return status;
		}
		catch
		{
			_access = RadioAccessStatus.DeniedBySystem;
			return RadioAccessStatus.DeniedBySystem;
		}
	}

	private static RadioSwitchKind? MapKind(RadioKind kind)
	{
		return kind switch
		{
			RadioKind.WiFi => RadioSwitchKind.Wifi,
			RadioKind.Bluetooth => RadioSwitchKind.Bluetooth,
			_ => null
		};
	}

	private static void UpdateCache(RadioSwitchKind kind, RadioState state)
	{
		bool changed;
		bool on;
		lock (Gate)
		{
			Entry entry = Cache[kind];
			bool wasAvailable = entry.Available;
			bool wasOn = entry.On;
			entry.Available = true;
			entry.On = state == RadioState.On;
			entry.StateText = state.ToString();
			entry.Note = string.Empty;
			on = entry.On;
			changed = !wasAvailable || wasOn != on;
		}
		if (changed)
		{
			try
			{
				StateChanged?.Invoke(kind, on);
			}
			catch
			{
			}
		}
	}

	private static void SetUnavailable(RadioSwitchKind kind, string note)
	{
		lock (Gate)
		{
			Entry entry = Cache[kind];
			entry.Available = false;
			entry.On = false;
			entry.StateText = "不可用";
			entry.Note = note;
		}
	}

	private static void SetUnavailableAll(string note)
	{
		SetUnavailable(RadioSwitchKind.Wifi, note);
		SetUnavailable(RadioSwitchKind.Bluetooth, note);
	}
}
