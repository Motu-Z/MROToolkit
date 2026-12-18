using System;
using System.Collections.Generic;
using System.Management;

namespace MROToolkit.Hardware;

internal enum EmdoorEwmiGroup : byte
{
	System = 0x01,
	Sensor = 0x02,
	Control = 0x03
}

internal enum EmdoorEwmiCommand : byte
{
	SystemGetVersion = 0x01,
	SensorGetFanRpm = 0x01,
	ControlGetWinKey = 0x01,
	ControlSetWinKey = 0x02,
	ControlGetFnKey = 0x03,
	ControlSetFnKey = 0x04,
	ControlGetCopilotKey = 0x05,
	ControlGetTouchpad = 0x07,
	ControlSetTouchpad = 0x08,
	ControlGetPerformanceMode = 0x09,
	ControlSetPerformanceMode = 0x0A
}

/// <summary>固件性能档位原始值。</summary>
internal enum EmdoorEwmiPerformanceMode : byte
{
	Unknown = 0,
	Balanced = 1,
	Performance = 2
}

/// <summary>快捷开关。Copilot 键只读，原始值不是 0/1。</summary>
internal enum EmdoorEwmiSwitch
{
	WinKey,
	FnKey,
	CopilotKey,
	Touchpad
}

/// <summary>一个快捷开关的原始读数。</summary>
internal sealed record EmdoorEwmiSwitchSample(EmdoorEwmiSwitch Switch, byte Raw, string Error)
{
	internal bool Ok => Error.Length == 0;

	/// <summary>Win 锁、Fn 锁、触摸板用 0/1 表示，Copilot 键保留固件原始值。</summary>
	internal bool? AsBoolean => Switch == EmdoorEwmiSwitch.CopilotKey
		? null
		: Ok && Raw <= 1 ? Raw != 0 : null;
}

internal sealed record EmdoorEwmiReply(byte Status, byte[] Data)
{
	internal bool Ok => Status == 0;

	internal byte Byte(int index) => Data[index];

	internal ushort UInt16(int index) => (ushort)(Data[index] | (Data[index + 1] << 8));
}

internal sealed record EmdoorWmiClassProbe(
	bool ClassFound,
	IReadOnlyList<string> Instances,
	string Error)
{
	internal bool Available => ClassFound && Instances.Count > 0;
}

internal sealed record EmdoorEwmiProbeResult(
	EmdoorWmiClassProbe Method,
	EmdoorWmiClassProbe Event,
	IReadOnlyDictionary<string, EmdoorWmiClassProbe> EmdAcpiClasses)
{
	internal bool Available => Method.Available;

	internal bool HasEmdAcpiSignature
	{
		get
		{
			foreach (EmdoorWmiClassProbe probe in EmdAcpiClasses.Values)
			{
				if (probe.ClassFound)
				{
					return true;
				}
			}
			return false;
		}
	}
}

/// <summary>亿道 Intel EWMI 的只读 WMI 可接入性探测。</summary>
internal static class EmdoorEwmi
{
	internal const string MethodClassName = "OemWMIMethod";
	internal const string EventClassName = "OemWMIEvent";
	internal const string MethodGuid = "0B30FD67-1B62-4FCA-B10B-50DC7ADE6A39";
	internal const string WmiNamespacePath = @"root\WMI";
	internal const string MethodName = "OemWMIfun";
	internal const string InputParameterName = "u8Input";
	internal const string OutputParameterName = "u8Output";
	internal const int RequestSize = 64;

	/// <summary>协议版本 01/01 的期望应答。</summary>
	internal static readonly byte[] ExpectedVersion = { 1, 0, 1, 0 };

	/// <summary>一次快照的整体时间预算；用尽后停止余下查询。</summary>
	private const int SnapshotBudgetMs = 4000;

	/// <summary>采样连续失败后的退避起点与上限。</summary>
	private const int SamplingBackoffBaseMs = 5000;
	private const int SamplingBackoffMaxMs = 60000;

	internal static readonly string[] EmdAcpiClassNames =
	{
		"EmdAcpi_LoadDefault",
		"EmdAcpi_ECInformation",
		"EmdAcpi_LedControl",
		"EmdAcpi_FanControl",
		"EmdAcpi_GetTypeCVBUS",
		"EmdAcpi_PowerPlanMode",
		"EmdAcpi_FunctionKey",
		"EmdAcpi_Keyboard_BackLight",
		"EmdAcpi_Battery_Charge_Mode",
		"EmdAcpi_Keyboard_BackLight_Status",
		"EmdAcpi_SetSecureBoot",
		"EmdAcpi_AutoPowerOn"
	};

