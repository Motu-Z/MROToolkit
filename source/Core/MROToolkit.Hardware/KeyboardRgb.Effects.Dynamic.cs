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
	private void EffectRaindropDots(int gen)
	{
		const int MaxDrops = 10;
		double[] alongPos = new double[MaxDrops];
		double[] latPos = new double[MaxDrops];
		double[] hue = new double[MaxDrops];
		double[] speed = new double[MaxDrops];
		int count = 0;
		ComputeDropFrame(out double cx, out double cy, out double extent);
		long clockStart = Stopwatch.GetTimestamp();
		double lastSpawn = 0.0;
		bool spawnedOnce = false;
		FrameLoop(gen, (byte[] buf) =>
		{
			double rate = Math.Clamp(EffectSpeed, 1, 20) / 10.0;
			double angle = (double)WaveAngle * Math.PI / 180.0;
			double dirX = Math.Cos(angle);
			double dirY = Math.Sin(angle);
			double perpX = -dirY;
			double perpY = dirX;
			double interval = 150.0 / rate;
			double now = Stopwatch.GetElapsedTime(clockStart).TotalMilliseconds;
			if (!spawnedOnce)
			{
				spawnedOnce = true;
				lastSpawn = now - interval;
			}
			while (count < MaxDrops && now - lastSpawn > interval)
			{
				lastSpawn += interval;
				alongPos[count] = -extent - Random.Shared.Next(6);
				latPos[count] = (Random.Shared.NextDouble() - 0.5) * 16.0;
				hue[count] = Random.Shared.Next(360);
				speed[count] = (0.08 + Random.Shared.Next(100) / 400.0) * rate * 0.55;
				count++;
			}
			double edgeAlong = extent - 0.6;
			for (int d = 0; d < count; d++)
			{
				double splash = alongPos[d] > edgeAlong ? Math.Min(1.0, (alongPos[d] - edgeAlong) / 0.8) : 0.0;
				for (int i = 0; i < Keymap.Length; i++)
				{
					KeyEntry key = Keymap[i];
					double vx = GetKeyX(key) - cx;
					double vy = GetKeyY(key) - cy;
					double along = vx * dirX + vy * dirY;
					double across = vx * perpX + vy * perpY;
					double ddx = Math.Abs(across - latPos[d]);
					double level = 0.0;
					if (ddx < 0.7)
					{
						double ahead = alongPos[d] - along;
						double ady = Math.Abs(ahead);
						if (ady < 0.6) level = (1.0 - ddx / 0.7) * (1.0 - ady / 0.6);
						if (ahead > 0.0 && ahead < 2.5)
						{
							level = Math.Max(level, (1.0 - ddx / 0.7) * (1.0 - ahead / 2.5) * 0.35);
						}
					}
					if (splash > 0.0 && ddx < 2.0)
					{
						double nearEdge = Math.Abs(along - edgeAlong);
						if (nearEdge < 1.2)
						{
							level = Math.Max(level, (1.0 - ddx / 2.0) * 0.6 * splash * (1.0 - nearEdge / 1.2));
						}
					}
					if (level <= 0.02) continue;
					HsvToRgb(hue[d], out byte r, out byte g, out byte b);
					EffectMixColor(buf, key.Offset,
						buf[key.Offset] + r * level,
						buf[key.Offset + 1] + g * level,
						buf[key.Offset + 2] + b * level);
				}
			}
		}, step =>
		{
			double frames = EffectFrames(10.0, step);
			int alive = 0;
			for (int d = 0; d < count; d++)
			{
				alongPos[d] += speed[d] * frames;
				if (alongPos[d] >= extent + 3.0) continue;
				if (alive != d)
				{
					alongPos[alive] = alongPos[d];
					latPos[alive] = latPos[d];
					hue[alive] = hue[d];
					speed[alive] = speed[d];
				}
				alive++;
			}
			count = alive;
		});
	}

	private void EffectBlinkStarfield(int gen)
	{
		int count = Keymap.Length;
		double[] phase = new double[count];
		double[] hue = new double[count];
		double[] level = new double[count];
		for (int i = 0; i < count; i++)
		{
			phase[i] = Random.Shared.Next(1000) / 40.0;
			hue[i] = Random.Shared.Next(360);
		}
		FrameLoop(gen, (byte[] buf) =>
		{
			for (int i = 0; i < count; i++)
			{
				HsvToRgb(hue[i], out byte r, out byte g, out byte b);
				EffectMixColor(buf, Keymap[i].Offset, r * level[i], g * level[i], b * level[i]);
			}
		}, step =>
		{
			double frames = EffectFrames(15.0, step);
			double advance = 0.04 * (Math.Clamp(EffectSpeed, 1, 20) / 10.0) * frames;
			double pFlash = 1.0 - Math.Pow(1.0 - 1.0 / 200.0, frames);
			double pHue = 1.0 - Math.Pow(1.0 - 1.0 / 400.0, frames);
			double smooth = 1.0 - Math.Pow(0.75, frames);
			for (int i = 0; i < count; i++)
			{
				phase[i] += advance;
				double target = 1.0;
				if (Random.Shared.NextDouble() >= pFlash)
				{
					double s = 0.5 * Math.Sin(phase[i]) + 0.5;
					target = s * s;
				}
				if (Random.Shared.NextDouble() < pHue) hue[i] = Random.Shared.Next(360);
				level[i] += (target - level[i]) * smooth;
			}
		});
	}

	private void EffectFlameBlaze(int gen)
	{
		double[] heat = new double[140];
		double[] lives = new double[15];
		double[] ax = new double[15];
		double[] by = new double[15];
		double[] cv = new double[15];
		int active = 0;
		double simMs = 0.0;
		double lastSpawnMs = -1000000.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				int col = (int)(GetKeyX(key) + 0.5);
				int row = key.Row;
				if (col < 0 || col > 19 || row < 0 || row > 6) continue;
				double h = heat[row * 20 + col];
				if (h < 0.3) continue;
				double r;
				double g;
				double b;
				if (h < 0.6)
				{
					double u = (h - 0.3) / 0.3;
					r = (byte)(200 + (int)(55.0 * u));
					g = (byte)(int)(120.0 * u);
					b = 0.0;
				}
				else if (h < 0.9)
				{
					double u = (h - 0.6) / 0.3;
					r = 255.0;
					g = (byte)(120 + (int)(135.0 * u));
					b = (byte)(int)(50.0 * u);
				}
				else
				{
					double u = (h - 0.9) / 0.3;
					r = 255.0;
					g = 255.0;
					b = (byte)(50 + (int)(150.0 * u));
				}
				EffectMixColor(buf, key.Offset, r, g, b);
			}
			for (int i = 0; i < 15; i++)
			{
				if (lives[i] <= 0.0) continue;
				foreach (KeyEntry key in Keymap)
				{
					double dx = GetKeyX(key) - ax[i];
					double dy = key.Row - by[i];
					double d = Math.Sqrt(dx * dx + dy * dy);
					if (d >= 0.8) continue;
					double bright = (1.0 - d / 0.8) * lives[i];
					EffectMixColor(buf, key.Offset,
						buf[key.Offset] + 255.0 * bright,
						buf[key.Offset + 1] + 200.0 * bright,
						buf[key.Offset + 2] + 50.0 * bright);
				}
			}
		}, step =>
		{
			double rate = Math.Clamp(EffectSpeed, 1, 20) / 10.0;
			double ms = Math.Clamp(15.0 / rate, 5.0, 80.0);
			double frames = EffectFrames(15.0, step);
			int sub = Math.Max(1, (int)Math.Round(frames));
			int interval = (int)(80.0 / rate);
			for (int n = 0; n < sub; n++)
			{
				simMs += ms;
				for (int c = 0; c < 20; c++)
				{
					double v = heat[120 + c] + (Random.Shared.Next(100) / 40.0) * rate;
					heat[120 + c] = Math.Min(v, 1.5);
				}
				for (int r = 5; r >= 0; r--)
				{
					for (int c = 0; c < 20; c++)
					{
						double left = c > 0 ? heat[(r + 1) * 20 + c - 1] * 0.15 : 0.0;
						double right = c < 19 ? heat[(r + 1) * 20 + c + 1] * 0.15 : 0.0;
						double v = 0.4 * heat[r * 20 + c]
							+ 0.35 * heat[(r + 1) * 20 + c]
							+ left + right - 0.12;
						if (v < 0.0) v = 0.0;
						else if (v > 1.2) v = 1.2;
						heat[r * 20 + c] = v;
					}
				}
				if (active <= 14 && simMs - lastSpawnMs > interval)
				{
					for (int i = 0; i < 15; i++)
					{
						if (lives[i] > 0.0) continue;
						ax[i] = Random.Shared.Next(18) + 1;
						by[i] = 6.0;
						cv[i] = (Random.Shared.Next(100) - 50) / 200.0;
						lives[i] = 1.0;
						active++;
						lastSpawnMs = simMs;
						break;
					}
				}
				for (int i = 0; i < 15; i++)
				{
					if (lives[i] <= 0.0) continue;
					by[i] -= 0.15 * rate;
					ax[i] += cv[i];
					lives[i] -= 0.015 * rate;
					if (lives[i] <= 0.0) active--;
				}
				for (int c = 0; c < 20; c++)
				{
					heat[120 + c] *= 0.65;
				}
			}
		});
	}

	private void EffectRaindropIce(int gen)
	{
		int count = Keymap.Length;
		double[] phase = new double[count];
		for (int i = 0; i < count; i++)
		{
			phase[i] = Random.Shared.Next(100) / 50.0;
		}
		double t = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			for (int i = 0; i < count; i++)
			{
				KeyEntry key = Keymap[i];
				double x = GetKeyX(key);
				double row = key.Row;
				double v = 0.35
					+ 0.25 * Math.Sin(0.35 * x + 0.8 * t)
					+ 0.2 * Math.Sin(0.6 * row - 0.5 * t + 1.0)
					+ 0.2 * Math.Sin(0.25 * (x + row) + 0.3 * t);
				if (v < 0.1) v = 0.1;
				else if (v > 1.0) v = 1.0;
				double m = 0.5 * Math.Sin(phase[i]) + 0.5;
				double s = v + 0.2 * m * m;
				double r;
				double g;
				double b;
				if (s <= 1.0)
				{
					r = (byte)(int)((byte)(int)(80.0 * s + 100.0 * s * s) * s);
					g = (byte)(int)((byte)(int)(160.0 * s + 60.0 * s * s) * s);
					b = (byte)(int)(255.0 * s);
				}
				else
				{
					r = 180.0;
					g = 220.0;
					b = 255.0;
				}
				EffectMixColor(buf, key.Offset, r, g, b);
			}
		}, step =>
		{
			double rate = Math.Clamp(EffectSpeed, 1, 20) / 10.0;
			double frames = EffectFrames(10.0, step);
			t += 0.04 * rate * frames;
			double dp = 0.02 * rate * frames;
			for (int i = 0; i < count; i++)
			{
				phase[i] += dp;
			}
		});
	}

	/// <summary>随机单点：整块键盘上同一时刻只亮一个随机键，短促渐灭后换下一个。</summary>
	private void EffectRandomDot(int gen)
	{
		var life = new double[Keymap.Length];
		var colors = new Color[Keymap.Length];
		int current = -1;
		_reactiveTick = 0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double progress = ReactiveProgress();
			if (current < 0 || life[current] <= 0.05)
			{
				if (current >= 0) life[current] = 0.0;
				current = Random.Shared.Next(Keymap.Length);
				colors[current] = HueToColor(Random.Shared.NextDouble() * 360.0);
				life[current] = 1.0;
			}
			double decay = (0.03 + (WaveSpeed - 4) * 0.004) * progress;
			for (int i = 0; i < Keymap.Length; i++)
			{
				if (life[i] <= 0.01) continue;
				SetKey(buf, Keymap[i].Offset, colors[i], life[i]);
				life[i] = Math.Max(0.0, life[i] - decay);
			}
		}, _ => { });
	}

	private void EffectSparkle(int gen)
	{
		double[] age = new double[Keymap.Length];
		double[] duration = new double[Keymap.Length];
		byte[] rr = new byte[Keymap.Length];
		byte[] gg = new byte[Keymap.Length];
		byte[] bb = new byte[Keymap.Length];
		FrameLoop(gen, (byte[] buf) =>
		{
			int target = Math.Clamp(SparkleDensity, 0, 20);
			int speed = SparkleSpeed;
			double lifeDuration = 70.0 - speed * 5.0;
			if (lifeDuration < 18.0) lifeDuration = 18.0;
			int aliveCount = 0;
			for (int i = 0; i < Keymap.Length; i++)
			{
				if (age[i] > 0.0) aliveCount++;
			}
			for (int n = 0; n < target - aliveCount; n++)
			{
				int idx = -1;
				for (int attempt = 0; attempt < 20; attempt++)
				{
					int c = Random.Shared.Next(Keymap.Length);
					if (age[c] == 0.0)
					{
						idx = c;
						break;
					}
				}
				if (idx < 0) break;
				age[idx] = 1.0;
				duration[idx] = lifeDuration + Random.Shared.Next(12);
				HsvToRgb(Random.Shared.Next(360), out rr[idx], out gg[idx], out bb[idx]);
			}
			for (int i = 0; i < Keymap.Length; i++)
			{
				if (age[i] <= 0.0) continue;
				double progress = age[i] / duration[i];
				double envelope = Math.Sin(Math.PI * progress);
				envelope *= envelope;
				SetKeyLinear(buf, Keymap[i].Offset,
					SrgbToLinear(rr[i]) * envelope,
					SrgbToLinear(gg[i]) * envelope,
					SrgbToLinear(bb[i]) * envelope);
			}
		}, step =>
		{
			for (int i = 0; i < Keymap.Length; i++)
			{
				if (age[i] <= 0.0) continue;
				age[i] += step;
				if (age[i] >= duration[i]) age[i] = 0.0;
			}
		});
	}

	private void EffectLightning(int gen)
	{
		double[] headPos = new double[4];
		double[] boltX = new double[4];
		double[] bendSeed = new double[4];
		double[] countdown = new double[4];
		for (int i = 0; i < 4; i++)
		{
			headPos[i] = 100.0;
			boltX[i] = 10.0;
			bendSeed[i] = Random.Shared.Next(628) / 100.0;
			countdown[i] = 10 + Random.Shared.Next(30);
		}
		double[] bright = new double[Keymap.Length];
		double[] previous = new double[Keymap.Length];
		double curStep = 1.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double speed = 0.05 + (double)LightningSpeed * 0.08;
			double bandWidth = 0.4 + (double)LightningSmooth * 0.15;
			double tailLen = bandWidth * 2.5;
			double finishPos = 6.0 + tailLen + 0.5;
			double xSigma = 0.18 + (double)LightningWidth * 0.10;
			int concurrent = Math.Clamp(LightningConcurrent, 1, 4);
			Array.Clear(bright);
			for (int s = 0; s < concurrent; s++)
			{
				if (headPos[s] > finishPos)
				{
					countdown[s] -= curStep;
					if (countdown[s] <= 0.0)
					{
						headPos[s] = -2.0;
						boltX[s] = (double)Random.Shared.Next(1900) / 100.0;
						bendSeed[s] = (double)Random.Shared.Next(628) / 100.0;
						countdown[s] = 20 + Random.Shared.Next(40);
					}
				}
				if (headPos[s] > finishPos) continue;
				for (int i = 0; i < Keymap.Length; i++)
				{
					double y = GetKeyY(Keymap[i]);
					double dv = headPos[s] - y;
					double centerX = boltX[s] + Math.Sin(y * 2.35 + bendSeed[s]) * 0.32;
					double dh = GetKeyX(Keymap[i]) - centerX;
					double front = dv < 0.0 ? SmoothUnit((dv + 0.85) / 0.85) : 1.0;
					double tail = dv > 0.0 ? Math.Exp(-dv / (tailLen * 0.52)) : 1.0;
					double h = dh / xSigma;
					double horizontal = Math.Exp(-0.5 * h * h);
					if (horizontal < 0.02) continue;
					double b = front * tail * horizontal;
					if (b > bright[i]) bright[i] = b;
				}
				headPos[s] += speed * curStep;
			}
			double smooth = LightningSmooth;
			double attack = 0.62 / (1.0 + smooth * 0.065);
			double release = 0.24 / (1.0 + smooth * 0.055);
			for (int i = 0; i < Keymap.Length; i++)
			{
				double target = bright[i] < 0.002 ? 0.0 : bright[i];
				double coefficient = target > previous[i] ? attack : release;
				double alpha = 1.0 - Math.Pow(1.0 - coefficient, curStep);
				previous[i] += (target - previous[i]) * alpha;
				double glow = previous[i];
				EffectMixColor(buf, Keymap[i].Offset, (0.0012 + glow * 0.90) * 255.0, (0.0012 + glow * 0.90) * 255.0, (0.0044 + glow) * 255.0);
			}
		}, step =>
		{
			curStep = step;
		});
	}

	private void EffectFlame(int gen)
	{
		double[] heat = new double[Keymap.Length];
		for (int i = 0; i < Keymap.Length; i++)
		{
			heat[i] = 100.0 + (double)Random.Shared.Next(60);
		}
		double flameAcc = 0.0;
		double flameStep = 1.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double num = 1.0 / (1.0 + (double)FlameSmooth * 0.6);
			double num2 = 40.0 + (double)FlameSpeed * 18.0;
			int num3 = Math.Max(1, 11 - FlameSpeed);
			flameAcc += flameStep;
			while (flameAcc >= num3)
			{
				flameAcc -= num3;
				for (int j = 0; j < Keymap.Length; j++)
				{
					double num4 = (double)Keymap[j].Row / 6.0;
					double num5 = 40.0 * num4;
					double num6 = 90.0 + num5 + ((double)Random.Shared.Next((int)num2) - num2 / 2.0);
					heat[j] = Math.Clamp(heat[j] * (1.0 - num) + num6 * num, 0.0, 255.0);
				}
			}
			for (int k = 0; k < Keymap.Length; k++)
			{
				int num7 = (int)heat[k];
				byte r;
				byte g;
				byte b;
				if (num7 < 85)
				{
					r = (byte)(num7 * 3);
					g = 0;
					b = 0;
				}
				else if (num7 < 170)
				{
					r = byte.MaxValue;
					g = (byte)((num7 - 85) * 3);
					b = 0;
				}
				else
				{
					r = byte.MaxValue;
					g = byte.MaxValue;
					b = (byte)((num7 - 170) * 3);
				}
				EffectMixColor(buf, Keymap[k].Offset, r, g, b);
			}
		}, scale =>
		{
			flameStep = scale;
		});
	}

	private void ComputeDropFrame(out double cx, out double cy, out double extent)
	{
		double minX = double.MaxValue, maxX = double.MinValue;
		double minY = double.MaxValue, maxY = double.MinValue;
		foreach (KeyEntry key in Keymap)
		{
			double x = GetKeyX(key), y = GetKeyY(key);
			if (x < minX) minX = x;
			if (x > maxX) maxX = x;
			if (y < minY) minY = y;
			if (y > maxY) maxY = y;
		}
		cx = (minX + maxX) / 2.0;
		cy = (minY + maxY) / 2.0;
		extent = Math.Sqrt((maxX - minX) * (maxX - minX) + (maxY - minY) * (maxY - minY)) / 2.0 + 0.8;
	}

	private void EffectRain(int gen)
	{
		const int MaxDrops = 20;
		double[] dropS = new double[MaxDrops];
		double[] dropLat = new double[MaxDrops];
		int[] dropColorIdx = new int[MaxDrops];
		ComputeDropFrame(out double cx, out double cy, out double extent);
		for (int i = 0; i < MaxDrops; i++)
		{
			dropS[i] = -extent + Random.Shared.NextDouble() * extent * 2.0;
			dropLat[i] = (Random.Shared.NextDouble() - 0.5) * 14.0;
			dropColorIdx[i] = Random.Shared.Next(Math.Max(1, RainColorCount));
		}
		double[] previousR = new double[Keymap.Length];
		double[] previousG = new double[Keymap.Length];
		double[] previousB = new double[Keymap.Length];
		double[] targetR = new double[Keymap.Length];
		double[] targetG = new double[Keymap.Length];
		double[] targetB = new double[Keymap.Length];
		double curStep = 1.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double speed = 0.03 + (double)RainSpeed * 0.02;
			int colorCount = Math.Clamp(RainColorCount, 1, 5);
			int activeDrops = Math.Max(1, Math.Clamp(RainDensity, 1, 5));
			double angle = (double)WaveAngle * Math.PI / 180.0;
			double dirX = Math.Cos(angle);
			double dirY = Math.Sin(angle);
			double perpX = -dirY;
			double perpY = dirX;
			Array.Clear(targetR);
			Array.Clear(targetG);
			Array.Clear(targetB);
			for (int d = 0; d < activeDrops; d++)
			{
				Color col = RainColors[dropColorIdx[d] % colorCount];
				double cr = SrgbToLinear(col.R);
				double cg = SrgbToLinear(col.G);
				double cb = SrgbToLinear(col.B);
				for (int i = 0; i < Keymap.Length; i++)
				{
					double vx = GetKeyX(Keymap[i]) - cx;
					double vy = GetKeyY(Keymap[i]) - cy;
					double along = vx * dirX + vy * dirY;
					double across = vx * perpX + vy * perpY;
					double dy = dropS[d] - along;
					double dx = (across - dropLat[d]) / 0.32;
					double horizontal = Math.Exp(-0.5 * dx * dx);
					double head = Math.Exp(-0.5 * (dy / 0.30) * (dy / 0.30));
					double tail = dy > 0.0 ? 0.34 * Math.Exp(-dy / 0.85) : 0.0;
					double intensity = horizontal * (head + tail);
					targetR[i] += cr * intensity;
					targetG[i] += cg * intensity;
					targetB[i] += cb * intensity;
				}
				dropS[d] += speed * curStep;
				if (dropS[d] > extent + 1.0)
				{
					dropS[d] = -extent - Random.Shared.NextDouble() * 2.0;
					dropLat[d] = (Random.Shared.NextDouble() - 0.5) * 14.0;
					dropColorIdx[d] = Random.Shared.Next(colorCount);
				}
			}
			for (int i = 0; i < Keymap.Length; i++)
			{
				double targetLevel = targetR[i] + targetG[i] + targetB[i];
				double previousLevel = previousR[i] + previousG[i] + previousB[i];
				double coefficient = targetLevel > previousLevel ? 0.30 : 0.14;
				double alpha = 1.0 - Math.Pow(1.0 - coefficient, curStep);
				previousR[i] += (targetR[i] - previousR[i]) * alpha;
				previousG[i] += (targetG[i] - previousG[i]) * alpha;
				previousB[i] += (targetB[i] - previousB[i]) * alpha;
				SetKeyLinear(buf, Keymap[i].Offset, previousR[i], previousG[i], previousB[i]);
			}
		}, step =>
		{
			curStep = step;
		});
	}

	private void EffectMatrix(int gen)
	{
		double[] angle = new double[5];
		double[] pos = new double[5];
		double[] spd = new double[5];
		int[] streakColor = new int[5];
		for (int i = 0; i < 5; i++)
		{
			angle[i] = (double)Random.Shared.Next(360) * Math.PI / 180.0;
			pos[i] = -30.0;
			spd[i] = 0.2 + (double)Random.Shared.Next(100) / 100.0;
			streakColor[i] = Random.Shared.Next(Math.Max(1, MatrixColorCount));
		}
		double[] colPos = new double[24];
		double[] colSpeed = new double[24];
		int[] colColor = new int[24];
		for (int j = 0; j < 24; j++)
		{
			colPos[j] = -Random.Shared.Next(8);
			colSpeed[j] = 0.05 + (double)Random.Shared.Next(100) / 300.0;
			colColor[j] = Random.Shared.Next(Math.Max(1, MatrixColorCount));
		}
		double[] laserAngle = new double[3];
		double[] laserPos = new double[3];
		double[] laserSpd = new double[3];
		int[] laserColor = new int[3];
		for (int k = 0; k < 3; k++)
		{
			laserAngle[k] = (double)Random.Shared.Next(4) * (Math.PI / 2.0);
			laserPos[k] = -30.0 - (double)k * 8.0;
			laserSpd[k] = 0.6 + (double)Random.Shared.Next(100) / 100.0;
			laserColor[k] = Random.Shared.Next(Math.Max(1, MatrixColorCount));
		}
		double[] rippleX = new double[3];
		double[] rippleY = new double[3];
		double[] rippleR = new double[3];
		int[] rippleColor = new int[3];
		for (int l = 0; l < 3; l++)
		{
			rippleX[l] = Random.Shared.Next(20);
			rippleY[l] = Random.Shared.Next(7);
			rippleR[l] = (double)l * 8.0;
			rippleColor[l] = Random.Shared.Next(Math.Max(1, MatrixColorCount));
		}
		int activeStreaks = Math.Clamp(MatrixDensity, 1, 5);
		double rerollCounter = 0.0;
		double matrixStep = 1.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			int num = Math.Clamp(MatrixColorCount, 1, 3);
			int num2 = Math.Clamp(MatrixStyle, 0, 3);
			double num3 = (0.3 + (double)MatrixSpeed * 0.15) * matrixStep;
			switch (num2)
			{
			case 0:
			{
				rerollCounter += matrixStep;
				if (rerollCounter >= 60.0)
				{
					activeStreaks = ComputeProbCount(Math.Clamp(MatrixDensity, 1, 5), 1, 5);
					rerollCounter -= 60.0;
				}
				for (int num23 = 0; num23 < Keymap.Length; num23++)
				{
					double keyX3 = GetKeyX(Keymap[num23]);
					double num24 = Keymap[num23].Row;
					double num25 = 0.0;
					int num26 = 0;
					for (int num27 = 0; num27 < activeStreaks; num27++)
					{
						double num28 = Math.Cos(angle[num27]);
						double num29 = Math.Sin(angle[num27]);
						double num30 = Math.Abs(keyX3 * num28 + num24 * num29 - pos[num27]);
						if (num30 < 1.5)
						{
							double num31 = 1.0 - num30 / 1.5;
							if (num31 > num25)
							{
								num25 = num31;
								num26 = streakColor[num27] % num;
							}
						}
					}
					if (num25 > 1.0)
					{
						num25 = 1.0;
					}
					Color color3 = MatrixColors[num26];
					SetKey(buf, Keymap[num23].Offset, (byte)((double)(int)color3.R * num25), (byte)((double)(int)color3.G * num25), (byte)((double)(int)color3.B * num25));
				}
				for (int num32 = 0; num32 < activeStreaks; num32++)
				{
					pos[num32] += spd[num32] * num3;
					if (pos[num32] > 30.0)
					{
						pos[num32] = -30.0;
						angle[num32] = (double)Random.Shared.Next(360) * Math.PI / 180.0;
						spd[num32] = 0.2 + (double)Random.Shared.Next(100) / 100.0;
						streakColor[num32] = Random.Shared.Next(num);
					}
				}
				break;
			}
			case 1:
			{
				for (int num33 = 0; num33 < Keymap.Length; num33++)
				{
					int num34 = Math.Clamp((int)(GetKeyX(Keymap[num33]) + 0.5), 0, 23);
					double num35 = colPos[num34] - (double)Keymap[num33].Row;
					double num36 = 0.0;
					if (num35 >= -0.3 && num35 < 4.0)
					{
						num36 = ((num35 < 0.0) ? 1.0 : (1.0 - num35 / 4.0));
					}
					if (num36 < 0.0)
					{
						num36 = 0.0;
					}
					Color color4 = MatrixColors[colColor[num34] % num];
					SetKey(buf, Keymap[num33].Offset, (byte)((double)(int)color4.R * num36), (byte)((double)(int)color4.G * num36), (byte)((double)(int)color4.B * num36));
				}
				for (int num37 = 0; num37 < 24; num37++)
				{
					colPos[num37] += colSpeed[num37] * num3;
					if (colPos[num37] > 10.0)
					{
						colPos[num37] = -Random.Shared.Next(6);
						colSpeed[num37] = 0.05 + (double)Random.Shared.Next(100) / 300.0;
						colColor[num37] = Random.Shared.Next(num);
					}
				}
				break;
			}
			case 2:
			{
				int num12 = ((Math.Clamp(MatrixDensity, 1, 5) >= 4) ? 3 : 2);
				for (int num13 = 0; num13 < Keymap.Length; num13++)
				{
					double keyX2 = GetKeyX(Keymap[num13]);
					double num14 = Keymap[num13].Row;
					double num15 = 0.0;
					int num16 = 0;
					for (int num17 = 0; num17 < num12; num17++)
					{
						double num18 = Math.Cos(laserAngle[num17]);
						double num19 = Math.Sin(laserAngle[num17]);
						double num20 = Math.Abs(keyX2 * num18 + num14 * num19 - laserPos[num17]);
						if (num20 < 0.6)
						{
							double num21 = 1.0 - num20 / 0.6;
							if (num21 > num15)
							{
								num15 = num21;
								num16 = laserColor[num17] % num;
							}
						}
					}
					if (num15 > 1.0)
					{
						num15 = 1.0;
					}
					Color color2 = MatrixColors[num16];
					SetKey(buf, Keymap[num13].Offset, (byte)((double)(int)color2.R * num15), (byte)((double)(int)color2.G * num15), (byte)((double)(int)color2.B * num15));
				}
				for (int num22 = 0; num22 < num12; num22++)
				{
					laserPos[num22] += laserSpd[num22] * num3 * 1.5;
					if (laserPos[num22] > 30.0)
					{
						laserPos[num22] = -30.0 - (double)Random.Shared.Next(20);
						laserAngle[num22] = (double)Random.Shared.Next(4) * (Math.PI / 2.0);
						laserSpd[num22] = 0.6 + (double)Random.Shared.Next(100) / 100.0;
						laserColor[num22] = Random.Shared.Next(num);
					}
				}
				break;
			}
			default:
			{
				for (int m = 0; m < Keymap.Length; m++)
				{
					double keyX = GetKeyX(Keymap[m]);
					double num4 = Keymap[m].Row;
					double num5 = 0.0;
					int num6 = 0;
					for (int n = 0; n < 3; n++)
					{
						double num7 = keyX - rippleX[n];
						double num8 = num4 - rippleY[n];
						double num9 = Math.Abs(Math.Sqrt(num7 * num7 + num8 * num8) - rippleR[n]);
						if (num9 < 1.2)
						{
							double num10 = 1.0 - num9 / 1.2;
							if (num10 > num5)
							{
								num5 = num10;
								num6 = rippleColor[n] % num;
							}
						}
					}
					if (num5 > 1.0)
					{
						num5 = 1.0;
					}
					Color color = MatrixColors[num6];
					SetKey(buf, Keymap[m].Offset, (byte)((double)(int)color.R * num5), (byte)((double)(int)color.G * num5), (byte)((double)(int)color.B * num5));
				}
				for (int num11 = 0; num11 < 3; num11++)
				{
					rippleR[num11] += num3 * 0.25;
					if (rippleR[num11] > 24.0)
					{
						rippleX[num11] = Random.Shared.Next(20);
						rippleY[num11] = Random.Shared.Next(7);
						rippleR[num11] = 0.0;
						rippleColor[num11] = Random.Shared.Next(num);
					}
				}
				break;
			}
			}
		}, scale =>
		{
			matrixStep = scale;
		});
	}

	private static int ComputeProbCount(int target, int minCount, int maxCount)
	{
		if (target >= maxCount)
		{
			return maxCount;
		}
		int num = Random.Shared.Next(100);
		if (num < 25)
		{
			return Math.Max(minCount, target - 1);
		}
		if (num < 75)
		{
			return target;
		}
		return Math.Min(maxCount, target + 1);
	}
}
