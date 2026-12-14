namespace PawnIO;

//

//
//   * Capabilities 位布局（由 IntelOcMailbox.Command(1, domain, 0) 读回）：
//       bit10 (0x400) -> 支持电压偏移（VoltageSupported）
//       bit8  (0x100) -> 支持倍频（RatioSupported）+ 低 8 位 = 最大倍频
//   * Value 位布局（由 IntelOcMailbox.Command(16, domain, 0) 读回）：
//       低 8 位   -> 当前倍频（Ratio）
//       位 21..31 -> 11 位补码电压偏移（OffsetMv，见 IntelOcMailbox.DecodeOffset）
//

//    只有 RuntimeCpuTuning 的 Intel 分支才会构造它。

internal sealed record IntelOcDomain(int Id, uint Value, uint Capabilities)
{
	public bool VoltageSupported => (Capabilities & 0x400) != 0;

	public bool RatioSupported
	{
		get
		{
			if ((Capabilities & 0x100) != 0 && MaximumRatio >= Ratio)
			{
				return Ratio > 0;
			}
			return false;
		}
	}

	public int MaximumRatio => (int)(Capabilities & 0xFF);

	public int Ratio => (int)(Value & 0xFF);

	public decimal OffsetMv => IntelOcMailbox.DecodeOffset(Value);
}
