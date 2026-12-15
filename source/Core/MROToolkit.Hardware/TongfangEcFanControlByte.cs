namespace MROToolkit.Hardware;

/// <summary>同方 EC 0x0751 的共享状态：模式位与独立强冷位分开提交。</summary>
internal static class TongfangEcFanControlByte
{
	internal const byte ModeMask = 0xB0;

	internal const byte FanBoostBit = 0x40;

	internal static readonly object Gate = new object();
}
