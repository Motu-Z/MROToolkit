//

//   （实现细节略）
//     · `EC.RW.ECRW_Tool.Fan_Speed`（约 931-947 行）调用
//       `SMUCommands.RyzenAccess.Write_EC_EX(51260/51261, speed)` · `Read_EC_EX(2848)` · `Write_EC_Init()`；
//     · 但 `SMUCommands.RyzenAccess.Write_EC_EX / Read_EC_EX`（约 1567 / 1588 行）的实现是
//       `RyzenNbAccesss.WriteIoPortByte(EC_ADDR_PORT = 0x4E, EC_DATA_PORT = 0x4F)`（`0x2E/0x2F` 命令 +

//     · 同文件的 SMU 邮箱命令表（`SMUCommands.commands`，约 999 行起）只有 CPU 侧命令
//       （Curve/Clock/Stapm/Fast/Slow/Thm/CoGfx…），**没有 EC 读/写命令**；
//     · `Write_EC_Init`（约 1555 行）= 读 `0x2000/0x2001`，若 `0x2000 == 0x55` 则读 `0x1060` 并写 `|0x80`。

//      本类按 7.3 的**方法语义**封装 `TryReadEc / TryWriteEc / TryEcInit`，底层复用 `EcLpcIo`
//      （与 7.3 相同的 ITE EC-RAM 端口时序）。若将来找到真正的 SMU-EC 命令号，只需替换本类实现。
//

using System;

namespace MROToolkit.Hardware;

internal static class SmuEcAccess
{

	internal static bool TryReadEc(ushort address, out byte value, out string note)
	{
		value = 0;
		note = "";
		if (!EcLpcIo.TryReadByteStable(address, out int read, out note))
		{
			return false;
		}
		value = (byte)(read & 0xFF);
		return true;
	}

	internal static bool TryWriteEc(ushort address, byte value, out string note)
	{
		note = "";
		if (address == EcLpcIo.Fan1TargetAddress || address == EcLpcIo.Fan2TargetAddress)
		{
			if (value > EcLpcIo.FanTargetMaxUnits100Rpm)
			{
				note = "拒绝：目标档 " + value + " 超出 0..68";
				return false;
			}
			bool ok = EcLpcIo.TryWriteFanTarget(address, value, out int readBack);
			note = "LPC 写 0x" + address.ToString("X4") + "=" + value + " ⇒ 回读=" + (readBack < 0 ? "读不到" : readBack.ToString()) + " · ok=" + ok;
			return ok;
		}
		if (address == EcLpcIo.EcUnlockAddress)
		{
			if (!EcLpcIo.TryReadByteStable(address, out int current, out string readNote))
			{
				note = "拒绝：读 0x1060 失败（" + readNote + "）";
				return false;
			}
			if (value != (current | 0x80))
			{
				note = "拒绝：0x1060 只允许 当前值|0x80（当前 0x" + current.ToString("X2") + "，请求 0x" + value.ToString("X2") + "）";
				return false;
			}
			bool ok = EcLpcIo.TryUnlockEcRam(out _, out _, out string unlockNote);
			note = "LPC 解锁：0x1060 ⇒ " + unlockNote;
			return ok;
		}
		note = "拒绝：地址 0x" + address.ToString("X4") + " 不在 SMU-EC 白名单";
		return false;
	}

	internal static bool TryEcInit(out string note)
	{

		bool id2Ok = EcLpcIo.TryReadByteStable(0x2001, out int id2, out string id2Note);
		string id2Text = "0x2001=" + (id2Ok ? "0x" + id2.ToString("X2") : "读不到") + "（" + id2Note + "）";
		if (!EcLpcIo.TryReadEcIdentity(out _, out _, out string idNote))
		{
			note = "身份未通过 ⇒ ⛔ 不解锁（" + idNote + "）· " + id2Text;
			return false;
		}
		bool ok = EcLpcIo.TryUnlockEcRam(out int before, out int after, out string unlockNote);
		note = "Init：0x1060 " + (before < 0 ? "读不到" : "0x" + before.ToString("X2"))
			+ " → " + (after < 0 ? "读不到" : "0x" + after.ToString("X2")) + " · " + unlockNote + " · " + id2Text;
		return ok;
	}

	internal static bool TryWriteManualMask(bool bit1, bool bit3, out string note)
	{
		bool ok = EcLpcIo.TryWriteFanManualMask(bit1, bit3, out int readBack);
		note = "LPC 写 0xB20（bit1=" + (bit1 ? "1" : "0") + " bit3=" + (bit3 ? "1" : "0")
			+ "）⇒ 回读=0x" + (readBack < 0 ? "读不到" : readBack.ToString("X2")) + " · ok=" + ok;
		return ok;
	}
}
