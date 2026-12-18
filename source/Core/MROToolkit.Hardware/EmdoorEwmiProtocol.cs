using System;

namespace MROToolkit.Hardware;

/// <summary>一次协议应答的解析结论。</summary>
internal enum EmdoorEwmiParseOutcome
{
	Ok,
	Empty,
	Truncated,
	FirmwareStatus
}

/// <summary>
/// 亿道 EWMI 请求与应答的纯编解码。客户端与测试共用同一份实现，不涉及 WMI。
/// </summary>
internal static class EmdoorEwmiProtocol
{
	/// <summary>应答至少包含 1 字节状态加 1 字节数据。</summary>
	internal const int MinimumOutputSize = 2;

	/// <summary>状态字节为 0 表示成功。</summary>
	internal const byte SuccessStatus = 0;

	/// <summary>固件用 0xFFFF 表示转速未报告；0 仍是合法的停转值。</summary>
	internal const ushort UnknownFanRpm = 0xFFFF;

	/// <summary>构造 64 字节请求：组、命令、参数依次放在前 3 字节，其余补零。</summary>
	internal static byte[] BuildRequest(EmdoorEwmiGroup group, EmdoorEwmiCommand command, byte argument)
	{
		byte[] request = new byte[EmdoorEwmi.RequestSize];
		request[0] = (byte)group;
		request[1] = (byte)command;
		request[2] = argument;
		return request;
	}

	/// <summary>
	/// 解析应答：output[0] 是状态字节，output[1..] 是数据。
	/// 空输出、长度不足与非 0 状态都返回失败，并带出原因文本。
	/// </summary>
	internal static bool TryParseReply(byte[]? output, out EmdoorEwmiReply reply,
		out EmdoorEwmiParseOutcome outcome, out string detail)
	{
		reply = null!;
		detail = "";
		if (output == null || output.Length == 0)
		{
			outcome = EmdoorEwmiParseOutcome.Empty;
			detail = "未返回 " + EmdoorEwmi.OutputParameterName + " 字节数组";
			return false;
		}
		if (output.Length < MinimumOutputSize)
		{
			outcome = EmdoorEwmiParseOutcome.Truncated;
			detail = "应答长度不足：" + output.Length + " 字节，至少需要 " + MinimumOutputSize + " 字节";
			return false;
		}

		byte[] data = new byte[output.Length - 1];
		Array.Copy(output, 1, data, 0, data.Length);
		reply = new EmdoorEwmiReply(output[0], data);
		if (!reply.Ok)
		{
			outcome = EmdoorEwmiParseOutcome.FirmwareStatus;
			detail = "固件状态=" + reply.Status + " · 应答=" + Describe(output, Math.Min(8, output.Length));
			return false;
		}

		outcome = EmdoorEwmiParseOutcome.Ok;
		return true;
	}

	/// <summary>读取一个字节的查询结果。</summary>
	internal static bool TryReadByte(byte[]? output, out byte value, out string detail)
	{
		value = 0;
		if (!TryParseReply(output, out EmdoorEwmiReply reply, out _, out detail))
		{
			return false;
		}
		if (reply.Data.Length < 1)
		{
			detail = "应答数据不足：需要 1 字节，实际 0 字节";
			return false;
		}
		value = reply.Byte(0);
		return true;
	}

	/// <summary>读取一个小端 16 位查询结果。</summary>
	internal static bool TryReadUInt16(byte[]? output, out ushort value, out string detail)
	{
		value = 0;
		if (!TryParseReply(output, out EmdoorEwmiReply reply, out _, out detail))
		{
			return false;
		}
		if (reply.Data.Length < 2)
		{
			detail = "应答数据不足：需要 2 字节，实际 " + reply.Data.Length + " 字节";
			return false;
		}
		value = reply.UInt16(0);
		return true;
	}

	/// <summary>把原始转速归一化为可显示值，过滤固件未报告的哨兵。</summary>
	internal static bool TryNormalizeFanRpm(ushort raw, out int rpm, out string detail)
	{
		if (raw == UnknownFanRpm)
		{
			rpm = -1;
			detail = "固件未报告风扇转速（0xFFFF）";
			return false;
		}
		rpm = raw;
		detail = "";
		return true;
	}

	/// <summary>校验协议版本应答，不匹配时返回实际版本文本。</summary>
	internal static bool TryReadVersion(byte[]? output, out string version, out string detail)
	{
		version = "";
		if (!TryParseReply(output, out EmdoorEwmiReply reply, out _, out detail))
		{
			return false;
		}
		byte[] expected = EmdoorEwmi.ExpectedVersion;
		if (reply.Data.Length < expected.Length)
		{
			detail = "版本应答数据不足：需要 " + expected.Length + " 字节，实际 " + reply.Data.Length + " 字节";
			return false;
		}
		for (int index = 0; index < expected.Length; index++)
		{
			if (reply.Data[index] != expected[index])
			{
				detail = "EWMI 协议版本不匹配：期望 " + JoinVersion(expected, expected.Length)
					+ "，实际 " + Describe(reply.Data, expected.Length);
				return false;
			}
		}
		version = JoinVersion(reply.Data, expected.Length);
		return true;
	}

	/// <summary>把版本字节拼成点分文本。</summary>
	internal static string JoinVersion(byte[] data, int count)
	{
		int length = Math.Min(count, data.Length);
		string[] parts = new string[length];
		for (int index = 0; index < length; index++)
		{
			parts[index] = data[index].ToString();
		}
		return string.Join(".", parts);
	}

	/// <summary>解析固件性能档位原始值，0 与未登记的值一律拒绝。</summary>
	internal static bool TryParsePerformanceMode(byte raw, out EmdoorEwmiPerformanceMode mode, out string detail)
	{
		mode = EmdoorEwmiPerformanceMode.Unknown;
		detail = "";
		if (raw == 0 || !Enum.IsDefined(typeof(EmdoorEwmiPerformanceMode), raw))
		{
			detail = "未知性能档原始值 " + raw;
			return false;
		}
		mode = (EmdoorEwmiPerformanceMode)raw;
		return true;
	}

	internal static string Describe(byte[] data, int count)
	{
		int length = Math.Min(count, data.Length);
		string[] parts = new string[length];
		for (int index = 0; index < length; index++)
		{
			parts[index] = data[index].ToString("X2");
		}
		return string.Join(" ", parts);
	}
}
