// 值 = PWM 占空比：档位 0/1/2/3 ⇒ 0x00 / 0x66 / 0xB3 / 0xFF（0% / 40% / 70% / 100%）。
//
// 本类的硬约束（能力位铁律 + 写白名单）：

//   · 不重试：写一次 → 回读必须等于目标；失败就如实返回 false；
//   · 写后同时读 WMI 功能号 18 作为**交叉验证**（日志打印两者）；
//   · ACPI（0x93）写不进 ⇒ 再试 LPC（EcLpcIo 已把 0x1807 加入写白名单）。
//

using System;
using MROToolkit.Gpu;

namespace MROToolkit.Hardware;

internal static class KeyboardEcBrightness
{

	internal const int RegisterAddress = 0x1807;

	private static readonly byte[] LevelValues = new byte[4] { 0x00, 0x66, 0xB3, 0xFF };

	internal static int ValueForLevel(int level)
	{
		return (level >= 0 && level <= 3) ? LevelValues[level] : -1;
	}

	internal static bool TryReadCurrentLevel(out int level)
	{
		level = -1;
		if (!EcPortIo.TryReadByte(RegisterAddress, out int pwm))
		{
			return false;
		}
		level = LevelFromPwm(pwm);
		return level >= 0;
	}

	internal const string LastBrightnessKey = "kbd_last_brightness";

	internal static int GetLastLevel()
	{
		return Math.Clamp(AppConfig.Get(LastBrightnessKey, 3), 1, 3);
	}

	internal static void RememberCurrentLevel(int level)
	{
		if (level >= 1 && level <= 3)
		{
			AppConfig.Set(LastBrightnessKey, level);
		}
	}

	internal static int LevelFromPwm(int pwm)
	{
		return pwm switch
		{
			0x00 => 0,
			0x66 => 1,
			0xB3 => 2,
			0xFF => 3,
			_ => -1,
		};
	}

	internal static bool TrySetLevel(int level, BaolongdaWmi wmi, out int readback, out int wmi18, string source = "未标注")
	{
		readback = -1;
		wmi18 = -1;

		MechrevoHw hw = Program.hw;
		if (hw == null || hw.DgpuGeneration != DgpuGenerationKind.Gen30 || !hw.UsesBaolongda)
		{
			string skipMessage = $"[kbd] 30 系 EC 键盘：跳过（非宝龙达 · gen={(hw == null ? "hw=null" : hw.DgpuGeneration.ToString())}）";
			if (Logger.TryMarkChanged("kbd30-ec-brightness-skip", skipMessage))
			{
				Logger.WriteError(skipMessage);
			}
			return false;
		}
		wmi18 = ReadWmi18(wmi);
		int targetValue = ValueForLevel(level);
		if (targetValue < 0)
		{
			LogVisible("kbd-ec-invalid-level", $"[kbd-ec] ⛔ 写亮度失败：档位={level} 越界（只允许 0..3）⇒ 不写");
			return false;
		}
		byte target = (byte)targetValue;

		int current = -1;
		bool currentOk = EcPortIo.TryReadByte(RegisterAddress, out current);
		if (currentOk && current == target)
		{
			readback = current;
			if (level > 0)
			{
				RememberCurrentLevel(level);
				LogOn(level, target);
			}
			LogVisible("kbd-ec-already-" + level,
				$"[kbd-ec] 写亮度：档位={level} 已是目标 0x1807=0x{target:X2}"
				+ $"（回读=0x{current:X2} ✅ · WMI18={FormatWmi18(wmi18)}）");
			return true;
		}

		string via = "ACPI";
		TraceEcWrite(level, target, source, via);
		bool wrote = EcPortIo.TryWriteByte(RegisterAddress, target);
		int rb = -1;
		bool rbOk = EcPortIo.TryReadByte(RegisterAddress, out rb);
		bool ok = wrote && rbOk && rb == target;

		if (!ok)
		{
			via = "LPC";
			TraceEcWrite(level, target, source, via);
			bool lpcWrote = EcLpcIo.TryWriteByte(RegisterAddress, target, out int lpcBack);
			bool lpcRead = EcLpcIo.TryReadByte(RegisterAddress, out int lpcCheck);
			if (lpcWrote && lpcRead && lpcCheck == target)
			{
				ok = true;
				rb = lpcCheck;
			}
			else
			{
				rb = lpcRead ? lpcCheck : rb;
			}
		}

		readback = rb;

		wmi18 = ReadWmi18(wmi);
		if (ok)
		{
			if (level > 0)
			{
				RememberCurrentLevel(level);
				LogOn(level, target);
			}
			LogVisible("kbd-ec-ok-" + level + "-" + via,
				$"[kbd-ec] 写亮度：档位={level} ⇒ 0x1807=0x{target:X2}"
				+ $"（回读=0x{readback:X2} ✅ · WMI18={FormatWmi18(wmi18)} · 通道={via}）");
			return true;
		}
		LogVisible("kbd-ec-fail-" + level + "-" + via,
			$"[kbd-ec] ⛔ 写亮度失败：档位={level} 目标=0x{target:X2}"
			+ $" 回读={(readback >= 0 ? "0x" + readback.ToString("X2") : "读不到")}"
			+ $"（WMI18={FormatWmi18(wmi18)} · 通道={via}）⇒ 不重试");
		return false;
	}

