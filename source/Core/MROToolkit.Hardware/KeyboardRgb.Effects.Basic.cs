using MROToolkit.Contracts;
using MROToolkit.Hardware.KeyboardWelcome;
using MROToolkit.Helpers;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MROToolkit.Hardware;

public partial class KeyboardRgb
{
	private void EffectStrobeSync(int gen)
	{
		double frame = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			int n = Math.Max(1, (int)(12.0 / (Math.Clamp(EffectSpeed, 1, 20) / 10.0)));
			long f = (long)Math.Floor(frame);
			double hue = 45.0 * (f / n) % 360.0;
			double level = f % 5 <= 2 ? 0.3 * Math.Sin(f * 0.8) + 0.7 : 0.06;
			HsvToRgb(hue, out byte r, out byte g, out byte b);
			foreach (KeyEntry key in Keymap)
			{
				EffectMixColor(buf, key.Offset, r * level, g * level, b * level);
			}
		}, step =>
		{
			frame += EffectFrames(35.0, step);
		});
	}

	private void EffectStaticLively(int gen)
	{
		double t = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double v = 0.08 * Math.Sin(0.7 * t + 2.0) + 0.12 * Math.Sin(t) + 0.25 * Math.Sin(2.3 * t + 1.0) + 0.55;
			double r;
			double g;
			double b;
			if (v < 0.15)
			{
				r = 38.0;
				g = 4.0;
				b = 12.0;
			}
			else if (v > 1.0)
			{
				r = 255.0;
				g = 45.0;
				b = 120.0;
			}
			else
			{
				r = 255.0 * v;
				g = 15.0 * v * v + 30.0 * v;
				b = 40.0 * v * v + 80.0 * v;
			}
			foreach (KeyEntry key in Keymap)
			{
				EffectMixColor(buf, key.Offset, r, g, b);
			}
		}, step =>
		{
			t += EffectPhase(0.035, 10.0, step);
		});
	}

	private void EffectBreathingRainbow(int gen)
	{
		double t = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double v = 0.45 + 0.15 * Math.Sin(0.7 * t + 1.2) + 0.4 * Math.Sin(t);
			double level = Math.Clamp(v, 0.08, 1.0);
			HsvToRgb(6.0 * t, out byte r, out byte g, out byte b);
			foreach (KeyEntry key in Keymap)
			{
				EffectMixColor(buf, key.Offset, r * level, g * level, b * level);
			}
		}, step =>
		{
			t += EffectPhase(0.03, 10.0, step);
		});
	}

	private void EffectStrobeNeon(int gen)
	{
		double t = 0.0;
		byte[,] palette =
		{
			{ 255, 20, 147 },
			{ 0, 255, 255 },
			{ 180, 0, 255 },
			{ 50, 255, 120 },
			{ 255, 100, 0 }
		};
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				double x = GetKeyX(key);
				double q = (key.Row * 0.3 + x / 3.5 + t) % 5.0;
				if (q < 0.0) q += 5.0;
				int idx = (int)q;
				if (idx > 4) idx = 4;
				double frac = q - idx;
				int next = (idx + 1) % 5;
				double cr = palette[idx, 0] * (1.0 - frac) + palette[next, 0] * frac;
				double cg = palette[idx, 1] * (1.0 - frac) + palette[next, 1] * frac;
				double cb = palette[idx, 2] * (1.0 - frac) + palette[next, 2] * frac;
				double sin1 = Math.Sin(0.6 * x + 2.0 * t);
				double sin2 = Math.Sin(1.2 * key.Row - 1.5 * t);
				double level = 0.3 * sin1 + 0.15 * sin2 + 0.7;
				if (level < 0.3) level = 0.3;
				else if (level > 1.0) level = 1.0;
				EffectMixColor(buf, key.Offset,
					(byte)(int)cr * level,
					(byte)(int)cg * level,
					(byte)(int)cb * level);
			}
		}, step =>
		{
			t += EffectPhase(0.018, 10.0, step);
		});
	}

	private void EffectBreath(int gen)
	{
		FrameLoop(gen, (byte[] buf) =>
		{
			double raw = (Math.Sin(BreathState) + 1.0) / 2.0;
			int levels = Math.Max(2, BreathSmooth);
			double level = Math.Floor(raw * levels) / levels;
			byte r = (byte)(BreathColor.R * level);
			byte g = (byte)(BreathColor.G * level);
			byte b = (byte)(BreathColor.B * level);
			foreach (KeyEntry keyEntry in Keymap)
			{
				SetKey(buf, keyEntry.Offset, r, g, b);
			}
		}, step =>
		{
			BreathState += (double)BreathSpeed / 100.0 * step;
		});
	}

	private void EffectStatic(int gen)
	{
		if (_xRank == null)
		{
			List<(double, int)> list = (from t in Keymap.Select((KeyEntry k, int i) => (x: GetKeyX(k), i: i))
				orderby t.x
				select t).ToList();
			_xRank = new int[Keymap.Length];
			for (int num = 0; num < list.Count; num++)
			{
				_xRank[list[num].Item2] = num;
			}
		}
		FrameLoop(gen, (byte[] buf) =>
		{
			int max = ((StaticLayout == 0) ? 6 : 10);
			int num2 = Math.Clamp(StaticZones, 1, max);
			for (int i = 0; i < Keymap.Length; i++)
			{
				int num3 = 0;
				if (num2 > 1)
				{
					if (StaticLayout == 0)
					{
						num3 = HorizontalZoneForRow(Keymap[i].Row, num2);
					}
					else
					{
						num3 = _xRank[i] * num2 / Keymap.Length;
						if (num3 >= num2)
						{
							num3 = num2 - 1;
						}
					}
				}
				Color color = StaticColors[num3];
				SetKey(buf, Keymap[i].Offset, color.R, color.G, color.B);
			}
		}, _ => { }, staticFrame: true);
	}

	private static int HorizontalZoneForRow(int row, int zoneCount)
	{
		return zoneCount switch
		{
			1 => 0, 
			2 => (row > 3) ? 1 : 0, 
			3 => (row > 1) ? ((row <= 4) ? 1 : 2) : 0, 
			4 => (row != 0) ? ((row <= 2) ? 1 : ((row <= 4) ? 2 : 3)) : 0, 
			5 => (row != 0) ? ((row == 1) ? 1 : ((row == 2) ? 2 : ((row <= 4) ? 3 : 4))) : 0, 
			6 => row switch
			{
				4 => 4, 
				3 => 3, 
				2 => 2, 
				1 => 1, 
				0 => 0, 
				_ => 5, 
			}, 
			_ => 0, 
		};
	}
}