	private static readonly string[] EmdAcpiSignatureClassNames =
	{
		"EmdAcpi_PowerPlanMode",
		"EmdAcpi_FanControl"
	};

	private static readonly object Gate = new();
	private static EmdoorEwmiProbeResult? _cachedAvailability;
	private static long _cacheExpires;
	private static EmdoorEwmiClient? _client;
	private static string _connectDetail = "";
	private static int _consecutiveSamplingFailures;
	private static long _samplingRetryNotBefore;

	/// <summary>通道是否已完成 GUID 校验与版本握手。</summary>
	internal static bool IsConnected
	{
		get
		{
			lock (Gate)
			{
				return _client is { IsConnected: true };
			}
		}
	}

	/// <summary>最近一次连接尝试的结果文本。</summary>
	internal static string ConnectDetail
	{
		get
		{
			lock (Gate)
			{
				return _connectDetail;
			}
		}
	}

	/// <summary>已握手通过的协议版本文本。</summary>
	internal static string ProtocolVersion
	{
		get
		{
			lock (Gate)
			{
				return _client?.ProtocolVersion ?? "";
			}
		}
	}

	/// <summary>
	/// 建立通道：类 GUID 校验通过并完成一次版本握手才算连接成功。
	/// 握手失败的连接会被丢弃，下次调用重新尝试。
	/// </summary>
	internal static bool Connect()
	{
		lock (Gate)
		{
			if (_client is { IsConnected: true })
			{
				return true;
			}

			_client?.Dispose();
			_client = EmdoorEwmiClient.TryCreate(out string detail);
			_connectDetail = detail;
			if (_client == null)
			{
				Logger.WriteLineThrottled("emdoor-ewmi-connect", "[emdoor-ewmi] 连接失败：" + detail, 30000);
			}
			return _client != null;
		}
	}

	/// <summary>丢弃当前通道，下次调用重新握手。</summary>
	internal static void Disconnect()
	{
		EmdoorEwmiClient? client;
		lock (Gate)
		{
			client = _client;
			_client = null;
			_consecutiveSamplingFailures = 0;
			_samplingRetryNotBefore = 0;
		}
		client?.Dispose();
	}

	/// <summary>取当前已握手通道；未连接时在锁内建立。</summary>
	private static bool TryEnsureClient(out EmdoorEwmiClient client, out string detail)
	{
		lock (Gate)
		{
			if (_client is { IsConnected: true })
			{
				client = _client;
				_connectDetail = ReadyDetail(client);
				detail = "";
				return true;
			}
			if (!Connect())
			{
				client = null!;
				detail = _connectDetail;
				return false;
			}
			client = _client!;
			detail = "";
			return true;
		}
	}

