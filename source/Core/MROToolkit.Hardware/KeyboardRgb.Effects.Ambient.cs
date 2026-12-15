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
	private void EffectAudioSpectrum(int gen)
	{
		const int Cols = 18;
		double[] level = new double[Cols];
		double[] smooth = new double[Cols];
		double[] target = new double[Cols];
		long frame = 0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double rate = Math.Clamp(EffectSpeed, 1, 20) / 10.0;
			int n = Math.Max(1, (int)(8.0 / rate));
			frame++;
			if (frame % n == 0)
			{
				for (int c = 0; c < Cols; c++)
				{
					double v = 2.0 * Math.Sin(0.5 * c + 0.1 * frame) + 1.0;
					if (Random.Shared.Next(100) <= 34) v += Random.Shared.Next(100) / 20.0;
					target[c] = Math.Min(v, 6.0);
				}
			}
			for (int c = 0; c < Cols; c++)
			{
				smooth[c] = 0.6 * smooth[c] + 0.3 * (target[c] - level[c]);
				level[c] = Math.Max(0.0, level[c] + rate * smooth[c]);
				target[c] *= 0.95;
			}
			for (int c = 0; c < Cols; c++)
			{
				int whole = (int)Math.Floor(level[c]);
				double frac = level[c] - whole;
				int minRow = 6 - whole;
				for (int row = 6; row >= 0 && row >= minRow; row--)
				{
					double intensity = row == minRow ? Math.Max(0.15, frac) : 1.0;
					HsvToRgb(120.0 - 18.0 * (6 - row), out byte r, out byte g, out byte b);
					foreach (KeyEntry key in Keymap)
					{
						if (key.Row != row) continue;
						if (Math.Abs(GetKeyX(key) - c - 0.5) >= 0.6) continue;
						EffectMixColor(buf, key.Offset, r * intensity, g * intensity, b * intensity);
					}
				}
			}
		}, _ => { });
	}

	private void EffectScreenCrosshair(int gen)
	{
		double t = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				double dx = GetKeyX(key) - 10.0;
				double dy = key.Row - 3.0;
				double adx = Math.Abs(dx);
				double ady = Math.Abs(dy);
				double d = Math.Sqrt(dx * dx + dy * dy);
				double level = 0.0;
				double ring = Math.Abs(d - t);
				if (ring < 1.0) level = 1.0 - ring;
				double lim = t + 1.0;
				if (ady < 0.5 && adx < lim)
				{
					level = Math.Max(level, 0.7 * (1.0 - adx / lim));
				}
				if (adx < 0.5 && ady < lim)
				{
					level = Math.Max(level, 0.7 * (1.0 - ady / lim));
				}
				if (d < 1.2) level = Math.Max(level, 0.9 * (1.0 - d / 1.2));
				if (d > 4.5 && d < 6.0 && (adx < 1.5 || ady < 1.5))
				{
					level = Math.Max(level, 0.5 * (1.0 - Math.Abs(d - 5.25) / 0.75));
				}
				if (level <= 0.0) continue;
				byte r = (byte)(int)(255.0 * level);
				byte g = (byte)(int)((byte)(int)(60.0 * level + 40.0 * (1.0 - level)) * level);
				byte b = (byte)(int)((byte)(int)(20.0 * level) * level);
				EffectMixColor(buf, key.Offset, r, g, b);
			}
		}, step =>
		{
			t += EffectPhase(0.12, 10.0, step);
			if (t > 8.0) t = 0.0;
		});
	}

	private void EffectScreenSync(int gen)
	{
		using var capture = new ScreenAmbientCapture();
		FrameLoop(gen, (byte[] buf) =>
		{
			if (capture.Ready && capture.Capture())
			{
				foreach (KeyEntry key in Keymap)
				{
					int r0 = key.Row, c0 = key.Col;
					int sumR = 0, sumG = 0, sumB = 0, n = 0;
					for (int dr = -1; dr <= 1; dr++)
					{
						int r = r0 + dr;
						if (r < 0 || r > 6) continue;
						int sy = Math.Clamp((int)((r + 0.5) * ScreenAmbientCapture.Height / 7.0), 0, ScreenAmbientCapture.Height - 1);
						for (int dc = -1; dc <= 1; dc++)
						{
							int c = c0 + dc;
							if (c < 0 || c > 19) continue;
							int sx = Math.Clamp((int)((c + 0.5) * ScreenAmbientCapture.Width / 20.0), 0, ScreenAmbientCapture.Width - 1);
							capture.Sample(sx, sy, out byte sb0, out byte sg0, out byte sr0);
							sumR += sr0;
							sumG += sg0;
							sumB += sb0;
							n++;
						}
					}
					EffectMixColor(buf, key.Offset, sumR / n, sumG / n, sumB / n);
				}
				return;
			}
			double s = 0.3 * (1.0 + Math.Sin(Environment.TickCount64 / 1000.0));
			byte sr = (byte)(int)(20.0 * s);
			byte sg = (byte)(int)(60.0 * s);
			byte sb = (byte)(int)(180.0 * s);
			foreach (KeyEntry key in Keymap)
			{
				EffectMixColor(buf, key.Offset, sr, sg, sb);
			}
		}, _ => { });
	}

	private void EffectScreenAmbient(int gen)
	{
		using var capture = new ScreenAmbientCapture();
		var prevR = new double[Keymap.Length];
		var prevG = new double[Keymap.Length];
		var prevB = new double[Keymap.Length];
		bool initialized = false;
		if (!capture.Ready)
		{
			_stream?.SetFeature(new byte[512]);
			return;
		}
		int radius = Math.Clamp(AmbientBlur, 1, 8);
		double response = 0.08 + Math.Clamp(AmbientResponse, 1, 10) * 0.052;
		FrameLoop(gen, (byte[] buf) =>
		{
			if (!capture.Capture())
			{
				return;
			}
			for (int i = 0; i < Keymap.Length; i++)
			{
				double keyX = GetKeyX(Keymap[i]);
				double keyY = GetKeyY(Keymap[i]);
				int centerX = (int)(keyX / 19.0 * (ScreenAmbientCapture.Width - 1) + 0.5);
				int centerY = (int)(keyY / 5.25 * (ScreenAmbientCapture.Height - 1) + 0.5);
				centerX = Math.Clamp(centerX, 0, ScreenAmbientCapture.Width - 1);
				centerY = Math.Clamp(centerY, 0, ScreenAmbientCapture.Height - 1);
				double sumR = 0.0, sumG = 0.0, sumB = 0.0, sumWeight = 0.0;
				for (int dy = -radius; dy <= radius; dy++)
				{
					int sy = centerY + dy;
					if (sy < 0 || sy >= ScreenAmbientCapture.Height) continue;
					for (int dx = -radius; dx <= radius; dx++)
					{
						int sx = centerX + dx;
						if (sx < 0 || sx >= ScreenAmbientCapture.Width) continue;
						double weight = 1.0 - Math.Sqrt(dx * dx + dy * dy) / (radius + 1.0);
						if (weight <= 0.0) continue;
						capture.Sample(sx, sy, out byte b, out byte g, out byte r);
						sumR += SrgbToLinear(r) * weight;
						sumG += SrgbToLinear(g) * weight;
						sumB += SrgbToLinear(b) * weight;
						sumWeight += weight;
					}
				}
				double targetR = sumWeight > 0.0 ? sumR / sumWeight : 0.0;
				double targetG = sumWeight > 0.0 ? sumG / sumWeight : 0.0;
				double targetB = sumWeight > 0.0 ? sumB / sumWeight : 0.0;
				if (!initialized)
				{
					prevR[i] = targetR;
					prevG[i] = targetG;
					prevB[i] = targetB;
				}
				else
				{
					prevR[i] += (targetR - prevR[i]) * response;
					prevG[i] += (targetG - prevG[i]) * response;
					prevB[i] += (targetB - prevB[i]) * response;
				}
				SetKeyLinear(buf, Keymap[i].Offset, prevR[i], prevG[i], prevB[i]);
			}
			initialized = true;
		}, _ => { });
	}

	/// <summary>音频联动：输出回环频谱按列映射到键位高度。</summary>
	private void EffectAudioReactive(int gen)
	{
		AudioSpectrumSource? spectrum;
		try
		{
			spectrum = new AudioSpectrumSource();
		}
		catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or NotSupportedException)
		{
			Logger.WriteError("[audio-fx] 回环不可用：" + ex.Message);
			spectrum = null;
		}
		if (spectrum == null)
		{
			_stream?.SetFeature(new byte[512]);
			return;
		}
		using (spectrum)
		{
			if (!spectrum.IsActive)
			{
				_stream?.SetFeature(new byte[512]);
				return;
			}
			double[] columns = Keymap.Select(item => GetKeyX(item)).Distinct().OrderBy(item => item).ToArray();
			int bandCount = columns.Length;
			int[] bandOf = new int[Keymap.Length];
			for (int i = 0; i < Keymap.Length; i++)
			{
				bandOf[i] = Array.IndexOf(columns, GetKeyX(Keymap[i]));
			}
			var shown = new double[bandCount];
			var previous = new double[bandCount];
			var target = new double[bandCount];
			var bands = new float[bandCount];
			double peak = 0.0;
			double average = 0.0;
			double strength = Math.Clamp(AppConfig.Get("audio_strength", 50) / 100.0, 0.1, 2.0);
			Color[] palette = AudioPalette();
			_reactiveTick = 0;
			int audioFrames = 0;
			Logger.WriteError($"[audio-fx] start bands={bandCount} active={spectrum.IsActive}");
			FrameLoop(gen, (byte[] buf) =>
			{
				double progress = ReactiveProgress();
				spectrum.ReadSpectrum(bands);
				if (++audioFrames <= 5 || audioFrames % 300 == 0)
				{
					float maxBand = 0f;
					for (int i = 0; i < bandCount; i++) maxBand = Math.Max(maxBand, bands[i]);
					Logger.WriteError($"[audio-fx] frame={audioFrames} max={maxBand:0.00}");
				}
				for (int i = 0; i < bandCount; i++)
				{
					target[i] = AudioColumnShape(bands, i, strength);
				}
				double mean = 0.0;
				double delta = 0.0;
				for (int i = 0; i < bandCount; i++)
				{
					mean += target[i];
					delta += Math.Max(0.0, target[i] - previous[i]);
					previous[i] = target[i];
				}
				mean /= Math.Max(1, bandCount);
				delta /= Math.Max(1, bandCount);
				double energy = Math.Clamp(delta * 5.0 + Math.Abs(mean - average) * 3.0, 0.0, 1.0);
				average = mean;
				peak += (energy - peak) * (1.0 - Math.Pow(energy > peak ? 0.72 : 0.94, progress));
				double rise = (0.075 + peak * 0.12) * progress * (strength * 1.35);
				double fall = (0.025 + peak * 0.065) * progress * (strength * 1.35);
				for (int i = 0; i < bandCount; i++)
				{
					shown[i] = target[i] > shown[i]
						? Math.Min(target[i], shown[i] + rise)
						: Math.Max(target[i], shown[i] - fall);
				}
				for (int i = 0; i < Keymap.Length; i++)
				{
					int band = bandOf[i];
					if (band < 0) continue;
					double lit = AudioKeyLit(shown[band], Keymap[i].Row);
					if (lit > 0.01)
					{
						SetKey(buf, Keymap[i].Offset, palette[band % palette.Length], lit);
					}
				}
			}, _ => { });
		}
	}

	/// <summary>音频列配色：audio_colors = 逗号分隔 RRGGBB，缺省用内置八色。</summary>
	private static Color[] AudioPalette()
	{
		var colors = new List<Color>();
		foreach (string item in (AppConfig.GetString("audio_colors", "") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
		{
			string hex = item.Trim();
			if (hex.Length != 6 || !int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out int rgb)) continue;
			colors.Add(Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255));
		}
		return colors.Count > 0 ? colors.ToArray() : AudioColumnColors;
	}

	/// <summary>单列频谱整形：邻带加权、列位渐亮、中段微凸、末端提亮，再按强度压曲线。</summary>
	internal static double AudioColumnShape(float[] bands, int index, double strength)
	{
		int count = bands.Length;
		double weighted = bands[index] * 0.68;
		double weight = 0.68;
		if (index > 0)
		{
			weighted += bands[index - 1] * 0.16;
			weight += 0.16;
		}
		if (index + 1 < count)
		{
			weighted += bands[index + 1] * 0.16;
			weight += 0.16;
		}
		double position = (double)index / Math.Max(1, count - 1);
		double ramp = 0.92 + position * 0.08;
		double centered = (position - 0.52) / 0.24;
		double bump = 1.0 + 0.07 * Math.Exp(-centered * centered);
		double edge = index >= count - 2 ? 1.08 : 1.0;
		double value = Math.Clamp(weighted / weight * ramp * bump * edge, 0.0, 1.0);
		if (value > 0.0 && value < 1.0)
		{
			double gamma = 0.75 + Math.Clamp(strength, 0.1, 2.0) * 0.25;
			double raised = Math.Pow(value, gamma);
			double lowered = Math.Pow(1.0 - value, gamma);
			value = raised / (raised + lowered);
		}
		return value;
	}

	/// <summary>列能量 → 键位亮度：按行高从上往下点亮。</summary>
	internal static double AudioKeyLit(double level, int row)
	{
		double lit = Math.Clamp(level * 8.6 - (6.0 - row), 0.0, 1.0);
		return lit > 0.01 ? Math.Pow(lit, 0.82) : 0.0;
	}
}
