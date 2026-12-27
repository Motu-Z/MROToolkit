using System;
using System.Drawing;

namespace MROToolkit.Hardware;

/// <summary>
/// A 面 EC Logo 下发：颜色 0x769-0x76B、效果与亮度档 0x7AB、提交位 0x78C、触发位 0x767。
/// <para>每个字节都按位读-改-写，只动自己那几位；任一字节读不到就整条不写。
/// 0x7AB 高三位控制亮度，低五位由固件维护。0x78C 只置提交位。</para>
/// <para>0x767 只置 Logo 位（bit6）与彩虹位（bit7），<b>不碰 bit5</b>：bit5 是键盘背光的提交位，
/// 置了会让固件认为键盘那次提交没被消化，之后键盘写入不再驱动灯（灯必须重新开关才恢复）。</para>
/// </summary>
internal static class EcLogoLight
{
	// 三个地址可被声明表覆盖（channelProfiles 里的 logoLight.params），没声明就用默认值。
	internal static int ModeIndexAddress => DeclarationRuntime.RegisterAddress("logoLight", "modeIndex", 0x7AB);
	internal static int BacklightWhiteAddress => DeclarationRuntime.RegisterAddress("logoLight", "white", 0x78C);
	internal static int RgbControlAddress => DeclarationRuntime.RegisterAddress("logoLight", "rgbControl", 0x7C5);
	internal const int RgbRedAddress = 0x769;
	internal const int RgbGreenAddress = 0x76A;
	internal const int RgbBlueAddress = 0x76B;

	internal const byte CommitBit = 0x10;

	/// <summary>0x7AB bit7-5 亮度档：1..4 对应 32/64/96/128。</summary>
	private static readonly byte[] BrightnessMap = { 0, 32, 64, 96, 128 };

	/// <summary>呼吸只有 7 个固定色，按最近色选码（1 白 2 红 3 绿 4 蓝 5 黄 6 紫 7 青）。</summary>
	private static readonly (byte Code, int R, int G, int B)[] Palette =
	{
		(1, 255, 255, 255),
		(2, 255, 0, 0),
		(3, 0, 255, 0),
		(4, 0, 0, 255),
		(5, 255, 255, 0),
		(6, 136, 0, 255),
		(7, 0, 255, 255),
	};

	/// <summary>一条写操作的最终目标值（纯计算，不碰硬件；便于核对）。</summary>
	internal readonly struct Plan
	{
		internal Plan(byte modeIndex, byte backlightWhite, byte rgbControl, int red, int green, int blue, byte triggerSet, byte triggerClear)
		{
			ModeIndex = modeIndex;
			BacklightWhite = backlightWhite;
			RgbControl = rgbControl;
			Red = red;
			Green = green;
			Blue = blue;
			TriggerSet = triggerSet;
			TriggerClear = triggerClear;
		}

		internal byte ModeIndex { get; }
		internal byte BacklightWhite { get; }
		internal byte RgbControl { get; }
		internal int Red { get; }
		internal int Green { get; }
		internal int Blue { get; }
		internal byte TriggerSet { get; }
		internal byte TriggerClear { get; }

		public override string ToString()
		{
			return "0x7AB=" + ModeIndex.ToString("X2") + " 0x78C=" + BacklightWhite.ToString("X2")
				+ " 0x7C5=" + RgbControl.ToString("X2")
				+ " rgb=(" + Red + "," + Green + "," + Blue + ") 0x767+=" + TriggerSet.ToString("X2") + " -=" + TriggerClear.ToString("X2");
		}
	}

	/// <summary>按当前寄存器值与请求算出要写的字节，纯计算。</summary>
	internal static Plan Compose(byte mode, byte white, byte rgbControl, string effect, bool on, int level, int colorArgb)
	{
		int brightness = Math.Clamp(level, 0, 4);
		if (!on || brightness <= 0)
		{
			return new Plan(
				(byte)(mode & 0x1F),
				(byte)(white | CommitBit),
				(byte)(rgbControl & 0xF8),
				0,
				0,
				0,
				// 只置 Logo 自己的位：0x767 的 bit5（Latch）是键盘背光的提交位，
				// 置了会让固件认为键盘那次提交没被消化，之后键盘写入不再驱动灯。
				EcTriggerByte.Logo,
				EcTriggerByte.Rainbow);
		}

		byte committed = (byte)(white | CommitBit);
		byte targetMode = (byte)((mode & 0x1F) | BrightnessMap[brightness]);
		int style = StyleOf(effect);
		if (style == 2)
		{
			byte code = NearestPalette(colorArgb);
			return new Plan(targetMode, committed, (byte)((rgbControl & 0xF8) | code), 0, 0, 0,
				EcTriggerByte.Logo, EcTriggerByte.Rainbow);
		}
		if (style == 0)
		{
			return new Plan(targetMode, committed, (byte)(rgbControl & 0xF8), 0, 0, 0,
				(byte)(EcTriggerByte.Logo | EcTriggerByte.Rainbow), 0);
		}

		Color color = Color.FromArgb(colorArgb);
		return new Plan(targetMode, committed, (byte)(rgbControl & 0xF8),
			color.R * 50 / 255, color.G * 50 / 255, color.B * 50 / 255,
			EcTriggerByte.Logo, EcTriggerByte.Rainbow);
	}