	internal static bool TrySetOff(BaolongdaWmi wmi, out int readback, out int wmi18, string source = "关灯写(EC)")
	{
		readback = -1;
		wmi18 = -1;

		MechrevoHw hw = Program.hw;
		if (hw == null || hw.DgpuGeneration != DgpuGenerationKind.Gen30 || !hw.UsesBaolongda)
		{
			string skipMessage = $"[kbd] 30 系 EC 键盘：跳过（非宝龙达 · gen={(hw == null ? "hw=null" : hw.DgpuGeneration.ToString())}）";
			if (Logger.TryMarkChanged("kbd30-ec-brightness-skip", skipMessage))
			{
				Logger.WriteError(skipMessage);
			}
			return false;
		}
		int remembered = GetLastLevel();
		if (EcPortIo.TryReadByte(RegisterAddress, out int current))
		{
			int currentLevel = LevelFromPwm(current);
			if (currentLevel > 0)
			{
				remembered = currentLevel;
				RememberCurrentLevel(currentLevel);
			}
		}
		if (!TrySetLevel(0, wmi, out readback, out wmi18, source))
		{
			return false;
		}
		LogVisible("kbd30-bright-off", $"[kbd] 30 系亮度=OFF：0x1807=0x00（已记忆删除前档位={remembered}）");
		return true;
	}

	private static void LogOn(int level, byte target)
	{
		LogVisible("kbd30-bright-on", $"[kbd] 30 系亮度=ON：0x1807=0x{target:X2}"
			+ $"（档位={level} · 上次亮度记忆={GetLastLevel()}）");
	}

	private static int ReadWmi18(BaolongdaWmi wmi)
	{
		if (wmi == null)
		{
			return -1;
		}
		try
		{
			return wmi.TryReadByte(BaolongdaWmi.Function.RgbKeyboardBrightness, out byte value) ? value : -1;
		}
		catch
		{
			return -1;
		}
	}

	private static string FormatWmi18(int wmi18)
	{
		return (wmi18 >= 0) ? wmi18.ToString() : "读不到";
	}

	private static void TraceEcWrite(int level, byte target, string source, string channel)
	{
		bool powerMirrorOn = Program.hw != null && Program.hw.KeyboardPower;
		Logger.WriteError($"[kbd-trace] 写 0x1807=0x{target:X2} ← 来源={source} · 档位={level}"
			+ $" · 电源意图={(powerMirrorOn ? "开" : "关")} · 通道={channel} · 调用链={DescribeEcCallChain(3)}");
	}

	private static string DescribeEcCallChain(int maxFrames)
	{
		try
		{
			System.Diagnostics.StackTrace stackTrace = new System.Diagnostics.StackTrace(2, fNeedFileInfo: false);
			string text = "";
			int count = Math.Min(Math.Max(0, maxFrames), stackTrace.FrameCount);
			for (int i = 0; i < count; i++)
			{
				var method = stackTrace.GetFrame(i)?.GetMethod();
				if (method == null)
				{
					continue;
				}
				if (text.Length > 0)
				{
					text += " ← ";
				}
				text += method.DeclaringType?.Name + "." + method.Name;
			}
			return (text.Length > 0) ? text : "n/a";
		}
		catch
		{
			return "n/a";
		}
	}

	private static void LogVisible(string key, string message)
	{
		if (Logger.TryMarkChanged(key, message))
		{
			Logger.WriteError(message);
		}
	}
}
