using System;

namespace MROToolkit.Hardware;

/// <summary>
/// 自定义层合成器：1→3 层自下而上叠加，3 个复用 512B 缓冲（累积/当前层/上一帧），零每帧分配。
/// <para>混合公式（a=上层，b=下层累积，α=opacity/100）：</para>
/// <para>Normal: a*α + b*(1-α)；Add: min(255, a*α + b)；</para>
/// <para>Screen: 255 - (255 - a*α)*(255 - b)/255；Multiply: (a*α)*b/255。</para>
/// </summary>
internal sealed class UserEffectCompositor
{
	private readonly byte[] _accumulated = new byte[KeyboardRgb.BufSize];
	private readonly byte[] _layer = new byte[KeyboardRgb.BufSize];
	private readonly byte[] _previous = new byte[KeyboardRgb.BufSize];

	internal byte[] Accumulated => _accumulated;

	internal byte[] LayerScratch => _layer;

	internal byte[] Previous => _previous;

	internal void Begin() => Array.Clear(_accumulated);

	internal void ApplyLayer(ReadOnlySpan<byte> upper, int opacity, UserMixMode mode) =>
		Blend(_accumulated, upper, _accumulated, opacity, mode);

	/// <summary>当前累积帧是否与上一帧不同（上一帧在 <see cref="Commit" /> 时记录）。</summary>
	internal bool Changed() => !_accumulated.AsSpan().SequenceEqual(_previous);

	internal void Commit() => Buffer.BlockCopy(_accumulated, 0, _previous, 0, KeyboardRgb.BufSize);

	internal static byte MixChannel(byte lower, byte upper, int opacity, UserMixMode mode)
	{
		double alpha = Math.Clamp(opacity, UserLayer.MinOpacity, UserLayer.MaxOpacity) / 100.0;
		double a = upper * alpha;
		double b = lower;
		double value = mode switch
		{
			UserMixMode.Add => Math.Min(255.0, a + b),
			UserMixMode.Screen => 255.0 - (255.0 - a) * (255.0 - b) / 255.0,
			UserMixMode.Multiply => a * b / 255.0,
			_ => a + b * (1.0 - alpha)
		};
		return (byte)Math.Clamp((int)(value + 0.5), 0, 255);
	}

	internal static void Blend(ReadOnlySpan<byte> lower, ReadOnlySpan<byte> upper, Span<byte> output,
		int opacity, UserMixMode mode)
	{
		if (lower.Length < KeyboardRgb.BufSize || upper.Length < KeyboardRgb.BufSize
			|| output.Length < KeyboardRgb.BufSize)
		{
			throw new ArgumentException("合成缓冲必须为 512 字节");
		}
		for (int i = 0; i < KeyboardRgb.BufSize; i++)
		{
			output[i] = MixChannel(lower[i], upper[i], opacity, mode);
		}
	}
}
