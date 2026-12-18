using System;
using System.Threading;

namespace MROToolkit.Hardware;

/// <summary>
/// 同方 10/16/20 系性能模式：EC 0x0751 选择 Gaming、Office、Turbo，
/// AC 下按固件默认表恢复 PL，电池下写 0。
/// </summary>
internal static class TongfangEcLegacyPerformanceMode
{
	private static bool ReadByte(int address, out byte value) =>
		AcpiDriverEc.TryReadByte(address, out value) || (InUse && TongfangWmiEc.TryReadByte((ushort)address, out value));

	private static bool WriteByte(int address, byte value) =>
		AcpiDriverEc.TryWriteByte(address, value) || (InUse && TongfangWmiEc.TryWriteByte((ushort)address, value));
	internal const string ProtocolName = "fanctl-1020";

	private const byte ModeGaming = 0x00;
	private const byte ModeTurbo = 0x10;
	private const byte ModeOffice = 0xA0;
	private const byte ModeMask = TongfangEcFanControlByte.ModeMask;
	private const int WriteGapMs = 6;
	private const int VerifyDelayMs = 30;

	internal static bool InUse => string.Equals(
		DeclarationRuntime.Param("performanceMode", "protocol")?.Trim(),
		ProtocolName,
		StringComparison.OrdinalIgnoreCase);

	private static int FanModeAddress => DeclarationRuntime.RegisterAddress("performanceMode", "fanMode", 0x751);

	private static int PlAddress(int index)
	{
		return index switch
		{
			0 => DeclarationRuntime.RegisterAddress("performanceMode", "pl1", 0x783),
			1 => DeclarationRuntime.RegisterAddress("performanceMode", "pl2", 0x784),
			2 => DeclarationRuntime.RegisterAddress("performanceMode", "pl4", 0x785),
			_ => throw new ArgumentOutOfRangeException(nameof(index))
		};
	}

	private static int DefaultPlAddress(string key, int fallback) =>
		DeclarationRuntime.RegisterAddress("performanceMode", key, fallback);

	private static bool TryReadThree(int address1, int address2, int address3,
		out byte[] values, out string detail)
	{
		values = new byte[3];
		detail = "";
		int[] addresses = { address1, address2, address3 };
		for (int i = 0; i < addresses.Length; i++)
		{
			if (!ReadByte(addresses[i], out values[i]))
			{
				detail = "读取 0x" + addresses[i].ToString("X3") + " 失败";
				return false;
			}
		}
		return true;
	}

	internal static bool TryDecodeMode(byte raw, out int visualMode)
	{
		bool turbo = (raw & ModeTurbo) != 0;
		bool office = (raw & 0x80) != 0;
		if (turbo && office)
		{
			visualMode = -1;
			return false;
		}
		visualMode = turbo ? 1 : (office ? 2 : 0);
		return true;
	}

	internal static bool TryBuildPlan(int visualMode, bool ac,
		byte[] gamingDefaults, byte[] officeDefaults,
		out byte targetMode, out byte[] targetPl, out string detail)
	{
		targetMode = 0;
		targetPl = new byte[3];
		detail = "";
		if (gamingDefaults == null || gamingDefaults.Length != 3
			|| officeDefaults == null || officeDefaults.Length != 3)
		{
			detail = "PL 默认值必须是 3 字节";
			return false;
		}

		byte semanticMode;
		switch (visualMode)
		{
			case 0:
				semanticMode = ModeGaming;
				if (ac)
				{
					Array.Copy(gamingDefaults, targetPl, 3);
				}
				break;
			case 1:
				semanticMode = ModeTurbo;
				break;
			case 2:
				semanticMode = ModeOffice;
				if (ac)
				{
					Array.Copy(officeDefaults, targetPl, 3);
				}
				break;
			default:
				detail = "该系列没有独立自定义档位";
				return false;
		}
		targetMode = semanticMode;
		return true;
	}

	internal static bool TryRead(out int visualMode)
	{
		visualMode = -1;
		return ReadByte(FanModeAddress, out byte raw)
			&& TryDecodeMode(raw, out visualMode);
	}

