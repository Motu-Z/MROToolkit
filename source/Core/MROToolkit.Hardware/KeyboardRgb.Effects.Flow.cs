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
	private void EffectWaveRainbow(int gen)
	{
		double t = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				double x = GetKeyX(key);
				double hue = 20.0 * Math.Sin(0.5 * x + 0.5 * t) + 14.0 * x + 3.0 * t + 9.0 * key.Row;
				HsvToRgb(hue, out byte r, out byte g, out byte b);
				EffectMixColor(buf, key.Offset, r, g, b);
			}
		}, step =>
		{
			t += EffectPhase(2.0, 10.0, step);
		});
	}

	private void EffectWaveSpectrum(int gen)
	{
		double t = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				double x = GetKeyX(key);
				double hue = 16.0 * x + t + 10.0 * Math.Sin(0.8 * key.Row + 0.3 * t);
				HsvToRgb(hue, out byte r, out byte g, out byte b);
				EffectMixColor(buf, key.Offset, r, g, b);
			}
		}, step =>
		{
			t += EffectPhase(0.4, 20.0, step);
		});
	}

	private void EffectMarqueeComet(int gen)
	{
		double t = 0.0;
		double pos = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double px = t % 24.0;
			double px2 = 24.0 - pos % 24.0;
			foreach (KeyEntry key in Keymap)
			{
				double x = GetKeyX(key);
				double dy = key.Row - 3.0;
				double d1 = Math.Sqrt((x - px) * (x - px) + dy * dy);
				double f1 = d1 < 5.5 ? (1.0 - d1 / 5.5) * (1.0 - d1 / 5.5) : 0.0;
				double d2 = Math.Sqrt((x - px2) * (x - px2) + dy * dy);
				double f2 = d2 < 5.5 ? (1.0 - d2 / 5.5) * (1.0 - d2 / 5.5) : 0.0;
				EffectMixColor(buf, key.Offset,
					100.0 * f1 + 255.0 * f2,
					200.0 * f1 + 120.0 * f2,
					255.0 * f1 + 30.0 * f2);
			}
		}, step =>
		{
			t += EffectPhase(0.22, 10.0, step);
			pos += EffectPhase(0.18, 10.0, step);
		});
	}

	private void EffectMarqueeLaser(int gen)
	{
		double xpos = -2.0;
		int dir = 1;
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				double dx = GetKeyX(key) - xpos;
				double d = Math.Abs(dx);
				double level = 0.0;
				if (d < 0.8)
				{
					double t = 1.0 - d / 0.8;
					level = t * t;
				}
				double directed = dir == 1 ? -dx : dx;
				if (directed > 0.0 && directed < 5.0)
				{
					level = Math.Max(level, (1.0 - directed / 5.0) * 0.3);
				}
				if (level <= 0.0) continue;
				double pr = (byte)(int)((byte)(int)(100.0 * level * level) * level);
				double pg = (byte)(int)((byte)(int)(220.0 * level) * level);
				double pb = (byte)(int)(255.0 * level);
				EffectMixColor(buf, key.Offset, pr, pg, pb);
			}
		}, step =>
		{
			xpos += dir * EffectPhase(0.18, 10.0, step);
			if (xpos > 20.0)
			{
				xpos = 20.0;
				dir = -1;
			}
			else if (xpos < -2.0)
			{
				xpos = -2.0;
				dir = 1;
			}
		});
	}

	private void EffectWaveDual(int gen)
	{
		double t = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				double x = GetKeyX(key);
				double v1 = 0.5 * Math.Sin(0.6 * (x + key.Row) + t) + 0.5;
				double v2 = 0.5 * Math.Sin(0.6 * (x - key.Row) - 1.2 * t + 1.5) + 0.5;
				EffectMixColor(buf, key.Offset,
					153.0 * v2 + 180.0 * v1,
					80.0 * v1 + 140.0 * v2,
					255.0 * v1 + 60.0 * v2);
			}
		}, step =>
		{
			t += EffectPhase(0.06, 10.0, step);
		});
	}

	private void EffectMarqueeSnake(int gen)
	{
		double phase = 0.0;
		double hueShift = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				double x = GetKeyX(key);
				double pos = key.Row * 20.0 + ((key.Row & 1) != 0 ? 19.0 - x : x) - phase;
				if (pos < 0.0) pos += 140.0;
				if (pos >= 140.0) pos -= 140.0;
				if (pos >= 14.0) continue;
				double fall = 1.0 - pos / 14.0;
				fall *= fall;
				if (fall <= 0.0) continue;
				HsvToRgb(pos * 12.0 + hueShift, out byte r, out byte g, out byte b);
				EffectMixColor(buf, key.Offset, r * fall, g * fall, b * fall);
			}
		}, step =>
		{
			phase += EffectPhase(0.35, 10.0, step);
			if (phase > 140.0) phase -= 140.0;
			hueShift = (hueShift + EffectPhase(0.5, 10.0, step)) % 360.0;
		});
	}

	private void EffectRotateAllKeys(int gen)
	{
		double cx = 0.0;
		double cy = 0.0;
		foreach (KeyEntry key in Keymap)
		{
			cx += GetKeyX(key);
			cy += key.Row;
		}
		cx /= Keymap.Length;
		cy /= Keymap.Length;
		double t = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				double dx = GetKeyX(key) - cx;
				double dy = key.Row - cy;
				double dist = Math.Sqrt(dx * dx + dy * dy);
				double angle = Math.Atan2(dy, dx) * 180.0 / Math.PI;
				double deg = (angle + 2.0 * t + 360.0) % 360.0;
				if (deg < 0.0) deg += 360.0;
				double b = Math.Max(0.4, 0.7 + 0.3 * (1.0 - dist / 10.0));
				HsvToRgb(deg, out byte r, out byte g, out byte hb);
				EffectMixColor(buf, key.Offset,
					(byte)(int)(r * b),
					(byte)(int)(g * b),
					(byte)(int)(hb * b));
			}
		}, step =>
		{
			t += EffectPhase(1.5, 10.0, step);
		});
	}

	private void EffectWave(int gen)
	{
		FrameLoop(gen, (byte[] buf) =>
		{
			double angle = (double)WaveAngle * Math.PI / 180.0;
			double dirX = Math.Cos(angle);
			double dirY = Math.Sin(angle);
			foreach (KeyEntry keyEntry in Keymap)
			{
				double proj = GetKeyX(keyEntry) * dirX + GetKeyY(keyEntry) * dirY;
				HsvToRgb(WaveState + proj * 15.0, out byte r, out byte g, out byte b);
				SetKey(buf, keyEntry.Offset, r, g, b);
			}
		}, step =>
		{
			WaveState += WaveSpeed * step;
		});
	}

	/// <summary>整板单色色相旋转（BetterRGB mode 11）。</summary>
	private void EffectFullRainbow(int gen)
	{
		double hue = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				HsvToRgb(hue, out byte r, out byte g, out byte b);
				EffectMixColor(buf, key.Offset, r, g, b);
			}
		}, step =>
		{
			hue = (hue + step / 30.0 * (4.0 + RainbowSpeed * 2.0)) % 360.0;
		});
	}

	private void EffectQuicksand(int gen)
	{
		const int Samples = 4;
		double[] sampleX = { -0.28, 0.28, -0.28, 0.28 };
		double[] sampleY = { -0.22, -0.22, 0.22, 0.22 };
		double seconds = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double speed = 0.22 + QuicksandSpeed * 0.16;
			double wavelength = 1.15 + QuicksandScale * 0.42;
			double flow = seconds * speed;
			for (int i = 0; i < Keymap.Length; i++)
			{
				double sumR = 0.0, sumG = 0.0, sumB = 0.0;
				for (int s = 0; s < Samples; s++)
				{
					double x = GetKeyX(Keymap[i]) + sampleX[s];
					double y = GetKeyY(Keymap[i]) + sampleY[s];
					double warpedY = y - flow
						+ 0.24 * Math.Sin(x * 0.68 + flow * 0.55)
						+ 0.10 * Math.Sin(x * 1.73 - flow * 0.31);
					double band = warpedY / wavelength;
					double phase = band + x * 0.035;
					double curtain = (Math.Sin(band * 2.0 * Math.PI) + 1.0) * 0.5;
					double intensity = 0.08 + 0.92 * SmoothUnit(curtain);
					double grain = 0.90 + 0.10 * Math.Sin(x * 2.41 + y * 3.17 + flow * 1.2);
					SamplePaletteLinear(QuicksandColors, phase, out double r, out double g, out double b);
					sumR += r * intensity * grain;
					sumG += g * intensity * grain;
					sumB += b * intensity * grain;
				}
				SetKeyLinear(buf, Keymap[i].Offset, sumR / Samples, sumG / Samples, sumB / Samples);
			}
		}, step =>
		{
			seconds += step / 30.0;
		});
	}

	/// <summary>按行并行的电流条带（BetterRGB mode 13）。</summary>
	private void EffectCurrent(int gen)
	{
		double[] sampleX = { -0.44, -0.31, -0.19, -0.06, 0.06, 0.19, 0.31, 0.44 };
		var prevR = new double[Keymap.Length];
		var prevG = new double[Keymap.Length];
		var prevB = new double[Keymap.Length];
		double seconds = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double travelSpeed = 0.50 + CurrentSpeed * 0.40;
			double width = CurrentWidth;
			double cycle = 22.0 + width;
			for (int i = 0; i < Keymap.Length; i++)
			{
				int row = EffectVisualRow(Keymap[i]);
				double sumR = 0.0, sumG = 0.0, sumB = 0.0;
				for (int s = 0; s < 8; s++)
				{
					double x = GetKeyX(Keymap[i]) + sampleX[s];
					double travelX = (row & 1) != 0 ? 19.0 - x : x;
					double head = (seconds * travelSpeed + row * 3.35) % cycle - width;
					double behind = head - travelX;
					double intensity = 0.0;
					if (behind > -0.75 && behind < width + 0.75)
					{
						double headCover = behind < 0.0 ? SmoothUnit((behind + 0.75) / 0.75) : 1.0;
						double tailCover = behind > width ? SmoothUnit((width + 0.75 - behind) / 0.75) : 1.0;
						double decay = behind > 0.0 ? behind : 0.0;
						intensity = Math.Exp(-decay / (0.42 * width + 0.45)) * headCover * tailCover;
					}
					double phase = (double)row / 7.0 + travelX * 0.045 + seconds * 0.075;
					SamplePaletteLinear(CurrentColors, phase, out double r, out double g, out double b);
					sumR += r * intensity;
					sumG += g * intensity;
					sumB += b * intensity;
				}
				double targetR = sumR / 8.0;
				double targetG = sumG / 8.0;
				double targetB = sumB / 8.0;
				double targetLevel = targetR + targetG + targetB;
				double previousLevel = prevR[i] + prevG[i] + prevB[i];
				double smoothing = targetLevel > previousLevel ? 0.30 : 0.14;
				prevR[i] += (targetR - prevR[i]) * smoothing;
				prevG[i] += (targetG - prevG[i]) * smoothing;
				prevB[i] += (targetB - prevB[i]) * smoothing;
				SetKeyLinear(buf, Keymap[i].Offset, prevR[i], prevG[i], prevB[i]);
			}
		}, step =>
		{
			seconds += step / 30.0;
		});
	}

	/// <summary>波浪：单色波峰沿 Angle 方向扫过，亮度起伏。</summary>
	private void EffectLocalWave(int gen)
	{
		FrameLoop(gen, (byte[] buf) =>
		{
			double angle = (double)WaveAngle * Math.PI / 180.0;
			double along = Math.Cos(angle);
			double across = Math.Sin(angle);
			Color color = StaticColor;
			foreach (KeyEntry key in Keymap)
			{
				double phase = (GetKeyX(key) * along + (double)key.Row * across) * 0.5 - WaveState;
				double level = 0.3 + 0.7 * (Math.Sin(phase) + 1.0) / 2.0;
				SetKey(buf, key.Offset, color, level);
			}
		}, step =>
		{
			WaveState += WaveSpeed * 0.035 * step;
		});
	}

	/// <summary>跑马：彩色彗尾从 Esc 起按键序（行优先）推进，带外留淡彩虹底色。</summary>
	private void EffectMarquee(int gen)
	{
		int count = Keymap.Length;
		// 色相沿键序绕 3 圈：102 键正好 1080°，走完一轮回到 Esc 时不跳色。
		const double TurnsPerSweep = 1080.0;
		double hueStep = TurnsPerSweep / count;
		FrameLoop(gen, (byte[] buf) =>
		{
			double phase = MarqueeState % count;
			if (phase < 0.0) phase += count;
			for (int i = 0; i < count; i++)
			{
				KeyEntry key = Keymap[i];
				double behind = i - phase;
				if (behind < 0.0) behind += count;
				double level = behind < 3.0 ? 1.0 : 0.14 + 0.9 * Math.Exp(-(behind - 3.0) / 4.5);
				HsvToRgb((i - phase) * hueStep, out byte r, out byte g, out byte b);
				SetKey(buf, key.Offset, Color.FromArgb(r, g, b), Math.Clamp(level, 0.0, 1.0));
			}
		}, step =>
		{
			MarqueeState += (0.6 + (WaveSpeed - 4) * 0.08) * step;
		});
	}

	/// <summary>极光跑马：每行随机起一点，向左右两侧扩散，扩散完本行随机换位。</summary>
	private void EffectMarqueeAurora(int gen)
	{
		const int Rows = 8;
		double[] rowMin = new double[Rows];
		double[] rowMax = new double[Rows];
		for (int r = 0; r < Rows; r++) { rowMin[r] = double.MaxValue; rowMax[r] = double.MinValue; }
		foreach (KeyEntry key in Keymap)
		{
			int r = EffectVisualRow(key);
			if (r < 0 || r >= Rows) continue;
			double x = GetKeyX(key);
			if (x < rowMin[r]) rowMin[r] = x;
			if (x > rowMax[r]) rowMax[r] = x;
		}
		double[] origin = new double[Rows];
		double[] radius = new double[Rows];
		for (int r = 0; r < Rows; r++)
		{
			if (rowMin[r] > rowMax[r]) { rowMin[r] = 0.0; rowMax[r] = 19.0; }
			origin[r] = rowMin[r] + Random.Shared.NextDouble() * (rowMax[r] - rowMin[r]);
			radius[r] = Random.Shared.NextDouble() * 6.0;
		}
		FrameLoop(gen, (byte[] buf) =>
		{
			double travelSpeed = 3.0 + Math.Clamp(EffectSpeed, 1, 20) * 0.9;
			foreach (KeyEntry key in Keymap)
			{
				int r = EffectVisualRow(key);
				if (r < 0 || r >= Rows) continue;
				double x = GetKeyX(key) - origin[r];
				double dist = Math.Abs(x);
				double delta = Math.Abs(dist - radius[r]);
				double level = Math.Exp(-(delta * delta) / 0.72);
				if (radius[r] > dist)
				{
					level += 0.28 * Math.Exp(-(radius[r] - dist) / 1.4);
				}
				if (level < 0.02) continue;
				double hue = 145.0 + Math.Clamp((radius[r] - dist) / 3.5, 0.0, 1.0) * 115.0;
				HsvToRgb(hue, out byte cr, out byte cg, out byte cb);
				EffectMixColor(buf, key.Offset, cr * level, cg * level, cb * level);
			}
		}, step =>
		{
			double travelSpeed = 3.0 + Math.Clamp(EffectSpeed, 1, 20) * 0.9;
			double dt = step / 30.0;
			for (int r = 0; r < Rows; r++)
			{
				radius[r] += travelSpeed * dt;
				double maxDist = Math.Max(origin[r] - rowMin[r], rowMax[r] - origin[r]) + 0.8;
				if (radius[r] >= maxDist)
				{
					origin[r] = rowMin[r] + Random.Shared.NextDouble() * (rowMax[r] - rowMin[r]);
					radius[r] = 0.0;
				}
			}
		});
	}

	private void EffectAurora(int gen)
	{
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				double x = GetKeyX(key);
				double row = (double)key.Row;
				double band = Math.Sin(x * 0.18 + row * 0.35 - AuroraState);
				double drift = Math.Sin(x * 0.07 - row * 0.22 + AuroraState * 0.6);
				HsvToRgb(150.0 + band * 30.0 + drift * 25.0, out byte r, out byte g, out byte b);
				SetKey(buf, key.Offset, Color.FromArgb(r, g, b), 0.35 + 0.45 * (drift * 0.5 + 0.5));
			}
		}, step =>
		{
			AuroraState += (0.025 + (WaveSpeed - 4) * 0.004) * step;
		});
	}

	private void EffectWheel(int gen)
	{
		var (cx, cy) = GetWheelCenter();
		FrameLoop(gen, (byte[] buf) =>
		{
			double dirMul = WheelReverse ? -1.0 : 1.0;
			foreach (KeyEntry keyEntry in Keymap)
			{
				double x = GetKeyX(keyEntry) - cx;
				double y = GetKeyY(keyEntry) - cy;
				double dist = Math.Sqrt(x * x + y * y);
				HsvToRgb(WheelState * dirMul + dist * 22.0, out byte r, out byte g, out byte b);
				SetKey(buf, keyEntry.Offset, r, g, b);
			}
		}, step =>
		{
			WheelState += WheelSpeed * step;
		});
	}

	internal static (double X, double Y) GetWheelCenter()
	{
		double x = 0.0;
		double y = 0.0;
		foreach (KeyEntry key in Keymap)
		{
			x += GetKeyX(key);
			y += GetKeyY(key);
		}
		return (x / Keymap.Length, y / Keymap.Length);
	}
}
