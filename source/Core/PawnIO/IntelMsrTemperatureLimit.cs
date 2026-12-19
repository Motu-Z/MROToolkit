using System;
using System.IO;
using System.Threading;

namespace PawnIO;

/// <summary>
/// Intel MSR 0x1A2（IA32_TEMPERATURE_TARGET）温度墙读写。
/// TjMax 位于 bits 23:16，TCC Activation Offset 位于 bits 29:24。
/// </summary>
internal static class IntelMsrTemperatureLimit
{
	private const uint MsrTemperatureTarget = 0x1A2u;
	private const int TjMaxShift = 16;
	private const ulong TjMaxMask = 0xFFUL << TjMaxShift;
	private const int OffsetShift = 24;
	private const int OffsetBits = 6;
	private const ulong OffsetMask = ((1UL << OffsetBits) - 1UL) << OffsetShift;
	private const ulong LockBit = 1UL << 31;
	private const int MinTjMax = 40;
	private const int MaxTjMax = 125;

	private static readonly object Gate = new();
	private static PawnIOWrapper? _pawn;
	private static bool _loadFailed;

	private static bool Ensure()
	{
		lock (Gate)
		{
			if (_pawn?.IsModuleLoaded == true)
			{
				return true;
			}
			if (_loadFailed)
			{
				return false;
			}
			try
			{
				using Stream? stream = MROToolkit.Hardware.PawnIOModuleLoader.Open("MROToolkit.IntelMSR.bin");
				if (stream == null)
				{
					_loadFailed = true;
					return false;
				}
				using MemoryStream memory = new();
				stream.CopyTo(memory);
				PawnIOWrapper pawn = new();
				if (pawn.Connect() != PawnIOWrapper.ConnectResult.OK || !pawn.LoadModule(memory.ToArray()))
				{
					pawn.Dispose();
					_loadFailed = true;
					return false;
				}
				_pawn = pawn;
				return true;
			}
			catch
			{
				_loadFailed = true;
				return false;
			}
		}
	}

	private static bool ReadMsr(out ulong value)
	{
		value = 0;
		if (!Ensure())
		{
			return false;
		}
		ulong[] output = new ulong[1];
		if (!_pawn!.Execute("ioctl_read_msr", new[] { (ulong)MsrTemperatureTarget }, output))
		{
			return false;
		}
		value = output[0];
		return true;
	}

	private static bool WriteMsr(ulong value)
	{
		return Ensure() && _pawn!.Execute("ioctl_write_msr", new[] { (ulong)MsrTemperatureTarget, value }, null);
	}

	internal static bool TryRead(out int tjMax, out int offset, out bool locked, out string detail)
	{
		lock (Gate)
		{
			tjMax = 0;
			offset = 0;
			locked = false;
			detail = "";
			if (!ReadMsr(out ulong raw))
			{
				detail = "MSR 0x1A2 读取失败（PawnIO/IntelMSR 不可用）";
				return false;
			}
			tjMax = (int)((raw & TjMaxMask) >> TjMaxShift);
			offset = (int)((raw & OffsetMask) >> OffsetShift);
			locked = (raw & LockBit) != 0;
			if (tjMax < MinTjMax || tjMax > MaxTjMax)
			{
				detail = $"MSR 0x1A2 TjMax 异常：{tjMax}℃（raw=0x{raw:X16}）";
				return false;
			}
			detail = $"0x1A2=0x{raw:X16} TjMax={tjMax}℃ TCC offset={offset} lock={locked}";
			return true;
		}
	}

	internal static bool TryApplyTarget(int targetCelsius, out int tjMax, out int offset, out bool locked, out string detail)
	{
		lock (Gate)
		{
			tjMax = 0;
			offset = 0;
			locked = false;
			detail = "";
			if (!ReadMsr(out ulong raw))
			{
				detail = "MSR 0x1A2 读取失败（PawnIO/IntelMSR 不可用）";
				return false;
			}
			tjMax = (int)((raw & TjMaxMask) >> TjMaxShift);
			locked = (raw & LockBit) != 0;
			if (tjMax < MinTjMax || tjMax > MaxTjMax)
			{
				detail = $"MSR 0x1A2 TjMax 异常：{tjMax}℃";
				return false;
			}
			if (locked)
			{
				detail = "MSR 0x1A2 lock=1，固件已锁定温度墙";
				return false;
			}
			offset = Math.Clamp(tjMax - targetCelsius, 0, (1 << OffsetBits) - 1);
			ulong value = (raw & ~OffsetMask) | (((ulong)offset << OffsetShift) & OffsetMask);
			if (!WriteMsr(value))
			{
				detail = "MSR 0x1A2 写入失败";
				return false;
			}
			Thread.Sleep(80);
			if (!ReadMsr(out ulong after))
			{
				detail = "MSR 0x1A2 写后读取失败";
				return false;
			}
			int gotOffset = (int)((after & OffsetMask) >> OffsetShift);
			bool ok = gotOffset == offset;
			detail = $"写入温度墙 {targetCelsius}℃（offset={offset}）⇒ 回读 offset={gotOffset} TjMax={tjMax}℃ ok={ok}";
			return ok;
		}
	}

	internal static bool TryApplyOffset(int targetOffset, out int tjMax, out int offset, out bool locked, out string detail)
	{
		lock (Gate)
		{
			tjMax = 0;
			offset = 0;
			locked = false;
			detail = "";
			if (!ReadMsr(out ulong raw))
			{
				detail = "MSR 0x1A2 读取失败（PawnIO/IntelMSR 不可用）";
				return false;
			}
			tjMax = (int)((raw & TjMaxMask) >> TjMaxShift);
			locked = (raw & LockBit) != 0;
			if (tjMax < MinTjMax || tjMax > MaxTjMax)
			{
				detail = $"MSR 0x1A2 TjMax 异常：{tjMax}℃";
				return false;
			}
			if (locked)
			{
				detail = "MSR 0x1A2 lock=1，固件已锁定温度墙";
				return false;
			}
			offset = Math.Clamp(targetOffset, 0, (1 << OffsetBits) - 1);
			ulong value = (raw & ~OffsetMask) | (((ulong)offset << OffsetShift) & OffsetMask);
			if (!WriteMsr(value))
			{
				detail = "MSR 0x1A2 写入失败";
				return false;
			}
			Thread.Sleep(80);
			if (!ReadMsr(out ulong after))
			{
				detail = "MSR 0x1A2 写后读取失败";
				return false;
			}
			int gotOffset = (int)((after & OffsetMask) >> OffsetShift);
			bool ok = gotOffset == offset;
			detail = $"写入 TCC offset={offset} ⇒ 回读 offset={gotOffset} TjMax={tjMax}℃ ok={ok}";
			return ok;
		}
	}
}
