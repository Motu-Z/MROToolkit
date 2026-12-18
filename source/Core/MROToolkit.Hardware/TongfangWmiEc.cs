using System;
using System.Globalization;
using System.Management;

namespace MROToolkit.Hardware;

/// <summary>同方 10–20 系 WMI EC mailbox 回退通道。</summary>
internal static class TongfangWmiEc
{
	private const string ClassName = "AcpiTest_MULong";
	private const string MethodName = "GetSetULong";
	private const string PreferredInstance = @"ACPI\PNP0C14\1_1";
	private const ushort ProjectIdAddress = 0x0740;
	private const ulong ReadFlag = 0x0100UL << 32;
	private const int CacheMs = 5000;
	private const int InvokeTimeoutMs = 1500;
	private static readonly object Gate = new();
	private static readonly object InvokeGate = new();
	private static ManagementObject? _instance;
	private static long _expires;
	private static long _nextProbeAt;
	private static long _verifiedUntil;
	private static bool _verified;

	internal static bool IsAvailable
	{
		get
		{
			if (!TryGetInstance(out ManagementObject? instance) || instance == null)
				return false;
			lock (Gate)
			{
				if (_verified && Environment.TickCount64 < _verifiedUntil)
					return true;
			}
			if (!TryInvoke(ReadFlag | ProjectIdAddress, requireReturn: true, out ulong returned))
				return false;
			byte projectId = (byte)returned;
			if (projectId == 0x00 || projectId == 0xFF)
			{
				ResetInstance();
				return false;
			}
			lock (Gate)
			{
				_verified = true;
				_verifiedUntil = Environment.TickCount64 + CacheMs;
			}
			return true;
		}
	}

	internal static bool TryReadByte(ushort address, out byte value)
	{
		value = 0;
		if (!IsAvailable)
			return false;
		if (!TryInvoke(ReadFlag | address, requireReturn: true, out ulong returned))
			return false;
		value = (byte)returned;
		return true;
	}

	internal static bool TryWriteByte(ushort address, byte value)
	{
		if (MROToolkit.Helpers.OfficialConsoleIsolation.EcReadOnly || !IsAvailable)
			return false;
		return TryInvoke(((ulong)value << 16) | address, requireReturn: false, out _);
	}

	private static bool TryInvoke(ulong data, bool requireReturn, out ulong returned)
	{
		returned = 0;
		lock (InvokeGate)
		{
			try
			{
				if (!TryGetInstance(out ManagementObject? instance) || instance == null)
					return false;
				using ManagementBaseObject input = instance.GetMethodParameters(MethodName);
				input["Data"] = data;
				InvokeMethodOptions options = new()
				{
					Timeout = TimeSpan.FromMilliseconds(InvokeTimeoutMs)
				};
				using ManagementBaseObject? output = instance.InvokeMethod(MethodName, input, options);
				if (!requireReturn)
					return true;
				return TryConvertReturn(output?["Return"], out returned);
			}
			catch (Exception ex)
			{
				Logger.WriteLineIfChanged("tongfang-wmi-ec", "10–20 系 WMI EC 调用失败：" + ex.GetType().Name);
				ResetInstance();
				return false;
			}
		}
	}

	private static bool TryConvertReturn(object? raw, out ulong value)
	{
		value = 0;
		if (raw == null)
			return false;
		if (raw is string text)
		{
			text = text.Trim();
			if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
				return ulong.TryParse(text.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
			return ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
		}
		try
		{
			value = Convert.ToUInt64(raw, CultureInfo.InvariantCulture);
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static bool TryGetInstance(out ManagementObject? instance)
	{
		lock (Gate)
		{
			long now = Environment.TickCount64;
			if (_instance != null && now < _expires)
			{
				instance = _instance;
				return true;
			}
			if (_instance == null && now < _nextProbeAt)
			{
				instance = null;
				return false;
			}
			instance = null;
			if (_instance != null)
			{
				try { _instance.Dispose(); } catch { }
				_instance = null;
			}
			_nextProbeAt = 0;
			_verified = false;
			_verifiedUntil = 0;
			ManagementObject? selected = null;
			try
			{
				EnumerationOptions options = new()
				{
					ReturnImmediately = true,
					Timeout = TimeSpan.FromMilliseconds(InvokeTimeoutMs)
				};
				using ManagementObjectSearcher searcher = new("root\\WMI", "SELECT * FROM " + ClassName, options);
				using ManagementObjectCollection results = searcher.Get();
				foreach (ManagementObject candidate in results)
				{
					string name = candidate["InstanceName"]?.ToString() ?? "";
					bool preferred = name.Equals(PreferredInstance, StringComparison.OrdinalIgnoreCase);
					if (!HasMethod(candidate))
					{
						candidate.Dispose();
						continue;
					}
					if (selected == null || preferred)
					{
						selected?.Dispose();
						selected = candidate;
						if (preferred)
							break;
					}
					else
					{
						candidate.Dispose();
					}
				}
				_instance = selected;
				selected = null;
				_expires = now + CacheMs;
				_nextProbeAt = _instance == null ? now + CacheMs : 0;
				instance = _instance;
				return instance != null;
			}
			catch
			{
				selected?.Dispose();
				_instance = null;
				_expires = now + CacheMs;
				_nextProbeAt = now + CacheMs;
				instance = null;
				return false;
			}
		}
	}

	private static bool HasMethod(ManagementObject instance)
	{
		try
		{
			using ManagementBaseObject? parameters = instance.GetMethodParameters(MethodName);
			return parameters != null;
		}
		catch
		{
			return false;
		}
	}

	private static void ResetInstance()
	{
		lock (InvokeGate)
		{
			lock (Gate)
			{
				if (_instance != null)
				{
					try { _instance.Dispose(); } catch { }
					_instance = null;
				}
				_expires = 0;
				_nextProbeAt = Environment.TickCount64 + CacheMs;
				_verified = false;
				_verifiedUntil = 0;
			}
		}
	}
}
