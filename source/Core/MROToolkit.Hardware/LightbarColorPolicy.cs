using System;

namespace MROToolkit.Hardware;

internal static class LightbarColorPolicy
{
	internal const string ColorBreathingEffect = "BreathingCycle";
	internal const byte ColorBreathingFirmwareEffect = 2;

	internal static int[] LoadBreathingPalette() =>
		LightingSettingsStore.Load("HidLightbar/Ctrl", "ColorMarquee").MixColors is { Length: 7 } palette
			? palette : LightChannelSettings.DefaultMixColors;

	internal static bool IsColorBreathing(string topic, string effect) =>
		ResolveChannel(topic) == Channel.Lightbar && effect == ColorBreathingEffect;

	/// <summary>非键盘灯效通道族（与 MQTT 主题一一对应）。</summary>
	internal enum Channel
	{
		/// <summary>不是非键盘灯效通道（键盘 / 未知主题）。</summary>
		None,
		/// <summary><c>HidLightbar/Ctrl</c>（灯带，含 HIDLightbar2/3/4）。</summary>
		Lightbar,
		/// <summary><c>HidLightbar_Logo/Ctrl</c>。</summary>
		Logo,
		/// <summary><c>HidLightbar_Hinge/Ctrl</c>。</summary>
		Hinge,
		/// <summary><c>HidLightbar_Sync/Ctrl</c>。</summary>
		Sync
	}

	internal static readonly int[] VendorRainbowPalette = new int[7]
	{
		unchecked((int)0xFFFF0000),
		unchecked((int)0xFFFFA500),
		unchecked((int)0xFFFFFF00),
		unchecked((int)0xFF00FF00),
		unchecked((int)0xFF00FFFF),
		unchecked((int)0xFF0000FF),
		unchecked((int)0xFF8B00FF)
	};

	internal static Channel ResolveChannel(string topic)
	{
		if (string.IsNullOrEmpty(topic))
		{
			return Channel.None;
		}
		return topic switch
		{
			"HidLightbar/Ctrl" => Channel.Lightbar,
			"HidLightbar_Logo/Ctrl" => Channel.Logo,
			"HidLightbar_Hinge/Ctrl" => Channel.Hinge,
			"HidLightbar_Sync/Ctrl" => Channel.Sync,
			_ => Channel.None
		};
	}

	/// <summary>是否属于本类管理的四个非键盘灯效通道。</summary>
	internal static bool IsLightbarChannel(string topic)
	{
		return ResolveChannel(topic) != Channel.None;
	}

	internal static bool IsCircular(string topic, string effect)
	{
		Channel channel = ResolveChannel(topic);
		if (channel == Channel.None || string.IsNullOrWhiteSpace(effect))
		{
			return false;
		}

		if (channel == Channel.Sync)
		{
			return false;
		}
		return effect switch
		{
			// 呼吸：Logo / 灯带 / 铰链 ⇒ 多段循环（厂商显式 true）
			"Breathing" => true,

			"Rainbow" => channel == Channel.Lightbar,
			// 反应 / 冲击：只有铰链通道厂商显式 true（Logo 上保持默认 false）
			"Reactive" => channel == Channel.Hinge,
			"Impact" => channel == Channel.Hinge,

			"Mix" => false,
			_ => false
		};
	}

	internal static bool WantsUserColor(string effect)
	{
		return KeyboardFirmwareEffects.IsSingleColorEffect(effect);
	}

	internal static bool UsesVendorRainbowPalette(string effect)
	{
		return string.Equals(effect, "Rainbow", StringComparison.OrdinalIgnoreCase);
	}

	internal static int ResolveLogoColorMode(string effect)
	{
		if (UsesVendorRainbowPalette(effect))
		{
			return 7;
		}
		if (string.Equals(effect, "Mix", StringComparison.OrdinalIgnoreCase))
		{
			return 1;
		}
		return LightForm.LightEffectColorMode(effect);
	}
}
