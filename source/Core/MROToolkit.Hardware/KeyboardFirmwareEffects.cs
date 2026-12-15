using System;
using MROToolkit.Properties;
using MROToolkit.Hardware;
namespace MROToolkit.Contracts;

internal static class KeyboardFirmwareEffects
{
	internal static bool SupportsExtendedWaves => Gpu.GpuGenerationProvider.Current().Generation == Gpu.DgpuGenerationKind.Gen50;

	internal static bool AllowsEffect(int code, bool? supportsExtendedWaves = null) =>
		code is not (0xA3 or 0xA4 or 0xA5) || (supportsExtendedWaves ?? SupportsExtendedWaves);

	internal static (string Id, string Label)[] All => SupportsExtendedWaves ? FullEffects : SharedEffects;

	private static readonly (string Id, string Label)[] FullEffects = new (string, string)[]
	{
		("Single", Strings.EffectSingle),
		("Breathing", Strings.EffectBreathing),
		("Wave", Strings.EffectWave),
		("Reactive", Strings.EffectReactive),
		("Rainbow", Strings.EffectRainbow),
		("Ripple", Strings.EffectRipple),
		("Raindrop", Strings.EffectRaindrop),
		("Marquee", Strings.EffectMarquee),
		("Spark", Strings.EffectSpark),
		("Aurora", Strings.EffectAurora),
		("Gaming", Strings.EffectGaming),
		("Dawn", "曙光"),
		("Flash", Strings.LightEffectFlash),
		("Mix", Strings.EffectMix),
		("RippleO", "涟漪 O"),
		("Thinking", "思维"),
		("Sine", "流畅正弦"),
		("Interlace", "流畅交织"),
		("Diagonal", "流畅斜向")
	};

	private static readonly (string Id, string Label)[] SharedEffects = Array.FindAll(FullEffects,
		item => item.Id is not ("Sine" or "Interlace" or "Diagonal"));

	internal static string ResolveSavedEffect(string effect)
	{
		if (effect is "Sine" or "Interlace" or "Diagonal") return SupportsExtendedWaves ? effect : "Wave";
		if (effect?.StartsWith("hid:", StringComparison.Ordinal) == true && int.TryParse(effect.AsSpan(4), out int mode))
		{
			int resolved = HidStreamerEffects.ResolveSavedMode(mode);
			if (resolved != mode) return "hid:" + resolved;
		}
		return effect;
	}

	internal static readonly (string Id, string Label)[] SingleZone = new (string, string)[4]
	{
		("Single", Strings.EffectSingle),
		("Breathing", Strings.EffectBreathing),
		("Rainbow", Strings.EffectRainbow),
		("Manual", Strings.EffectManual)
	};

	internal static readonly (string Id, string Label)[] FourZone = new (string, string)[6]
	{
		("Single", Strings.EffectSingle),
		("Breathing", Strings.EffectBreathing),
		("Wave", Strings.EffectWave),
		("Rainbow", Strings.EffectRainbow),
		("Mix", Strings.EffectMix),
		("Flash", Strings.LightEffectFlash)
	};

	internal static readonly (string Id, string Label)[] FourZoneSingleColor = new (string, string)[1]
	{
		("Single", Strings.EffectSingle)
	};

	private static readonly string[] RgbkbTypeOrdinals = new string[29]
	{
		"Normal", "SingleZone", "FourZone", "FourZoneSingleColor", "MEZone_1st", "MEZone_2nd_101", "MEZone_2nd_102", "MEZone_3p1nd_101", "MEZone_3p1nd_102", "MEZone_3p1nd_103",
		"MEZone_3p1nd_104", "MEZone_2p1nd_85", "MEZone_2p1nd_86", "MEZone_2p1nd_87", "MEZone_2p1nd_88", "MEZone_2p2nd", "MEZone_Lighbar", "MEZone_2p2nd_97", "MEZone_2p2nd_98", "MEZone_2p2nd_99",
		"MEZone_2p2nd_100", "MEZone_3nd_98", "MEZone_3nd_99", "MEZone_Lighbar2", "MEZone_Lighbar3", "MEZone_Lighbar4", "MEZone_Lighbar4_logo", "MEZone_Lighbar4_hinge", "MEZone_Lighbar4_sync"
	};

	private static readonly string[] PerKeyTypes = new string[16]
	{
		"MEZone_2nd_101", "MEZone_2nd_102", "MEZone_2p1nd_85", "MEZone_2p1nd_86", "MEZone_2p1nd_87", "MEZone_2p1nd_88", "MEZone_2p2nd_97", "MEZone_2p2nd_98", "MEZone_2p2nd_99", "MEZone_2p2nd_100",
		"MEZone_3nd_98", "MEZone_3nd_99", "MEZone_3p1nd_101", "MEZone_3p1nd_102", "MEZone_3p1nd_103", "MEZone_3p1nd_104"
	};