	/// <summary>读取一次性只读快照；每项独立成败。</summary>
	internal static EmdoorEwmiSnapshot? ReadSnapshot()
	{
		EmdoorEwmiClient client;
		lock (Gate)
		{
			// 连续失败后的退避期内直接返回，不让反复故障占住采样线程。
			long now = Environment.TickCount64;
			if (now < _samplingRetryNotBefore)
			{
				_connectDetail = "采样退避中，" + (_samplingRetryNotBefore - now) + "ms 后重试";
				return null;
			}

			if (_client is not { IsConnected: true } && !Connect())
			{
				RegisterSamplingFailure();
				return null;
			}
			client = _client!;
			_connectDetail = ReadyDetail(client);
		}

		long deadline = Environment.TickCount64 + SnapshotBudgetMs;
		bool transportFailed = false;
		bool Exhausted() => transportFailed || Environment.TickCount64 >= deadline;
		void MarkTransportFailure()
		{
			// 通道已经不可用，余下查询不会再成功。
			transportFailed = true;
		}
		const string budgetError = "快照时间预算已用尽";

		EmdoorEwmiPerformanceMode mode = EmdoorEwmiPerformanceMode.Unknown;
		string modeError = "";
		if (Exhausted())
		{
			modeError = budgetError;
		}
		else if (client.TryReadByte(EmdoorEwmiGroup.Control, EmdoorEwmiCommand.ControlGetPerformanceMode, 0,
			out byte rawMode, out string modeDetail))
		{
			if (!EmdoorEwmiProtocol.TryParsePerformanceMode(rawMode, out mode, out modeError))
			{
				modeError = modeError.Length == 0 ? modeDetail : modeError;
			}
		}
		else
		{
			modeError = modeDetail;
			if (client.LastFailureIsTransport)
			{
				MarkTransportFailure();
			}
		}

		List<EmdoorEwmiFanReading> fans = new(2);
		for (byte index = 0; index < 2; index++)
		{
			if (Exhausted())
			{
				fans.Add(new EmdoorEwmiFanReading(index, -1, budgetError));
			}
			else if (client.TryReadUInt16(EmdoorEwmiGroup.Sensor, EmdoorEwmiCommand.SensorGetFanRpm, index,
				out ushort rawRpm, out string fanDetail))
			{
				if (EmdoorEwmiProtocol.TryNormalizeFanRpm(rawRpm, out int rpm, out string normalizeDetail))
				{
					fans.Add(new EmdoorEwmiFanReading(index, rpm, ""));
				}
				else
				{
					fans.Add(new EmdoorEwmiFanReading(index, -1, normalizeDetail));
				}
			}
			else
			{
				fans.Add(new EmdoorEwmiFanReading(index, -1, fanDetail));
				if (client.LastFailureIsTransport)
				{
					MarkTransportFailure();
				}
			}
		}

		List<EmdoorEwmiSwitchSample> switches = new(4);
		foreach (EmdoorEwmiSwitch item in SwitchOrder)
		{
			if (Exhausted())
			{
				switches.Add(new EmdoorEwmiSwitchSample(item, 0, budgetError));
			}
			else if (TryReadSwitchSample(client, item, out byte value, out string switchDetail))
			{
				switches.Add(new EmdoorEwmiSwitchSample(item, value, ""));
			}
			else
			{
				switches.Add(new EmdoorEwmiSwitchSample(item, 0, switchDetail));
				if (client.LastFailureIsTransport)
				{
					MarkTransportFailure();
				}
			}
		}

		EmdoorEwmiBatteryReading? battery = EmdoorEwmiBatteryReading.TryRead(out string batteryError);
		lock (Gate)
		{
			if (ReferenceEquals(_client, client))
			{
				if (transportFailed)
				{
					RegisterSamplingFailure();
					_connectDetail = "状态读取失败，采样退避中";
				}
				else
				{
					RegisterSamplingSuccess();
					_connectDetail = ReadyDetail(client);
				}
			}
		}
		return new EmdoorEwmiSnapshot(
			Environment.TickCount64,
			client.ProtocolVersion,
			client.InstancePath,
			mode,
			modeError,
			fans,
			switches,
			battery?.OnAc,
			battery?.Charging,
			battery?.Percent ?? -1,
			battery == null ? batteryError : "");
	}

	/// <summary>读取当前性能档位。</summary>
	internal static bool TryGetPerformanceMode(out EmdoorEwmiPerformanceMode mode, out string detail)
	{
		mode = EmdoorEwmiPerformanceMode.Unknown;
		detail = "";
		if (!TryEnsureClient(out EmdoorEwmiClient client, out detail))
		{
			return false;
		}
		if (!client.TryReadByte(EmdoorEwmiGroup.Control, EmdoorEwmiCommand.ControlGetPerformanceMode, 0,
			out byte raw, out detail))
		{
			return false;
		}
		if (!EmdoorEwmiProtocol.TryParsePerformanceMode(raw, out mode, out detail))
		{
			return false;
		}
		return true;
	}

	/// <summary>
	/// 切换性能档位。仅接受 1（均衡）与 2（性能）两档，写入后回读确认。
	/// </summary>
	internal static bool TrySetPerformanceMode(int mode, out string detail)
	{
		detail = "";
		if (mode is not ((int)EmdoorEwmiPerformanceMode.Balanced or (int)EmdoorEwmiPerformanceMode.Performance))
		{
			detail = "EWMI 仅支持 1（均衡）与 2（性能）两档，请求值=" + mode;
			return false;
		}
		if (!TryEnsureClient(out EmdoorEwmiClient client, out detail))
		{
			return false;
		}
		bool ok = client.TryWriteAndConfirm(EmdoorEwmiGroup.Control, EmdoorEwmiCommand.ControlSetPerformanceMode,
			EmdoorEwmiCommand.ControlGetPerformanceMode, (byte)mode, (byte)mode,
			settleBeforeReadback: false, out detail);
		if (!ok)
		{
			Logger.WriteError("[emdoor-ewmi] 性能档写入未确认：" + detail);
		}
		return ok;
	}

