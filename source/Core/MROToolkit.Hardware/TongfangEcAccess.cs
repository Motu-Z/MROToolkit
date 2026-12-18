using System;

namespace MROToolkit.Hardware;

/// <summary>
/// 同方 10/16/20 系 EC 访问入口：优先 ACPIDriver，确认属于 10/16/20 系时再回退到 WMI mailbox。
/// </summary>
internal static class TongfangEcAccess
{
	internal static bool WmiFallbackAllowed => BackendRouter.CurrentIdentity.Tongfang1020Family;

	internal static bool TryReadByte(int address, out byte value)
	{
		value = 0;
		if (address < 0 || address > ushort.MaxValue)
			return false;
		if (AcpiDriverEc.TryReadByte(address, out value))
			return true;
		return WmiFallbackAllowed && TongfangWmiEc.TryReadByte((ushort)address, out value);
	}

	internal static bool TryWriteByte(int address, byte value)
	{
		if (address < 0 || address > ushort.MaxValue)
			return false;
		if (MROToolkit.Helpers.OfficialConsoleIsolation.EcReadOnly)
			return false;
		if (AcpiDriverEc.TryWriteByte(address, value))
			return true;
		return WmiFallbackAllowed && TongfangWmiEc.TryWriteByte((ushort)address, value);
	}

	internal static bool TryReadPair(int firstAddress, int secondAddress, out byte firstValue, out byte secondValue)
	{
		firstValue = 0;
		secondValue = 0;
		if (firstAddress < 0 || firstAddress > ushort.MaxValue
			|| secondAddress < 0 || secondAddress > ushort.MaxValue)
			return false;
		if (AcpiDriverEc.TryReadByte(firstAddress, out firstValue)
			&& AcpiDriverEc.TryReadByte(secondAddress, out secondValue))
			return true;
		if (!WmiFallbackAllowed)
			return false;
		return TongfangWmiEc.TryReadByte((ushort)firstAddress, out firstValue)
			&& TongfangWmiEc.TryReadByte((ushort)secondAddress, out secondValue);
	}
}