	private enum KeyboardKind
	{
		PerKey,
		SingleZone,
		FourZone,
		FourZoneSingleColor
	}

	internal static bool IsSingleColorEffect(string? effect)
	{
		if (string.IsNullOrWhiteSpace(effect))
		{
			return false;
		}
		return effect switch
		{

			"Rainbow" => false,
			"Aurora" => false,
			"Gaming" => false,
			_ => true
		};
	}

	internal static bool Contains(string id)
	{
		if (Exists(All, id) || Exists(SingleZone, id))
		{
			return true;
		}
		return Exists(FourZone, id) || Exists(FourZoneSingleColor, id);
	}

	internal static int EffectiveKeyboardType(int keyboardType)
	{
		if (keyboardType > 0)
		{
			return keyboardType;
		}
		try
		{
			MechrevoHw hw = Program.hw;
			if (hw == null)
			{
				return keyboardType;
			}
			// Customize/Info 上报的 KeyboardType 优先（Setting/Status 里没有这个键，旧代码恒 0）。
			if (hw.CustomizeKeyboardType > 0)
			{
				return hw.CustomizeKeyboardType;
			}
			return hw.WujieSmuApu ? 1 : keyboardType;
		}
		catch
		{
			return keyboardType;
		}
	}

	internal static bool IsSingleZoneRgb(int keyboardType)
	{
		keyboardType = EffectiveKeyboardType(keyboardType);
		if (!LightCompatibilitySwitches.KeyboardKindModelEnabled)
		{
			return (uint)(keyboardType - 1) <= 1u;
		}
		return Classify(keyboardType) == KeyboardKind.SingleZone;
	}

	/// <summary>四分区（ordinal=2）：走它自己的分支与 6 项灯效表，不再被当单分区。</summary>
	internal static bool IsFourZoneRgb(int keyboardType)
	{
		keyboardType = EffectiveKeyboardType(keyboardType);
		if (!LightCompatibilitySwitches.KeyboardKindModelEnabled)
		{
			return false;
		}
		return Classify(keyboardType) == KeyboardKind.FourZone;
	}

	internal static bool IsGcuZoneKeyboardPath(int keyboardType)
	{
		keyboardType = EffectiveKeyboardType(keyboardType);
		return (uint)(keyboardType - 1) <= 1u;
	}

	internal static bool IsKnownItePerKey(int keyboardType)
	{
		keyboardType = EffectiveKeyboardType(keyboardType);
		return (uint)keyboardType < (uint)RgbkbTypeOrdinals.Length
			&& Array.IndexOf(PerKeyTypes, RgbkbTypeOrdinals[keyboardType]) >= 0;
	}

	internal static (string Id, string Label)[] Visible(int keyboardType)
	{
		keyboardType = EffectiveKeyboardType(keyboardType);
		if (!LightCompatibilitySwitches.KeyboardKindModelEnabled)
		{
			return ((uint)(keyboardType - 1) <= 1u) ? SingleZone : All;
		}
		return Classify(keyboardType) switch
		{
			KeyboardKind.SingleZone => SingleZone,
			KeyboardKind.FourZone => FourZone,
			KeyboardKind.FourZoneSingleColor => FourZoneSingleColor,
			_ => All
		};
	}

	private static KeyboardKind Classify(int keyboardType)
	{
		keyboardType = EffectiveKeyboardType(keyboardType);
		string name = (keyboardType >= 0 && keyboardType < RgbkbTypeOrdinals.Length) ? RgbkbTypeOrdinals[keyboardType] : null;
		if (string.IsNullOrWhiteSpace(name))
		{
			return KeyboardKind.PerKey;
		}
		if (Array.Exists(PerKeyTypes, (string t) => string.Equals(t, name, StringComparison.OrdinalIgnoreCase)))
		{
			return KeyboardKind.PerKey;
		}
		return name.ToUpperInvariant() switch
		{
			"SINGLEZONE" => KeyboardKind.SingleZone,
			"FOURZONE" => KeyboardKind.FourZone,
			"FOURZONESINGLECOLOR" => KeyboardKind.FourZoneSingleColor,
			_ => KeyboardKind.PerKey
		};
	}

	private static bool Exists((string Id, string Label)[] table, string id)
	{
		return Array.Exists(table, ((string Id, string Label) e) => string.Equals(e.Id, id, StringComparison.Ordinal));
	}
}