	/// <summary>读取一个快捷开关的原始值。</summary>
	internal static bool TryGetSwitch(EmdoorEwmiSwitch target, out byte raw, out string detail)
	{
		raw = 0;
		detail = "";
		if (!TryEnsureClient(out EmdoorEwmiClient client, out detail))
		{
			return false;
		}
		// Copilot 键的原始值不是 0/1，只原样返回；二值开关遇到非 0/1 有界重读。
		if (target == EmdoorEwmiSwitch.CopilotKey)
		{
			return client.TryReadByte(EmdoorEwmiGroup.Control, GetCommand(target), 0, out raw, out detail);
		}
		if (!client.TryReadBinarySwitch(GetCommand(target), out bool value, out detail))
		{
			return false;
		}
		raw = value ? (byte)1 : (byte)0;
		return true;
	}

	/// <summary>写入一个快捷开关，写入后回读确认。</summary>
	internal static bool TrySetSwitch(EmdoorEwmiSwitch target, bool on, out string detail)
	{
		detail = "";
		if (target == EmdoorEwmiSwitch.CopilotKey)
		{
			detail = "Copilot 键锁尚无写入验证，保持只读";
			return false;
		}
		if (!TryEnsureClient(out EmdoorEwmiClient client, out detail))
		{
			return false;
		}
		byte expected = on ? (byte)1 : (byte)0;
		bool ok = client.TryWriteAndConfirm(EmdoorEwmiGroup.Control, SetCommand(target),
			GetCommand(target), expected, expected, settleBeforeReadback: true, out detail);
		if (!ok)
		{
			Logger.WriteError("[emdoor-ewmi] " + target + " 写入未确认：" + detail);
		}
		return ok;
	}

	/// <summary>读取一路风扇转速（0 或 1）。</summary>
	internal static bool TryGetFanRpm(int index, out int rpm, out string detail)
	{
		rpm = -1;
		detail = "";
		if (index is not (0 or 1))
		{
			detail = "风扇通道只支持 0 与 1，请求值=" + index;
			return false;
		}
		if (!TryEnsureClient(out EmdoorEwmiClient client, out detail))
		{
			return false;
		}
		if (!client.TryReadUInt16(EmdoorEwmiGroup.Sensor, EmdoorEwmiCommand.SensorGetFanRpm, (byte)index,
			out ushort raw, out detail))
		{
			return false;
		}
		return EmdoorEwmiProtocol.TryNormalizeFanRpm(raw, out rpm, out detail);
	}

	private static readonly EmdoorEwmiSwitch[] SwitchOrder =
	{
		EmdoorEwmiSwitch.WinKey,
		EmdoorEwmiSwitch.FnKey,
		EmdoorEwmiSwitch.CopilotKey,
		EmdoorEwmiSwitch.Touchpad
	};

	/// <summary>
	/// 读取一个开关样本：Copilot 键只取原始值，二值开关遇到非 0/1 有界重读。
	/// </summary>
	private static bool TryReadSwitchSample(EmdoorEwmiClient client, EmdoorEwmiSwitch target,
		out byte raw, out string detail)
	{
		raw = 0;
		detail = "";
		if (target == EmdoorEwmiSwitch.CopilotKey)
		{
			return client.TryReadByte(EmdoorEwmiGroup.Control, GetCommand(target), 0, out raw, out detail);
		}
		if (!client.TryReadBinarySwitch(GetCommand(target), out bool value, out detail))
		{
			return false;
		}
		raw = value ? (byte)1 : (byte)0;
		return true;
	}

	/// <summary>采样失败计数加一并延长退避窗口。</summary>
	private static void RegisterSamplingFailure()
	{
		_consecutiveSamplingFailures++;
		int shift = Math.Min(_consecutiveSamplingFailures - 1, 4);
		long delay = Math.Min((long)SamplingBackoffBaseMs << shift, SamplingBackoffMaxMs);
		_samplingRetryNotBefore = Environment.TickCount64 + delay;
	}

