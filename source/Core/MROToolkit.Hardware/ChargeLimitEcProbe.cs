namespace MROToolkit.Hardware;

internal readonly struct ChargeLimitEcProbe
{

	internal const int Unreadable = -1;

	internal ChargeLimitEcProbe(int upper, int lower, int gate, int effect, int storedLimit, int romId, bool channelOpened, string channelNote)
	{
		Upper = upper;
		Lower = lower;
		Gate = gate;
		Effect = effect;
		StoredLimit = storedLimit;
		RomId = romId;
		ChannelOpened = channelOpened;
		ChannelNote = channelNote;
	}

	/// <summary>未探测过的空值（全部不可读）。</summary>
	internal static readonly ChargeLimitEcProbe Empty = new(-1, -1, -1, -1, -1, -1, false, "未探测");

	internal int Upper { get; }

	internal int Lower { get; }

	internal int Gate { get; }

	internal int Effect { get; }

	internal int StoredLimit { get; }

	internal int RomId { get; }

	/// <summary>通道（\\.\ACPIDriver）是否打开成功。</summary>
	internal bool ChannelOpened { get; }

	internal string ChannelNote { get; }

	/// <summary>0x0742 的 bit2 是否置位；null = 该寄存器读不到（⇒ 无法判定）。</summary>
	internal bool? EffectBitSet => (Effect < 0) ? null : ((Effect & EcChargeLimit.EffectBitMask) != 0);

	/// <summary>把原始字节格式化成日志用文本；不可读时明确写"不可读"。</summary>
	internal static string FormatRaw(int raw)
	{
		return (raw < 0) ? "不可读" : ("0x" + raw.ToString("X2"));
	}

	/// <summary>把 0x0742 的原始值与 bit2 一起格式化成"生效 / 未生效 / 无法判定"的依据片段。</summary>
	internal string DescribeEffect()
	{
		if (Effect < 0)
		{
			return "无法判定（0x0742 读不到）";
		}
		bool set = (Effect & EcChargeLimit.EffectBitMask) != 0;
		return $"{(set ? "生效" : "未生效")}（0x0742=0x{Effect:X2}，bit2={(set ? 1 : 0)}）";
	}

	internal string DescribeAll()
	{
		string upperNote = (Upper < 0)
			? string.Empty
			: $"（bit7={(((Upper & EcChargeLimit.EnabledFlagMask) != 0) ? "1=已启用限充" : "0")}，低 7 位=0x{(Upper & EcChargeLimit.PercentMask).ToString("X2")}={EcChargeLimit.PercentFor(Upper)}%）";
		return $"0x{EcChargeLimit.UpperRegister:X3}={FormatRaw(Upper)}{upperNote}、0x{EcChargeLimit.LowerRegister:X3}={FormatRaw(Lower)}、"
			+ $"0x{EcChargeLimit.GateRegister:X3}={FormatRaw(Gate)}、0x{EcChargeLimit.EffectRegister:X3}={FormatRaw(Effect)}、"
			+ $"0x{EcChargeLimit.RomIdRegister:X3}={FormatRaw(RomId)}、0x{EcChargeLimit.StoredLimitRegister:X3}={FormatRaw(StoredLimit)}";
	}
}
