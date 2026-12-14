using System;
using System.Threading.Tasks;
using MROToolkit.Hardware;

namespace MROToolkit.Battery;

internal enum ChargeLimitEffect
{
	/// <summary>无法判定：0x0742 读不到（通道不可用 / 机型差异）。</summary>
	Undetermined,
	/// <summary>生效：0x0742 bit2 = 1。</summary>
	Verified,
	/// <summary>未生效：0x0742 读得到但 bit2 ≠ 1。</summary>
	Ineffective
}

internal sealed class ChargeLimitEffectRecord
{
	internal ChargeLimitEffectRecord(int limit, ChargeLimitEffect effect, ChargeLimitEcProbe probe, DateTime checkedAt, bool superseded)
	{
		Limit = limit;
		Effect = effect;
		Probe = probe;
		CheckedAt = checkedAt;
		Superseded = superseded;
	}

	internal static readonly ChargeLimitEffectRecord None = new(-1, ChargeLimitEffect.Undetermined, ChargeLimitEcProbe.Empty, DateTime.MinValue, false);

	/// <summary>本次判定对应的命令上限（%）。</summary>
	internal int Limit { get; }

	internal ChargeLimitEffect Effect { get; }

	/// <summary>判定当时只读探测到的全部原始值。</summary>
	internal ChargeLimitEcProbe Probe { get; }

	internal DateTime CheckedAt { get; }

	/// <summary>结果产生时已被更新的一次写入取代（仅留档，不采纳为"最近一次"）。</summary>
	internal bool Superseded { get; }

	internal string DescribeVerdict()
	{
		return Effect switch
		{
			ChargeLimitEffect.Verified => "生效",
			ChargeLimitEffect.Ineffective => "未生效",
			_ => "无法判定"
		};
	}
}

internal static class ChargeLimitEffectEvidence
{
	private static readonly object Gate = new object();

	private static int _generation;

	private static ChargeLimitEffectRecord _latest = ChargeLimitEffectRecord.None;

	internal static ChargeLimitEffectRecord Latest
	{
		get
		{
			lock (Gate)
			{
				return _latest;
			}
		}
	}

	internal static void Begin(int limit)
	{
		if (limit < EcChargeLimit.MinimumPercent || limit > EcChargeLimit.MaximumPercent)
		{
			return;
		}
		if (limit >= 100)
		{
			// 上限 100% ＝ 不限充：0x0742 的 bit2 只对 <100% 的限充有意义，

			_ = Task.Run(delegate
			{
				try
				{
					ChargeLimitEcProbe probe = EcChargeLimit.ProbeRegisters();
					Logger.WriteLine($"限充真效果判据：命令上限 100%（＝不限充），跳过生效判定（0x{EcChargeLimit.EffectRegister:X3} bit2 只对 <100% 的限充有意义）；只读探测 {probe.DescribeAll()}；通道 {probe.ChannelNote}");
				}
				catch (Exception ex)
				{
					Logger.WriteLine("限充只读探测失败（不影响限充本身）：" + ex.Message);
				}
			});
			return;
		}
		int generation;
		lock (Gate)
		{
			generation = ++_generation;
		}

		Task gateRestore = EcChargeLimit.GateRestoreCompleted;
		_ = Task.Run(async delegate
		{
			try
			{
				await gateRestore.ConfigureAwait(continueOnCapturedContext: false);
				await Task.Delay(EcChargeLimit.EffectCheckDelayMs).ConfigureAwait(continueOnCapturedContext: false);
				Observe(generation, limit);
			}
			catch (Exception ex)
			{
				Logger.WriteLine("限充真效果判据执行失败（不影响限充本身）：" + ex.Message);
			}
		});
	}

	internal static ChargeLimitEffectRecord Observe(int generation, int limit)
	{
		ChargeLimitEcProbe probe = EcChargeLimit.ProbeRegisters();
		bool? bitSet = probe.EffectBitSet;
		ChargeLimitEffect effect;
		string verdictBasis;
		if (!bitSet.HasValue)
		{
			// 0x7B9 之外的辅助位都读不到 ⇒ 如实按"无法判定"，既不当成功也不当失败。
			effect = ChargeLimitEffect.Undetermined;
			verdictBasis = "bit2 读不到";
		}
		else if (bitSet.Value)
		{
			effect = ChargeLimitEffect.Verified;
			verdictBasis = "bit2=1（控制环路激活）";
		}
		else
		{
			// 二级判据：bit2 只表示"控制环路激活"，靠存储值维持的机型上本来就是 0。
			// 此时若 0x7B9 的 bit7（REACHED 已到上限）已置、且低 7 位等于目标值，同样说明已经限住。
			bool reached = probe.Upper >= 0
				&& (probe.Upper & 0x80) != 0
				&& (probe.Upper & EcChargeLimit.PercentMask) == limit;
			if (reached)
			{
				effect = ChargeLimitEffect.Verified;
				verdictBasis = "bit2=0，但 0x" + EcChargeLimit.UpperRegister.ToString("X3") + " 已到上限（bit7=1 且值=" + limit + "）";
			}
			else
			{
				effect = ChargeLimitEffect.Ineffective;
				verdictBasis = "bit2=0 且 0x" + EcChargeLimit.UpperRegister.ToString("X3") + " 未显示已到上限";
			}
		}
		bool superseded;
		lock (Gate)
		{
			superseded = generation != _generation;
			if (!superseded)
			{
				_latest = new ChargeLimitEffectRecord(limit, effect, probe, DateTime.Now, superseded: false);
			}
		}
		string verdictText = effect switch
		{
			ChargeLimitEffect.Verified => "✅ 生效",
			ChargeLimitEffect.Ineffective => "❌ 未生效",
			_ => "⚠️ 无法判定",
		};
		string effectRaw = ChargeLimitEcProbe.FormatRaw(probe.Effect);
		string bitText = (bitSet.HasValue ? (bitSet.Value ? "1" : "0") : "?");
		string auxUpper = (probe.Upper < 0) ? "不可读" : (EcChargeLimit.PercentFor(probe.Upper) + "%（已掩 bit7「已启用」标志，低 7 位才是百分数；原始值见上面只读探测）");
		Logger.WriteLine(
			$"限充真效果判据（上游判据 0x{EcChargeLimit.EffectRegister:X3} bit2）{verdictText}：命令上限 {limit}%；" +
			$"0x{EcChargeLimit.EffectRegister:X3}={effectRaw}（bit2={bitText}·判据：{verdictBasis}）{(superseded ? "［已被更新的一次写入取代，仅留档］" : "")}；" +
			$"只读探测 {probe.DescribeAll()}；通道 {probe.ChannelNote}；" +
			$"辅助信息（旧判据）：0x{EcChargeLimit.UpperRegister:X3} 回读 {auxUpper}");
		return new ChargeLimitEffectRecord(limit, effect, probe, DateTime.Now, superseded);
	}

	/// <summary>测试/自检用：清空代次与最近一次结果。</summary>
	internal static void ResetForTests()
	{
		lock (Gate)
		{
			_generation = 0;
			_latest = ChargeLimitEffectRecord.None;
		}
	}
}
