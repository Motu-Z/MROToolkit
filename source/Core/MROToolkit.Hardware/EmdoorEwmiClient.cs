using System;
using System.Collections.Generic;
using System.Management;
using System.Threading;

namespace MROToolkit.Hardware;

/// <summary>
/// 亿道 Intel EWMI 的串行协议客户端：root\WMI 的 OemWMIMethod.OemWMIfun，64 字节请求。
/// 所有调用在同一把锁内串行完成；每次调用都有超时。
/// 写命令在回读未确认时有限重试；拿不到应答的传输失败不重发写命令。
/// </summary>
internal sealed class EmdoorEwmiClient : IDisposable
{
	private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(2);
	private static readonly TimeSpan InvokeTimeout = TimeSpan.FromSeconds(5);
	private static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(100);
	private static readonly TimeSpan LockSettleDelay = TimeSpan.FromMilliseconds(100);
	private const int MaxAttempts = 3;
	private const int ReadbackCount = 2;

	private readonly object _gate = new();
	private readonly ManagementObject _instance;
	private bool _disposed;

	private EmdoorEwmiClient(ManagementObject instance)
	{
		_instance = instance;
	}

	internal string InstancePath { get; private set; } = "";

	internal string ProtocolVersion { get; private set; } = "";

	/// <summary>最近一次调用失败是否属于传输层失败（无应答、超时、异常）。</summary>
	internal bool LastFailureIsTransport { get; private set; }

	internal bool IsConnected
	{
		get
		{
			lock (_gate)
			{
				return !_disposed;
			}
		}
	}

	/// <summary>
	/// 解析类、校验类 GUID，并完成一次版本握手。类存在但握手不通过一律视为不可用。
	/// </summary>
	internal static EmdoorEwmiClient? TryCreate(out string detail)
	{
		detail = "";
		ManagementClass? methodClass = null;
		List<ManagementObject>? candidates = null;
		try
		{
			ManagementScope scope = new(EmdoorEwmi.WmiNamespacePath)
			{
				Options = new ConnectionOptions { Timeout = QueryTimeout }
			};
			scope.Connect();
			methodClass = new ManagementClass(scope, new ManagementPath(EmdoorEwmi.MethodClassName), null);
			methodClass.Options.Timeout = QueryTimeout;
			methodClass.Get();
			string guid = methodClass.Qualifiers["Guid"]?.Value?.ToString() ?? "";
			if (!Guid.TryParse(guid, out Guid parsed) || parsed != new Guid(EmdoorEwmi.MethodGuid))
			{
				detail = EmdoorEwmi.MethodClassName + " 类 GUID 不匹配：" + guid;
				return null;
			}

			candidates = FindInstances(scope);
			if (candidates.Count == 0)
			{
				detail = EmdoorEwmi.MethodClassName + " 没有可用实例";
				return null;
			}

			string lastHandshake = "";
			for (int index = 0; index < candidates.Count; index++)
			{
				ManagementObject candidate = candidates[index];
				EmdoorEwmiClient client = new(candidate)
				{
					InstancePath = candidate.Path?.RelativePath ?? EmdoorEwmi.MethodClassName
				};
				if (client.TryHandshake(out string version, out string handshakeDetail))
				{
					candidates[index] = null!;
					detail = "EWMI 通道就绪 · 实例=" + client.InstancePath + " · 协议=" + version;
					return client;
				}
				lastHandshake = handshakeDetail;
				client.Dispose();
				candidates[index] = null!;
			}

			detail = "EWMI 协议握手失败：" + lastHandshake;
			return null;
		}
		catch (Exception ex)
		{
			detail = "EWMI 通道解析失败：" + ex.GetType().Name + " " + ex.Message;
			return null;
		}
		finally
		{
			if (candidates != null)
			{
				foreach (ManagementObject? leftover in candidates)
				{
					leftover?.Dispose();
				}
			}
			methodClass?.Dispose();
		}
	}

