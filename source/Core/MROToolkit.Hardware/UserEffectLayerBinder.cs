using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;

namespace MROToolkit.Hardware;

/// <summary>层引用渲染器的配色能力分组。</summary>
internal enum LayerColorBinding
{
	None,
	Single,
	Palette,
	EffectTint
}

/// <summary>把 UserLayer 的运动/颜色/Params 映射到该层独立渲染引擎（KeyboardRgb 实例）的字段。</summary>
internal static class UserEffectLayerBinder
{
	internal static LayerColorBinding ColorBindingOf(int mode) => mode switch
	{
		0 or 3 or 10 or 18 or 19 or 30 => LayerColorBinding.Single,
		7 or 8 or 9 or 36 or 39 or 42 => LayerColorBinding.Palette,
		24 or 25 or 26 or 27 or 28 or 31 or 32 or 33 or 34 or 35 or 37 or 38
			or 40 or 41 or 44 or 45 or 46 or 47 or 48 or 49 or 50 => LayerColorBinding.EffectTint,
		_ => LayerColorBinding.None
	};

	internal static void Apply(KeyboardRgb engine, UserLayer layer)
	{
		if (LegacyLightingGate.DisableLegacyKeyboardRendering) return;
		int mode = layer.SourceMode;
		ApplySpeed(engine, mode, layer.Speed);
		if (mode == 4) engine.WheelReverse = layer.Direction != 0;
		if (mode == 1 || mode == 18) engine.WaveAngle = Math.Clamp(layer.Angle, 0, UserLayer.MaxAngle);
		ApplyColor(engine, mode, layer);
		// Params 是 schema 键（LightingParams）的显式覆盖，最后应用以压过上面的常规映射。
		foreach (KeyValuePair<string, int> pair in layer.Params)
		{
			if (LightingParams.TryGet(pair.Key, out LightingParam? param) && param != null)
			{
				param.Apply(engine, pair.Value.ToString(CultureInfo.InvariantCulture));
			}
		}
	}

	/// <summary>层速度 1–10 线性换算到渲染器内部速度域（1..max）。</summary>
	internal static int ScaleSpeed(int uiSpeed, int max)
	{
		int speed = Math.Clamp(uiSpeed, UserLayer.MinSpeed, UserLayer.MaxSpeed);
		if (max <= 1) return max;
		return Math.Clamp((int)Math.Round(1.0 + (speed - 1) * (max - 1) / 9.0), 1, max);
	}

	private static void ApplySpeed(KeyboardRgb engine, int mode, int speed)
	{
		switch (mode)
		{
			case 0:
				engine.BreathSpeed = ScaleSpeed(speed, 100);
				return;
			case 1:
			case 18:
			case 20:
			case 21:
			case 23:
				engine.WaveSpeed = ScaleSpeed(speed, 20);
				return;
			case 2:
				engine.SparkleSpeed = ScaleSpeed(speed, 20);
				return;
			case 4:
				engine.WheelSpeed = ScaleSpeed(speed, 20);
				return;
			case 5:
				engine.LightningSpeed = ScaleSpeed(speed, 20);
				return;
			case 6:
				engine.FlameSpeed = ScaleSpeed(speed, 20);
				return;
			case 7:
				engine.RainSpeed = ScaleSpeed(speed, 20);
				return;
			case 8:
				engine.MatrixSpeed = ScaleSpeed(speed, 20);
				return;
			case 10:
			case 30:
				engine.TouchRippleSpeed = ScaleSpeed(speed, 10);
				return;
			case 19:
				engine.RippleOSpeed = ScaleSpeed(speed, 20);
				return;
			case 29:
				engine.RainbowSpeed = ScaleSpeed(speed, 20);
				return;
			case 36:
				engine.QuicksandSpeed = ScaleSpeed(speed, 10);
				return;
			case 39:
				engine.CurrentSpeed = ScaleSpeed(speed, 10);
				return;
			case 42:
				engine.TouchCurrentSpeed = ScaleSpeed(speed, 10);
				return;
		}
		if (ColorBindingOf(mode) == LayerColorBinding.EffectTint)
		{
			engine.EffectSpeed = ScaleSpeed(speed, 20);
		}
	}

	private static void ApplyColor(KeyboardRgb engine, int mode, UserLayer layer)
	{
		LayerColorBinding binding = ColorBindingOf(mode);
		if (binding == LayerColorBinding.None) return;
		Color[] colors = UserColor.ParseAll(layer.Colors, UserLayer.MaxColors);
		switch (binding)
		{
			case LayerColorBinding.EffectTint:
				// EffectRandom=true 走渲染器自带彩虹/随机色；固定色走 EffectColor 混色。
				if (layer.ColorMode == UserColorMode.Single || layer.ColorMode == UserColorMode.Palette7)
				{
					if (colors.Length > 0)
					{
						engine.EffectColor = colors[0];
						engine.EffectRandom = false;
					}
				}
				else
				{
					engine.EffectRandom = true;
				}
				break;
			case LayerColorBinding.Single:
				if (layer.ColorMode == UserColorMode.None) return;
				ApplySingle(engine, mode, layer.ColorMode, colors);
				break;
			case LayerColorBinding.Palette:
				if (layer.ColorMode == UserColorMode.None || colors.Length == 0) return;
				ApplyPalette(engine, mode, colors);
				break;
		}
	}

	private static void ApplySingle(KeyboardRgb engine, int mode, UserColorMode colorMode, Color[] colors)
	{
		bool random = colorMode == UserColorMode.Random;
		switch (mode)
		{
			case 0:
				if (colors.Length > 0) engine.BreathColor = colors[0];
				break;
			case 3:
				engine.ReactiveRandom = random || colors.Length == 0;
				if (!engine.ReactiveRandom) engine.ReactiveColor = colors[0];
				break;
			case 10:
			case 30:
				engine.RippleRandom = random || colors.Length == 0;
				if (!engine.RippleRandom) engine.RippleColor = colors[0];
				break;
			case 18:
			case 19:
				if (colors.Length > 0) engine.StaticColor = colors[0];
				break;
		}
	}

	private static void ApplyPalette(KeyboardRgb engine, int mode, Color[] colors)
	{
		switch (mode)
		{
			case 7:
				Fill(engine.RainColors, colors, cycle: false);
				engine.RainColorCount = Math.Clamp(colors.Length, 1, engine.RainColors.Length);
				break;
			case 8:
				Fill(engine.MatrixColors, colors, cycle: false);
				engine.MatrixColorCount = Math.Clamp(colors.Length, 1, engine.MatrixColors.Length);
				break;
			case 9:
				Fill(engine.StaticColors, colors, cycle: false);
				engine.StaticZones = Math.Clamp(colors.Length, 1, engine.StaticColors.Length);
				break;
			case 36:
				Fill(engine.QuicksandColors, colors, cycle: true);
				break;
			case 39:
				Fill(engine.CurrentColors, colors, cycle: true);
				break;
			case 42:
				Fill(engine.TouchCurrentColors, colors, cycle: true);
				break;
		}
	}

	private static void Fill(Color[] target, Color[] colors, bool cycle)
	{
		for (int i = 0; i < target.Length; i++)
		{
			if (i < colors.Length) target[i] = colors[i];
			else if (cycle) target[i] = colors[i % colors.Length];
			else break;
		}
	}
}