	internal static bool TryReadGamingDefaults(out int pl1, out int pl2, out int pl4)
	{
		pl1 = pl2 = pl4 = 0;
		if (!ReadByte(DefaultPlAddress("gamingPl1", 0x730), out byte rawPl1)
			|| !ReadByte(DefaultPlAddress("gamingPl2", 0x731), out byte rawPl2)
			|| !ReadByte(DefaultPlAddress("gamingPl4", 0x732), out byte rawPl4))
		{
			return false;
		}
		pl1 = rawPl1;
		pl2 = rawPl2;
		pl4 = rawPl4;
		return true;
	}

	internal static bool TryApplyPowerLimits(int? pl1, int? pl2, int? pl4, out string detail)
	{
		detail = "";
		lock (TongfangEcFanControlByte.Gate)
		{
			byte[] before = new byte[3];
			for (int i = 0; i < before.Length; i++)
			{
				if (!ReadByte(PlAddress(i), out before[i]))
				{
					detail = "读取当前 PL 失败";
					return false;
				}
			}
			int[] target = { pl1 ?? before[0], pl2 ?? before[1], pl4 ?? before[2] };
			if (target[0] is < 0 or > 255 || target[1] is < 0 or > 255 || target[2] is < 0 or > 255)
			{
				detail = "PL 超出单字节范围";
				return false;
			}
			if (target[0] > 0 && target[1] > 0 && target[2] > 0
				&& (target[0] > target[1] || target[1] > target[2]))
			{
				detail = "PL 需满足 PL1 ≤ PL2 ≤ PL4";
				return false;
			}
			bool same = true;
			for (int i = 0; i < target.Length; i++)
			{
				same &= target[i] == before[i];
			}
			if (same)
			{
				detail = "PL " + target[0] + "/" + target[1] + "/" + target[2] + " 已与目标一致";
				return true;
			}

			bool wrote = false;
			bool ok = WriteOrdered(before, target, ref wrote);
			Thread.Sleep(VerifyDelayMs);
			bool verified = ok;
			for (int i = 0; i < target.Length; i++)
			{
				verified &= ReadByte(PlAddress(i), out byte after) && after == target[i];
			}
			if (verified)
			{
				detail = "PL " + target[0] + "/" + target[1] + "/" + target[2] + " 已回读确认";
				return true;
			}

			bool restored = !wrote || TryRestorePowerLimits(before);
			detail = "PL " + target[0] + "/" + target[1] + "/" + target[2]
				+ (restored ? " 写入失败，已恢复原值" : " 写入失败，恢复原值失败");
			return false;
		}
	}

	private static bool WriteOrdered(byte[] before, int[] target, ref bool wrote)
	{
		int[] decreases = { 0, 1, 2 };
		int[] increases = { 2, 1, 0 };
		bool ok = true;
		for (int i = 0; i < decreases.Length && ok; i++)
		{
			int index = decreases[i];
			if (target[index] < before[index])
			{
				wrote = true;
				ok &= WriteByte(PlAddress(index), (byte)target[index]);
				Thread.Sleep(WriteGapMs);
			}
		}
		for (int i = 0; i < increases.Length && ok; i++)
		{
			int index = increases[i];
			if (target[index] > before[index])
			{
				wrote = true;
				ok &= WriteByte(PlAddress(index), (byte)target[index]);
				Thread.Sleep(WriteGapMs);
			}
		}
		return ok;
	}

	private static bool TryRestorePowerLimits(byte[] values)
	{
		bool ok = true;
		for (int i = 0; i < values.Length; i++)
		{
			ok &= WriteByte(PlAddress(i), values[i]);
			Thread.Sleep(WriteGapMs);
		}
		return ok;
	}