	internal static bool? ReadPower()
	{
		return AcpiDriverEc.TryReadMany([ModeIndexAddress, BacklightWhiteAddress], out byte[] state)
			? DecodePower(state[0], state[1])
			: null;
	}

	internal static bool? DecodePower(byte mode, byte white)
	{
		int brightness = mode >> 5;
		if ((white & 0x01) != 0 || brightness >= BrightnessMap.Length)
		{
			return null;
		}
		return brightness > 0;
	}

	internal static bool TryApply(string effect, bool on, int brightness, int speed, int colorArgb, out string detail, bool dryRun = false)
	{
		if (LegacyLightingGate.DisableLegacyAuxLighting)
		{
			detail = "TopLapRGB 接管中，跳过 MRT EC Logo 下发";
			return true;
		}
		if (DeclarationRuntime.FeatureBlocked("logoLight", "ec", "hid", "mqtt"))
		{
			detail = "声明表判定本机无 Logo 灯，未写任何寄存器";
			return false;
		}
		if (!AcpiDriverEc.TryReadByte(ModeIndexAddress, out byte mode)
			|| !AcpiDriverEc.TryReadByte(BacklightWhiteAddress, out byte white)
			|| !AcpiDriverEc.TryReadByte(RgbControlAddress, out byte rgbControl))
		{
			detail = "EC Logo 寄存器读不到（0x7AB/0x78C/0x7C5）";
			Logger.WriteLine("[ec-logo] " + detail);
			return false;
		}

		Plan plan = Compose(mode, white, rgbControl, effect, on, brightness, colorArgb);
		if (dryRun)
		{
			detail = "EC Logo 试运行（未写入）：" + plan;
			Logger.WriteLine("[ec-logo] " + detail);
			return true;
		}

		bool ok = true;
		if (on && brightness > 0)
		{
			ok = AcpiDriverEc.TryWriteByte(RgbControlAddress, plan.RgbControl)
				&& AcpiDriverEc.TryWriteByte(RgbRedAddress, Math.Clamp(plan.Red, 0, 50))
				&& AcpiDriverEc.TryWriteByte(RgbGreenAddress, Math.Clamp(plan.Green, 0, 50))
				&& AcpiDriverEc.TryWriteByte(RgbBlueAddress, Math.Clamp(plan.Blue, 0, 50))
				&& EcTriggerByte.TryApply(plan.TriggerSet, plan.TriggerClear);
		}

		// 提交前重读，保留灯效下发期间发生的键盘开关和亮度变化。
		ok = ok && AcpiDriverEc.TryReadByte(ModeIndexAddress, out byte latestMode)
			&& AcpiDriverEc.TryWriteByte(ModeIndexAddress, (latestMode & 0x1F) | (plan.ModeIndex & 0xE0))
			&& AcpiDriverEc.TryReadByte(BacklightWhiteAddress, out byte latestWhite)
			&& AcpiDriverEc.TryWriteByte(BacklightWhiteAddress, latestWhite | CommitBit);

		string mismatch = ok ? Verify(plan) : "寄存器更新失败";
		if (mismatch.Length > 0)
		{
			ok = false;
		}
		detail = "EC Logo " + (on && brightness > 0 ? "ON" : "OFF") + " ⇒ " + (ok ? "OK" : "FAIL")
			+ (mismatch.Length > 0 ? " · " + mismatch : string.Empty) + "（" + plan + "）";
		Logger.WriteLine("[ec-logo] " + detail);
		return ok;
	}

	private static string Verify(Plan plan)
	{
		if (!AcpiDriverEc.TryReadByte(ModeIndexAddress, out byte modeAfter)) return "回读失败";
		return (modeAfter & 0xE0) == (plan.ModeIndex & 0xE0)
			? string.Empty
			: $"Logo 亮度回读不符（期望 {plan.ModeIndex >> 5}，实际 {modeAfter >> 5}）";
	}

	/// <summary>0 = 硬件彩虹，1 = 固定色，2 = 7 色呼吸。</summary>
	private static int StyleOf(string effect)
	{
		if (string.Equals(effect, "Breathing", StringComparison.OrdinalIgnoreCase))
		{
			return 2;
		}
		if (string.Equals(effect, "Rainbow", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(effect, "ColorMarquee", StringComparison.OrdinalIgnoreCase))
		{
			return 0;
		}
		return 1;
	}

	private static byte NearestPalette(int colorArgb)
	{
		Color color = Color.FromArgb(colorArgb);
		byte best = 1;
		int bestDistance = int.MaxValue;
		foreach ((byte code, int r, int g, int b) in Palette)
		{
			int dr = color.R - r;
			int dg = color.G - g;
			int db = color.B - b;
			int distance = dr * dr + dg * dg + db * db;
			if (distance < bestDistance)
			{
				bestDistance = distance;
				best = code;
			}
		}
		return best;
	}
}
