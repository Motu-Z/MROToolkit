using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace MROToolkit.Helpers;

internal static class NativeLockKey
{
	/// <summary>大小写锁定键的虚拟键码。</summary>
	internal const int CapsLockVirtualKey = 0x14;

	/// <summary>数字小键盘锁定键的虚拟键码。</summary>
	internal const int NumLockVirtualKey = 0x90;

	/// <summary>ScrollLock 虚拟键码（NUC 的 Fn+SCRLK 实际产生这个键）。</summary>
	internal const int ScrollLockVirtualKey = 0x91;

	/// <summary>上述两个键通用的扫描码（模拟按键时随虚拟键码一起给出）。</summary>
	private const byte CommonScanCode = 0x45;

	private const uint FlagExtendedKey = 0x0001;

	/// <summary>标志位：按键抬起。</summary>
	private const uint FlagKeyUp = 0x0002;

	/// <summary>锁定态在 <c>GetKeyState</c> 返回值里的位掩码。</summary>
	private const int LockedBitMask = 0x0001;

	private const int AfterInjectDelayMs = 50;

	[DllImport("user32.dll", SetLastError = false)]
	private static extern short GetKeyState(int virtualKey);

	[DllImport("user32.dll", SetLastError = false)]
	private static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);

	[DllImport("user32.dll", SetLastError = false)]
	private static extern IntPtr GetForegroundWindow();

	[DllImport("user32.dll", SetLastError = false)]
	private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

	[DllImport("kernel32.dll", SetLastError = false)]
	private static extern uint GetCurrentThreadId();

	[DllImport("user32.dll", SetLastError = false)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, [MarshalAs(UnmanagedType.Bool)] bool fAttach);

	internal static bool IsOn(int virtualKey)
	{
		// 只读当前键盘状态，不能 AttachThreadInput：
		// 本方法每 200ms 被 OSD 轮询三次，反复 attach/detach 前台线程会重置
		// USER32 的鼠标双击计数，导致双击偶尔失效。
		try
		{
			return (GetKeyState(virtualKey) & LockedBitMask) != 0;
		}
		catch (Exception)
		{
			return false;
		}
	}

	internal static bool IsCapsLockOn()
	{
		return IsOn(CapsLockVirtualKey);
	}

	internal static bool IsNumLockOn()
	{
		return IsOn(NumLockVirtualKey);
	}

	internal static bool IsScrollLockOn()
	{
		return IsOn(ScrollLockVirtualKey);
	}

	internal static bool TrySet(int virtualKey, bool target, out string note)
	{
		note = "";
		try
		{
			bool before = IsOn(virtualKey);
			if (before == target)
			{
				note = "当前已是目标态 ⇒ 未发送模拟按键";
				return true;
			}
			// 一次切换 = 按下 + 抬起（带扩展键标志）。
			keybd_event((byte)virtualKey, CommonScanCode, FlagExtendedKey, UIntPtr.Zero);
			keybd_event((byte)virtualKey, CommonScanCode, FlagExtendedKey | FlagKeyUp, UIntPtr.Zero);

			try
			{
				Thread.Sleep(AfterInjectDelayMs);
			}
			catch (Exception)
			{
			}
			bool after = IsOn(virtualKey);
			note = $"发送前={Describe(before)} · 发送后回读={Describe(after)} · 目标={Describe(target)}"
				+ (after == target
					? " ⇒ 回读一致 ✅"
					: " ⇒ ⚠️ 回读尚未反映（**已下发**；按键注入是异步的，最终状态由定时器校正）");

			return true;
		}
		catch (Exception ex)
		{
			note = "模拟按键异常：" + ex.Message;
			return false;
		}
	}

	internal static bool TrySetCapsLock(bool target, out string note)
	{
		return TrySet(CapsLockVirtualKey, target, out note);
	}

	internal static bool TrySetNumLock(bool target, out string note)
	{
		return TrySet(NumLockVirtualKey, target, out note);
	}

	internal static bool TrySetScrollLock(bool target, out string note)
	{
		return TrySet(ScrollLockVirtualKey, target, out note);
	}

	internal static string Describe(bool locked)
	{
		return locked ? "锁定" : "未锁定";
	}
}