	/// <summary>采样成功后退避窗口清零。</summary>
	private static void RegisterSamplingSuccess()
	{
		_consecutiveSamplingFailures = 0;
		_samplingRetryNotBefore = 0;
	}

	private static string ReadyDetail(EmdoorEwmiClient client) =>
		"EWMI 通道就绪 · 实例=" + client.InstancePath + " · 协议=" + client.ProtocolVersion;

	private static EmdoorEwmiCommand GetCommand(EmdoorEwmiSwitch target) => target switch
	{
		EmdoorEwmiSwitch.WinKey => EmdoorEwmiCommand.ControlGetWinKey,
		EmdoorEwmiSwitch.FnKey => EmdoorEwmiCommand.ControlGetFnKey,
		EmdoorEwmiSwitch.CopilotKey => EmdoorEwmiCommand.ControlGetCopilotKey,
		EmdoorEwmiSwitch.Touchpad => EmdoorEwmiCommand.ControlGetTouchpad,
		_ => throw new ArgumentOutOfRangeException(nameof(target))
	};

	private static EmdoorEwmiCommand SetCommand(EmdoorEwmiSwitch target) => target switch
	{
		EmdoorEwmiSwitch.WinKey => EmdoorEwmiCommand.ControlSetWinKey,
		EmdoorEwmiSwitch.FnKey => EmdoorEwmiCommand.ControlSetFnKey,
		EmdoorEwmiSwitch.Touchpad => EmdoorEwmiCommand.ControlSetTouchpad,
		_ => throw new ArgumentOutOfRangeException(nameof(target))
	};

	internal static EmdoorEwmiProbeResult ProbeAvailability()
	{
		lock (Gate)
		{
			long now = Environment.TickCount64;
			if (_cachedAvailability != null && now < _cacheExpires)
			{
				return _cachedAvailability;
			}

			Dictionary<string, EmdoorWmiClassProbe> signature =
				new Dictionary<string, EmdoorWmiClassProbe>(StringComparer.OrdinalIgnoreCase);
			foreach (string className in EmdAcpiSignatureClassNames)
			{
				signature[className] = QueryClass(className);
			}

			_cachedAvailability = new EmdoorEwmiProbeResult(
				QueryClass(MethodClassName),
				QueryClass(EventClassName),
				signature);
			_cacheExpires = now + 5000;
			return _cachedAvailability;
		}
	}

	internal static EmdoorEwmiProbeResult ProbeDetailed()
	{
		Dictionary<string, EmdoorWmiClassProbe> emdAcpi =
			new Dictionary<string, EmdoorWmiClassProbe>(StringComparer.OrdinalIgnoreCase);
		foreach (string className in EmdAcpiClassNames)
		{
			emdAcpi[className] = QueryClass(className);
		}

		return new EmdoorEwmiProbeResult(
			QueryClass(MethodClassName),
			QueryClass(EventClassName),
			emdAcpi);
	}

	private static EmdoorWmiClassProbe QueryClass(string className)
	{
		List<string> instances = new List<string>();
		try
		{
			ManagementScope scope = new ManagementScope(@"root\WMI");
			ObjectQuery query = new ObjectQuery("SELECT * FROM " + className);
			EnumerationOptions options = new EnumerationOptions
			{
				Timeout = TimeSpan.FromSeconds(2),
				ReturnImmediately = true,
				Rewindable = false
			};
			using ManagementObjectSearcher searcher = new ManagementObjectSearcher(scope, query, options);
			using ManagementObjectCollection results = searcher.Get();
			foreach (ManagementObject item in results)
			{
				try
				{
					string name = item["InstanceName"]?.ToString() ?? "(instance)";
					instances.Add(name);
				}
				finally
				{
					item.Dispose();
				}
			}

			return new EmdoorWmiClassProbe(true, instances, string.Empty);
		}
		catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.InvalidClass
			|| ex.ErrorCode == ManagementStatus.NotFound)
		{
			return new EmdoorWmiClassProbe(false, Array.Empty<string>(), ex.Message);
		}
		catch (Exception ex)
		{
			return new EmdoorWmiClassProbe(false, Array.Empty<string>(),
				ex.GetType().Name + ": " + ex.Message);
		}
	}
}