	private static List<ManagementObject> FindInstances(ManagementScope scope)
	{
		ObjectQuery query = new("SELECT * FROM " + EmdoorEwmi.MethodClassName);
		EnumerationOptions options = new()
		{
			Timeout = QueryTimeout,
			ReturnImmediately = true,
			Rewindable = false
		};
		List<ManagementObject> preferred = new();
		List<ManagementObject> fallback = new();
		using ManagementObjectSearcher searcher = new(scope, query, options);
		using ManagementObjectCollection results = searcher.Get();
		foreach (ManagementObject candidate in results)
		{
			if (preferred.Count + fallback.Count >= 8)
			{
				candidate.Dispose();
				break;
			}
			string name = candidate["InstanceName"]?.ToString() ?? candidate.Path?.RelativePath ?? "";
			bool hwmi = name.IndexOf("HWMI", StringComparison.OrdinalIgnoreCase) >= 0;
			if (hwmi) preferred.Add(candidate);
			else fallback.Add(candidate);
		}
		preferred.AddRange(fallback);
		return preferred;
	}

	private bool TryHandshake(out string version, out string detail)
	{
		version = "";
		detail = "";
		if (!TryInvokeLocked(EmdoorEwmiGroup.System, EmdoorEwmiCommand.SystemGetVersion, 0,
			out byte[]? output, out _, out detail)
			|| !EmdoorEwmiProtocol.TryReadVersion(output, out version, out detail))
		{
			return false;
		}
		ProtocolVersion = version;
		return true;
	}

	/// <summary>读取一个字节的查询命令。</summary>
	internal bool TryReadByte(EmdoorEwmiGroup group, EmdoorEwmiCommand command, byte argument,
		out byte value, out string detail)
	{
		value = 0;
		return TryRead(group, command, argument, EmdoorEwmiProtocol.TryReadByte, out value, out detail);
	}

	/// <summary>读取一个小端 16 位查询命令，失败时有界重试。</summary>
	internal bool TryReadUInt16(EmdoorEwmiGroup group, EmdoorEwmiCommand command, byte argument,
		out ushort value, out string detail)
	{
		value = 0;
		return TryRead(group, command, argument, EmdoorEwmiProtocol.TryReadUInt16, out value, out detail);
	}

	/// <summary>
	/// 读取一个二值开关：非 0/1 的读数按固定间隔重读，超过上限后判为失败。
	/// </summary>
	internal bool TryReadBinarySwitch(EmdoorEwmiCommand command, out bool value, out string detail)
	{
		value = false;
		detail = "";
		byte last = 0;
		for (int attempt = 1; attempt <= MaxAttempts; attempt++)
		{
			if (!TryReadByte(EmdoorEwmiGroup.Control, command, 0, out last, out detail))
			{
				return false;
			}
			if (last <= 1)
			{
				value = last != 0;
				return true;
			}
			if (attempt < MaxAttempts)
			{
				Thread.Sleep(SettleDelay);
			}
		}
		detail = "未知状态值 " + last;
		return false;
	}

	/// <summary>
	/// 下发写命令后回读配对查询，直到读回目标值或达到重试上限。
	/// 传输层失败立即返回，不重发写命令。
	/// </summary>
	internal bool TryWriteAndConfirm(EmdoorEwmiGroup group, EmdoorEwmiCommand setCommand,
		EmdoorEwmiCommand getCommand, byte argument, byte expected, bool settleBeforeReadback,
		out string detail)
	{
		detail = "";
		lock (_gate)
		{
			ObjectDisposedException.ThrowIf(_disposed, this);
			byte actual = 0;
			string lastWriteDetail = "";
			for (int attempt = 1; attempt <= MaxAttempts; attempt++)
			{
				// 写命令返回非 0 状态时固件可能已经生效，仍进入回读判断；
				// 只有拿不到任何应答才算传输失败，此时不重发写命令。
				if (!TryInvokeLocked(group, setCommand, argument, out _, out EmdoorEwmiParseOutcome writeOutcome,
						out string writeDetail)
					&& writeOutcome == EmdoorEwmiParseOutcome.Empty)
				{
					detail = writeDetail;
					return false;
				}
				lastWriteDetail = writeDetail;

				// 锁开关的写命令不等固件生效，立即回读会拿到陈旧状态。
				if (settleBeforeReadback)
				{
					Thread.Sleep(LockSettleDelay);
				}

				for (int check = 0; check < ReadbackCount; check++)
				{
					if (check > 0)
					{
						Thread.Sleep(SettleDelay);
					}
					if (!TryInvokeLocked(group, getCommand, 0, out byte[]? readOutput, out _, out string readDetail))
					{
						detail = readDetail;
						return false;
					}
					if (!EmdoorEwmiProtocol.TryReadByte(readOutput, out actual, out string parseDetail))
					{
						detail = parseDetail;
						return false;
					}
					if (actual == expected)
					{
						detail = "写入并回读一致：值=" + expected + " · 尝试=" + attempt;
						return true;
					}
				}

				if (attempt < MaxAttempts)
				{
					Thread.Sleep(SettleDelay);
				}
			}

			detail = "写入后回读不一致：期望=" + expected + " 实际=" + actual
				+ (lastWriteDetail.Length == 0 ? "" : " · 最后写入：" + lastWriteDetail);
			return false;
		}
	}

