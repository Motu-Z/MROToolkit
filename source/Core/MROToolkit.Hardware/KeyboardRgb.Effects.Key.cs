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
	private void EffectReactiveSpread(int gen)
	{
		int count = Keymap.Length;
		double[] age = new double[count];
		double[] hue = new double[count];
		double[] px = new double[count];
		double[] py = new double[count];
		int[] vk = new int[count];
		for (int i = 0; i < count; i++) vk[i] = VirtualKeyFor(Keymap[i].Name);
		double t = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			for (int i = 0; i < count; i++)
			{
				if (vk[i] <= 0) continue;
				bool down = UseGlobalInput || BuiltInKeyDownProvider == null
					? (GetAsyncKeyState(vk[i]) & 0x8000) != 0
					: BuiltInKeyDownProvider(vk[i]);
				if (!down) continue;
				hue[i] = t;
				age[i] = 1.0;
				px[i] = GetKeyX(Keymap[i]);
				py[i] = Keymap[i].Row;
			}
			for (int i = 0; i < count; i++)
			{
				double a = age[i];
				if (a <= 0.01) continue;
				double x = GetKeyX(Keymap[i]);
				double d = Math.Sqrt((x - px[i]) * (x - px[i]) + (Keymap[i].Row - py[i]) * (Keymap[i].Row - py[i]));
				double delta = Math.Abs(d - (1.0 - a) * 6.0);
				double level;
				if (delta < 1.2 && a > 0.1)
				{
					double j = (1.0 - delta / 1.2) * a;
					if (d < 1.5) j += (1.0 - d / 1.5) * a;
					level = Math.Min(1.0, j);
				}
				else if (d < 1.5)
				{
					level = (1.0 - d / 1.5) * a;
				}
				else
				{
					level = 0.0;
				}
				HsvToRgb(hue[i] + d * 8.0, out byte r, out byte g, out byte b);
				EffectMixColor(buf, Keymap[i].Offset, r * level, g * level, b * level);
			}
		}, step =>
		{
			t = (t + EffectPhase(0.3, 10.0, step)) % 360.0;
			double decay = EffectPhase(0.025, 10.0, step);
			for (int i = 0; i < count; i++)
			{
				if (age[i] <= 0.01) continue;
				age[i] = Math.Max(age[i] - decay, 0.0);
			}
		});
	}

	private void EffectReactiveTypeWarm(int gen)
	{
		int count = Keymap.Length;
		double[] life = new double[count];
		int[] vk = new int[count];
		for (int i = 0; i < count; i++)
		{
			vk[i] = VirtualKeyFor(Keymap[i].Name);
		}
		FrameLoop(gen, (byte[] buf) =>
		{
			for (int i = 0; i < count; i++)
			{
				if (vk[i] <= 0) continue;
				bool down = UseGlobalInput || BuiltInKeyDownProvider == null
					? (GetAsyncKeyState(vk[i]) & 0x8000) != 0
					: BuiltInKeyDownProvider(vk[i]);
				if (down) life[i] = 1.0;
			}
			for (int i = 0; i < count; i++)
			{
				double l = life[i];
				if (l > 0.01)
				{
					byte r = (byte)(int)(255.0 * l);
					byte g = (byte)(int)((byte)(int)(220.0 * l + 30.0) * l);
					byte b = (byte)(int)((byte)(int)(100.0 * l * l) * l);
					EffectMixColor(buf, Keymap[i].Offset, r, g, b);
				}
				else if (EffectRandom)
				{
					SetKey(buf, Keymap[i].Offset, 3, 5, 18);
				}
				else
				{
					double br = EffectColor.R / 255.0;
					double bg = EffectColor.G / 255.0;
					double bb = EffectColor.B / 255.0;
					byte r = (byte)(int)(br * 34.0);
					byte g = (byte)(int)(bg * 34.0);
					byte b = (byte)(int)(bb * 34.0);
					SetKey(buf, Keymap[i].Offset, r, g, b);
				}
			}
		}, step =>
		{
			double rate = Math.Clamp(EffectSpeed, 1, 20) / 10.0;
			double decay = 0.018 * rate * EffectFrames(10.0, step);
			for (int i = 0; i < count; i++)
			{
				if (life[i] <= 0.0) continue;
				life[i] = Math.Max(0.0, life[i] - decay);
			}
		});
	}

	private void EffectRipplePulse(int gen)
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
		double[] radii = { 0.0, 4.0, 8.0 };
		double t = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				double dx = GetKeyX(key) - cx;
				double dy = key.Row - cy;
				double dist = Math.Sqrt(dx * dx + dy * dy);
				for (int k = 0; k < 3; k++)
				{
					double delta = Math.Abs(dist - radii[k]);
					if (delta >= 1.5) continue;
					double b = 1.0 - delta / 1.5;
					b = b * b * 0.8;
					HsvToRgb(5.0 * t + 120.0 * k, out byte hr, out byte hg, out byte hb);
					EffectMixColor(buf, key.Offset,
						buf[key.Offset] + hr * b,
						buf[key.Offset + 1] + hg * b,
						buf[key.Offset + 2] + hb * b);
				}
				if (dist < 2.5)
				{
					double b = (1.0 - dist / 2.5) * 0.25;
					EffectMixColor(buf, key.Offset,
						buf[key.Offset] + 255.0 * b,
						buf[key.Offset + 1] + 200.0 * b,
						buf[key.Offset + 2] + 100.0 * b);
				}
			}
		}, step =>
		{
			double inc = EffectPhase(0.12, 10.0, step);
			for (int k = 0; k < 3; k++)
			{
				radii[k] += inc;
				if (radii[k] > 10.0) radii[k] -= 12.0;
			}
			t += EffectPhase(0.3, 10.0, step);
		});
	}

	private sealed class TouchRippleEvent
	{
		internal bool Active;
		internal double X;
		internal double Y;
		internal byte R;
		internal byte G;
		internal byte B;
		internal double Elapsed;
	}

	/// <summary>按键触发环带扩散并随寿命淡出（BetterRGB mode 10）。</summary>
	private void EffectTouchRipple(int gen)
	{
		const int MaxEvents = 20;
		var events = new TouchRippleEvent[MaxEvents];
		for (int i = 0; i < MaxEvents; i++) events[i] = new TouchRippleEvent();
		var vk = new int[Keymap.Length];
		for (int i = 0; i < Keymap.Length; i++) vk[i] = VirtualKeyFor(Keymap[i].Name);
		var wasDown = new bool[Keymap.Length];
		int nextSlot = 0;
		double speed = 2.0 + TouchRippleSpeed * 1.4;
		double width = 0.35 + TouchRippleWidth * 0.25;
		double lifetime = Math.Max(0.2, (2300.0 - TouchRippleSpeed * 120.0) / 1000.0);
		FrameLoop(gen, (byte[] buf) =>
		{
			for (int i = 0; i < Keymap.Length; i++)
			{
				if (vk[i] <= 0) continue;
				bool down = UseGlobalInput || BuiltInKeyDownProvider == null
					? (GetAsyncKeyState(vk[i]) & 0x8000) != 0
					: BuiltInKeyDownProvider(vk[i]);
				if (down && !wasDown[i])
				{
					TouchRippleEvent ev = events[nextSlot];
					ev.Active = true;
					ev.X = GetKeyX(Keymap[i]);
					ev.Y = GetKeyY(Keymap[i]);
					ev.Elapsed = 0.0;
					if (RippleRandom)
					{
						HsvToRgb(Random.Shared.Next(360), out ev.R, out ev.G, out ev.B);
					}
					else
					{
						ev.R = RippleColor.R;
						ev.G = RippleColor.G;
						ev.B = RippleColor.B;
					}
					nextSlot = (nextSlot + 1) % MaxEvents;
				}
				wasDown[i] = down;
			}
			for (int i = 0; i < Keymap.Length; i++)
			{
				double keyX = GetKeyX(Keymap[i]);
				double keyY = GetKeyY(Keymap[i]);
				double outR = 0.0, outG = 0.0, outB = 0.0;
				for (int e = 0; e < MaxEvents; e++)
				{
					TouchRippleEvent ev = events[e];
					if (!ev.Active) continue;
					if (ev.Elapsed >= lifetime)
					{
						ev.Active = false;
						continue;
					}
					double dx = keyX - ev.X;
					double dy = keyY - ev.Y;
					double radius = ev.Elapsed * speed;
					double band = 1.0 - Math.Abs(Math.Sqrt(dx * dx + dy * dy) - radius) / width;
					if (band <= 0.0) continue;
					double fade = 1.0 - ev.Elapsed / lifetime;
					double intensity = band * fade;
					outR += ev.R * intensity;
					outG += ev.G * intensity;
					outB += ev.B * intensity;
				}
				SetKey(buf, Keymap[i].Offset,
					(byte)Math.Min(255.0, outR), (byte)Math.Min(255.0, outG), (byte)Math.Min(255.0, outB));
			}
		}, step =>
		{
			double dt = step / 30.0;
			for (int e = 0; e < MaxEvents; e++)
			{
				if (events[e].Active) events[e].Elapsed += dt;
			}
		});
	}

	private void EffectRippleAurora(int gen)
	{
		const int MaxEvents = 20;
		var events = new TouchRippleEvent[MaxEvents];
		for (int i = 0; i < MaxEvents; i++) events[i] = new TouchRippleEvent();
		var vk = new int[Keymap.Length];
		for (int i = 0; i < Keymap.Length; i++) vk[i] = VirtualKeyFor(Keymap[i].Name);
		var wasDown = new bool[Keymap.Length];
		int nextSlot = 0;
		double speed = 2.4 + TouchRippleSpeed * 1.5;
		double width = 1.4 + TouchRippleWidth * 0.35;
		double lifetime = Math.Max(0.4, (2200.0 - TouchRippleSpeed * 110.0) / 1000.0);
		FrameLoop(gen, (byte[] buf) =>
		{
			for (int i = 0; i < Keymap.Length; i++)
			{
				if (vk[i] <= 0) continue;
				bool down = UseGlobalInput || BuiltInKeyDownProvider == null
					? (GetAsyncKeyState(vk[i]) & 0x8000) != 0
					: BuiltInKeyDownProvider(vk[i]);
				if (down && !wasDown[i])
				{
					TouchRippleEvent ev = events[nextSlot];
					ev.Active = true;
					ev.X = GetKeyX(Keymap[i]);
					ev.Y = GetKeyY(Keymap[i]);
					ev.Elapsed = 0.0;
					nextSlot = (nextSlot + 1) % MaxEvents;
				}
				wasDown[i] = down;
			}
			for (int i = 0; i < Keymap.Length; i++)
			{
				double keyX = GetKeyX(Keymap[i]);
				double keyY = GetKeyY(Keymap[i]);
				double outR = 0.0, outG = 0.0, outB = 0.0;
				for (int e = 0; e < MaxEvents; e++)
				{
					TouchRippleEvent ev = events[e];
					if (!ev.Active) continue;
					if (ev.Elapsed >= lifetime)
					{
						ev.Active = false;
						continue;
					}
					double dx = keyX - ev.X;
					double dy = keyY - ev.Y;
					double radius = ev.Elapsed * speed;
					double dist = Math.Sqrt(dx * dx + dy * dy);
					double band = 1.0 - Math.Abs(dist - radius) / width;
					if (band <= 0.0) continue;
					double fade = 1.0 - ev.Elapsed / lifetime;
					double intensity = band * band * fade;
					double hue = 150.0 + Math.Clamp(dist / 14.0, 0.0, 1.0) * 110.0;
					HsvToRgb(hue, out byte r, out byte g, out byte b);
					outR += r * intensity;
					outG += g * intensity;
					outB += b * intensity;
				}
				if (outR + outG + outB <= 0.0) continue;
				EffectMixColor(buf, Keymap[i].Offset, outR, outG, outB);
			}
		}, step =>
		{
			double dt = step / 30.0;
			for (int e = 0; e < MaxEvents; e++)
			{
				if (events[e].Active) events[e].Elapsed += dt;
			}
		});
	}

	private sealed class TouchCurrentEvent
	{
		internal bool Active;
		internal int Row;
		internal double OriginX;
		internal double PalettePhase;
		internal double Elapsed;
	}

	/// <summary>按键所在行向两侧扩散的电流（BetterRGB mode 14）。</summary>
	private void EffectTouchCurrent(int gen)
	{
		const int MaxEvents = 20;
		const int Samples = 4;
		double[] sampleX = { -0.28, 0.28, -0.28, 0.28 };
		var events = new TouchCurrentEvent[MaxEvents];
		for (int i = 0; i < MaxEvents; i++) events[i] = new TouchCurrentEvent();
		var vk = new int[Keymap.Length];
		for (int i = 0; i < Keymap.Length; i++) vk[i] = VirtualKeyFor(Keymap[i].Name);
		var wasDown = new bool[Keymap.Length];
		int nextSlot = 0;
		FrameLoop(gen, (byte[] buf) =>
		{
			for (int i = 0; i < Keymap.Length; i++)
			{
				if (vk[i] <= 0) continue;
				bool down = UseGlobalInput || BuiltInKeyDownProvider == null
					? (GetAsyncKeyState(vk[i]) & 0x8000) != 0
					: BuiltInKeyDownProvider(vk[i]);
				if (down && !wasDown[i])
				{
					TouchCurrentEvent ev = events[nextSlot];
					ev.Active = true;
					ev.Row = EffectVisualRow(Keymap[i]);
					ev.OriginX = GetKeyX(Keymap[i]);
					ev.PalettePhase = Random.Shared.NextDouble();
					ev.Elapsed = 0.0;
					nextSlot = (nextSlot + 1) % MaxEvents;
				}
				wasDown[i] = down;
			}
			double travelSpeed = 1.0 + TouchCurrentSpeed * 1.5;
			double sigma = 0.20 + TouchCurrentWidth * 0.20 + travelSpeed * 0.03;
			double lifetime = (21.0 + sigma * 3.0) / travelSpeed;
			for (int i = 0; i < Keymap.Length; i++)
			{
				double sumR = 0.0, sumG = 0.0, sumB = 0.0;
				int row = EffectVisualRow(Keymap[i]);
				for (int s = 0; s < Samples; s++)
				{
					double sampleR = 0.0, sampleG = 0.0, sampleB = 0.0;
					double x = GetKeyX(Keymap[i]) + sampleX[s];
					for (int e = 0; e < MaxEvents; e++)
					{
						TouchCurrentEvent ev = events[e];
						if (!ev.Active || ev.Row != row) continue;
						if (ev.Elapsed >= lifetime)
						{
							ev.Active = false;
							continue;
						}
						double radius = ev.Elapsed * travelSpeed;
						double delta = Math.Abs(Math.Abs(x - ev.OriginX) - radius);
						double intensity = Math.Exp(-(delta * delta) / (2.0 * sigma * sigma));
						double edgeFade = 1.0 - SmoothUnit(ev.Elapsed / lifetime);
						double phase = ev.PalettePhase + (x - ev.OriginX) * 0.045 + ev.Elapsed * 0.12;
						SamplePaletteLinear(TouchCurrentColors, phase, out double r, out double g, out double b);
						sampleR += r * intensity * edgeFade;
						sampleG += g * intensity * edgeFade;
						sampleB += b * intensity * edgeFade;
					}
					sumR += Math.Min(1.0, sampleR);
					sumG += Math.Min(1.0, sampleG);
					sumB += Math.Min(1.0, sampleB);
				}
				SetKeyLinear(buf, Keymap[i].Offset, sumR / Samples, sumG / Samples, sumB / Samples);
			}
		}, step =>
		{
			double dt = step / 30.0;
			for (int e = 0; e < MaxEvents; e++)
			{
				if (events[e].Active) events[e].Elapsed += dt;
			}
		});
	}

	/// <summary>涟漪：沿左右方向排开多个环心，每个环心只有一圈在扩，彼此错开（固件 6 的形态）。</summary>
	/// <remarks>不是从两侧边缘起环，也不是单点叠三环 —— 多个环心横排、各自单环连续外扩，
	/// 到边缘淡出后从本环心重来，视觉上才是「一片水面多点涟漪」。</remarks>
	private void EffectLocalRipple(int gen)
	{
		const int Sources = 4;
		const double MaxRadius = 9.0;
		double leftX = double.MaxValue;
		double rightX = double.MinValue;
		double midRow = 0.0;
		foreach (KeyEntry key in Keymap)
		{
			double x = GetKeyX(key);
			leftX = Math.Min(leftX, x);
			rightX = Math.Max(rightX, x);
			midRow += key.Row;
		}
		midRow /= Math.Max(1, Keymap.Length);
		double[] centers = new double[Sources];
		double[] radii = new double[Sources];
		for (int i = 0; i < Sources; i++)
		{
			// 环心横排在 x 的 1/8…7/8 处，避开左右边缘（贴边起环会像两条竖线）。
			centers[i] = (leftX + (rightX - leftX) * (i + 0.5) / Sources) * 0.62;
			// 初相位错开，避免所有环同时归零造成「一跳一跳」。
			radii[i] = MaxRadius * i / Sources;
		}
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				double dx = GetKeyX(key) * 0.62;
				double dy = (double)key.Row - midRow;
				double best = 0.0;
				for (int i = 0; i < Sources; i++)
				{
					double delta = Math.Sqrt((dx - centers[i]) * (dx - centers[i]) + dy * dy) - radii[i];
					double fade = 1.0 - radii[i] / MaxRadius;
					if (fade <= 0.0) continue;
					double level = Math.Exp(-delta * delta / 4.5) * fade;
					if (level > best) best = level;
				}
				if (best <= 0.02) continue;
				SetKey(buf, key.Offset, StaticColor, best);
			}
		}, step =>
		{
			double delta = 0.12 * (1.0 + (RippleOSpeed - 4) * 0.12) * step;
			for (int i = 0; i < Sources; i++)
			{
				radii[i] += delta;
				if (radii[i] > MaxRadius) radii[i] -= MaxRadius;
			}
		});
	}

	private void EffectReactive(int gen)
	{
		var wasDown = new bool[Keymap.Length];
		var vk = new int[Keymap.Length];
		for (int i = 0; i < Keymap.Length; i++)
		{
			vk[i] = VirtualKeyFor(Keymap[i].Name);
		}
		var fadeLife = new double[Keymap.Length];
		var rr = new byte[Keymap.Length];
		var gg = new byte[Keymap.Length];
		var bb = new byte[Keymap.Length];
		double curStep = 1.0;
		_reactiveTick = 0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double duration = Math.Max(1, ReactiveDuration);
			for (int i = 0; i < Keymap.Length; i++)
			{
				if (vk[i] <= 0) continue;
				bool keyDown = UseGlobalInput || BuiltInKeyDownProvider == null
					? (GetAsyncKeyState(vk[i]) & 0x8000) != 0
					: BuiltInKeyDownProvider(vk[i]);
				if (keyDown)
				{
					if (!wasDown[i])
					{
						if (ReactiveRandom)
						{
							rr[i] = (byte)Random.Shared.Next(256);
							gg[i] = (byte)Random.Shared.Next(256);
							bb[i] = (byte)Random.Shared.Next(256);
						}
						else
						{
							rr[i] = ReactiveColor.R;
							gg[i] = ReactiveColor.G;
							bb[i] = ReactiveColor.B;
						}
					}
					wasDown[i] = true;
					fadeLife[i] = duration;
				}
				else
				{
					wasDown[i] = false;
				}
			}
			for (int i = 0; i < Keymap.Length; i++)
			{
				if (vk[i] <= 0) continue;
				if (wasDown[i])
				{
					SetKey(buf, Keymap[i].Offset, rr[i], gg[i], bb[i]);
				}
				else if (fadeLife[i] > 0.0)
				{
					double fade = fadeLife[i] / duration;
					SetKey(buf, Keymap[i].Offset, (byte)(rr[i] * fade), (byte)(gg[i] * fade), (byte)(bb[i] * fade));
					fadeLife[i] = Math.Max(0.0, fadeLife[i] - curStep);
				}
			}
		}, step =>
		{
			curStep = step;
		});
	}

	/// <summary>按键位置起彩色涟漪：半宽 2.2、全亮半径 20、衰减 6、gamma 0.65。</summary>
	private void EffectColorfulRipple(int gen)
	{
		const int RippleSpeed = 5;
		var vk = new int[Keymap.Length];
		for (int i = 0; i < Keymap.Length; i++)
		{
			vk[i] = VirtualKeyFor(Keymap[i].Name);
		}
		var held = new bool[Keymap.Length];
		var ripples = new List<RippleMark>(8);
		_reactiveTick = 0;
		int frames = 0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double progress = ReactiveProgress();
			int pressed = 0;
			for (int i = 0; i < Keymap.Length; i++)
			{
				if (vk[i] <= 0) continue;
				bool keyDown = UseGlobalInput || BuiltInKeyDownProvider == null
					? (GetAsyncKeyState(vk[i]) & 0x8000) != 0
					: BuiltInKeyDownProvider(vk[i]);
				if (!keyDown)
				{
					held[i] = false;
					continue;
				}
				pressed++;
				if (held[i]) continue;
				held[i] = true;
				ripples.Add(new RippleMark(GetKeyX(Keymap[i]), Keymap[i].Row, Random.Shared.NextDouble() * 360.0));
				if (ripples.Count > 8) ripples.RemoveAt(0);
			}
			double frameMax = 0.0;
			for (int i = 0; i < Keymap.Length; i++)
			{
				double x = GetKeyX(Keymap[i]);
				double best = 0.0;
				Color color = Color.Black;
				foreach (RippleMark ripple in ripples)
				{
					double dx = x - ripple.X;
					double dy = ((double)Keymap[i].Row - ripple.Y) * 2.1;
					double distance = Math.Sqrt(dx * dx + dy * dy);
					double lit = RippleIntensity(distance, ripple.Radius, ripple.Opacity);
					if (lit <= best) continue;
					best = lit;
					color = HueToColor(ripple.Hue + distance * 18.0 + ripple.Radius * 7.0);
				}
				if (best > 0.01)
				{
					SetKey(buf, Keymap[i].Offset, color, best);
					if (best > frameMax) frameMax = best;
				}
			}
			if (++frames <= 3 || pressed > 0)
			{
				Logger.WriteError($"[ripple] frame={frames} pressed={pressed} rings={ripples.Count} max={frameMax:0.00}");
			}
			double expansion = RippleExpansion(RippleSpeed, progress);
			for (int i = ripples.Count - 1; i >= 0; i--)
			{
				ripples[i].Radius += expansion;
				ripples[i].Opacity = RippleOpacity(ripples[i].Radius);
				if (ripples[i].Opacity <= 0.01) ripples.RemoveAt(i);
			}
		}, _ => { });
	}

	internal static double RippleExpansion(int speed, double progress) =>
		(0.09 + Math.Clamp(speed, 1, 20) * 0.045) * progress;

	internal static double RippleOpacity(double radius) =>
		radius <= 20.0 ? 1.0 : Math.Max(0.0, 1.0 - (radius - 20.0) / 6.0);

	internal static double RippleIntensity(double distance, double radius, double opacity)
	{
		double ring = Math.Abs(distance - radius);
		double falloff = Math.Max(0.0, 1.0 - ring / 2.2) * opacity;
		return falloff > 0.0 ? Math.Pow(falloff, 0.65) : 0.0;
	}

	private sealed class RippleMark(double x, double y, double hue)
	{
		internal double X { get; } = x;
		internal double Y { get; } = y;
		internal double Hue { get; } = hue;
		internal double Radius { get; set; }
		internal double Opacity { get; set; } = 1.0;
	}
}