	internal static bool TryApply(int visualMode, out string detail)
	{
		detail = "";
		if (visualMode is < 0 or > 2)
		{
			detail = visualMode == 3 ? "该系列没有独立自定义档位" : "未知性能模式";
			return false;
		}
		if (!ReadByte(FanModeAddress, out byte currentMode))
		{
			detail = "读取档位字节失败";
			return false;
		}

		byte[] beforePl = new byte[3];
		for (int i = 0; i < beforePl.Length; i++)
		{
			if (!ReadByte(PlAddress(i), out beforePl[i]))
			{
				detail = "读取当前 PL 失败";
				return false;
			}
		}

		bool ac = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus
			== System.Windows.Forms.PowerLineStatus.Online;
		byte[] gamingDefaults = new byte[3];
		byte[] officeDefaults = new byte[3];
		if (ac && visualMode == 0
			&& !TryReadThree(
				DefaultPlAddress("gamingPl1", 0x730),
				DefaultPlAddress("gamingPl2", 0x731),
				DefaultPlAddress("gamingPl4", 0x732),
				out gamingDefaults, out detail))
		{
			return false;
		}
		if (ac && visualMode == 2
			&& !TryReadThree(
				DefaultPlAddress("officePl1", 0x734),
				DefaultPlAddress("officePl2", 0x735),
				DefaultPlAddress("officePl4", 0x736),
				out officeDefaults, out detail))
		{
			return false;
		}

		if (!TryBuildPlan(visualMode, ac, gamingDefaults, officeDefaults,
			out byte targetMode, out byte[] targetPl, out detail))
		{
			return false;
		}
		bool modeMatches = ModeSemanticBits(currentMode) == ModeSemanticBits(targetMode);
		bool plMatches = true;
		for (int i = 0; i < beforePl.Length; i++)
		{
			plMatches &= beforePl[i] == targetPl[i];
		}
		if (modeMatches && plMatches)
		{
			detail = "档位及 PL 已与目标一致";
			return true;
		}

		bool wrote = false;
		bool ok = true;
		if (!modeMatches)
		{
			ok &= TryWriteModeBits(targetMode);
			wrote = true;
			Thread.Sleep(WriteGapMs);
		}
		for (int i = 0; i < targetPl.Length && ok; i++)
		{
			if (beforePl[i] == targetPl[i])
			{
				continue;
			}
			ok &= WriteByte(PlAddress(i), targetPl[i]);
			wrote = true;
			Thread.Sleep(WriteGapMs);
		}

		Thread.Sleep(VerifyDelayMs);
		bool readMode = ReadByte(FanModeAddress, out byte afterMode);
		bool modeOk = readMode && ModeSemanticBits(afterMode) == ModeSemanticBits(targetMode);
		bool plOk = true;
		byte[] afterPl = new byte[3];
		for (int i = 0; i < afterPl.Length; i++)
		{
			plOk &= ReadByte(PlAddress(i), out afterPl[i]) && afterPl[i] == targetPl[i];
		}

		if (ok && modeOk && plOk)
		{
			detail = "档位与 PL 已确认";
			Logger.WriteError("[tongfang-ec] 性能模式切换：档位 0x"
				+ currentMode.ToString("X2") + "→0x" + afterMode.ToString("X2")
				+ " PL " + string.Join("/", targetPl)
				+ " 供电=" + (ac ? "AC" : "DC") + " ⇒ OK");
			return true;
		}

		bool restored = !wrote || TryRestore(currentMode, beforePl);
		detail = (modeOk ? "" : "档位回读不符")
			+ (plOk ? "" : " PL 回读不符")
			+ (ok ? "" : " 写入失败")
			+ (restored ? "，已恢复原值" : "，恢复原值失败");
		Logger.WriteError("[tongfang-ec] 性能模式切换失败：" + detail);
		return false;
	}

	private static byte ModeSemanticBits(byte raw) => (byte)(raw & ModeMask);

	internal static byte MergeModeBits(byte current, byte semanticMode) =>
		(byte)((current & ~ModeMask) | (semanticMode & ModeMask));

	private static bool TryWriteModeBits(byte semanticMode)
	{
		lock (TongfangEcFanControlByte.Gate)
		{
			if (!ReadByte(FanModeAddress, out byte current))
			{
				return false;
			}
			byte target = MergeModeBits(current, semanticMode);
			return target == current || WriteByte(FanModeAddress, target);
		}
	}

	private static bool TryRestore(byte mode, byte[] pl)
	{
		bool ok = TryWriteModeBits(ModeSemanticBits(mode));
		Thread.Sleep(WriteGapMs);
		for (int i = 0; i < pl.Length; i++)
		{
			ok &= WriteByte(PlAddress(i), pl[i]);
			Thread.Sleep(WriteGapMs);
		}
		if (!ok)
		{
			return false;
		}
		Thread.Sleep(VerifyDelayMs);
		if (!ReadByte(FanModeAddress, out byte restoredMode)
			|| ModeSemanticBits(restoredMode) != ModeSemanticBits(mode))
		{
			return false;
		}
		for (int i = 0; i < pl.Length; i++)
		{
			if (!ReadByte(PlAddress(i), out byte restoredPl) || restoredPl != pl[i])
			{
				return false;
			}
		}
		return true;
	}
}