	private delegate bool ReplyDecoder<T>(byte[]? output, out T value, out string detail);

	private bool TryRead<T>(EmdoorEwmiGroup group, EmdoorEwmiCommand command, byte argument,
		ReplyDecoder<T> decode, out T value, out string detail)
	{
		value = default!;
		detail = "";
		lock (_gate)
		{
			ObjectDisposedException.ThrowIf(_disposed, this);
			for (int attempt = 1; attempt <= MaxAttempts; attempt++)
			{
				if (!TryInvokeLocked(group, command, argument, out byte[]? output, out _, out string currentDetail))
				{
					detail = currentDetail;
					// 传输层失败（无应答、超时、异常）重试也不会变好，立即失败。
					if (LastFailureIsTransport)
					{
						return false;
					}
					if (attempt < MaxAttempts)
					{
						Thread.Sleep(SettleDelay);
					}
					continue;
				}

				if (decode(output, out value, out detail))
				{
					return true;
				}
				return false;
			}
			return false;
		}
	}

	/// <summary>
	/// 执行一次 WMI 调用并解析应答。拿不到输出字节数组属于传输失败，
	/// 其余解析结论由 <see cref="EmdoorEwmiProtocol" /> 给出。
	/// </summary>
	private bool TryInvokeLocked(EmdoorEwmiGroup group, EmdoorEwmiCommand command, byte argument,
		out byte[]? output, out EmdoorEwmiParseOutcome outcome, out string detail)
	{
		output = null;
		outcome = EmdoorEwmiParseOutcome.Empty;
		detail = DescribeCommand(group, command);
		LastFailureIsTransport = false;
		try
		{
			byte[] request = EmdoorEwmiProtocol.BuildRequest(group, command, argument);

			using ManagementBaseObject inParameters = _instance.GetMethodParameters(EmdoorEwmi.MethodName);
			PropertyData? input = FindProperty(inParameters, EmdoorEwmi.InputParameterName);
			if (input == null)
			{
				detail += " 方法缺少 " + EmdoorEwmi.InputParameterName + " 参数";
				LastFailureIsTransport = true;
				return false;
			}
			inParameters[input.Name] = request;

			InvokeMethodOptions options = new() { Timeout = InvokeTimeout };
			using ManagementBaseObject outParameters = _instance.InvokeMethod(EmdoorEwmi.MethodName, inParameters, options);
			object? raw = outParameters == null ? null : outParameters[EmdoorEwmi.OutputParameterName];
			if (raw is not byte[] bytes || bytes.Length == 0)
			{
				detail += " 未返回 " + EmdoorEwmi.OutputParameterName + " 字节数组";
				LastFailureIsTransport = true;
				return false;
			}

			output = bytes;
			bool ok = EmdoorEwmiProtocol.TryParseReply(bytes, out _, out outcome, out string parseDetail);
			detail += ok ? " 成功" : " " + parseDetail;
			return ok;
		}
		catch (Exception ex)
		{
			LastFailureIsTransport = true;
			detail += " 调用异常：" + ex.GetType().Name + " " + ex.Message;
			return false;
		}
	}

	private static PropertyData? FindProperty(ManagementBaseObject parameters, string name)
	{
		foreach (PropertyData property in parameters.Properties)
		{
			if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
			{
				return property;
			}
		}
		return null;
	}

	private static string DescribeCommand(EmdoorEwmiGroup group, EmdoorEwmiCommand command)
	{
		return "EWMI " + ((byte)group).ToString("X2") + "/" + ((byte)command).ToString("X2");
	}

	public void Dispose()
	{
		lock (_gate)
		{
			if (_disposed)
			{
				return;
			}
			_disposed = true;
			_instance.Dispose();
		}
	}
}
